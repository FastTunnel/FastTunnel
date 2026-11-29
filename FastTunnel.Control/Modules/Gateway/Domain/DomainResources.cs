// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Gateway.Domain;

/// <summary>
/// 域名预留聚合。覆盖规格里的三条创建路径：开发域名、平台预留域名、自带域名。
/// 一个聚合只管「这个域名归谁、能不能用」，不管路由是否已下发；后者是端点与租约的职责。
/// </summary>
public class DomainReservation
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    /// <summary>规范化（小写、去尾点）后的完整域名。全局唯一，由数据库约束裁决并发申请。</summary>
    public required string Hostname { get; set; }

    public DomainKind Kind { get; set; }

    /// <summary>资源生命周期状态，与 <see cref="UsageState"/> 分别记录。</summary>
    public DomainResourceState State { get; set; } = DomainResourceState.PendingVerification;

    /// <summary>端点绑定情况，仅用于列表展示，由端点事件推进。</summary>
    public DomainUsageState UsageState { get; set; } = DomainUsageState.Unbound;

    /// <summary>
    /// 自带域名的 CNAME 目标（本次申请专属、不可复用）。开发域名与平台预留域名为空。
    /// 过期申请释放待验证占用后，重新申请会拿到新目标，凭新目标才能证明域名控制权。
    /// </summary>
    public string? CnameTarget { get; set; }

    /// <summary>CNAME 目标的申请时间，用于过期回收待验证占用。</summary>
    public DateTime? CnameRequestedAt { get; set; }

    public DateTime? CnameCheckedAt { get; set; }

    /// <summary>最近一次 DNS 检查的可诊断结果，页面直接展示。</summary>
    public string? LastDnsError { get; set; }

    public string? CertificateId { get; set; }

    public DateTime? VerifiedAt { get; set; }

    public DateTime? AvailableAt { get; set; }

    /// <summary>「需处理」状态的原因与恢复渠道，运营下架与用户主动停用共用这一列。</summary>
    public string? NeedsActionReason { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>释放后的隔离期终点：期间同名不可再分配，防止旧仿冒接管流量。</summary>
    public DateTime? IsolationUntil { get; set; }

    public DateTime? ReleasedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public long Version { get; set; }

    /// <summary>开发域名由系统分配，页面不支持改名与手动释放。</summary>
    public bool IsUserManaged => Kind != DomainKind.Development;

    /// <summary>只有「可用」且证书已分发到边缘的域名才允许公开 HTTPS。</summary>
    public bool IsServable => State == DomainResourceState.Available && CertificateId is not null;

    /// <summary>自带域名提交申请：生成一次性 CNAME 目标，进入待验证。</summary>
    public void RequestOwnershipCheck(string target, DateTime now)
    {
        if (Kind != DomainKind.BringYourOwn)
        {
            throw ControlException.Validation("只有自带域名需要 DNS 所有权验证");
        }
        if (State is not (DomainResourceState.PendingVerification or DomainResourceState.Released))
        {
            throw ControlException.Conflict("domain_state_conflict", "该域名申请已进入后续阶段，无需重复验证");
        }

        CnameTarget = target;
        CnameRequestedAt = now;
        CnameCheckedAt = null;
        LastDnsError = null;
        State = DomainResourceState.PendingVerification;
        Touch(now);
    }

    /// <summary>DNS 检查通过：进入待签发，交由后台 ACME 作业推进。</summary>
    public void MarkDnsVerified(DateTime now)
    {
        if (State != DomainResourceState.PendingVerification)
        {
            throw ControlException.Conflict("domain_state_conflict", $"当前状态 {State} 不接受 DNS 验证结果");
        }

        VerifiedAt = now;
        LastDnsError = null;
        State = DomainResourceState.PendingIssuance;
        Touch(now);
    }

    /// <summary>DNS 检查失败：保留待验证状态并记录解析现状，页面据此给修正建议。</summary>
    public void MarkDnsFailed(string reason, DateTime now)
    {
        LastDnsError = reason;
        CnameCheckedAt = now;
        if (State == DomainResourceState.PendingVerification)
        {
            Touch(now);
        }
    }

    /// <summary>证书就绪并分发到边缘后才对公网开放。</summary>
    public void MarkAvailable(string certificateId, DateTime now)
    {
        if (State is DomainResourceState.PendingIssuance or DomainResourceState.Available or DomainResourceState.NeedsAction)
        {
            CertificateId = certificateId;
            State = DomainResourceState.Available;
            NeedsActionReason = null;
            AvailableAt ??= now;
            Touch(now);
            return;
        }

        throw ControlException.Conflict("domain_state_conflict", $"当前状态 {State} 无法转为可用");
    }

    /// <summary>续期失败等可自愈问题：保留可用证书并告警，不把域名直接下线。</summary>
    public void MarkNeedsAction(string reason, DateTime now)
    {
        NeedsActionReason = reason;
        if (State == DomainResourceState.Available)
        {
            State = DomainResourceState.NeedsAction;
        }
        Touch(now);
    }

    /// <summary>到期或验证失效后停止通过该域名接入，但保留归属记录。</summary>
    public void StopServing(string reason, DateTime now)
    {
        NeedsActionReason = reason;
        CertificateId = null;
        State = DomainResourceState.NeedsAction;
        Touch(now);
    }

    /// <summary>
    /// 释放。先由应用层撤销路由并等节点确认或租约到期，再进入本状态；
    /// 隔离期内同名校验会拒绝再分配。
    /// </summary>
    public void BeginRelease(DateTime now, TimeSpan isolation)
    {
        if (State == DomainResourceState.Released)
        {
            return;
        }
        if (UsageState is DomainUsageState.Online or DomainUsageState.Starting)
        {
            throw ControlException.Conflict("domain_in_use", "域名上仍有在线端点，需先停用端点", Hostname);
        }

        State = DomainResourceState.Releasing;
        IsolationUntil = now + isolation;
        Touch(now);
    }

    public void CompleteRelease(DateTime now)
    {
        State = DomainResourceState.Released;
        ReleasedAt = now;
        UsageState = DomainUsageState.Unbound;
        Touch(now);
    }

    /// <summary>
    /// 重新领取一个已释放的域名。<c>hostname</c> 上的唯一索引是全表生效的，隔离期结束后
    /// 同名再申请只能复用旧行重置状态，不能再插一条。自带域名回到待验证，平台域名回到待签发，
    /// 都必须重新证明归属，旧证书与旧 CNAME 目标一律作废。
    ///
    /// 领取同时把行转给新工作空间：不转移归属的话，申请方拿到的是一条别人名下的记录，
    /// 列表看不见、端点绑不上，配额还算在原主头上。
    /// </summary>
    public void Reclaim(string tenantId, DateTime now)
    {
        if (State != DomainResourceState.Released)
        {
            throw ControlException.Conflict("domain_state_conflict", $"当前状态 {State} 不能被重新领取");
        }

        TenantId = tenantId;
        CertificateId = null;
        CnameTarget = null;
        CnameRequestedAt = null;
        CnameCheckedAt = null;
        LastDnsError = null;
        NeedsActionReason = null;
        VerifiedAt = null;
        AvailableAt = null;
        ReleasedAt = null;
        IsolationUntil = null;
        UsageState = DomainUsageState.Unbound;
        State = DomainResourceState.PendingVerification;
        Touch(now);
    }

    /// <summary>隔离期结束后同名可再次分配；未结束前占用仍然生效。</summary>
    public bool HoldsName(DateTime now) =>
        State != DomainResourceState.Released || (IsolationUntil is not null && IsolationUntil > now);

    public void SetUsageState(DomainUsageState state, DateTime now)
    {
        if (state == UsageState)
        {
            return;
        }
        UsageState = state;
        Touch(now);
    }

    public void SetDescription(string text, DateTime now)
    {
        Description = text;
        Touch(now);
    }

    /// <summary>
    /// 状态推进只负责盖时间戳：<c>Version</c> 是乐观并发列，由 <c>ControlDbContext</c> 在
    /// SaveChanges 时对已修改实体统一递增，实体自己再加一次会让「按版本提交」每次跳两格。
    /// </summary>
    private void Touch(DateTime now)
    {
        UpdatedAt = now;
    }
}

