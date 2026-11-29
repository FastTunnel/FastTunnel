// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using FastTunnel.Core.Config;
using FastTunnel.Core.Models;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Client;

/// <summary>
/// 向数据面节点领取本主体的隧道名册（Webs/Forwards）。与 P2P 授权策略同一条领取链路：
/// 同一个端口、同一种 <c>FT_TOKEN</c> 请求头、同一套证书规则，因此不需要额外放行端口，
/// 也不会绕过用户配置的证书指纹。有了它，「这台设备该开哪些隧道」只在服务端台账里维护一次，
/// 客户端不必再逐台手写 <c>appsettings.json</c>。
///
/// 这是纯增量能力：节点不认识该端点（旧版本）或没为该凭据配置名册时返回 null，
/// 调用方据此沿用本地配置，既有部署的行为一字不变。
/// </summary>
internal sealed class TunnelRosterDirectory(SuiDaoServer server, string credential, ILogger logger) : IDisposable
{
    /// <summary>领不到时的退避上限：名册是低频状态，不必把失败重试打成洪水。</summary>
    private const double MaxRetrySeconds = 300;

    /// <summary>服务端没给缓存头时的兜底刷新周期。</summary>
    private static readonly TimeSpan DefaultRefresh = TimeSpan.FromMinutes(1);

    private readonly Uri address = new($"{(server.UseTls ? "https" : "http")}://{server.ServerAddr}:{server.ServerPort}"
        + ProtocolConst.TUNNEL_ROSTER_PATH);
    private readonly HttpClient http = new(Pin(server, logger)) { Timeout = TimeSpan.FromSeconds(15) };
    private double backoff = 1;

    /// <summary>下次领取前的等待：成功取服务端 <c>max-age</c>，失败按退避。</summary>
    internal TimeSpan RefreshAfter { get; private set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 领一次名册。节点不支持该端点、凭据非主体（旧共享 token）或网络异常时返回 null，
    /// 调用方按 <see cref="RefreshAfter"/> 再试，并在此之前沿用本地配置。
    /// </summary>
    internal async Task<TunnelRoster?> FetchAsync(CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add(ProtocolConst.FASTTUNNEL_TOKEN, credential);
        request.Headers.Add(ProtocolConst.TunnelTokenHeader, credential);
        try
        {
            using var answer = await http.SendAsync(request, cancellation);
            if (!answer.IsSuccessStatusCode)
            {
                // 404 是节点没开名册能力、400 是没走 TLS、401/403 是这份凭据认不出主体：
                // 都属于「问了也没有」，退到刻钟级，避免闲置客户端反复空问
                RefreshAfter = answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest
                    or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? TimeSpan.FromMinutes(15) : NextRetry();
                logger.LogDebug("从 {Node} 领取隧道名册未成功：HTTP {Status}", address.Host, (int)answer.StatusCode);
                return null;
            }

            var roster = await answer.Content.ReadFromJsonAsync(AppJsonContext.Default.TunnelRoster, cancellation);
            RefreshAfter = answer.Headers.CacheControl?.MaxAge is { } maxAge
                ? TimeSpan.FromSeconds(Math.Clamp(maxAge.TotalSeconds, 15, 600))
                : DefaultRefresh;
            backoff = 1;
            return roster;
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested
            && ex is HttpRequestException or TaskCanceledException or InvalidOperationException or NotSupportedException)
        {
            RefreshAfter = NextRetry();
            logger.LogWarning("无法从 {Node} 领取隧道名册：{Message}", address.Host, ex.Message);
            return null;
        }
    }

    private TimeSpan NextRetry()
    {
        var wait = TimeSpan.FromSeconds(backoff);
        backoff = Math.Min(backoff * 2, MaxRetrySeconds);
        return wait;
    }

    /// <summary>沿用 P2P 信令的证书规则：固定指纹优先，其次系统 CA，最后才允许显式跳过校验。</summary>
    private static HttpClientHandler Pin(SuiDaoServer server, ILogger logger)
    {
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        if (server.UseTls)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                TunnelCertificate.Validate(certificate, errors, server, logger);
        }

        return handler;
    }

    public void Dispose()
    {
        http.Dispose();
    }
}
