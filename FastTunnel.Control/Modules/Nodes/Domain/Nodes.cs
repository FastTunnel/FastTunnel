// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Nodes.Domain;

/// <summary>
/// 数据面节点（公网入口或私网中继）。节点永不直连数据库，只通过控制面 API 交换策略、租约与用量。
///
/// 身份模型按规范第 4 节：运营先签发一次性引导凭据，节点兑换后拿到独立运行密钥并按轮换流程更新。
/// 公网注册用户无法注册数据面节点。短指纹只用于审计关联，鉴权使用完整摘要。
/// </summary>
public class DataNode
{
    public required string Id { get; set; }

    public required string Name { get; set; }

    public string? Region { get; set; }

    /// <summary>客户端回程使用的公开地址。</summary>
    public required string PublicAddr { get; set; }

    /// <summary>单端口分流的监听端口（FastTunnel 的 BinPort）。</summary>
    public int BinPort { get; set; }

    /// <summary>对外 HTTPS 主机名后缀，节点据此校验 Host 归属。</summary>
    public string? EdgeDomain { get; set; }

    /// <summary>固定 TCP 地址的端口池，真实监听冲突域由 <see cref="ListenDomain"/> 界定。</summary>
    public int PortPoolStart { get; set; }

    public int PortPoolEnd { get; set; }

    private string listenDomain = string.Empty;

