// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using FastTunnel.Contracts;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Gateway.Domain;

/// <summary>
/// 运行端点聚合：把某个已授权地址资源绑定到一台设备上的本地服务。
/// 地址归工作空间所有，端点归设备会话所有，因此停止代理只结束转发、保留地址。
/// </summary>
public class Edge
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    /// <summary>归属设备。地址资源与设备必须同租户，由含租户的复合外键约束保证。</summary>
    public required string DeviceId { get; set; }

    public EdgeProtocol Protocol { get; set; }

    /// <summary>绑定的域名资源；HTTP/HTTPS/TLS 端点必填。</summary>
    public string? DomainReservationId { get; set; }

    /// <summary>绑定的固定 TCP 地址；TCP/UDP 端点必填。</summary>
    public string? TcpAddressId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>回源地址，节点侧仅允许指向该设备的本地端口。</summary>
    public string? LocalAddr { get; set; }

    public bool RequireBasicAuth { get; set; }

    public string? BasicAuthUser { get; set; }

    /// <summary>Basic auth 口令的 Identity 格式散列；明文既不入库也不回传节点。</summary>
    public string? BasicAuthHash { get; set; }

    /// <summary>期望状态由用户或运营写入，观测状态由节点回执推进，两者分列展示。</summary>
    public EdgeDesiredState DesiredState { get; set; } = EdgeDesiredState.Running;

    public EdgeState State { get; set; } = EdgeState.Pending;

    public EdgeDisableReason DisabledBy { get; set; } = EdgeDisableReason.None;

    /// <summary>离线原因使用可读文案，页面据此给出各自的恢复路径。</summary>
    public string? StateReason { get; set; }

    public DateTime? StateObservedAt { get; set; }

    /// <summary>当前承载节点，来自生效中的租约。</summary>
    public string? NodeId { get; set; }

    /// <summary>当前监听租约，代次校验以 <see cref="Lease.Epoch"/> 为准。</summary>
    public string? LeaseId { get; set; }

    public long LeaseEpoch { get; set; }

    public string Description { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }

    public long Version { get; set; }

    public bool IsServing => State == EdgeState.Active && DesiredState == EdgeDesiredState.Running;

    /// <summary>
    /// 节点回执。只接受与当前租约代次一致的 <c>active</c> 上报，
    /// 旧节点或旧客户端的延迟事件不能把路由抢回来。
    /// </summary>
    public bool ReportActive(string nodeId, long epoch, DateTime now)
    {
        if (DesiredState != EdgeDesiredState.Running)
        {
            return false;
        }
        if (epoch != LeaseEpoch || nodeId != NodeId)
        {
            return false;
        }

        State = EdgeState.Active;
        StateReason = null;
        StateObservedAt = now;
        Touch(now);
        return true;
    }

    /// <summary>客户端会话结束或节点掉线：进入离线，地址与租约保留可复用。</summary>
    public void ReportOffline(string reason, DateTime now)
    {
        if (State == EdgeState.Disabled || DesiredState == EdgeDesiredState.Stopped)
        {
            return;
        }
        State = EdgeState.Offline;
        StateReason = reason;
        StateObservedAt = now;
        Touch(now);
    }

    /// <summary>租约到期且未续约：等待重新绑定，期间不对外提供路由。</summary>
    public void ReportExpired(string reason, DateTime now)
    {
        State = EdgeState.Expired;
        StateReason = reason;
        StateObservedAt = now;
        LeaseId = null;
        LeaseEpoch = 0;
        NodeId = null;
        Touch(now);
    }

    /// <summary>
    /// 路由与监听的生效确认：客户端只有在收到 active 之后才展示可访问地址。
    /// </summary>
    public void AttachLease(string leaseId, string nodeId, long epoch, DateTime now)
    {
        LeaseId = leaseId;
        NodeId = nodeId;
        LeaseEpoch = epoch;
        if (DesiredState == EdgeDesiredState.Running)
        {
            State = EdgeState.Pending;
            StateReason = null;
        }
        Touch(now);
    }

    /// <summary>用户停用与运营下架走同一状态，但原因与恢复权限不同。</summary>
    public void Disable(EdgeDisableReason by, string reason, DateTime now)
    {
        DesiredState = EdgeDesiredState.Stopped;
        State = EdgeState.Disabled;
        DisabledBy = by;
        StateReason = reason;
        StateObservedAt = now;
        Touch(now);
    }

    /// <summary>运营下架的恢复需要重新校验租户状态、域名归属与当前租约。</summary>
    public void Resume(DateTime now)
    {
        if (DisabledBy == EdgeDisableReason.Platform)
        {
            throw ControlException.Forbidden("平台下架的入口需由运营恢复后重试");
        }
        DesiredState = EdgeDesiredState.Running;
        State = EdgeState.Pending;
        DisabledBy = EdgeDisableReason.None;
        StateReason = null;
        Touch(now);
    }

    public void MarkDeleted(DateTime now)
    {
        DeletedAt = now;
        State = EdgeState.Disabled;
        DisabledBy = EdgeDisableReason.User;
        Touch(now);
    }

    /// <summary>
    /// 端点状态变化对资源使用状态的映射：资源状态与使用状态分别记录，
    /// 页面才能区分「代理未连接」「配置等待生效」「入口被停用」「边缘故障」。
    /// </summary>
    public DomainUsageState ObservedUsageState() => (DesiredState, State) switch
    {
        (EdgeDesiredState.Stopped, _) => DomainUsageState.Unbound,
        (_, EdgeState.Active) => DomainUsageState.Online,
        (_, EdgeState.Pending) => DomainUsageState.Starting,
        _ => DomainUsageState.Offline,
    };

    private void Touch(DateTime now)
    {
        UpdatedAt = now;
    }
}

