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
/// 域名资源入口，覆盖开发、平台预留与自带三种类型。
/// 申请类接口接幂等键：控制台重试不应该产生两条同名申请，也不应该换一个新的 CNAME 目标。
/// </summary>
[ApiController]
[Route("v1/domains")]
[Authorize(Policy = AuthSchemes.Any)]
public sealed class DomainsController(
    DomainService domains,
    IdempotencyService idempotency,
    TenantAccess access) : ControllerBase
{
    public sealed record CreateDomainRequest(string? Kind, string? Hostname, string? Description, string? TenantId);

    public sealed record UpdateDomainRequest(string? Description, long? Version);

    /// <summary>列表附带配额占用，创建入口要在提交前就显示「还能加几个」。</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tenantId, [FromQuery] string? kind, [FromQuery] string? state, [FromQuery] string? search, CancellationToken token) =>
        Ok(new
        {
            items = await domains.ListAsync(Caller, tenantId, kind, state, search, token),
            quota = await domains.QuotaAsync(Caller, tenantId, token),
        });

    [HttpPost]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Create([FromBody] CreateDomainRequest request, CancellationToken token)
    {
        var key = Idempotency.FromRequest(Request);
        var scope = $"domain.create:{await RequestScope.ResolveTenantAsync(access, Caller, request.TenantId, token)}";
        var outcome = await idempotency.ExecuteAsync(scope, key,
            new { request.Kind, request.Hostname, request.Description, request.TenantId }, async () =>
            {
                var domain = await domains.ReserveAsync(Caller, request.TenantId, request.Kind, request.Hostname, request.Description, token);
                return (StatusCodes.Status201Created, System.Text.Json.JsonSerializer.Serialize(DomainService.View(domain), JsonTypeOptions.Shared));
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
        Ok(await domains.DetailAsync(Caller, tenantId, id, token));

    [HttpPatch("{id}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateDomainRequest request, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(DomainService.View(await domains.PatchAsync(Caller, tenantId, id, request.Description, request.Version, token)));

    /// <summary>手动复查 DNS。校验由后台作业执行，这里只回受理结果与作业 ID 供页面轮询。</summary>
    [HttpPost("{id}/check-dns")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> CheckDns(string id, [FromQuery] string? tenantId, CancellationToken token)
    {
        var operationId = await domains.CheckDnsAsync(Caller, tenantId, id, token);
        return Accepted(new { OperationId = operationId, Message = "已提交 DNS 检查，稍后刷新查看结果" });
    }

    /// <summary>释放域名。进入释放中并挂隔离期，隔离期内同名不能再分配。</summary>
    [HttpDelete("{id}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Release(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(DomainService.View(await domains.ReleaseAsync(Caller, tenantId, id, token)));

    private Caller Caller => new(User);
}
