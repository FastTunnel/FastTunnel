// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Network.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FastTunnel.Control.Modules.Network.Api;

/// <summary>
/// C 端「客户端管理」入口：列出账号名下登录过的客户端、撤销某台，以及供客户端回报在线的心跳。
///
/// 列表与撤销走浏览器会话（控制面 <c>/v1</c> Cookie + CSRF）；心跳走接入令牌本身（按摘要查表），
/// 与 <c>/v1/tunnel-access/config</c> 同一鉴权口径——令牌的用途是连节点转发流量，不该借用管理台身份。
/// </summary>
[ApiController]
[Route("v1/devices")]
public sealed class DevicesController(DeviceService devices) : ControllerBase
{
    public sealed record HeartbeatRequest(string? Token, string? DeviceId);

    /// <summary>本工作空间的客户端台账：含在线状态与历史（已撤销/过期行一并返回，供页面解释）。</summary>
    [HttpGet]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> List([FromQuery] string? tenantId, CancellationToken token) =>
        Ok(new { items = await devices.ListAsync(Caller, tenantId, token) });

    /// <summary>撤销一台客户端：标记设备撤销并吊销其专属入网凭据，节点下次复检即断开这台设备。</summary>
    [HttpPost("{id}/revoke")]
    [Authorize(Policy = AuthSchemes.Any)]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Revoke(string id, [FromQuery] string? tenantId, [FromBody] RevokeBody? body, CancellationToken token) =>
        Ok(await devices.RevokeAsync(Caller, tenantId, id, body?.Reason, token));

    /// <summary>客户端心跳：接入令牌有效且设备可用时刷新最近在线时间，否则回 404 让客户端重新登录。</summary>
    [HttpPost("heartbeat")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> Heartbeat([FromBody] HeartbeatRequest request, CancellationToken token) =>
        await devices.HeartbeatAsync(request.Token, request.DeviceId, token) ? NoContent() : NotFound(new { code = "device_unavailable", message = "接入令牌或设备已失效，请在客户端重新登录" });

    private Caller Caller => new(User);

    public sealed record RevokeBody(string? Reason);
}
