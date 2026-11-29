// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// 工作空间用例：改名、成员邀请与角色管理、所有权转让、退出与删除。
///
/// 角色判定全部落在服务端（规范第 3 节权限表），入口只表达意图。成员关系的删除一律走
/// <c>RevokedAt</c> 软撤销而不是物理删除：设备与审计条目都以 <c>account_id</c> 归属，
/// 抹掉行会让历史操作查不到经办人。
/// </summary>
public sealed class WorkspaceService(
    ControlDbContext db,
    TenantAccess access,
    PlatformFlags flags,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    /// <summary>创建工作空间（用户可拥有多个）。slug 由用户指定，撞名或命中保留字则报冲突。</summary>
    public async Task<Tenant> CreateAsync(Caller caller, string? name, string? slug, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length is < 2 or > 64)
        {
            throw ControlException.Validation("工作空间名称需要 2-64 个字符");
        }
        var accountId = caller.RequireSubject();
        await access.EnsureAccountUsableAsync(accountId, token);

        var wanted = NormalizeSlug(slug) ?? Emails.SlugFromEmail(await PrimaryEmailAsync(accountId, token));
        var tenant = new Tenant
        {
            Id = Ids.New("ten"),
            Name = name.Trim(),
            Slug = await ReserveSlugAsync(wanted, token),
            OwnerAccountId = accountId,
            CreatedAt = clock.UtcNow,
        };
        await TenantDefaults.ApplyAsync(tenant, flags, options, token);
        db.Tenants.Add(tenant);
        db.TenantMembers.Add(new TenantMember
        {
            Id = Ids.New("mbr"),
            TenantId = tenant.Id,
            AccountId = accountId,
            Role = MemberRole.Owner,
            CreatedAt = clock.UtcNow,
        });
        audit.Record("workspace.create", tenant.Id, "workspace", tenant.Id, new { slug = tenant.Slug });
        await db.SaveChangesAsync(token);
        return tenant;
    }

    public async Task<object> DetailAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, member) = await access.ViewAsync(caller, tenantId);
        var members = await db.TenantMembers.AsNoTracking().CountAsync(m => m.TenantId == tenant.Id && m.RevokedAt == null, token);
        return new
        {
            Id = tenant.Id,
            Slug = tenant.Slug,
            Name = tenant.Name,
            Plan = tenant.Plan,
            Status = tenant.Status,
            SuspensionReason = tenant.SuspensionReason,
            P2pEnabled = tenant.P2pEnabled,
            TcpEnabled = tenant.TcpEnabled,
            Cidr = tenant.Cidr,
            PolicyVersion = tenant.PolicyVersion,
            CreatedAt = tenant.CreatedAt,
            MyRole = member.Role,
            Members = members,
            Quota = new
            {
                MaxDevices = tenant.MaxDevices,
                MaxEdges = tenant.MaxEdges,
                MaxDomains = tenant.MaxDomains,
                MaxTcpUdpPorts = tenant.MaxTcpUdpPorts,
                MaxMonthlyBytes = tenant.MaxMonthlyBytes,
                MaxRelayMonthlyBytes = tenant.MaxRelayMonthlyBytes,
                MaxConcurrentSessions = tenant.MaxConcurrentSessions,
                MaxBandwidthMbps = tenant.MaxBandwidthMbps,
            },
            SelfEnroll = member.AllowSelfEnroll,
            EndpointPublish = member.AllowEndpointPublish,
        };
    }

    public async Task<Tenant> RenameAsync(Caller caller, string? tenantId, string? name, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, tenantId, MemberAction.UpdateSettings);
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length is < 2 or > 64)
        {
            throw ControlException.Validation("工作空间名称需要 2-64 个字符");
        }
        var previous = tenant.Name;
        tenant.Name = name.Trim();
        audit.Record("workspace.rename", tenant.Id, "workspace", tenant.Id, new { from = previous, to = tenant.Name });
        await db.SaveChangesAsync(token);
        return tenant;
    }

    /// <summary>成员清单。附带账号展示名，方便管理员辨认邀请对象；被撤销的成员保留在结果里供审计追溯。</summary>
    public async Task<List<object>> ListMembersAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, tenantId);
        var rows = await (from m in db.TenantMembers.AsNoTracking().Where(m => m.TenantId == tenant.Id)
                          join a in db.Accounts.AsNoTracking() on m.AccountId equals a.Id
                          orderby m.CreatedAt
                          select new { m, a }).ToListAsync(token);
        return rows.Select(r => (object)new
        {
            Id = r.m.Id,
            AccountId = r.m.AccountId,
            Email = r.a.Email,
            DisplayName = r.a.DisplayName,
            Role = r.m.Role,
            SelfEnroll = r.m.AllowSelfEnroll,
            EndpointPublish = r.m.AllowEndpointPublish,
            JoinedAt = r.m.CreatedAt,
            InvitedAt = r.m.InvitedAt,
            RevokedAt = r.m.RevokedAt,
            Active = r.m.IsActive,
            IsSelf = r.m.AccountId == caller.Subject,
        }).ToList();
    }

    /// <summary>
    /// 邀请已有账号加入。邮箱不存在时返回 404 而不是静默成功：首版不做邀请邮件的挂起队列，
    /// 「已发送但无人能接受」比明确的「该账号尚未注册」更容易让管理员误判。
    /// </summary>
    public async Task<object> InviteAsync(Caller caller, string? tenantId, string? email, string? role, CancellationToken token = default)
    {
        var (tenant, actor) = await access.RequireAsync(caller, tenantId, MemberAction.InviteMember);
        var targetRole = ParseRole(role);
        if (targetRole == MemberRole.Owner)
        {
            throw ControlException.Validation("所有者只能通过转让变更");
        }
        if (targetRole == MemberRole.Admin && !actor.CanManagePolicy(MemberAction.AppointAdmin))
        {
            throw ControlException.Forbidden("只有所有者可以任命管理员");
        }

        var normalized = Emails.Normalize(email ?? string.Empty);
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.NormalizedEmail == normalized, token)
            ?? throw ControlException.NotFound("账号");
        account.EnsureUsable(clock.UtcNow);

        var existing = await db.TenantMembers.FirstOrDefaultAsync(
            m => m.TenantId == tenant.Id && m.AccountId == account.Id, token);
        if (existing is not null && existing.IsActive)
        {
            throw ControlException.Conflict("already_member", "该账号已是工作空间成员", account.Id);
        }

        var now = clock.UtcNow;
        var member = existing ?? new TenantMember
        {
            Id = Ids.New("mbr"),
            TenantId = tenant.Id,
            AccountId = account.Id,
            CreatedAt = now,
        };
        member.Role = targetRole;
        member.InvitedAt = now;
        member.RevokedAt = null;
        if (existing is null)
        {
            db.TenantMembers.Add(member);
        }
        tenant.BumpPolicy();
        audit.Record("workspace.member.invite", tenant.Id, "member", member.Id, new { account = account.Id, role = targetRole.ToString() });
        await db.SaveChangesAsync(token);
        return new { Id = member.Id, AccountId = account.Id, Role = targetRole };
    }

    public async Task<object> UpdateMemberAsync(Caller caller, string? tenantId, string memberId, MemberPatch patch, CancellationToken token = default)
    {
        var (tenant, actor) = await access.RequireAsync(caller, tenantId, MemberAction.InviteMember);
        var member = await db.TenantMembers.FirstOrDefaultAsync(m => m.Id == memberId && m.TenantId == tenant.Id && m.RevokedAt == null, token)
            ?? throw ControlException.NotFound("成员");
        if (member.Role == MemberRole.Owner)
        {
            throw ControlException.Conflict("owner_immutable", "所有者角色需要走转让流程", member.Id);
        }

        if (patch.Role is not null)
        {
            var next = ParseRole(patch.Role);
            if (next == MemberRole.Owner)
            {
                throw ControlException.Validation("所有者只能通过转让变更");
            }
            if (next != member.Role && (next == MemberRole.Admin || member.Role == MemberRole.Admin)
                && !actor.CanManagePolicy(MemberAction.AppointAdmin))
            {
                throw ControlException.Forbidden("只有所有者可以变更管理员角色");
            }
            member.Role = next;
        }
        if (patch.AllowSelfEnroll is { } selfEnroll)
        {
            member.AllowSelfEnroll = selfEnroll;
        }
        if (patch.AllowEndpointPublish is { } publish)
        {
            member.AllowEndpointPublish = publish;
        }

        tenant.BumpPolicy();
        audit.Record("workspace.member.update", tenant.Id, "member", member.Id, new { role = member.Role });
        await db.SaveChangesAsync(token);
        return new { Id = member.Id, Role = member.Role, SelfEnroll = member.AllowSelfEnroll, EndpointPublish = member.AllowEndpointPublish };
    }

    /// <summary>移除成员。所有者不可移除；移除后其设备与入口由工作空间保留，交给后续治理动作处置。</summary>
    public async Task RemoveMemberAsync(Caller caller, string? tenantId, string memberId, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, tenantId, MemberAction.InviteMember);
        var member = await db.TenantMembers.FirstOrDefaultAsync(m => m.Id == memberId && m.TenantId == tenant.Id && m.RevokedAt == null, token)
            ?? throw ControlException.NotFound("成员");
        if (member.Role == MemberRole.Owner)
        {
            throw ControlException.Conflict("owner_required", "所有者不能被移出，请先转让所有权", member.Id);
        }
        if (member.Role == MemberRole.Admin && !await IsOwnerAsync(caller, tenant.Id, token))
        {
            throw ControlException.Forbidden("只有所有者可以移除管理员");
        }

        member.RevokedAt = clock.UtcNow;
        tenant.BumpPolicy();
        audit.Record("workspace.member.remove", tenant.Id, "member", member.Id, new { account = member.AccountId });
        await db.SaveChangesAsync(token);
    }

    /// <summary>自助退出。所有者必须先转让，否则工作空间会失去归属，资源无法继续判定权限。</summary>
    public async Task LeaveAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, member) = await access.ViewAsync(caller, tenantId);
        if (member.Role == MemberRole.Owner)
        {
            throw ControlException.Conflict("owner_required", "所有者需要先转让所有权才能退出", tenant.Id);
        }
        member.RevokedAt = clock.UtcNow;
        tenant.BumpPolicy();
        audit.Record("workspace.member.leave", tenant.Id, "member", member.Id);
        await db.SaveChangesAsync(token);
    }

    public async Task TransferOwnershipAsync(Caller caller, string? tenantId, string? email, CancellationToken token = default)
    {
        var (tenant, actor) = await access.RequireAsync(caller, tenantId, MemberAction.TransferOwnership);
        var normalized = Emails.Normalize(email ?? string.Empty);
        var target = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.NormalizedEmail == normalized, token)
            ?? throw ControlException.NotFound("账号");
        if (target.Id == actor.AccountId)
        {
            throw ControlException.Validation("已经是所有者");
        }

        var next = await db.TenantMembers.FirstOrDefaultAsync(
            m => m.TenantId == tenant.Id && m.AccountId == target.Id && m.RevokedAt == null, token)
            ?? throw ControlException.Conflict("not_member", "接收方需要先成为成员", target.Id);

        actor.Role = MemberRole.Admin;
        next.Role = MemberRole.Owner;
        tenant.OwnerAccountId = target.Id;
        tenant.BumpPolicy();
        audit.Record("workspace.transfer", tenant.Id, "workspace", tenant.Id, new { from = actor.AccountId, to = target.Id });
        await db.SaveChangesAsync(token);
    }

    /// <summary>删除工作空间（仅所有者）。资源清理由作业队列执行，这里只保证策略立刻失效且不可再次进入。</summary>
    public async Task DeleteAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, tenantId, MemberAction.DeleteWorkspace);
        tenant.Status = TenantStatus.Deleted;
        tenant.SuspensionReason = "用户删除";
        tenant.BumpPolicy();
        var now = clock.UtcNow;
        foreach (var member in await db.TenantMembers.Where(m => m.TenantId == tenant.Id && m.RevokedAt == null).ToListAsync(token))
        {
            member.RevokedAt = now;
        }
        await OperationQueue.EnqueueAsync(db, clock, "workspace.purge", tenant.Id, "workspace", tenant.Id, $"workspace.purge:{tenant.Id}",
            new { tenant.Id }, token);
        audit.Record("workspace.delete", tenant.Id, "workspace", tenant.Id);
        await db.SaveChangesAsync(token);
    }

    public record MemberPatch
    {
        public string? Role { get; init; }
        public bool? AllowSelfEnroll { get; init; }
        public bool? AllowEndpointPublish { get; init; }
    }

    private async Task<bool> IsOwnerAsync(Caller caller, string tenantId, CancellationToken token) =>
        (await db.TenantMembers.AsNoTracking().FirstOrDefaultAsync(
            m => m.TenantId == tenantId && m.AccountId == caller.RequireSubject() && m.RevokedAt == null, token))?.Role == MemberRole.Owner;

    private async Task<string> PrimaryEmailAsync(string accountId, CancellationToken token) =>
        await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Email).FirstAsync(token);

    /// <summary>slug 一旦分配就是域名命名空间，因此这里只做冲突与保留字校验，不提供改名。</summary>
    private async Task<string> ReserveSlugAsync(string wanted, CancellationToken token)
    {
        if (wanted.Length is < 3 or > 32)
        {
            throw ControlException.Validation("工作空间短名需要 3-32 个字符（小写字母、数字、连字符）");
        }
        if (IsReserved(wanted))
        {
            throw ControlException.Conflict("slug_reserved", "该短名为平台保留", wanted);
        }
        if (await db.Tenants.AnyAsync(t => t.Slug == wanted, token))
        {
            throw ControlException.Conflict("slug_taken", "该短名已被使用", wanted);
        }
        return wanted;
    }

    /// <summary>保留字来自部署配置（网关域名标签）加上一层平台词汇，两者都不能被租户占用。</summary>
    private bool IsReserved(string slug) =>
        options.Gateway.ReservedNames.Any(r => string.Equals(r, slug, StringComparison.OrdinalIgnoreCase))
        || PlatformReserved.Contains(slug);

    private static readonly HashSet<string> PlatformReserved =
        new(StringComparer.OrdinalIgnoreCase) { "fasttunnel", "console", "control", "dashboard", "internal", "system" };

    private static string? NormalizeSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim().ToLowerInvariant();
        var ok = text.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') && !text.StartsWith('-') && !text.EndsWith('-');
        if (!ok)
        {
            throw ControlException.Validation("工作空间短名只能使用小写字母、数字与连字符");
        }
        return text;
    }

    private static MemberRole ParseRole(string? role) => role?.Trim().ToLowerInvariant() switch
    {
        null or "" => MemberRole.Member,
        "owner" => MemberRole.Owner,
        "admin" => MemberRole.Admin,
        "member" => MemberRole.Member,
        _ => throw ControlException.Validation("角色只支持 admin 与 member"),
    };
}
