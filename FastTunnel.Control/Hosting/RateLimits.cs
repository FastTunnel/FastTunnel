// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Control.Hosting;

/// <summary>限流策略名。规范第 4 节要求注册、发信、验证、登录分别限流，这里把口子集中定义。</summary>
public static class RatePolicies
{
    public const string Register = "register";
    public const string SendVerify = "send-verify";
    public const string Verify = "verify";
    public const string Login = "login";
    public const string Reset = "reset";
    public const string Enroll = "enroll";
    public const string Node = "node";
    public const string Write = "write";
    public const string Public = "public";

    public static IServiceCollection AddFastTunnelRateLimiters(this IServiceCollection services, ControlOptions options)
    {
        var limits = options.Limits;

        static string Ip(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        static string Actor(HttpContext ctx) => new Caller(ctx.User).Subject ?? Ip(ctx);

        // 每个策略给一个 Retry-After 提示值，被拒时回给客户端，避免用户无依据地反复重试。
        var retryHints = new System.Collections.Generic.Dictionary<string, int>
        {
            [Register] = 3600,
            [SendVerify] = 600,
            [Verify] = 300,
            [Reset] = 600,
            [Login] = 60,
            [Enroll] = 300,
            [Node] = 30,
            [Write] = 30,
            [Public] = 60,
        };

        services.AddRateLimiter(rl =>
        {
            rl.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // 全局兜底（未显式挂策略的端点）也要回 problem+json，否则默认是裸 429，前端拿不到 code。
            rl.OnRejected = (ctx, token) => Reject(ctx.HttpContext, PolicyOf(ctx.HttpContext), retryHints, token);

            Window(rl, Register, limits.RegisterPerHour, TimeSpan.FromHours(1), Ip, retryHints);
            Window(rl, SendVerify, limits.SendVerifyPerHour, TimeSpan.FromHours(1), Ip, retryHints);
            Window(rl, Verify, limits.VerifyPerHour, TimeSpan.FromHours(1), Ip, retryHints);
            Window(rl, Reset, limits.ResetPerHour, TimeSpan.FromHours(1), Ip, retryHints);
            Window(rl, Login, limits.LoginPerMinutePerIp, TimeSpan.FromMinutes(1), Ip, retryHints);
            Window(rl, Enroll, limits.EnrollPerTenantPerHour, TimeSpan.FromHours(1), ctx => ctx.User.FindFirst(FtClaims.Tenant)?.Value ?? Ip(ctx), retryHints);
            Window(rl, Node, Math.Max(limits.NodeBootstrapPerHour, 600), TimeSpan.FromMinutes(1), ctx => NodeKey(ctx), retryHints);
            Window(rl, Write, limits.WritePerMinutePerAccount, TimeSpan.FromMinutes(1), Actor, retryHints);
            Window(rl, Public, 60, TimeSpan.FromMinutes(1), Ip, retryHints);
        });

        return services;
    }

    /// <summary>节点接口按节点标识分区，避免同一节点的批量心跳被某个出口 IP 上的其他租户拖住。</summary>
    private static string NodeKey(HttpContext ctx)
    {
        var hint = ctx.Request.Headers["X-FastTunnel-Node-Id"].ToString();
        return string.IsNullOrEmpty(hint) || hint.Length > 64 ? (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown") : hint;
    }

    /// <summary>
    /// 固定窗口限流。Retry-After 取自该策略自己的窗口，而不是全局猜测值：
    /// 注册限流要等一小时，登录限流只等一分钟，回错数字会让客户端脚本做出错误的退避。
    /// </summary>
    private static void Window(
        RateLimiterOptions rl,
        string policy,
        int permit,
        TimeSpan window,
        Func<HttpContext, string> partition,
        System.Collections.Generic.IReadOnlyDictionary<string, int> retryHints)
    {
        // 拒绝回调只有全局那一个（限流器级别的 options 不带 OnRejected），所以在这里把策略名记到请求上，
        // 让 Retry-After 能回到该策略自己的窗口长度。partition 求值是每个请求都发生的，不依赖缓存命中。
        rl.AddPolicy(policy, ctx =>
        {
            ctx.Items[PolicyItem] = policy;
            return RateLimitPartition.GetFixedWindowLimiter(partition(ctx), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
        });
    }

    private const string PolicyItem = "ft.rate-limit.policy";

    private static string? PolicyOf(HttpContext http) => http.Items.TryGetValue(PolicyItem, out var v) ? v as string : null;

    /// <summary>与业务配额用同一个错误体形状，前端只需按 code 区分 quota_exceeded / rate_limited。</summary>
    private static async ValueTask Reject(HttpContext? http, string? policy, System.Collections.Generic.IReadOnlyDictionary<string, int> retryHints, CancellationToken token)
    {
        if (http is null || http.Response.HasStarted)
        {
            return;
        }

        var retrySeconds = policy is null ? 60 : retryHints.GetValueOrDefault(policy, 60);
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.ContentType = "application/problem+json; charset=utf-8";
        http.Response.Headers.RetryAfter = retrySeconds.ToString();
        var problem = new ControlProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "请求过于频繁",
            Detail = $"请稍后重试（限流策略 {policy ?? "default"}）；若持续受限请通过帮助渠道联系",
            Code = "rate_limited",
            TraceId = TraceIds.Current(http),
        };
        await http.Response.WriteAsync(ProblemResults.ToJson(problem), token);
    }
}
