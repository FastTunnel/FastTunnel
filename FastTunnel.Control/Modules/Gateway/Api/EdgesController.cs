// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FastTunnel.Control.Modules.Gateway.Api;

/// <summary>
/// 运行端点入口，CLI 与控制台共用。创建即申请监听租约，因此带幂等键：
/// 客户端网络重试不应该拿到两个端点或两条租约。
/// </summary>
[ApiController]
[Route("v1/edges")]
[Authorize(Policy = AuthSchemes.Any)]
public sealed class EdgesController(
    EdgeService edges,
    IdempotencyService idempotency,
    TenantAccess access) : ControllerBase
{
    public sealed record CreateEdgeRequest(
        string? DeviceId,
        string? Protocol,
        string? DomainId,
        string? TcpAddressId,
        string? Url,
        string? LocalAddr,
        string? Name,
        string? Description,
        BasicAuthRequest? BasicAuth,
        string? TenantId);

    public sealed record BasicAuthRequest(string? User, string? Password);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tenantId, [FromQuery] string? state, [FromQuery] string? deviceId, CancellationToken token) =>
        Ok(new { items = await edges.ListAsync(Caller, tenantId, state, deviceId, token) });

    [HttpPost]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Create([FromBody] CreateEdgeRequest request, CancellationToken token)
    {
        var key = Idempotency.FromRequest(Request);
        var scope = $"edge.create:{await RequestScope.ResolveTenantAsync(access, Caller, request.TenantId, token)}";
        // 摘要要覆盖所有会改变端点内容的字段：漏掉 BasicAuth 时，同键重试会回放首次结果，
        // 用户以为口令已经配好。口令只进摘要，不落库。
        var outcome = await idempotency.ExecuteAsync(scope, key,
            new
            {
                request.DeviceId,
                request.Protocol,
                request.DomainId,
                request.TcpAddressId,
                request.Url,
                request.LocalAddr,
                request.Name,
                request.Description,
                basicUser = request.BasicAuth?.User,
                basicPassword = request.BasicAuth?.Password is null ? null : Idempotency.Digest(request.BasicAuth.Password),
                request.TenantId,
            },
            async () =>
            {
                var edge = await edges.CreateAsync(Caller, request.TenantId, request.DeviceId, request.Protocol, request.DomainId,
                    request.TcpAddressId, request.Url, request.LocalAddr, request.Name, request.Description,
                    request.BasicAuth?.User, request.BasicAuth?.Password, token);
                return (StatusCodes.Status201Created, System.Text.Json.JsonSerializer.Serialize(edge, JsonTypeOptions.Shared));
            });

        return new ContentResult
        {
            StatusCode = outcome.Status,
            Content = outcome.Body,
            ContentType = "application/json; charset=utf-8",
        };
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Detail(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(await edges.DetailAsync(Caller, tenantId, id, token));

    [HttpPost("{id}/stop")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Stop(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(await edges.StopAsync(Caller, tenantId, id, token));

    [HttpPost("{id}/start")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Start(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(await edges.StartAsync(Caller, tenantId, id, token));

    /// <summary>删除端点。监听占用立即结束，地址是否回到平台池还要看节点确认与隔离期。</summary>
    [HttpDelete("{id}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Delete(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Accepted(await edges.DeleteAsync(Caller, tenantId, id, token));

    private Caller Caller => new(User);
}