public enum DomainKind
{
    /// <summary>工作空间创建时幂等分配、长期复用、客户端重启后一致。</summary>
    Development = 0,

    /// <summary>用户在平台后缀下自选名称，平台证书，无需用户配置 DNS。</summary>
    PlatformReserved = 1,

    /// <summary>用户自带子域名，需要 CNAME 验证与独立签发。</summary>
    BringYourOwn = 2,
}

/// <summary>资源自身生命周期，与端点是否在线无关，因此独立于 <see cref="DomainUsageState"/>。</summary>
public enum DomainResourceState
{
    PendingVerification = 0,
    PendingIssuance = 1,
    Available = 2,
    NeedsAction = 3,
    Releasing = 4,
    Released = 5,
}

/// <summary>
/// 计入配额的状态集合。查询里用 <c>QuotaStates.Contains(d.State)</c>（EF 翻成 IN 子句）。
/// 释放中与已释放不再占用容量，但名称仍受 <c>IsolationUntil</c> 保护——
/// 配额管「能不能再来一个」，隔离期管「这个名字会不会被人接管」，两套判定不能合并。
/// </summary>
public static class DomainQuota
{
    public static readonly DomainResourceState[] CountedStates =
    [
        DomainResourceState.PendingVerification,
        DomainResourceState.PendingIssuance,
        DomainResourceState.Available,
        DomainResourceState.NeedsAction,
    ];
}

