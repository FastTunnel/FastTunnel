// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Text.Json;
using FastTunnel.Control.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 统一错误响应。规范第 7 节要求机器可读错误码与请求追踪 ID，且判定口径固定：
/// 并发冲突与幂等键内容不一致 <c>409</c>、配额或频率超限 <c>429</c>、租户外资源按 <c>404</c>。
/// 前端与节点都按 <c>code</c> 分支，所以文案改动不能影响判定，这里把 code 固定成契约的一部分。
/// </summary>
public sealed class ControlProblemDetails : ProblemDetails
{
    [System.Text.Json.Serialization.JsonPropertyName("code")]
    public string? Code { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("trace_id")]
    public string? TraceId { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("target")]
    public string? Target { get; set; }
}

public static class ProblemResults
{
    /// <summary>请求追踪 ID 的来源：优先沿用上游传入的 <c>X-Request-Id</c>，便于跨服务串起来。</summary>
    public const string RequestIdHeader = "X-Request-Id";

    public static ControlProblemDetails From(ControlException error, string requestId)
    {
        var problem = new ControlProblemDetails
        {
            Status = error.Status,
            Title = error.Status switch
            {
                400 => "请求无效",
                403 => "无权执行该操作",
                404 => "资源不存在",
                409 => "状态冲突",
                429 => "超出配额或请求频率",
                _ => "请求失败",
            },
            Detail = error.Message,
            Code = error.Code,
            Target = error.Target,
            TraceId = requestId,
        };
        problem.Extensions["request_id"] = requestId;
        return problem;
    }

    public static ControlProblemDetails From(Exception error, string requestId, bool includeDetails) => new()
    {
        Status = StatusCodes.Status500InternalServerError,
        Title = "服务内部错误",
        // 未预期异常不把类型与堆栈回给客户端；排查靠 trace_id 对齐服务端日志。
        Detail = includeDetails ? error.ToString() : "请求未能完成，请携带追踪 ID 联系支持",
        Code = includeDetails ? error.GetType().Name : "internal_error",
        TraceId = requestId,
    };

    public static string ToJson(ControlProblemDetails problem) => JsonSerializer.Serialize(problem, JsonTypeOptions.Shared);
}

/// <summary>
/// 控制面对外 JSON 的统一形状：camelCase，与 <c>FastTunnel.Contracts.ContractJson</c> 同口径，
/// 但控制面跑框架依赖版、不要求源生成，所以用反射序列化器。
/// </summary>
public static class JsonTypeOptions
{
    public static readonly JsonSerializerOptions Shared = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new UtcDateTimeConverter(), new UtcDateTimeNullConverter() },
    };

    /// <summary>
    /// 给 MVC 的 <c>JsonSerializerOptions</c> 上同一套口径，避免控制器与手写序列化的字段写法漂移。
    /// </summary>
    public static void Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never;
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new UtcDateTimeConverter());
        options.Converters.Add(new UtcDateTimeNullConverter());
    }
}

/// <summary>
/// 控制面所有时间列按约定存 UTC，但 SQLite 往返会把 <c>DateTime.Kind</c> 降成 Unspecified，
/// 于是序列化出的字符串没有时区标识，浏览器按本地时区解析后整站时间偏差一个时区。
/// 写出时统一按 UTC 补上 <c>Z</c>；读入时把无标识的值同样当作 UTC，保证两头口径一致。
/// </summary>
public sealed class UtcDateTimeConverter : System.Text.Json.Serialization.JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTime.SpecifyKind(reader.GetDateTime(), DateTimeKind.Utc);

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

/// <summary><c>DateTime?</c> 走同一个口径，只是多了空值分支。</summary>
public sealed class UtcDateTimeNullConverter : System.Text.Json.Serialization.JsonConverter<DateTime?>
{
    private static readonly UtcDateTimeConverter Inner = new();

    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == System.Text.Json.JsonTokenType.Null ? null : Inner.Read(ref reader, typeToConvert, options);

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }
        Inner.Write(writer, value.Value, options);
    }
}

/// <summary>把异常映射成 problem+json 的中间件，放在最外层，保证任何管线阶段的异常都有 trace_id。</summary>
public sealed class ProblemDetailsMiddleware(RequestDelegate next, IHostEnvironment environment)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ControlException error)
        {
            await WriteAsync(context, ProblemResults.From(error, TraceIds.Current(context)));
        }
        catch (Exception error)
        {
            var logger = context.RequestServices.GetService<Microsoft.Extensions.Logging.ILogger<ProblemDetailsMiddleware>>();
            logger?.LogError(error, "未处理异常 {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteAsync(context, ProblemResults.From(error, TraceIds.Current(context), environment.IsDevelopment()));
        }
    }

    private static async Task WriteAsync(HttpContext context, ControlProblemDetails problem)
    {
        if (context.Response.HasStarted)
        {
            throw new InvalidOperationException("响应已开始，无法写入错误体");
        }
        context.Response.Clear();
        context.Response.StatusCode = problem.Status ?? 500;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        await context.Response.WriteAsync(ProblemResults.ToJson(problem), System.Text.Encoding.UTF8);
    }
}

/// <summary>请求追踪 ID 的写入与读取。</summary>
public static class TraceIds
{
    public static string Current(HttpContext context)
    {
        if (context.Items.TryGetValue("ft.request_id", out var existing) && existing is string id)
        {
            return id;
        }
        var incoming = context.Request.Headers[ProblemResults.RequestIdHeader].ToString();
        id = string.IsNullOrEmpty(incoming) || incoming.Length > 64 ? Guid.NewGuid().ToString("N") : incoming;
        context.Items["ft.request_id"] = id;
        return id;
    }

    public static void Attach(HttpContext context)
    {
        var id = Current(context);
        context.Response.Headers[ProblemResults.RequestIdHeader] = id;
    }
}

/// <summary>幂等键请求头。创建类接口接受它，重复提交返回首次结果。</summary>
public static class Idempotency
{
    public const string Header = "Idempotency-Key";

    public static string? FromRequest(HttpRequest request)
    {
        var value = request.Headers[Header].ToString();
        return string.IsNullOrWhiteSpace(value) || value.Length > 128 ? null : value.Trim();
    }

    /// <summary>请求体摘要：同键不同内容要判定为冲突，这里只取会影响结果的字段。</summary>
    public static string Digest(object? payload)
    {
        var text = payload is null ? string.Empty : JsonSerializer.Serialize(payload, JsonTypeOptions.Shared);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// 凭据摘要口径。与控制面之外（节点的 BanRegistry、契约层的 KeyFormats）保持一致：
/// 鉴权比对完整 SHA-256，短指纹只用于审计关联与展示。
/// </summary>
public static class CredentialDigests
{
    public static string Of(string secret) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    /// <summary>与节点 <c>BanRegistry.Fingerprint</c> 同一口径：<c>sha256:</c> + 摘要前 8 字节。</summary>
    public static string Fingerprint(string secret)
    {
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));
        return "sha256:" + Convert.ToHexString(digest, 0, 8).ToLowerInvariant();
    }
}
