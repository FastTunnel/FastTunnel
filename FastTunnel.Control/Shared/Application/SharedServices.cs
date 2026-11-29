// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Shared.Application;

/// <summary>
/// 审计写入。规范第 4 节要求审计覆盖授权、撤销、封禁、入口及密钥操作，处置动作记录操作者与原因。
/// 这里刻意与业务写入共用同一个 <see cref="ControlDbContext"/>：审计条目和资源变更在同一事务提交，
/// 不会出现「资源改了但审计丢了」或反向的情况。
/// </summary>
public sealed class AuditWriter(ControlDbContext db, IHttpContextAccessor accessor, IClock clock)
{
    public void Record(string action, string? tenantId, string? targetType = null, string? targetId = null, object? detail = null, string? ticketId = null)
    {
        var caller = accessor.HttpContext is { } http ? new Caller(http.User) : default;
        db.AuditEvents.Add(new AuditEntry
        {
            Id = Ids.New("aud"),
            TenantId = tenantId ?? caller.TenantId,
            ActorType = caller.ActorType switch
            {
                FtClaims.DeviceActor => Modules.Telemetry.Domain.ActorType.Device,
                FtClaims.NodeActor => Modules.Telemetry.Domain.ActorType.Node,
                FtClaims.AgentActor or FtClaims.ApiActor => Modules.Telemetry.Domain.ActorType.Account,
                _ => Modules.Telemetry.Domain.ActorType.Account,
            },
            ActorId = caller.Subject,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Detail = detail is null ? null : JsonSerializer.Serialize(detail, JsonTypeOptions.Shared),
            Ip = accessor.HttpContext?.Connection.RemoteIpAddress?.ToString(),
            RequestId = accessor.HttpContext is { } h ? TraceIds.Current(h) : null,
            TicketId = ticketId,
            CreatedAt = clock.UtcNow,
        });
    }
}

/// <summary>
/// 幂等执行。创建类接口带 Idempotency-Key 时：
/// 首次执行把结果与响应体一起落库；重试同键同内容直接回放首次结果；
/// 同键不同内容按规范返回 409，避免客户端误用同一个键发不同请求。
/// </summary>
public sealed class IdempotencyService(ControlDbContext db, IClock clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// 在幂等键保护下执行一次创建操作。返回的状态与响应体一起落库，
    /// 因此重试拿到的是首次结果的逐字回放，而不是重新执行。
    /// </summary>
    public async Task<IdempotencyOutcome> ExecuteAsync(string scope, string? key, object payload, Func<Task<(int Status, string? Body)>> action)
    {
        if (string.IsNullOrEmpty(key))
        {
            var direct = await action();
            return new IdempotencyOutcome(direct.Status, direct.Body, Replayed: false);
        }

        var digest = Idempotency.Digest(payload);
        var existing = await db.IdempotencyKeys.FirstOrDefaultAsync(x => x.Scope == scope && x.Key == key);
        if (existing is not null)
        {
            if (!existing.Matches(digest))
            {
                throw ControlException.Conflict("idempotency_key_reuse", "该幂等键已用于另一个请求", key);
            }
            if (existing.IsCompleted)
            {
                return new IdempotencyOutcome(existing.HttpStatus, existing.ResponseBody, Replayed: true);
            }
            // 上一次请求还没落结果（进程在中间崩溃）：继续执行，业务侧自己保证同键不会重复分配资源。
        }
        else
        {
            db.IdempotencyKeys.Add(new IdempotencyRecord
            {
                Id = Ids.New("idmp"),
                Scope = scope,
                Key = key,
                RequestDigest = digest,
                ExpiresAt = clock.UtcNow + Lifetime,
                CreatedAt = clock.UtcNow,
            });
            // 先把键占位再执行：否则两个并发重试都看不到对方，会各自跑一遍创建逻辑。
            await db.SaveChangesAsync();
        }

        var outcome = await action();
        var record = await db.IdempotencyKeys.FirstAsync(x => x.Scope == scope && x.Key == key);
        record.HttpStatus = outcome.Status;
        record.ResponseBody = outcome.Body;
        // 结果要在这里落库：业务侧的 SaveChanges 早于 action 返回，没人再替幂等记录提交第二次，
        // 否则记录永远停在「未落结果」，重试会重新执行而不是回放。
        await db.SaveChangesAsync();
        return new IdempotencyOutcome(outcome.Status, outcome.Body, Replayed: false);
    }
}

public readonly record struct IdempotencyOutcome(int Status, string? Body, bool Replayed);

