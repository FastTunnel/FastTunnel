#pragma warning disable CS1591

using System;

namespace FastTunnel.Contracts;

public enum NodeStatus
{
    /// <summary>正常接单。</summary>
    Ready = 0,

    /// <summary>只维持既有会话，不再分配新入口（滚动升级用）。</summary>
    Draining = 1,

    /// <summary>控制面拒绝该节点，节点应立即停止对外服务。</summary>
    Rejected = 2,
}

public enum LeaseKind
{
    TcpPort = 0,
    UdpPort = 1,
    Hostname = 2,
    VirtualIp = 3,
}

/// <summary>节点首次注册。不带 NodeId 时控制面新建节点并回一份节点密钥。</summary>
public sealed class NodeHelloRequest
{
    public string? NodeId { get; init; }

    /// <summary>已有的节点密钥（<c>ftn_*</c>）的 SHA-256 十六进制摘要；首次注册留空。</summary>
    public string? NodeKeyDigest { get; init; }

    public required string Name { get; init; }

    public string? Region { get; init; }

    public required string PublicAddr { get; init; }

    public int BinPort { get; init; }

    /// <summary>节点可向控制面申请的公网端口区间，控制面在此范围内发放租约。</summary>
    public int PortPoolStart { get; init; }

    public int PortPoolEnd { get; init; }

    public string ClientVersion { get; init; } = string.Empty;

    /// <summary>节点声明的能力位，控制面据此决定能把哪些租户调给它。</summary>
    public string[] Capabilities { get; init; } = [];
}

public sealed class NodeHelloResponse
{
    public required string NodeId { get; init; }

    /// <summary>仅首次注册返回一次，此后控制面只存摘要。节点要立刻落盘保护。</summary>
    public string? NodeKeySecret { get; init; }

    public int HeartbeatSeconds { get; init; } = 20;

    public int SnapshotPollSeconds { get; init; } = 15;

    public int LeaseRenewSeconds { get; init; } = 300;

    /// <summary>节点可服务的租户数上限，0 表示由控制面按默认容量处理。</summary>
    public int MaxTenants { get; init; }
}

public sealed class NodeHeartbeatRequest
{
    public required string NodeId { get; init; }

    /// <summary>节点当前生效的快照版本，控制面据此判断是否需要推送。</summary>
    public long SnapshotVersion { get; init; }

    public int OnlineDevices { get; init; }

    public int ActiveEdges { get; init; }

    public int ActiveConnections { get; init; }

    public long BytesIn { get; init; }

    public long BytesOut { get; init; }

    public string? LastError { get; init; }
}

public sealed class NodeHeartbeatResponse
{
    public NodeStatus Status { get; init; }

    /// <summary>控制面侧最新版本；与节点上报值不同则节点应立刻拉快照。</summary>
    public long LatestSnapshotVersion { get; init; }

    public string? Message { get; init; }
}

public sealed class SnapshotRequest
{
    /// <summary>节点已持有的版本，服务端据此决定是否回全量。</summary>
    public long SinceVersion { get; init; }

    /// <summary>只回这些租户的切片；空数组表示该节点被授权的全部租户。</summary>
    public string[] TenantIds { get; init; } = [];
}

/// <summary>
/// 策略快照。版本单调递增，节点用它做乐观并发：应用新快照前先确认版本比当前大，
/// 否则丢弃迟到的响应。
/// </summary>
public sealed class PolicySnapshot
{
    public long Version { get; init; }

    public DateTimeOffset GeneratedAt { get; init; }

    /// <summary>为 true 表示自 <see cref="SnapshotRequest.SinceVersion"/> 起无变化。</summary>
    public bool NotModified { get; init; }

    public TenantPolicy[] Tenants { get; init; } = [];

    /// <summary>被撤销的设备 ID，节点要立刻断开对应会话。</summary>
    public string[] RevokedDeviceIds { get; init; } = [];
}

public sealed class LeaseRequest
{
    public required string NodeId { get; init; }

    public LeaseKind Kind { get; init; }

    public required string TenantId { get; init; }

    public required string DeviceId { get; init; }

    /// <summary>希望的具体值（如 <c>api--acme.ft.example.com</c> 或 21001）；0/空表示由控制面挑。</summary>
    public string? Requested { get; init; }
}

public sealed class LeaseResponse
{
    public bool Granted { get; init; }

    /// <summary>实际分配到的值。</summary>
    public string? Value { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>拒绝原因，节点原样转给客户端日志。</summary>
    public string? Reason { get; init; }
}

public sealed class UsageItem
{
    public required string TenantId { get; init; }

    public string? DeviceId { get; init; }

    public EdgeProtocol Protocol { get; init; }

    /// <summary>按小时对齐的 UTC 起点。</summary>
    public DateTimeOffset BucketStart { get; init; }

    public long BytesIn { get; init; }

    public long BytesOut { get; init; }

    public long Requests { get; init; }

    public int PeakConnections { get; init; }
}

public sealed class UsageBatchRequest
{
    public required string NodeId { get; init; }

    public UsageItem[] Items { get; init; } = [];
}
