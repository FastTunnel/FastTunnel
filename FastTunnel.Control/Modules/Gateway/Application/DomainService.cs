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
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 域名预留用例：三条创建路径（开发域名自动分配、平台预留、自带域名）、DNS 检查与释放。
///
/// 状态推进交给后台作业：自带域名先排 <c>dns_check</c>，验证通过后由作业排 <c>issue_cert</c>；
/// 平台与开发域名直接排签发。资源行与待发布事件在同一次 <c>SaveChanges</c> 里提交，
/// 因此不会出现「名字占了但没人签发」的悬空占用。
/// </summary>
public sealed class DomainService(
    ControlDbContext db,
    TenantAccess access,
    PlatformFlags flags,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    /// <summary>
    /// 列表。开发域名按「工作空间可见即可用」幂等补齐，因此读取带一次写入；
    /// 释放中与已释放的行仍然返回，页面要能解释配额为什么被占着。
    /// </summary>
    public async Task<List<object>> ListAsync(Caller caller, string? tenantId, string? kind, string? state, string? search, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await ResolveAsync(caller, tenantId, token));
        await EnsureDevelopmentAsync(tenant, token);

        var query = db.DomainReservations.AsNoTracking().Where(d => d.TenantId == tenant.Id);
        if (RequestScope.Parse<DomainKind>(kind) is { } k)
        {
            query = query.Where(d => d.Kind == k);
        }
        if (RequestScope.Parse<DomainResourceState>(state) is { } s)
        {
            query = query.Where(d => d.State == s);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var needle = search.Trim().ToLowerInvariant();
            query = query.Where(d => d.Hostname.Contains(needle) || d.Id.Contains(needle) || d.Description.Contains(needle));
        }
        var rows = await query.OrderByDescending(d => d.CreatedAt).Take(200).ToListAsync(token);
        return rows.Select(View).ToList();
    }

    /// <summary>
    /// 配额占用。规格要求「提交前就看清还能不能加」，所以列表响应带这一块，
    /// 而不是等用户点创建再吃一个 429。口径与 <see cref="EnsureQuotaAsync"/> 完全一致。
    /// </summary>
    public async Task<object> QuotaAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await ResolveAsync(caller, tenantId, token));
        var used = await db.DomainReservations.CountAsync(d => d.TenantId == tenant.Id && DomainQuota.CountedStates.Contains(d.State), token);
        return new
        {
            Used = used,
            Limit = tenant.MaxDomains,
            Remaining = Math.Max(0, tenant.MaxDomains - used),
        };
    }

    /// <summary>详情带证书与关联端点：页面按「连接方式 / DNS 设置 / TLS 证书 / 关联端点」分区取数。</summary>
    public async Task<object> DetailAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await ResolveAsync(caller, tenantId, token));
        var domain = await RequireOwnedAsync(tenant.Id, id, token);
        var certificate = domain.CertificateId is null
            ? null
            : await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == domain.CertificateId, token);
        var edges = await db.Edges.AsNoTracking()
            .Where(e => e.DomainReservationId == domain.Id && e.DeletedAt == null)
            .OrderByDescending(e => e.CreatedAt)
            .ToListAsync(token);

        return new
        {
            Domain = View(domain),
            Certificate = certificate is null
                ? null
                : new
                {
                    certificate.Id,
                    certificate.Hostname,
                    certificate.Issuer,
                    State = certificate.State,
                    certificate.NotBefore,
                    certificate.NotAfter,
                    certificate.DeployedAt,
                    certificate.RenewedAt,
                    certificate.NextRetryAt,
                    // 「下次续期」按证书自己的到期日推算：线上这张由边缘 cert-manager 实测下发并续期，
                    // 控制面既拿不到它的续期时刻，也不该把只在续期失败时才写的 NextRetryAt 当成续期时间。
                    NextRenewAt = certificate.NotAfter - TimeSpan.FromDays(Math.Max(options.Gateway.CertificateRenewDays, 1)),
                    certificate.LastError,
                },
            Edges = edges.Select(e => new { e.Id, e.Name, e.Protocol, e.State, e.DesiredState, e.DeviceId, e.NodeId }),
            Cli = $"FastTunnel.Client http 8080 --domain {(domain.Kind == DomainKind.BringYourOwn ? domain.Hostname : domain.Hostname.Split('.')[0])}",
        };
    }

    /// <summary>预留平台域名：名称必须落在配置允许的后缀之下，DNS 由平台自己保证，不需要用户配置。</summary>
    public async Task<DomainReservation> ReservePlatformAsync(Caller caller, string? tenantId, string? hostname, string? description, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await ResolveAsync(caller, tenantId, token), MemberAction.UpdateSettings);
        var normalized = Hostnames.Require(hostname);
        var suffix = Hostnames.MatchedSuffix(normalized, options.Gateway)
            ?? throw ControlException.Validation($"预留域名需要落在平台后缀之内：{string.Join("、", options.Gateway.PlatformDomainSuffixes)}", normalized);
        if (options.Gateway.ReservedNames.Contains(normalized[..(normalized.Length - suffix.Length)].TrimEnd('.')))
        {
            throw ControlException.Conflict("domain_reserved", "该名称为平台保留，不能占用", normalized);
        }
        Hostnames.RequireNoNamespaceSeparator(normalized, suffix);
        return await CreateAsync(tenant, normalized, DomainKind.PlatformReserved, description, token);
    }

    /// <summary>自带域名：先占位待验证，生成一次性 CNAME 目标，由 dns_check 作业确认归属。</summary>
    public async Task<DomainReservation> BringYourOwnAsync(Caller caller, string? tenantId, string? hostname, string? description, CancellationToken token = default)
    {
        var resolved = await ResolveAsync(caller, tenantId, token);
        if (!await flags.IsEnabledAsync("custom_domain_enabled", options.Features.CustomDomainEnabled, resolved, token))
        {
            throw ControlException.Forbidden("自带域名能力尚未对该工作空间开放，可先使用平台预留域名或开发域名");
        }
        var (tenant, _) = await access.RequireAsync(caller, resolved, MemberAction.UpdateSettings);
        var normalized = Hostnames.Require(hostname);
        if (Hostnames.IsPlatformZone(normalized, options.Gateway))
        {
            throw ControlException.Validation("该域名属于平台自己管理的区域，请改用「预留平台域名」", normalized);
        }
        return await CreateAsync(tenant, normalized, DomainKind.BringYourOwn, description, token, verifyDns: true);
    }

    /// <summary>
    /// POST /v1/domains 的统一入口。省略 <c>kind</c> 时按后缀推断：落在平台后缀内视为预留平台域名，
    /// 否则按自带域名处理并进入 DNS 验证。开发域名由系统随工作空间分配，不接受手动申请。
    /// </summary>
    public async Task<DomainReservation> ReserveAsync(Caller caller, string? tenantId, string? kind, string? hostname, string? description, CancellationToken token = default)
    {
        var requested = ParseKind(kind);
        // 平台后缀是服务端配置，页面拿不到也不该猜：kind 明确是平台域名时，
        // 用户只填名称前缀即可，这里补上首个已配置后缀再走统一的完整域名校验。
        var candidate = hostname ?? string.Empty;
        if (requested == DomainKind.PlatformReserved && !candidate.Contains('.') && options.Gateway.PlatformDomainSuffixes.Count > 0)
        {
            candidate += options.Gateway.PlatformDomainSuffixes[0];
        }

        var normalized = Hostnames.Require(candidate);
        switch (requested ?? (Hostnames.MatchedSuffix(normalized, options.Gateway) is null ? DomainKind.BringYourOwn : DomainKind.PlatformReserved))
        {
            case DomainKind.PlatformReserved:
                return await ReservePlatformAsync(caller, tenantId, normalized, description, token);
            case DomainKind.BringYourOwn:
                return await BringYourOwnAsync(caller, tenantId, normalized, description, token);
            default:
                throw ControlException.Validation("开发域名由系统随工作空间自动分配，不能手动申请", "development");
        }
    }

    private static DomainKind? ParseKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "platform" or "reserved" or "platform_reserved" or "platformreserved" => DomainKind.PlatformReserved,
        "byo" or "custom" or "bring_your_own" or "bringyourown" or "bring-your-own" => DomainKind.BringYourOwn,
        "development" or "dev" => DomainKind.Development,
        _ => throw ControlException.Validation($"不支持的域名类型「{kind}」，可取 platform 或 byo"),
    };

    /// <summary>
    /// 手动触发一次 DNS 复查。每次点击都是独立事件（事件 ID 带随机后缀），否则作业去重会让重试按钮失效。
    /// </summary>
    public async Task<string?> CheckDnsAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await ResolveAsync(caller, tenantId, token), MemberAction.UpdateSettings);
        var domain = await RequireOwnedAsync(tenant.Id, id, token);
        if (domain.Kind != DomainKind.BringYourOwn)
        {
            throw ControlException.Validation("只有自带域名需要 DNS 检查");
        }
        if (domain.CnameTarget is not { Length: > 0 } target)
        {
            throw ControlException.Conflict("domain_state_conflict", "该域名申请没有待验证的 CNAME 目标");
        }

        var operation = await OperationQueue.EnqueueAsync(db, clock, "dns_check", tenant.Id, "domain", domain.Id,
            $"dns_check:{domain.Id}:{Nonce()}", new { domainId = domain.Id, expected = target }, token);
        audit.Record("domain.dns.check", tenant.Id, "domain", domain.Id, new { hostname = domain.Hostname, operation = operation?.Id });
        await db.SaveChangesAsync(token);
        return operation?.Id;
    }

    /// <summary>改说明。带 version 时按版本前置条件写，让并发编辑显式失败而不是后写悄悄覆盖。</summary>
    public async Task<DomainReservation> PatchAsync(Caller caller, string? tenantId, string id, string? description, long? version, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await ResolveAsync(caller, tenantId, token), MemberAction.UpdateSettings);
        var domain = await RequireOwnedAsync(tenant.Id, id, token);
        if (version is not null && version.Value != domain.Version)
        {
            throw ControlException.Conflict("version_conflict", "域名记录已被修改，请刷新后重试", domain.Hostname);
        }
        if (string.IsNullOrWhiteSpace(description) && version is null)
        {
            throw ControlException.Validation("没有要更新的字段");
        }
        if (!string.IsNullOrWhiteSpace(description))
        {
            domain.SetDescription(description.Trim(), clock.UtcNow);
        }
        audit.Record("domain.update", tenant.Id, "domain", domain.Id, new { hostname = domain.Hostname });
        await db.SaveChangesAsync(token);
        return domain;
    }

    /// <summary>
    /// 释放。有活动端点时先拒绝（地址还在承接流量），否则进入释放中并挂上隔离期；
    /// 隔离期由租约收敛作业收尾，期间同名不能再次分配，防止旧仿冒接管流量。
    /// </summary>
    public async Task<DomainReservation> ReleaseAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await ResolveAsync(caller, tenantId, token), MemberAction.UpdateSettings);
        var domain = await RequireOwnedAsync(tenant.Id, id, token);
        if (!domain.IsUserManaged)
        {
            throw ControlException.Forbidden("开发域名随工作空间长期保留，不能单独释放");
        }

        var live = await db.Edges.AnyAsync(e => e.DomainReservationId == domain.Id && e.DeletedAt == null
            && (e.State == EdgeState.Pending || e.State == EdgeState.Active), token);
        if (live)
        {
            throw ControlException.Conflict("domain_in_use", "域名上仍有运行中的端点，请先停用端点再释放", domain.Hostname);
        }

        domain.BeginRelease(clock.UtcNow, TimeSpan.FromDays(options.Gateway.DomainIsolationDays));
        tenant.BumpPolicy();
        audit.Record("domain.release", tenant.Id, "domain", domain.Id, new { hostname = domain.Hostname, isolationUntil = domain.IsolationUntil });
        await db.SaveChangesAsync(token);
        return domain;
    }

    /// <summary>签发作业成功后回写证书，让域名进入「可用」。</summary>
    internal static object View(DomainReservation domain) => new
    {
        Id = domain.Id,
        Hostname = domain.Hostname,
        Kind = domain.Kind,
        State = domain.State,
        UsageState = domain.UsageState,
        Servable = domain.IsServable,
        UserManaged = domain.IsUserManaged,
        CnameTarget = domain.CnameTarget,
        CnameRequestedAt = domain.CnameRequestedAt,
        CnameCheckedAt = domain.CnameCheckedAt,
        LastDnsError = domain.LastDnsError,
        CertificateId = domain.CertificateId,
        NeedsActionReason = domain.NeedsActionReason,
        Description = domain.Description,
        HttpsUrl = domain.IsServable ? $"https://{domain.Hostname}" : null,
        VerifiedAt = domain.VerifiedAt,
        AvailableAt = domain.AvailableAt,
        IsolationUntil = domain.IsolationUntil,
        ReleasedAt = domain.ReleasedAt,
        CreatedAt = domain.CreatedAt,
        UpdatedAt = domain.UpdatedAt,
        Version = domain.Version,
    };

    internal static string Nonce() => new string(Ids.Secret(12).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// 开发域名幂等分配。工作空间一旦可见就该有一个能直接复制使用的地址，
    /// 所以它在列表读取与签发接入令牌时补齐，而不是等用户做一次「创建」动作——
    /// 桌面客户端可以先登录再从没打开过门户，节点要靠这条记录给出默认域名。
    /// </summary>
    internal async Task<DomainReservation> EnsureDevelopmentAsync(Tenant tenant, CancellationToken token)
    {
        var existing = await db.DomainReservations.FirstOrDefaultAsync(d => d.TenantId == tenant.Id && d.Kind == DomainKind.Development, token);
        if (existing is not null)
        {
            if (existing.State != DomainResourceState.Released)
            {
                return existing;
            }
            // 工作空间删除后留下的墓碑行：重新领取并补签，否则开发域名一次回收就再也回不来。
            var revived = clock.UtcNow;
            existing.Reclaim(tenant.Id, revived);
            existing.MarkDnsVerified(revived);
            await QueueCertAsync(existing, $"reclaim-{revived:yyyyMMddHH}", token);
            audit.Record("domain.reclaim", tenant.Id, "domain", existing.Id, new { hostname = existing.Hostname, kind = "development" });
            await db.SaveChangesAsync(token);
            return existing;
        }

        var now = clock.UtcNow;
        var hostname = $"dev--{tenant.Slug}{options.Gateway.DevelopmentDomainSuffix}";
        var domain = new DomainReservation
        {
            Id = Ids.New("dom"),
            TenantId = tenant.Id,
            Hostname = hostname,
            Kind = DomainKind.Development,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.DomainReservations.Add(domain);
        // 这一段 DNS 归平台所有，用户不需要配置任何记录，直接进待签发。
        domain.MarkDnsVerified(now);
        await QueueCertAsync(domain, "initial", token);
        audit.Record("domain.allocate", tenant.Id, "domain", domain.Id, new { hostname, kind = "development" });
        try
        {
            await db.SaveChangesAsync(token);
            return domain;
        }
        catch (DbUpdateException error) when (DbConflicts.IsUniqueViolation(error))
        {
            // 同租户并发首屏：隐式事务已把资源行与作业一起回滚，改为复用赢家那条记录。
            db.ChangeTracker.Clear();
            return await db.DomainReservations.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Hostname == hostname && d.TenantId == tenant.Id, token)
                // 走到这里说明同名行属于别的工作空间（例如旧空间删除后标识被复用），
                // 把它当本空间的开发域名返回会踩穿端点表的复合外键，只能报冲突。
                ?? throw ControlException.Conflict("domain_taken", "开发域名已被其他工作空间占用，请联系运营核对工作空间标识", hostname);
        }
    }

    private async Task<DomainReservation> CreateAsync(Tenant tenant, string hostname, DomainKind kind, string? description, CancellationToken token, bool verifyDns = false)
    {
        var now = clock.UtcNow;
        var held = await db.DomainReservations.FirstOrDefaultAsync(d => d.Hostname == hostname, token);
        if (held is not null)
        {
            // hostname 上的唯一索引是全表生效的，所以占用判定要分三种拒绝与一种复用，逐条给下一步。
            if (held.State == DomainResourceState.Releasing)
            {
                throw ControlException.Conflict("domain_releasing", "该域名正在释放过程中，隔离期结束后可重新申请", hostname);
            }
            if (held.State == DomainResourceState.Released && held.HoldsName(now))
            {
                throw ControlException.Conflict("domain_isolation", $"该名称在释放隔离期内，{held.IsolationUntil:yyyy-MM-dd} UTC 之后可重新申请", hostname);
            }
            if (held.State != DomainResourceState.Released)
            {
                throw ControlException.Conflict(held.TenantId == tenant.Id ? "domain_exists" : "domain_taken",
                    held.TenantId == tenant.Id ? "该域名已在本工作空间" : "该域名已被其他工作空间占用", hostname);
            }
            if (held.Kind != kind)
            {
                throw ControlException.Conflict("domain_kind_conflict", "该名称此前以别的类型登记过，请联系运营处理", hostname);
            }
            // 隔离期结束后名称回到公共资源池。跨工作空间接管要同时满足两个条件：
            // 端点表按 (tenant_id, domain_reservation_id) 建复合外键，旧主名下还留着任何端点行
            // （含软删除）就不能改归属，否则外键当场断裂；这种名称交运营清理历史后再放。
            if (held.TenantId != tenant.Id)
            {
                if (await db.Edges.AnyAsync(e => e.DomainReservationId == held.Id, token))
                {
                    throw ControlException.Conflict("domain_history_conflict", "该名称此前绑定过端点，需由运营清理历史记录后才能跨工作空间重新申请", hostname);
                }
                var previous = held.TenantId;
                held.Reclaim(tenant.Id, now);
                audit.Record("domain.reclaim", tenant.Id, "domain", held.Id, new { hostname, previousTenant = previous, kind = held.Kind.ToString() });
            }
            else
            {
                held.Reclaim(tenant.Id, now);
            }
        }

        var domain = held ?? new DomainReservation
        {
            Id = Ids.New("dom"),
            TenantId = tenant.Id,
            Hostname = hostname,
            Kind = kind,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (!string.IsNullOrWhiteSpace(description))
        {
            domain.SetDescription(description.Trim(), now);
        }
        await EnsureQuotaAsync(tenant, token);
        if (held is null)
        {
            db.DomainReservations.Add(domain);
        }

        if (verifyDns)
        {
            domain.RequestOwnershipCheck(NewCnameTarget(), now);
            await OperationQueue.EnqueueAsync(db, clock, "dns_check", tenant.Id, "domain", domain.Id,
                $"dns_check:{domain.Id}:initial", new { domainId = domain.Id, expected = domain.CnameTarget }, token);
        }
        else
        {
            domain.MarkDnsVerified(now);
            await QueueCertAsync(domain, "initial", token);
        }
        audit.Record(verifyDns ? "domain.byo.request" : "domain.reserve", tenant.Id, "domain", domain.Id,
            new { hostname, kind = domain.Kind.ToString() });
        await DbConflicts.SaveAsync(db, token, () => ControlException.Conflict("domain_taken", "该域名已被其他工作空间占用", hostname));
        return domain;
    }

    private async Task QueueCertAsync(DomainReservation domain, string generation, CancellationToken token)
    {
        // 开启数据面在线观测后，「资源状态」由 DataPlaneObserver 通过对公网 HTTPS 证书的实探测推进；
        // 此时不再排通配/ACME 签发作业，否则签发器（节点无私钥、ACME 未接入）会永久失败并刷屏，
        // 与观测器争抢同一个 State 列。
        if (!string.IsNullOrWhiteSpace(options.Observation.DataPlaneBaseUrl))
        {
            return;
        }
        _ = await OperationQueue.EnqueueAsync(db, clock, "issue_cert", domain.TenantId, "domain", domain.Id,
            $"issue_cert:{domain.Id}:{generation}", new { domainId = domain.Id }, token);
    }

    /// <summary>
    /// CNAME 目标每次申请唯一且不可复用：它就是这次申请的归属凭据，
    /// 复用会让已过期的旧申请把新域名的验证一起「通过」。
    /// </summary>
    private string NewCnameTarget() => $"{Nonce()}.{options.Gateway.EdgeDomain}";

    private async Task EnsureQuotaAsync(Tenant tenant, CancellationToken token)
    {
        var used = await db.DomainReservations.CountAsync(d => d.TenantId == tenant.Id && DomainQuota.CountedStates.Contains(d.State), token);
        if (used >= tenant.MaxDomains)
        {
            throw ControlException.Quota($"域名配额已用满（{used}/{tenant.MaxDomains}，含自动分配的开发域名）。释放不用的域名或联系运营提高配额", tenant.Slug);
        }
    }

    private async Task<string> ResolveAsync(Caller caller, string? tenantId, CancellationToken token) =>
        await RequestScope.ResolveTenantAsync(access, caller, tenantId, token);

    private async Task<DomainReservation> RequireOwnedAsync(string tenantId, string id, CancellationToken token) =>
        await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId, token)
            ?? throw ControlException.NotFound("域名");
}
