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
/// 固定 TCP 地址资源入口。地址是长期归属，端口什么时候回到平台池由隔离期与节点确认决定，
/// 因此这里的删除语义是「释放」而不是立即回收。
/// </summary>
[ApiController]
[Route("v1/tcp-addresses")]
[Authorize(Policy = AuthSchemes.Any)]
public sealed class TcpAddressesController(
    TcpAddressService addresses,
    IdempotencyService idempotency,
    TenantAccess access) : ControllerBase
{
    public sealed record CreateAddressRequest(string? Region, string? Description, string? TenantId);

    public sealed record UpdateAddressRequest(string? Description, long? Version);

    /// <summary>列表附带配额占用，创建弹窗要在提交前显示「还能预留几个」。</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tenantId, [FromQuery] string? region, [FromQuery] string? state, [FromQuery] string? search, CancellationToken token) =>
        Ok(new
        {
            items = await addresses.ListAsync(Caller, tenantId, region, state, search, token),
            quota = await addresses.QuotaAsync(Caller, tenantId, token),
        });

    /// <summary>可选区域与剩余端口：没有可承接节点时页面要能提前说明，而不是等预留失败。</summary>
    [HttpGet("regions")]
    public async Task<IActionResult> Regions([FromQuery] string? tenantId, CancellationToken token) =>
        Ok(new { items = await addresses.RegionsAsync(Caller, tenantId, token) });

    [HttpPost]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Create([FromBody] CreateAddressRequest request, CancellationToken token)
    {
        var key = Idempotency.FromRequest(Request);
        var scope = $"tcp.create:{await RequestScope.ResolveTenantAsync(access, Caller, request.TenantId, token)}";
        var outcome = await idempotency.ExecuteAsync(scope, key,
            new { request.Region, request.Description, request.TenantId }, async () =>
            {
                var address = await addresses.ReserveAsync(Caller, request.TenantId, request.Region, request.Description, token);
                return (StatusCodes.Status201Created, System.Text.Json.JsonSerializer.Serialize(TcpAddressService.View(address), JsonTypeOptions.Shared));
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
        Ok(await addresses.DetailAsync(Caller, tenantId, id, token));

    [HttpPatch("{id}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateAddressRequest request, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(TcpAddressService.View(await addresses.PatchAsync(Caller, tenantId, id, request.Description, request.Version, token)));

    [HttpDelete("{id}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Release(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(TcpAddressService.View(await addresses.ReleaseAsync(Caller, tenantId, id, token)));

    private Caller Caller => new(User);
}