/// <summary>
/// 租户访问判定。所有资源查询与写入按租户限定，跨租户的资源详情按 404 处理，
/// 角色判定按规范第 3 节的权限表在服务端完成。
/// </summary>
public sealed class TenantAccess(ControlDbContext db, IClock clock)
{
    /// <summary>
    /// 取得当前调用者在指定工作空间的活动成员关系。
    /// 凭据未绑定租户时（浏览器会话）按 <paramref name="tenantId"/> 查名册；
    /// 不匹配即抛 404，不透露该工作空间是否存在。
    /// </summary>
    public async Task<(Tenant Tenant, TenantMember Member)> RequireAsync(Caller caller, string? tenantId, MemberAction action)
    {
        var resolved = ResolveTenantId(caller, tenantId);
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == resolved);
        if (tenant is null || tenant.Status == TenantStatus.Deleted)
        {
            throw ControlException.NotFound("工作空间");
        }

        var member = caller.IsBrowser || caller.IsAgentOrApi
            ? await db.TenantMembers.FirstOrDefaultAsync(m => m.TenantId == tenant.Id && m.AccountId == caller.RequireSubject() && m.RevokedAt == null)
            : await DeviceMembershipAsync(caller, tenant.Id);

        if (member is null)
        {
            throw ControlException.NotFound("工作空间");
        }

        // 账号状态与成员关系共同决定访问：租户暂停与账号停用都要挡住写路径。
        tenant.EnsureActive();
        if (!member.CanManagePolicy(action))
        {
            throw ControlException.Forbidden("当前角色不能执行该操作");
        }

        return (tenant, member);
    }

    /// <summary>读取类操作只要求成员存在，不要求治理权限。</summary>
    public async Task<(Tenant Tenant, TenantMember Member)> ViewAsync(Caller caller, string? tenantId)
    {
        var resolved = ResolveTenantId(caller, tenantId);
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == resolved && t.Status != TenantStatus.Deleted);
        if (tenant is null)
        {
            throw ControlException.NotFound("工作空间");
        }

        var member = caller.IsBrowser || caller.IsAgentOrApi
            ? await db.TenantMembers.AsNoTracking().FirstOrDefaultAsync(m => m.TenantId == tenant.Id && m.AccountId == caller.RequireSubject() && m.RevokedAt == null)
            : await DeviceMembershipAsync(caller, tenant.Id);

        if (member is null)
        {
            throw ControlException.NotFound("工作空间");
        }
        return (tenant, member);
    }

    /// <summary>设备会话令牌与 Agent Key 已经自带租户归属，成员关系从签发时的授权账号继承。</summary>
    private async Task<TenantMember?> DeviceMembershipAsync(Caller caller, string tenantId)
    {
        var deviceTenant = caller.TenantId;
        if (deviceTenant != tenantId)
        {
            return null;
        }
        var keyOwner = caller.KeyId is null ? null : await db.AuthKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == caller.KeyId);
        var accountId = keyOwner?.OwnerAccountId;
        if (accountId is null)
        {
            // 设备凭据没有具体账号归属时，按工作空间所有者授权，等价于tailscale的key归属语义。
            accountId = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId)).OwnerAccountId;
        }
        return await db.TenantMembers.AsNoTracking().FirstOrDefaultAsync(m => m.TenantId == tenantId && m.AccountId == accountId && m.RevokedAt == null);
    }

    private static string ResolveTenantId(Caller caller, string? tenantId)
    {
        var resolved = tenantId ?? caller.TenantId ?? caller.Subject ?? throw ControlException.Forbidden("缺少工作空间标识");
        return resolved;
    }

    /// <summary>调用者名下所有可访问的工作空间（概览页与工作空间切换用）。</summary>
    public async Task<List<TenantSummary>> ListAccessibleAsync(Caller caller, CancellationToken token = default)
    {
        if (caller.Subject is null)
        {
            return [];
        }

        var query = from m in db.TenantMembers.AsNoTracking().Where(m => m.AccountId == caller.Subject && m.RevokedAt == null)
                    join t in db.Tenants.AsNoTracking() on m.TenantId equals t.Id
                    where t.Status != TenantStatus.Deleted
                    select new TenantSummary(t.Id, t.Slug, t.Name, m.Role, t.Status, t.P2pEnabled, t.TcpEnabled, t.PolicyVersion);
        return await query.ToListAsync(token);
    }

    /// <summary>账号状态也要参与判定：租户没被暂停但账号被停用，同样不能继续操作。</summary>
    public async Task EnsureAccountUsableAsync(string accountId, CancellationToken token = default)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, token);
        if (account is null)
        {
            throw ControlException.NotFound("账号");
        }
        account.EnsureUsable(clock.UtcNow);
    }
}

public readonly record struct TenantSummary(
    string Id, string Slug, string Name, MemberRole Role, TenantStatus Status, bool P2pEnabled, bool TcpEnabled, long PolicyVersion);
