// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;
using FastTunnel.Core.Security;
using FastTunnel.Core.Server;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Api.Models;

/// <summary>
/// 管理台接口的 NativeAOT 序列化元数据。
///
/// NativeAOT 下 System.Text.Json 只能用源生成：MVC 的输入/输出格式化器拿不到
/// JsonTypeInfo 时，请求会在 ReadRequestBodyAsync 或结果执行阶段抛异常，接口回成空响应体。
/// 这里的类型清单就是接口的全部出入站形状：新增控制器返回值时必须同步登记，
/// 否则只有 AOT 包会坏，框架依赖包与 Docker 镜像看不出问题。
///
/// <c>ApiResponse.data</c> 声明为 <c>object</c>，序列化时按运行时类型查解析器，
/// 所以每个真正会被放进 data 的具体类型都要单列一条（数组要按数组登记，
/// 不能只登记元素类型）；控制器里那些来自 Core 的集合一律先 <c>ToArray()</c>
/// 落定运行时类型，避免「源码看是 IReadOnlyList、运行时是 List」这类漏登记。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
// 请求体
[JsonSerializable(typeof(GetTokenRequest))]
[JsonSerializable(typeof(AccessGatePatch))]
[JsonSerializable(typeof(PeerEnrollRequest))]
[JsonSerializable(typeof(PeerTicketRequest))]
[JsonSerializable(typeof(PeerSubjectRequest))]
[JsonSerializable(typeof(PeerGrantRequest))]
[JsonSerializable(typeof(BanRequest))]
[JsonSerializable(typeof(UnbanRequest))]
// 响应信封与标量 data
[JsonSerializable(typeof(ApiResponse))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
// Access
[JsonSerializable(typeof(AccessStateResponse))]
// Peers
[JsonSerializable(typeof(PeerCredentialView))]
[JsonSerializable(typeof(PeerTicketView))]
[JsonSerializable(typeof(PeerDeviceView[]))]
[JsonSerializable(typeof(PeerGrantsView[]))]
[JsonSerializable(typeof(RemovedView))]
[JsonSerializable(typeof(ChangedView))]
[JsonSerializable(typeof(PeerAccess[]))]
[JsonSerializable(typeof(EnrollTicket[]))]
// Abuse
[JsonSerializable(typeof(BanOutcomeView))]
[JsonSerializable(typeof(UnbannedView))]
[JsonSerializable(typeof(BanRecord))]
[JsonSerializable(typeof(BanRecord[]))]
[JsonSerializable(typeof(AuditEntry[]))]
// Ops
[JsonSerializable(typeof(ApiErrorView))]
[JsonSerializable(typeof(HealthResponseView))]
[JsonSerializable(typeof(TrafficView))]
// System
[JsonSerializable(typeof(ResponseTaskListView))]
[JsonSerializable(typeof(WebMappingListView))]
[JsonSerializable(typeof(ForwardMappingListView))]
[JsonSerializable(typeof(DefaultServerConfig))]
[JsonSerializable(typeof(OnlineSummaryView))]
[JsonSerializable(typeof(OnlineUserView))]
[JsonSerializable(typeof(OnlineUserView[]))]
    [JsonSerializable(typeof(ClientSessionView))]
    [JsonSerializable(typeof(ClientSessionView[]))]
    [JsonSerializable(typeof(ClientServiceView))]
    [JsonSerializable(typeof(ForwardServiceView))]
    [JsonSerializable(typeof(ForwardServiceView[]))]
public partial class ApiJsonContext : JsonSerializerContext
{
}

public static class ApiJsonOptionsExtensions
{
    /// <summary>
    /// 把 <see cref="ApiJsonContext"/> 挂到 MVC 的解析链上。插到最前面而不是追加：
    /// 链上后面的解析器在 AOT 下是空的反射解析器，谁先给出 JsonTypeInfo 用谁。
    /// </summary>
    public static IMvcBuilder AddFastTunnelApiJson(this IMvcBuilder builder) =>
        builder.AddJsonOptions(options => options.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default));
}