public enum EdgeState
{
    /// <summary>已创建，等待节点完成监听与路由配置。</summary>
    Pending = 0,
    Active = 1,
    Offline = 2,
    Expired = 3,
    Disabled = 4,
}

public enum EdgeDesiredState
{
    Running = 0,
    Stopped = 1,
}

public enum EdgeDisableReason
{
    None = 0,
    /// <summary>用户主动停用，租户可自行恢复。</summary>
    User = 1,
    /// <summary>运营下架，恢复需要运营重新校验归属。</summary>
    Platform = 2,
}

/// <summary>
/// 监听租约聚合：主机名、公网端口、虚拟地址的全局唯一占用。
/// 地址预留与运行端点各自独立建模，租约只承载运行期的路由与监听归属，
/// 因此端点停止后工作空间仍保留已预留的地址。
/// </summary>
public class Lease
{
    public required string Id { get; set; }

    public string? TenantId { get; set; }

    public string? EdgeId { get; set; }

    public string? DeviceId { get; set; }

    public string? NodeId { get; set; }

    public LeaseKind Kind { get; set; }

    /// <summary>被占用的值：主机名、端口号或虚拟地址。</summary>
    public required string Value { get; set; }

    public LeaseState State { get; set; } = LeaseState.Pending;

    /// <summary>
    /// 递增代次。续约与重新绑定都必须匹配代次，节点重启后先确认租约归属才恢复接单，
    /// 失效的旧会话不能重新占用地址。
    /// </summary>
    public long Epoch { get; set; } = 1;

    public DateTime AcquiredAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? ConfirmedAt { get; set; }

    public DateTime? ReleasedAt { get; set; }

    /// <summary>释放后的隔离期终点，端口按隔离期与节点确认策略回到平台池。</summary>
    public DateTime? IsolationUntil { get; set; }

    /// <summary>
    /// 持有中的状态集合。查询里用 <c>HeldStates.Contains(l.State)</c>（EF 会翻成 IN 子句），
    /// 不要在别处重写这两个状态，否则运行期判定和数据库筛选会分叉。
    /// </summary>
    public static readonly LeaseState[] HeldStates = [LeaseState.Pending, LeaseState.Active];

    public bool IsHeld => ((System.Collections.Generic.IEnumerable<LeaseState>)HeldStates).Contains(State);

    /// <summary>节点接管：代次递增，旧节点的后续回执自动失效。</summary>
    public void TakeOver(string nodeId, TimeSpan ttl, DateTime now)
    {
        NodeId = nodeId;
        Epoch = checked(Epoch + 1);
        State = LeaseState.Pending;
        AcquiredAt = now;
        ExpiresAt = now + ttl;
        ConfirmedAt = null;
        ReleasedAt = null;
    }

    /// <summary>续约。代次不匹配即拒绝，返回 false 让调用方把路由让给新持有者。</summary>
    public bool TryRenew(string nodeId, long epoch, TimeSpan ttl, DateTime now)
    {
        if (!IsHeld || NodeId != nodeId || epoch != Epoch)
        {
            return false;
        }
        ExpiresAt = now + ttl;
        return true;
    }

    /// <summary>活性检查通过后的生效确认，控制面据此把端点标记为可访问。</summary>
    public bool TryConfirm(string nodeId, long epoch, DateTime now)
    {
        if (!IsHeld || NodeId != nodeId || epoch != Epoch)
        {
            return false;
        }
        State = LeaseState.Active;
        ConfirmedAt = now;
        return true;
    }

    public void Release(DateTime now, TimeSpan isolation)
    {
        if (State == LeaseState.Released)
        {
            return;
        }
        State = LeaseState.Released;
        ReleasedAt = now;
        IsolationUntil = isolation > TimeSpan.Zero ? now + isolation : null;
    }

    public bool Expired(DateTime now) => IsHeld && ExpiresAt <= now;

    public void MarkExpired(DateTime now)
    {
        if (IsHeld)
        {
            State = LeaseState.Expired;
            ReleasedAt = now;
        }
    }
}

public enum LeaseState
{
    /// <summary>已分配但节点尚未回报监听成功。</summary>
    Pending = 0,
    Active = 1,
    Released = 2,
    Expired = 3,
}

/// <summary>ACME 或上传得到的证书。私钥不落明文列，只存密钥库引用。</summary>
public class TlsCertificate
{
    public required string Id { get; set; }

    public string? TenantId { get; set; }

    public required string Hostname { get; set; }

    public required string ChainPem { get; set; }

    public string? PrivateKeyRef { get; set; }

    public string Issuer { get; set; } = string.Empty;

    /// <summary>pending / issued / failed / deployed，页面显示处理进度。</summary>
    public CertificateState State { get; set; } = CertificateState.Pending;

    public string? LastError { get; set; }

    public DateTime NotBefore { get; set; }

    public DateTime NotAfter { get; set; }

    public DateTime? RenewedAt { get; set; }

    /// <summary>续期作业的下次重试时间，失败时区分可自动重试与需用户处理。</summary>
    public DateTime? NextRetryAt { get; set; }

    /// <summary>是否已分发到边缘；只有分发完成才允许公开 HTTPS。</summary>
    public DateTime? DeployedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public bool ExpiresWithin(TimeSpan window, DateTime now) => NotAfter - now <= window;
}

public enum CertificateState
{
    Pending = 0,
    Issued = 1,
    Deployed = 2,
    Failed = 3,
    Expired = 4,
}
