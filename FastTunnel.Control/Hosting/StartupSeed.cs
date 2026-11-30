// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Nodes.Domain;
using FastTunnel.Control.Modules.Ops.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 启动种子。只补运行必需的单行记录与默认配置，不创建业务资源：
/// 工作空间、域名、设备都由注册流程产生，避免种子数据与真实流程走两条路径。
/// </summary>
public static class StartupSeed
{
    public static async Task ApplyAsync(ControlDbContext db, ControlOptions options)
    {
        var now = DateTime.UtcNow;

        if (!await db.GlobalSequences.AnyAsync())
        {
            db.GlobalSequences.Add(new Modules.Nodes.Domain.GlobalSequence
            {
                Id = "policy",
                PolicyRevision = 1,
                SnapshotRevision = 1,
                UpdatedAt = now,
            });
        }

        // 平台开关落库而不是只读配置：规范第 8 节要求「先按租户灰度、发布或回滚配置版本」，
        // 需要能被运营在运行时改，配置里的值只是首次启动的初值。
        await EnsureSettingAsync(db, "registration_open", options.Features.RegistrationOpen, now);
        await EnsureSettingAsync(db, "https_enabled", options.Features.HttpsEnabled, now);
        await EnsureSettingAsync(db, "p2p_enabled", options.Features.P2pEnabled, now);
        await EnsureSettingAsync(db, "tcp_enabled", options.Features.TcpEnabled, now);
        await EnsureSettingAsync(db, "custom_domain_enabled", options.Features.CustomDomainEnabled, now);
        await EnsureSettingAsync(db, "default_quota", System.Text.Json.JsonSerializer.Serialize(new
        {
            maxDevices = options.Quotas.MaxDevices,
            maxEdges = options.Quotas.MaxEdges,
            maxDomains = options.Quotas.MaxDomains,
            maxTcpUdpPorts = options.Quotas.MaxTcpUdpPorts,
            maxMonthlyBytes = options.Quotas.MaxMonthlyBytes,
            maxRelayMonthlyBytes = options.Quotas.MaxRelayMonthlyBytes,
            maxConcurrentSessions = options.Quotas.MaxConcurrentSessions,
        }), now);

        await EnsureSingleNodeAsync(db, options, now);

        // 运营名册从配置邮箱同步。账号必须先注册并通过验证，这里只授予平台角色，
        // 不在代码里创建任何带口令的初始管理员。
        foreach (var email in options.Ops.AdminEmails)
        {
            var normalized = email.Trim().ToLowerInvariant();
            var account = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedEmail == normalized);
            if (account is null || !account.EmailConfirmed)
            {
                continue;
            }
            if (!await db.PlatformMembers.AnyAsync(m => m.AccountId == account.Id))
            {
                db.PlatformMembers.Add(new PlatformMember
                {
                    Id = Ids.New("ops"),
                    AccountId = account.Id,
                    Role = PlatformRole.PlatformAdmin,
                    CreatedAt = now,
                });
                db.AuditEvents.Add(new Modules.Telemetry.Domain.AuditEntry
                {
                    Id = Ids.New("aud"),
                    ActorType = Modules.Telemetry.Domain.ActorType.System,
                    Action = "platform.member.seed",
                    TargetType = "account",
                    TargetId = account.Id,
                    CreatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync();
    }

    private const string SingleNodeId = "node-single";

    /// <summary>
    /// 单节点部署：按配置维护一条固定的 Active 节点记录。节点注册接口尚未交付，
    /// 固定 TCP/UDP 地址的端口池与端点租约都从节点表推导，所以这里直接落种子行。
    /// 已存在时只同步配置字段，不动其它节点，也不覆盖引导凭据相关字段。
    /// </summary>
    private static async Task EnsureSingleNodeAsync(ControlDbContext db, ControlOptions options, DateTime now)
    {
        var config = options.SingleNode;
        if (!config.Enabled)
        {
            return;
        }

        var name = config.Name.Trim();
        var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == SingleNodeId || n.Name == name);
        if (node is null)
        {
            db.Nodes.Add(new DataNode
            {
                Id = SingleNodeId,
                Name = name,
                Region = config.Region?.Trim(),
                PublicAddr = config.PublicAddr!.Trim(),
                BinPort = config.BinPort,
                EdgeDomain = options.Gateway.EdgeDomain,
                ListenDomain = config.ListenDomain!,
                PortPoolStart = config.PortPoolStart,
                PortPoolEnd = config.PortPoolEnd,
                Role = NodeRole.PublicEdge,
                Capabilities = ["tcp", "udp"],
                Status = NodeLifecycle.Active,
                EnrolledAt = now,
                LastHeartbeatAt = now,
                SnapshotVersion = 1,
                AppliedPolicyVersion = 1,
                ClientVersion = "control-single-node",
            });
            return;
        }

        node.Region = config.Region?.Trim();
        node.PublicAddr = config.PublicAddr!.Trim();
        node.BinPort = config.BinPort;
        node.EdgeDomain = options.Gateway.EdgeDomain;
        node.ListenDomain = config.ListenDomain!;
        node.PortPoolStart = config.PortPoolStart;
        node.PortPoolEnd = config.PortPoolEnd;
        node.Role = NodeRole.PublicEdge;
        node.Status = NodeLifecycle.Active;
        node.StatusReason = null;
        node.Version++;
    }

    private static async Task EnsureSettingAsync(ControlDbContext db, string key, object value, DateTime now)
    {
        if (await db.PlatformSettings.AnyAsync(s => s.Key == key))
        {
            return;
        }
        db.PlatformSettings.Add(new PlatformSetting
        {
            Id = Ids.New("cfg"),
            Key = key,
            Value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            Revision = 1,
            ChangeReason = "首次启动写入配置初值",
            CreatedAt = now,
            UpdatedAt = now,
        });
    }
}
