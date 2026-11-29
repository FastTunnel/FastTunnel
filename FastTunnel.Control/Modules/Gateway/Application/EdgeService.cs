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
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Modules.Nodes.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 运行端点用例：把已授权的地址资源绑到某台设备的本地服务上，并推进它的期望状态。
///
/// 端点创建即分配监听租约（代次从 1 起），节点只有在监听与路由就绪、活性检查通过之后才回报
/// <c>active</c>，客户端在这之前不能把地址当作可访问。停止与删除只结束运行期占用，
/// 地址资源仍归工作空间所有，重连可以拿回同一个地址。
/// </summary>
public sealed class EdgeService(
    ControlDbContext db,
    TenantAccess access,
    PlatformFlags flags,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    /// <summary>Basic 认证口令沿用账号同一套 Identity 散列参数；明文既不入库也不回传节点。</summary>
    private static readonly PasswordHasher<string> BasicHasher = new();

    public async Task<List<object>> ListAsync(Caller caller, string? tenantId, string? state, string? deviceId, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var query = db.Edges.AsNoTracking().Where(e => e.TenantId == tenant.Id && e.DeletedAt == null);
        if (RequestScope.Parse<EdgeState>(state) is { } s)
        {
            query = query.Where(e => e.State == s);
        }
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            query = query.Where(e => e.DeviceId == deviceId.Trim());
        }
        var rows = await query.OrderByDescending(e => e.CreatedAt).Take(200).ToListAsync(token);
        return await BuildAsync(rows, token);
    }

    public async Task<object> DetailAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var edge = await RequireOwnedAsync(tenant.Id, id, token);
        var lease = edge.LeaseId is null
            ? null
            : await db.Leases.AsNoTracking().FirstOrDefaultAsync(l => l.Id == edge.LeaseId, token);
        var row = (await BuildAsync([edge], token))[0];
        return new
        {
            Edge = row,
            Lease = lease is null
                ? null
                : new { lease.Id, lease.Kind, lease.Value, lease.State, lease.NodeId, lease.Epoch, lease.AcquiredAt, lease.ExpiresAt, lease.ConfirmedAt },
        };
    }

    /// <summary>创建端点。地址要么显式给出（资源 ID 或 URL），要么用工作空间的开发域名。</summary>
    public async Task<object> CreateAsync(Caller caller, string? tenantId, string? deviceId, string? protocol, string? domainId,
        string? tcpAddressId, string? url, string? localAddr, string? name, string? description,
        string? basicAuthUser, string? basicAuthPassword, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.PublishEndpoint);
        var proto = ParseProtocol(protocol);
        var now = clock.UtcNow;

        await EnsureHttpsAsync(tenant, proto, token);
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            throw ControlException.Validation("必须指定归属设备");
        }
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId.Trim() && d.TenantId == tenant.Id, token)
            ?? throw ControlException.NotFound("设备");
        if (!device.IsUsable(now))
        {
            throw ControlException.Conflict("device_unusable", "该设备已撤销或过期，端点需要绑到可用设备", device.Name);
        }
        await EnsureQuotaAsync(tenant, token);

        var edge = new Edge
        {
            Id = Ids.New("edge"),
            TenantId = tenant.Id,
            DeviceId = device.Id,
            Protocol = proto,
            Name = RequireName(name, device.Name),
            LocalAddr = RequireLocalAddr(localAddr),
            Description = (description ?? string.Empty).Trim(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        ApplyBasicAuth(edge, device.Id, basicAuthUser, basicAuthPassword, proto);

        // 端点行先进变更跟踪：域名/地址的引用是外键，节点尚未注册时租约会失败，
        // 但那时整事务回滚，不会留下半条端点。
        db.Edges.Add(edge);
        await BindResourceAsync(edge, tenant, domainId, tcpAddressId, url, proto, now, token);
        await AttachLeaseAsync(edge, tenant, now, token);
        tenant.BumpPolicy();
        audit.Record("edge.create", tenant.Id, "edge", edge.Id, new
        {
            protocol = proto.ToString(),
            device = device.Id,
            name = edge.Name,
            domain = edge.DomainReservationId,
            tcp = edge.TcpAddressId,
        });
        await DbConflicts.SaveAsync(db, token, () => ControlException.Conflict(
            "edge_conflict", "该地址已有运行中的端点，请先停用现有端点", edge.DomainReservationId ?? edge.TcpAddressId ?? url));
        return (await BuildAsync([edge], token))[0];
    }

    /// <summary>停用端点：结束转发与监听占用，地址资源保留可复用。</summary>
    public Task<object> StopAsync(Caller caller, string? tenantId, string id, CancellationToken token = default) =>
        SetDesiredAsync(caller, tenantId, id, stopped: true, token);

    public Task<object> StartAsync(Caller caller, string? tenantId, string id, CancellationToken token = default) =>
        SetDesiredAsync(caller, tenantId, id, stopped: false, token);

    /// <summary>
    /// 删除端点。租约立即释放并进入隔离期，节点在收到新策略版本后撤路由；
    /// 控制面不替节点伪造「已确认」，因此返回的是受理后的删除态。
    /// </summary>
    public async Task<object> DeleteAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.PublishEndpoint);
        var edge = await RequireOwnedAsync(tenant.Id, id, token);
        if (edge.DeletedAt is not null)
        {
            return new { Id = edge.Id, Deleted = true, Message = "端点已删除" };
        }

        await ReleaseLeaseAsync(edge, token);
        edge.MarkDeleted(clock.UtcNow);
        await SyncUsageAsync(edge, token);
        tenant.BumpPolicy();
        audit.Record("edge.delete", tenant.Id, "edge", edge.Id, new { name = edge.Name });
        await DbConflicts.SaveAsync(db, token, () => ControlException.Conflict("edge_conflict", "端点删除与并发改动冲突，请刷新后重试", edge.Id));
        return new { Id = edge.Id, Deleted = true, Message = "端点已删除，监听占用随租约释放结束", UpdatedAt = edge.UpdatedAt };
    }

    private async Task<object> SetDesiredAsync(Caller caller, string? tenantId, string id, bool stopped, CancellationToken token)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.PublishEndpoint);
        var edge = await RequireOwnedAsync(tenant.Id, id, token);
        if (edge.DeletedAt is not null)
        {
            throw ControlException.NotFound("端点");
        }

        var now = clock.UtcNow;
        if (stopped)
        {
            if (edge.DisabledBy == EdgeDisableReason.Platform)
            {
                throw ControlException.Forbidden("该入口已被平台下架，需由运营恢复", "edge_suspended");
            }
            edge.Disable(EdgeDisableReason.User, "用户在控制台或 CLI 停用", now);
            await ReleaseLeaseAsync(edge, token);
        }
        else
        {
            edge.Resume(now);
            await ReattachLeaseAsync(edge, now, token);
        }
        await SyncUsageAsync(edge, token);
        tenant.BumpPolicy();
        audit.Record(stopped ? "edge.stop" : "edge.start", tenant.Id, "edge", edge.Id, new { name = edge.Name });
        // 启动会重新占用监听租约，同名的占用是唯一索引：并发启动两个端点时后到的应该拿到 409，
        // 而不是把数据库异常直接抛成 500。
        await DbConflicts.SaveAsync(db, token, () => ControlException.Conflict(
            "edge_conflict", "该地址的监听占用已被另一个端点取得，请先停用现有端点", edge.DomainReservationId ?? edge.TcpAddressId ?? edge.Id));
        return (await BuildAsync([edge], token))[0];
    }

    /// <summary>解析并锁定端点绑定的地址资源，同时校验「一个地址只允许一个有效端点」。</summary>
    private async Task BindResourceAsync(Edge edge, Tenant tenant, string? domainId, string? tcpAddressId, string? url, EdgeProtocol proto, DateTime now, CancellationToken token)
    {
        if (proto is EdgeProtocol.Tcp or EdgeProtocol.Udp)
        {
            var address = await FindAddressAsync(tenant.Id, tcpAddressId, url, token);
            if (address.State is not (TcpAddressState.Reserved or TcpAddressState.NeedsAction))
            {
                throw ControlException.Conflict("address_unavailable", "该地址正在释放或已释放，不能绑定端点", address.Endpoint);
            }
            var clash = await db.Edges.AsNoTracking().FirstOrDefaultAsync(e => e.TcpAddressId == address.Id && e.DeletedAt == null
                && (e.State == EdgeState.Pending || e.State == EdgeState.Active), token);
            if (clash is not null)
            {
                throw ControlException.Conflict("edge_conflict", $"该地址已有端点 {clash.Name}", clash.Id);
            }
            edge.TcpAddressId = address.Id;
            address.SetUsageState(DomainUsageState.Starting, now);
            return;
        }

        var domain = await FindDomainAsync(tenant.Id, domainId, url, now, token);
        if (domain.State is DomainResourceState.Releasing or DomainResourceState.Released)
        {
            throw ControlException.Conflict("domain_unavailable", "该域名正在释放或已释放，不能绑定端点", domain.Hostname);
        }
        var current = await db.Edges.AsNoTracking().FirstOrDefaultAsync(e => e.DomainReservationId == domain.Id && e.DeletedAt == null
            && (e.State == EdgeState.Pending || e.State == EdgeState.Active), token);
        if (current is not null)
        {
            throw ControlException.Conflict("edge_conflict", $"该域名已有端点 {current.Name}", current.Id);
        }
        edge.DomainReservationId = domain.Id;
        domain.SetUsageState(DomainUsageState.Starting, now);
    }

    private async Task<TcpAddressReservation> FindAddressAsync(string tenantId, string? tcpAddressId, string? url, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(tcpAddressId))
        {
            return await db.TcpAddresses.FirstOrDefaultAsync(a => a.Id == tcpAddressId.Trim() && a.TenantId == tenantId, token)
                ?? throw ControlException.NotFound("TCP 地址");
        }
        var endpoint = NormalizeTcpEndpoint(url);
        if (endpoint is null)
        {
            throw ControlException.Validation("TCP/UDP 端点需要给出已预留的地址（tcpAddressId 或 --url tcp://host:port）");
        }
        var colon = endpoint.LastIndexOf(':');
        var host = endpoint[..colon];
        var port = int.Parse(endpoint[(colon + 1)..]);
        return await db.TcpAddresses.FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Hostname == host && a.Port == port, token)
            ?? throw ControlException.NotFound("TCP 地址");
    }

    private async Task<DomainReservation> FindDomainAsync(string tenantId, string? domainId, string? url, DateTime now, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(domainId))
        {
            return await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == domainId.Trim() && d.TenantId == tenantId, token)
                ?? throw ControlException.NotFound("域名");
        }

        var hostname = NormalizeHost(url);
        if (hostname is null)
        {
            // 不给 URL 时用工作空间的开发域名，对应 CLI 的 `fasttunnel http 8080`。
            var existing = await db.DomainReservations.FirstOrDefaultAsync(d => d.TenantId == tenantId && d.Kind == DomainKind.Development, token);
            if (existing is not null)
            {
                return await ReuseDevelopmentAsync(existing, tenantId, now, token);
            }

            var tenant = await db.Tenants.FirstAsync(t => t.Id == tenantId, token);
            var hostname2 = $"dev--{tenant.Slug}{options.Gateway.DevelopmentDomainSuffix}";
            // 只认本工作空间名下的同名旧行：域名行与端点行之间是 (tenant_id, domain_reservation_id)
            // 复合外键，把别人的记录绑进端点当场就是外键违例，而且等于跨租户接管了对方的入口。
            var prior = await db.DomainReservations.FirstOrDefaultAsync(d => d.Hostname == hostname2 && d.TenantId == tenantId, token);
            if (prior is not null)
            {
                return await ReuseDevelopmentAsync(prior, tenantId, now, token);
            }
            if (await db.DomainReservations.AnyAsync(d => d.Hostname == hostname2, token))
            {
                throw ControlException.Conflict("domain_taken", "开发域名已被其他工作空间占用，请联系运营核对工作空间标识", hostname2);
            }
            // 开发域名同样占一个域名配额，否则绕过 /domains 就能超出上限。
            var used = await db.DomainReservations.CountAsync(d => d.TenantId == tenantId && DomainQuota.CountedStates.Contains(d.State), token);
            if (used >= tenant.MaxDomains)
            {
                throw ControlException.Quota($"域名配额已用满（{used}/{tenant.MaxDomains}），无法自动分配开发域名", tenant.Slug);
            }

            var created = new DomainReservation
            {
                Id = Ids.New("dom"),
                TenantId = tenantId,
                Hostname = hostname2,
                Kind = DomainKind.Development,
                CreatedAt = now,
                UpdatedAt = now,
            };
            // 开发域名由平台直接授予，跳过 DNS 验证，但证书仍要走后台签发作业，
            // 否则 HTTPS 端点永远拿不到证书。
            created.MarkDnsVerified(now);
            db.DomainReservations.Add(created);
            await QueueCertAsync(created, "initial", token);
            audit.Record("domain.allocate", tenantId, "domain", created.Id, new { hostname = hostname2, kind = "development", via = "edge" });
            return created;
        }

        return await db.DomainReservations.FirstOrDefaultAsync(d => d.TenantId == tenantId && d.Hostname == hostname, token)
            ?? throw ControlException.NotFound("域名");
    }

    /// <summary>
    /// 复用已有的开发域名行。已释放的旧行（工作空间删除后残留的墓碑）要重新领取并补签证书，
    /// 否则开发域名一旦被回收就永远回不来；其余状态交给调用方校验。
    /// </summary>
    private async Task<DomainReservation> ReuseDevelopmentAsync(DomainReservation domain, string tenantId, DateTime now, CancellationToken token)
    {
        if (domain.State != DomainResourceState.Released)
        {
            return domain;
        }
        domain.Reclaim(tenantId, now);
        domain.MarkDnsVerified(now);
        await QueueCertAsync(domain, $"reclaim-{now:yyyyMMddHH}", token);
        audit.Record("domain.reclaim", tenantId, "domain", domain.Id, new { hostname = domain.Hostname, kind = domain.Kind.ToString(), via = "edge" });
        return domain;
    }

    private async Task QueueCertAsync(DomainReservation domain, string generation, CancellationToken token) =>
        _ = await OperationQueue.EnqueueAsync(db, clock, "issue_cert", domain.TenantId, "domain", domain.Id,
            $"issue_cert:{domain.Id}:{generation}", new { domainId = domain.Id }, token);

    /// <summary>为新端点分配监听租约：占用值代次从 1 起，节点确认后才算生效。</summary>
    private async Task AttachLeaseAsync(Edge edge, Tenant tenant, DateTime now, CancellationToken token)
    {
        var (node, kind, value) = await DescribeAsync(edge, token);
        var lease = new Lease
        {
            Id = Ids.New("lse"),
            TenantId = tenant.Id,
            EdgeId = edge.Id,
            DeviceId = edge.DeviceId,
            NodeId = node.Id,
            Kind = kind,
            Value = value,
            State = LeaseState.Pending,
            Epoch = 1,
            AcquiredAt = now,
            ExpiresAt = now + TimeSpan.FromSeconds(options.Nodes.LeaseRenewSeconds),
        };
        db.Leases.Add(lease);
        edge.AttachLease(lease.Id, node.Id, lease.Epoch, now);
    }

    /// <summary>重启端点：原节点仍持有租约就原地接管（代次递增），否则重新挑一台承载节点。</summary>
    private async Task ReattachLeaseAsync(Edge edge, DateTime now, CancellationToken token)
    {
        var previous = edge.LeaseId is null ? null : await db.Leases.FirstOrDefaultAsync(l => l.Id == edge.LeaseId, token);
        if (previous is { NodeId: { Length: > 0 } oldNode } && previous.State != LeaseState.Released)
        {
            previous.TakeOver(oldNode, TimeSpan.FromSeconds(options.Nodes.LeaseRenewSeconds), now);
            edge.AttachLease(previous.Id, oldNode, previous.Epoch, now);
            return;
        }
        var tenant = await db.Tenants.FirstAsync(t => t.Id == edge.TenantId, token);
        await AttachLeaseAsync(edge, tenant, now, token);
    }

    private async Task<(DataNode Node, LeaseKind Kind, string Value)> DescribeAsync(Edge edge, CancellationToken token)
    {
        if (edge.TcpAddressId is not null)
        {
            var address = await db.TcpAddresses.AsNoTracking().FirstAsync(a => a.Id == edge.TcpAddressId, token);
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Status == NodeLifecycle.Active
                && n.ListenDomain == address.ListenDomain && n.PortPoolStart <= address.Port && n.PortPoolEnd >= address.Port, token)
                ?? throw new ControlException("no_capacity", "该地址所属节点当前不可用，请释放后重新预留", 503, address.Endpoint);
            var kind = edge.Protocol == EdgeProtocol.Udp ? LeaseKind.UdpPort : LeaseKind.TcpPort;
            return (node, kind, $"{address.ListenDomain}:{address.Port}");
        }

        var domain = await db.DomainReservations.AsNoTracking().FirstAsync(d => d.Id == edge.DomainReservationId, token);
        var edgeNode = await db.Nodes.AsNoTracking()
            .Where(n => n.Status == NodeLifecycle.Active && n.Role != NodeRole.PrivateRelay)
            .OrderBy(n => n.ActiveEdges)
            .FirstOrDefaultAsync(token)
            ?? throw new ControlException("no_capacity", "暂无可承接公网入口的节点，请稍后重试", 503, domain.Hostname);
        return (edgeNode, LeaseKind.Hostname, domain.Hostname);
    }

    private async Task ReleaseLeaseAsync(Edge edge, CancellationToken token)
    {
        if (edge.LeaseId is null)
        {
            return;
        }
        var lease = await db.Leases.FirstOrDefaultAsync(l => l.Id == edge.LeaseId, token);
        lease?.Release(clock.UtcNow, TimeSpan.FromDays(options.Gateway.PortIsolationDays));
        edge.LeaseId = null;
        edge.LeaseEpoch = 0;
        edge.NodeId = null;
    }

    /// <summary>端点状态回写资源的使用状态，列表才能区分「可用地址」与「在线端点」。</summary>
    private Task SyncUsageAsync(Edge edge, CancellationToken token) => EdgeUsageSync.ApplyAsync(db, edge, clock.UtcNow, token);

    /// <summary>
    /// 端点行 + 它绑定的地址一起返回，页面直接拿到可访问 URL；
    /// 未生效的端点仍然带上目标 URL，由 <c>serving</c> 区分「启动中」与「可访问」。
    /// </summary>
    private async Task<List<object>> BuildAsync(List<Edge> rows, CancellationToken token)
    {
        var domainIds = rows.Where(e => e.DomainReservationId != null).Select(e => e.DomainReservationId!).Distinct().ToList();
        var addressIds = rows.Where(e => e.TcpAddressId != null).Select(e => e.TcpAddressId!).Distinct().ToList();
        var domains = domainIds.Count == 0
            ? []
            : await db.DomainReservations.AsNoTracking().Where(d => domainIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, token);
        var addresses = addressIds.Count == 0
            ? []
            : await db.TcpAddresses.AsNoTracking().Where(a => addressIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, token);

        return rows.Select(e =>
        {
            var host = e.DomainReservationId is not null && domains.TryGetValue(e.DomainReservationId, out var d) ? d.Hostname
                : e.TcpAddressId is not null && addresses.TryGetValue(e.TcpAddressId, out var a) ? a.Endpoint
                : null;
            var scheme = e.Protocol switch
            {
                EdgeProtocol.Http or EdgeProtocol.Https or EdgeProtocol.Tls => "https",
                EdgeProtocol.Udp => "udp",
                _ => "tcp",
            };
            return (object)new
            {
                Id = e.Id,
                Name = e.Name,
                Protocol = e.Protocol,
                DeviceId = e.DeviceId,
                DomainReservationId = e.DomainReservationId,
                TcpAddressId = e.TcpAddressId,
                Host = host,
                Url = host is null ? null : $"{scheme}://{host}",
                LocalAddr = e.LocalAddr,
                RequireBasicAuth = e.RequireBasicAuth,
                BasicAuthUser = e.BasicAuthUser,
                DesiredState = e.DesiredState,
                State = e.State,
                DisabledBy = e.DisabledBy,
                StateReason = e.StateReason,
                StateObservedAt = e.StateObservedAt,
                NodeId = e.NodeId,
                LeaseId = e.LeaseId,
                LeaseEpoch = e.LeaseEpoch,
                Serving = e.IsServing,
                Description = e.Description,
                CreatedAt = e.CreatedAt,
                UpdatedAt = e.UpdatedAt,
                Version = e.Version,
            };
        }).ToList();
    }

    private async Task EnsureHttpsAsync(Tenant tenant, EdgeProtocol proto, CancellationToken token)
    {
        if (proto != EdgeProtocol.Https || await flags.IsEnabledAsync("https_enabled", options.Features.HttpsEnabled, tenant.Id, token))
        {
            return;
        }
        throw ControlException.Forbidden("平台当前未开启 HTTPS 入口，请使用 HTTP 或联系运营", "feature_disabled");
    }

    private async Task EnsureQuotaAsync(Tenant tenant, CancellationToken token)
    {
        var live = await db.Edges.CountAsync(e => e.TenantId == tenant.Id && e.DeletedAt == null
            && (e.State == EdgeState.Pending || e.State == EdgeState.Active), token);
        if (live >= tenant.MaxEdges)
        {
            throw ControlException.Quota($"在线端点配额已用满（{live}/{tenant.MaxEdges}）。先停用不用的端点，或联系运营提高配额", tenant.Slug);
        }
    }

    private async Task<Edge> RequireOwnedAsync(string tenantId, string id, CancellationToken token) =>
        await db.Edges.FirstOrDefaultAsync(e => e.Id == id && e.TenantId == tenantId, token)
            ?? throw ControlException.NotFound("端点");

    private static void ApplyBasicAuth(Edge edge, string deviceId, string? user, string? password, EdgeProtocol proto)
    {
        if (string.IsNullOrWhiteSpace(user) && string.IsNullOrWhiteSpace(password))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password))
        {
            throw ControlException.Validation("Basic 认证需要同时给出用户名与口令");
        }
        if (proto is not (EdgeProtocol.Http or EdgeProtocol.Https or EdgeProtocol.Tls))
        {
            throw ControlException.Validation("只有 HTTP(S) 端点支持 Basic 认证");
        }
        edge.RequireBasicAuth = true;
        edge.BasicAuthUser = user.Trim();
        edge.BasicAuthHash = BasicHasher.HashPassword(deviceId, password);
    }

    private static string RequireLocalAddr(string? localAddr)
    {
        var text = (localAddr ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return "127.0.0.1:80";
        }
        var colon = text.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(text[(colon + 1)..], out var port) || port is < 1 or > 65535)
        {
            throw ControlException.Validation("回源地址写法应为 host:port，例如 127.0.0.1:8080", localAddr);
        }
        var host = text[..colon];
        if (host.Length is 0 or > 253 || !host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or ':'))
        {
            throw ControlException.Validation("回源主机名写法无效", localAddr);
        }
        return $"{host}:{port}";
    }

    private static string RequireName(string? name, string deviceName)
    {
        var text = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length == 0)
        {
            text = deviceName;
        }
        if (text.Length is < 1 or > 63 || !text.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.' or '_'))
        {
            throw ControlException.Validation("端点名称只能使用字母、数字、点、下划线与连字符，长度不超过 63", name);
        }
        return text;
    }

    /// <summary>从 CLI 传的 URL 里取主机名：域名端点只接受 http/https，tcp 走另一条分支。</summary>
    private static string? NormalizeHost(string? url)
    {
        var text = (url ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length == 0)
        {
            return null;
        }
        if (!text.StartsWith("http://", StringComparison.Ordinal) && !text.StartsWith("https://", StringComparison.Ordinal))
        {
            throw ControlException.Validation("域名端点的 --url 需要以 http:// 或 https:// 开头，TCP 地址请用 tcpAddressId", url);
        }
        return Hostnames.Require(text, "URL");
    }

    private static string? NormalizeTcpEndpoint(string? url)
    {
        var text = (url ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length == 0)
        {
            return null;
        }
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            text = text[(scheme + 3)..];
        }
        var slash = text.IndexOf('/');
        if (slash >= 0)
        {
            text = text[..slash];
        }
        var colon = text.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(text[(colon + 1)..], out var port) || port is < 1 or > 65535)
        {
            throw ControlException.Validation("TCP 地址写法应为 tcp://host:port", url);
        }
        return $"{text[..colon]}:{port}";
    }

    private static EdgeProtocol ParseProtocol(string? protocol)
    {
        var text = (protocol ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return EdgeProtocol.Https;
        }
        return Enum.TryParse<EdgeProtocol>(text, ignoreCase: true, out var parsed)
            ? parsed
            : throw ControlException.Validation($"不支持的协议「{protocol}」，可取 http、https、tcp、udp、tls");
    }
}

/// <summary>
/// 端点状态 → 地址资源使用状态的唯一回写入口。用例层与后台收敛作业都走这里，
/// 否则租约到期后域名列表还挂着「在线」，页面解释不了为什么地址打不开。
/// </summary>
internal static class EdgeUsageSync
{
    public static async Task ApplyAsync(ControlDbContext db, Edge edge, DateTime now, CancellationToken token)
    {
        var observed = edge.ObservedUsageState();
        if (edge.DomainReservationId is not null)
        {
            var domain = await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == edge.DomainReservationId, token);
            domain?.SetUsageState(observed, now);
        }
        if (edge.TcpAddressId is not null)
        {
            var address = await db.TcpAddresses.FirstOrDefaultAsync(a => a.Id == edge.TcpAddressId, token);
            address?.SetUsageState(observed, now);
        }
    }
}