/// <summary>页面「可用地址」与「在线端点」的差异由此状态表达。</summary>
public enum DomainUsageState
{
    Unbound = 0,
    Starting = 1,
    Online = 2,
    Offline = 3,
}

/// <summary>
/// 固定 TCP 地址预留聚合。对外地址是 <c>1.tcp.ft.example.net:23147</c> 这样的主机名+端口，
/// 主机名与端口保持固定，其解析 IP 可随节点配置变化。
/// </summary>
public class TcpAddressReservation
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    /// <summary>区域是分配入口，首批单区域也显示区域与可用性。</summary>
    public required string Region { get; set; }

    public required string Hostname { get; set; }

    public int Port { get; set; }

    /// <summary>
    /// 真实监听冲突域。两个不同 DNS 名解析到同一监听地址时必须共用这一列做唯一性判定，
    /// 否则会重复占用同一端口。
    /// </summary>
    public required string ListenDomain { get; set; }

    public TcpAddressState State { get; set; } = TcpAddressState.Reserved;

    public DomainUsageState UsageState { get; set; } = DomainUsageState.Unbound;

    public string Description { get; set; } = string.Empty;

    public string? NeedsActionReason { get; set; }

    public DateTime? IsolationUntil { get; set; }

    public DateTime? ReleasedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public long Version { get; set; }

    /// <summary>对外连接串，列表与详情共用同一份拼接逻辑。</summary>
    public string Endpoint => Hostname + ":" + Port;

    public void MarkDeployFailed(string reason, DateTime now)
    {
        State = TcpAddressState.NeedsAction;
        NeedsActionReason = reason;
        UsageState = DomainUsageState.Offline;
        Touch(now);
    }

    public void BeginRelease(DateTime now, TimeSpan isolation)
    {
        if (State == TcpAddressState.Released)
        {
            return;
        }
        if (UsageState is DomainUsageState.Online or DomainUsageState.Starting)
        {
            throw ControlException.Conflict("address_in_use", "地址仍有活动绑定，需先停用端点", Endpoint);
        }

        State = TcpAddressState.Releasing;
        IsolationUntil = now + isolation;
        Touch(now);
    }

    /// <summary>端口只有在收到节点确认或租约到期后才回到平台池。</summary>
    public void CompleteRelease(DateTime now)
    {
        State = TcpAddressState.Released;
        ReleasedAt = now;
        UsageState = DomainUsageState.Unbound;
        Touch(now);
    }

    public bool HoldsPort(DateTime now) =>
        State != TcpAddressState.Released || (IsolationUntil is not null && IsolationUntil > now);

    public void SetUsageState(DomainUsageState state, DateTime now)
    {
        if (state == UsageState)
        {
            return;
        }
        UsageState = state;
        Touch(now);
    }

    private void Touch(DateTime now)
    {
        UpdatedAt = now;
    }
}

public enum TcpAddressState
{
    /// <summary>已预留 · 未绑定。预留本身不提供可访问的本地服务。</summary>
    Reserved = 0,
    NeedsAction = 1,
    Releasing = 2,
    Released = 3,
}

/// <summary>
/// 计入 TCP 配额的状态集合，口径与 <see cref="DomainQuota.CountedStates"/> 一致：
/// 进入释放流程就不再占容量，端口什么时候回到池子里由隔离期与节点确认决定。
/// </summary>
public static class TcpAddressQuota
{
    public static readonly TcpAddressState[] CountedStates = [TcpAddressState.Reserved, TcpAddressState.NeedsAction];
}
