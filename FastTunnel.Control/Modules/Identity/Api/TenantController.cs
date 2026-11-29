// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Application;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FastTunnel.Control.Modules.Identity.Api;

/// <summary>
/// 工作空间入口。路径沿用规范第 7 节冻结的 <c>/v1/tenants</c>，产品语境里的「工作空间」与数据面的
/// tenant 是同一个东西，不再另开一组别名路径。跨租户一律 404，判定都在 <see cref="TenantAccess"/> 完成。
/// </summary>
[ApiController]
[Route("v1/tenants")]
[Authorize(Policy = AuthSchemes.Any)]
public sealed class TenantController(
    WorkspaceService workspaces,
    TenantAccess access,
    IdempotencyService idempotency) : ControllerBase
{
    public sealed record CreateTenantRequest(string? Name, string? Slug);

    public sealed record RenameTenantRequest(string? Name);

    public sealed record InviteMemberRequest(string? Email, string? Role);

    public sealed record UpdateMemberRequest(string? Role, bool? AllowSelfEnroll, bool? AllowEndpointPublish);

    public sealed record TransferRequest(string? Email);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token) => Ok(new { items = await access.ListAccessibleAsync(Caller, token) });

    /// <summary>创建工作空间。控制台会因网络重试重复提交，因此这里接幂等键并逐字回放首次结果。</summary>
    [HttpPost]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Create([FromBody] CreateTenantRequest request, CancellationToken token)
    {
        var key = Idempotency.FromRequest(Request);
        var outcome = await idempotency.ExecuteAsync("tenant.create", key,
            new { request.Name, request.Slug }, async () =>
            {
                var tenant = await workspaces.CreateAsync(Caller, request.Name, request.Slug, token);
                return (StatusCodes.Status201Created, System.Text.Json.JsonSerializer.Serialize(
                    new { tenant.Id, tenant.Slug, tenant.Name, policyVersion = tenant.PolicyVersion }, JsonTypeOptions.Shared));
            });

        // 首次与回放都返回同一份字符串，保证「重试拿到逐字相同的结果」这条语义不被序列化差异破坏。
        return new ContentResult
        {
            StatusCode = outcome.Status,
            Content = outcome.Body,
            ContentType = "application/json; charset=utf-8",
        };
    }

    [HttpGet("{tenantId}")]
    public async Task<IActionResult> Detail(string tenantId, CancellationToken token) => Ok(await workspaces.DetailAsync(Caller, tenantId, token));

    [HttpPatch("{tenantId}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Rename(string tenantId, [FromBody] RenameTenantRequest request, CancellationToken token)
    {
        var tenant = await workspaces.RenameAsync(Caller, tenantId, request.Name, token);
        return Ok(new { Id = tenant.Id, Name = tenant.Name, PolicyVersion = tenant.PolicyVersion });
    }

    [HttpDelete("{tenantId}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Delete(string tenantId, CancellationToken token)
    {
        await workspaces.DeleteAsync(Caller, tenantId, token);
        return Accepted(new { Message = "工作空间已删除，资源清理由后台作业完成" });
    }

    [HttpGet("{tenantId}/members")]
    public async Task<IActionResult> Members(string tenantId, CancellationToken token) =>
        Ok(new { items = await workspaces.ListMembersAsync(Caller, tenantId, token) });

    [HttpPost("{tenantId}/members")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Invite(string tenantId, [FromBody] InviteMemberRequest request, CancellationToken token) =>
        Ok(await workspaces.InviteAsync(Caller, tenantId, request.Email, request.Role, token));

    [HttpPatch("{tenantId}/members/{memberId}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> UpdateMember(string tenantId, string memberId, [FromBody] UpdateMemberRequest request, CancellationToken token) =>
        Ok(await workspaces.UpdateMemberAsync(Caller, tenantId, memberId,
            new WorkspaceService.MemberPatch { Role = request.Role, AllowSelfEnroll = request.AllowSelfEnroll, AllowEndpointPublish = request.AllowEndpointPublish }, token));

    [HttpDelete("{tenantId}/members/{memberId}")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> RemoveMember(string tenantId, string memberId, CancellationToken token)
    {
        await workspaces.RemoveMemberAsync(Caller, tenantId, memberId, token);
        return NoContent();
    }

    [HttpPost("{tenantId}/members/leave")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Leave(string tenantId, CancellationToken token)
    {
        await workspaces.LeaveAsync(Caller, tenantId, token);
        return NoContent();
    }

    [HttpPost("{tenantId}/ownership")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Transfer(string tenantId, [FromBody] TransferRequest request, CancellationToken token)
    {
        await workspaces.TransferOwnershipAsync(Caller, tenantId, request.Email, token);
        return Ok(new { Message = "所有权已转让" });
    }

    private Caller Caller => new(User);
}