    /// <summary>
    /// 该节点的实际监听冲突域，同一值下的端口不可重复占用。
    /// DNS 名称不区分大小写，但 PostgreSQL 的字符串比较区分，因此写入即归一：
    /// 节点上报 <c>TCP.Example.NET</c> 时，端口池与租约占用查询会静默失配，
    /// 表现为「有节点却排不出地址」，SQLite 下又复现不出来。
    /// </summary>
    public required string ListenDomain
    {
        get => listenDomain;
        set => listenDomain = value.Trim().TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>public_edge / private_relay / both，决定它能承接哪类租户切片。</summary>
    public NodeRole Role { get; set; } = NodeRole.PublicEdge;

    public List<string> Capabilities { get; set; } = [];

    /// <summary>兑换引导凭据后颁发的运行密钥摘要；明文只在注册响应里出现一次。</summary>
    public string? SecretDigest { get; set; }

    /// <summary>轮换期间并存的新旧密钥摘要，旧密钥在新密钥确认后失效。</summary>
    public string? PendingSecretDigest { get; set; }

    public DateTime? SecretRotatedAt { get; set; }

    /// <summary>一次性引导凭据的关联 ID，仅用于审计追溯。</summary>
    public string? BootstrapKeyId { get; set; }

    /// <summary>审计用的短指纹（与 BanRegistry 同一口径），不作为鉴权材料。</summary>
    public string? SecretFingerprint { get; set; }

    public NodeLifecycle Status { get; set; } = NodeLifecycle.Active;

    /// <summary>摘流原因，滚动升级前停止新分配时使用。</summary>
    public string? StatusReason { get; set; }

    public string ClientVersion { get; set; } = string.Empty;

    public DateTime EnrolledAt { get; set; }

    public DateTime? LastHeartbeatAt { get; set; }

    /// <summary>节点回报的快照版本，用来发现落后节点。</summary>
    public long SnapshotVersion { get; set; }

    /// <summary>节点已应用的策略修订，用于展示撤销传播进度。</summary>
    public long AppliedPolicyVersion { get; set; }

    public int OnlineDevices { get; set; }

    public int ActiveEdges { get; set; }

    public int ActiveConnections { get; set; }

    public long BytesIn { get; set; }

    public long BytesOut { get; set; }

    public string? LastError { get; set; }

    /// <summary>该节点承载的租户数量，用于调度与配额告警。</summary>
    public int TenantCount { get; set; }

    public long Version { get; set; }

    public bool AcceptsWork => Status == NodeLifecycle.Active;

    /// <summary>节点用引导凭据换取运行密钥。已兑换过的凭据不能再次兑换。</summary>
    public void IssueSecret(string secretDigest, string fingerprint, DateTime now)
    {
        if (SecretDigest is not null)
        {
            throw ControlException.Conflict("node_already_enrolled", "该节点已完成注册，请使用运行密钥并走轮换流程");
        }
        SecretDigest = secretDigest;
        SecretFingerprint = fingerprint;
        EnrolledAt = now;
    }

    /// <summary>
    /// 轮换：先提交新密钥摘要，节点确认使用后旧密钥失效。
    /// 这样在网络抖动下总有一个可用凭据，避免出现节点集体掉线窗口。
    /// </summary>
    public void StageSecretRotation(string newDigest, DateTime now)
    {
        if (SecretDigest is null)
        {
            throw ControlException.Conflict("node_not_enrolled", "节点尚未完成注册");
        }
        PendingSecretDigest = newDigest;
        SecretRotatedAt = now;
    }

    public void CompleteSecretRotation(string usedDigest, DateTime now)
    {
        if (PendingSecretDigest is null)
        {
            return;
        }
        if (usedDigest == PendingSecretDigest)
        {
            SecretDigest = usedDigest;
            PendingSecretDigest = null;
            SecretRotatedAt = now;
        }
    }

    public bool CanAuthenticate(string digest) =>
        digest == SecretDigest || (PendingSecretDigest is not null && digest == PendingSecretDigest);

    /// <summary>滚动升级：先摘流停止新分配，让现有连接自然结束或迁移。</summary>
    public void Drain(string reason, DateTime now)
    {
        Status = NodeLifecycle.Draining;
        StatusReason = reason;
    }

    public void ResumeServing(DateTime now)
    {
        Status = NodeLifecycle.Active;
        StatusReason = null;
    }

    public void Retire(string reason, DateTime now)
    {
        Status = NodeLifecycle.Retired;
        StatusReason = reason;
    }

    /// <summary>心跳带来的运行指标快照。控制面不可达时节点不接单，因此心跳也是接单前提。</summary>
    public void RecordHeartbeat(NodeMetrics metrics, long snapshotVersion, DateTime now)
    {
        LastHeartbeatAt = now;
        SnapshotVersion = snapshotVersion;
        AppliedPolicyVersion = Math.Max(AppliedPolicyVersion, metrics.PolicyVersion);
        OnlineDevices = metrics.OnlineDevices;
        ActiveEdges = metrics.ActiveEdges;
        ActiveConnections = metrics.ActiveConnections;
        BytesIn = metrics.BytesIn;
        BytesOut = metrics.BytesOut;
        TenantCount = metrics.TenantCount;
        ClientVersion = metrics.ClientVersion;
        LastError = metrics.LastError;
    }

    /// <summary>端口池内的下一个可用端口由应用层结合租约表判定，这里只做范围校验。</summary>
    public bool OwnsPort(int port) => port is >= 1 and <= 65535 && port >= PortPoolStart && port <= PortPoolEnd;
}

public enum NodeLifecycle
{
    Active = 0,
    Draining = 1,
    Retired = 2,
}

public enum NodeRole
{
    PublicEdge = 0,
    PrivateRelay = 1,
    Both = 2,
}

/// <summary>节点回报的容量指标，进入运营总览与调度打分。</summary>
public readonly record struct NodeMetrics(
    int OnlineDevices,
    int ActiveEdges,
    int ActiveConnections,
    long BytesIn,
    long BytesOut,
    int TenantCount,
    long PolicyVersion,
    string ClientVersion,
    string? LastError);

/// <summary>
/// 全局序列。策略修订与快照版本必须是单调整数，节点与客户端按「只接受更大版本」应用，
/// 因此把它放在单行记录里由事务递增，而不是各模块各自维护。
/// </summary>
public class GlobalSequence
{
    public required string Id { get; set; }

    public long PolicyRevision { get; set; } = 1;

    public long SnapshotRevision { get; set; } = 1;

    public DateTime UpdatedAt { get; set; }

    public long Version { get; set; }

    public long BumpPolicy(DateTime now) => PolicyRevision = checked(PolicyRevision + 1);

    public long BumpSnapshot(DateTime now) => SnapshotRevision = checked(SnapshotRevision + 1);
}
