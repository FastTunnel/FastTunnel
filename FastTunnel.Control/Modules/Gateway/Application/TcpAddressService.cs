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
using FastTunnel.Contracts;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Nodes.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 固定 TCP 地址用例：从节点端口池事务分配「主机名:端口」，以及改说明与释放。
///
/// 端口池不是一张独立的表，而是从节点（已注册节点，或单节点部署的启动种子）的
/// <c>ListenDomain + PortPool</c> 推导出来的：真实监听冲突域由节点界定，不同 DNS 名解析到
/// 同一监听地址时共用同一份占用判定。
/// </summary>
public sealed class TcpAddressService(
    ControlDbContext db,
    TenantAccess access,
    PlatformFlags flags,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    public async Task<List<object>> ListAsync(Caller caller, string? tenantId, string? region, string? state, string? search, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var query = db.TcpAddresses.AsNoTracking().Where(a => a.TenantId == tenant.Id);
        if (!string.IsNullOrWhiteSpace(region))
        {
            var regionNeedle = region.Trim().ToLowerInvariant();
            query = query.Where(a => a.Region.ToLower() == regionNeedle);
        }
        if (RequestScope.Parse<TcpAddressState>(state) is { } s)
        {
            query = query.Where(a => a.State == s);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var needle = search.Trim().ToLowerInvariant();
            query = query.Where(a => a.Hostname.Contains(needle) || a.Id.Contains(needle) || a.Description.Contains(needle));
        }
        var rows = await query.OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync(token);
        return rows.Select(View).ToList();
    }

    public async Task<object> DetailAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var address = await RequireOwnedAsync(tenant.Id, id, token);
        var edges = await db.Edges.AsNoTracking()
            .Where(e => e.TcpAddressId == address.Id && e.DeletedAt == null)
            .OrderByDescending(e => e.CreatedAt)
            .ToListAsync(token);
        return new
        {
            Address = View(address),
            Edges = edges.Select(e => new { e.Id, e.Name, e.Protocol, e.State, e.DesiredState, e.DeviceId, e.NodeId }),
            Connect = address.Endpoint,
            Cli = $"FastTunnel.Client tcp {address.Port}:5432",
        };
    }

    /// <summary>预留地址。区域可选：不填就由平台在可承接的节点里挑负载最低的一台。</summary>
    public async Task<TcpAddressReservation> ReserveAsync(Caller caller, string? tenantId, string? region, string? description, CancellationToken token = default)
    {
        var resolved = await RequestScope.ResolveTenantAsync(access, caller, tenantId, token);
        if (!await flags.IsEnabledAsync("tcp_enabled", options.Features.TcpEnabled, resolved, token))
        {
            throw ControlException.Forbidden("固定 TCP 地址尚未对该工作空间开放，可联系运营开通");
        }
        var (tenant, _) = await access.RequireAsync(caller, resolved, MemberAction.UpdateSettings);
        await EnsureQuotaAsync(tenant, token);

        var now = clock.UtcNow;
        var candidates = await db.Nodes.AsNoTracking()
            .Where(n => n.Status == NodeLifecycle.Active && n.Role != NodeRole.PrivateRelay && n.PortPoolEnd >= n.PortPoolStart)
            .OrderBy(n => n.ActiveEdges)
            .ToListAsync(token);
        if (!string.IsNullOrWhiteSpace(region))
        {
            var needle = region.Trim();
            candidates = candidates.Where(n => string.Equals(n.Region, needle, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (candidates.Count == 0)
        {
            throw new ControlException("no_capacity", "该区域暂无可承接固定地址的节点，请稍后重试或换区域", 503, region);
        }

        foreach (var node in candidates)
        {
            var taken = await OccupiedPortsAsync(node, token);
            for (var port = node.PortPoolStart; port <= node.PortPoolEnd; port++)
            {
                if (taken.Contains(port))
                {
                    continue;
                }

                var address = new TcpAddressReservation
                {
                    Id = Ids.New("tcpa"),
                    TenantId = tenant.Id,
                    Region = node.Region ?? node.Name,
                    Hostname = $"{port - node.PortPoolStart + 1}.tcp.{node.ListenDomain}",
                    Port = port,
                    ListenDomain = node.ListenDomain,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Description = (description ?? string.Empty).Trim(),
                };
                db.TcpAddresses.Add(address);
                tenant.BumpPolicy();
                audit.Record("tcp_address.reserve", tenant.Id, "tcp_address", address.Id,
                    new { endpoint = address.Endpoint, region = address.Region, node = node.Id });
                // 端口占用最终由 (listen_domain, port) 的部分唯一索引裁决：并发预留只有一个能拿到同一端口。
                try
                {
                    await db.SaveChangesAsync(token);
                    return address;
                }
                catch (DbUpdateException error) when (DbConflicts.IsUniqueViolation(error))
                {
                    db.ChangeTracker.Clear();
                    break;
                }
            }
        }

        throw new ControlException("pool_exhausted", "该区域端口池已用尽，请联系运营扩容或换区域", 429, tenant.Slug);
    }

    public async Task<TcpAddressReservation> PatchAsync(Caller caller, string? tenantId, string id, string? description, long? version, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.UpdateSettings);
        var address = await RequireOwnedAsync(tenant.Id, id, token);
        if (version is not null && version.Value != address.Version)
        {
            throw ControlException.Conflict("version_conflict", "地址记录已被修改，请刷新后重试", address.Endpoint);
        }
        if (string.IsNullOrWhiteSpace(description) && version is null)
        {
            throw ControlException.Validation("没有要更新的字段");
        }
        if (!string.IsNullOrWhiteSpace(description))
        {
            address.Description = description.Trim();
            address.UpdatedAt = clock.UtcNow;
        }
        audit.Record("tcp_address.update", tenant.Id, "tcp_address", address.Id, new { endpoint = address.Endpoint });
        await db.SaveChangesAsync(token);
        return address;
    }

    /// <summary>释放。有活动绑定时拒绝；否则进入释放中，端口在隔离期与节点确认之后才回到池子。</summary>
    public async Task<TcpAddressReservation> ReleaseAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.UpdateSettings);
        var address = await RequireOwnedAsync(tenant.Id, id, token);
        var live = await db.Edges.AnyAsync(e => e.TcpAddressId == address.Id && e.DeletedAt == null
            && (e.State == EdgeState.Pending || e.State == EdgeState.Active), token);
        if (live)
        {
            throw ControlException.Conflict("address_in_use", "地址仍有活动端点，请先停用端点再释放", address.Endpoint);
        }

        var isolation = TimeSpan.FromDays(options.Gateway.PortIsolationDays);
        address.BeginRelease(clock.UtcNow, isolation);
        // 监听租约一并释放：端口回到池子的时间由隔离期决定，不是数据库删行那么轻。
        var leases = await db.Leases
            .Where(l => l.Kind == LeaseKind.TcpPort && l.Value == $"{address.ListenDomain}:{address.Port}" && Lease.HeldStates.Contains(l.State))
            .ToListAsync(token);
        foreach (var lease in leases)
        {
            lease.Release(clock.UtcNow, isolation);
        }
        tenant.BumpPolicy();
        audit.Record("tcp_address.release", tenant.Id, "tcp_address", address.Id,
            new { endpoint = address.Endpoint, isolationUntil = address.IsolationUntil, leases = leases.Count });
        await db.SaveChangesAsync(token);
        return address;
    }

    /// <summary>某节点监听冲突域内当前被占的端口：预留行与运行期租约都要算，否则两个租户能拿到同一端口。</summary>
    private async Task<HashSet<int>> OccupiedPortsAsync(DataNode node, CancellationToken token)
    {
        var now = clock.UtcNow;
        var ports = await db.TcpAddresses
            .Where(a => a.ListenDomain == node.ListenDomain && a.State != TcpAddressState.Released && (a.IsolationUntil == null || a.IsolationUntil > now))
            .Select(a => a.Port)
            .ToListAsync(token);
        var leases = await db.Leases
            .Where(l => l.Kind == LeaseKind.TcpPort && Lease.HeldStates.Contains(l.State))
            .Select(l => l.Value)
            .ToListAsync(token);
        var set = new HashSet<int>(ports);
        foreach (var value in leases)
        {
            // 租约值形如 listen:port，只有落在同一冲突域且同一节点池内的才要避开。
            var colon = value.LastIndexOf(':');
            if (colon <= 0 || !value[..colon].Equals(node.ListenDomain, StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(value[(colon + 1)..], out var port))
            {
                continue;
            }
            set.Add(port);
        }
        return set;
    }

    private async Task EnsureQuotaAsync(Tenant tenant, CancellationToken token)
    {
        var used = await db.TcpAddresses.CountAsync(a => a.TenantId == tenant.Id && TcpAddressQuota.CountedStates.Contains(a.State), token);
        if (used >= tenant.MaxTcpUdpPorts)
        {
            throw ControlException.Quota($"固定 TCP 地址配额已用满（{used}/{tenant.MaxTcpUdpPorts}）。释放不用的地址或联系运营提高配额", tenant.Slug);
        }
    }

    private async Task<TcpAddressReservation> RequireOwnedAsync(string tenantId, string id, CancellationToken token) =>
        await db.TcpAddresses.FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId, token)
            ?? throw ControlException.NotFound("TCP 地址");

    /// <summary>配额占用，口径与 <see cref="EnsureQuotaAsync"/> 一致：创建入口要在提交前就说清还能不能加。</summary>
    public async Task<object> QuotaAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var used = await db.TcpAddresses.CountAsync(a => a.TenantId == tenant.Id && TcpAddressQuota.CountedStates.Contains(a.State), token);
        return new
        {
            Used = used,
            Limit = tenant.MaxTcpUdpPorts,
            Remaining = Math.Max(0, tenant.MaxTcpUdpPorts - used),
        };
    }

    /// <summary>
    /// 可选区域与剩余端口。规格要求弹窗里先看到「哪个区域还有地址」，而不是提交后吃 503，
    /// 因此候选节点与端口占用的判定必须和 <see cref="ReserveAsync"/> 共用同一套口径。
    /// </summary>
    public async Task<List<object>> RegionsAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var nodes = await db.Nodes.AsNoTracking()
            .Where(n => n.Status == NodeLifecycle.Active && n.Role != NodeRole.PrivateRelay && n.PortPoolEnd >= n.PortPoolStart)
            .ToListAsync(token);
        var result = new List<object>();
        // 单区域也要显示区域与可用性，所以这里按区域聚合而不是直接铺节点列表。
        foreach (var group in nodes.GroupBy(n => n.Region ?? n.Name).OrderBy(g => g.Key))
        {
            var total = 0;
            var free = 0;
            foreach (var node in group)
            {
                var taken = await OccupiedPortsAsync(node, token);
                var size = node.PortPoolEnd - node.PortPoolStart + 1;
                total += size;
                free += Math.Max(0, size - taken.Count(port => port >= node.PortPoolStart && port <= node.PortPoolEnd));
            }
            result.Add(new { region = group.Key, nodes = group.Count(), portsTotal = total, portsFree = free, available = free > 0 });
        }
        return result;
    }

    internal static object View(TcpAddressReservation address) => new
    {
        Id = address.Id,
        Hostname = address.Hostname,
        Port = address.Port,
        Endpoint = address.Endpoint,
        Region = address.Region,
        ListenDomain = address.ListenDomain,
        State = address.State,
        UsageState = address.UsageState,
        NeedsActionReason = address.NeedsActionReason,
        Description = address.Description,
        IsolationUntil = address.IsolationUntil,
        ReleasedAt = address.ReleasedAt,
        CreatedAt = address.CreatedAt,
        UpdatedAt = address.UpdatedAt,
        Version = address.Version,
    };
}
