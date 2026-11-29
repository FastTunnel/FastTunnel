#pragma warning disable CS1591

using System;

namespace FastTunnel.Contracts;

/// <summary>钥匙用途。决定它能换到什么，以及在哪一端校验。</summary>
public enum AuthKeyKind
{
    /// <summary>一次性入网码（<c>fte1.*</c>）：兑换成设备凭据后即失效。</summary>
    Enroll = 0,

    /// <summary>长效 agent key（<c>ftk_*</c>）：客户端配置里直接填，等价 ngrok 的 authtoken。</summary>
    Agent = 1,

    /// <summary>节点接入钥匙（<c>ftn_*</c>）：数据面节点向控制面注册时使用。</summary>
    Node = 2,

    /// <summary>开放 API 访问令牌（<c>fta_*</c>）：脚本/CI 调用租户 API。</summary>
    Api = 3,
}

public enum DeviceState
{
    Active = 0,
    Ephemeral = 1,
    Revoked = 2,
    Expired = 3,
}

public enum EdgeProtocol
{
    Http = 0,
    Https = 1,
    Tcp = 2,
    Udp = 3,
    Tls = 4,
}

public enum AclAction
{
    Accept = 0,
    Deny = 1,
}

/// <summary>节点看到的设备视图。刻意不含任何密钥明文，只有指纹。</summary>
/// <remarks>
/// 策略快照会落到每台节点内存里，节点是最容易被拿到的一层；把明文凭据放进来等于
/// 一次节点失陷泄露全部租户设备。数据面只需要「进来的 token 指纹是否等于某台在册设备」，
/// 所以这里给的是 <see cref="TokenFingerprint"/>（<c>sha256:</c> 前缀，与 BanRegistry 同一口径）。
/// </remarks>
public sealed class DeviceDto
{
    public required string Id { get; init; }

    public required string TenantId { get; init; }

    public required string Name { get; init; }

    public string? Hostname { get; init; }

    public string? Os { get; init; }

    /// <summary>租户网段内分配的虚拟地址，未开启 L3 时为空。</summary>
    public string? VirtualIp { get; init; }

    public string? TokenFingerprint { get; init; }

    public DeviceState State { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }

    /// <summary>当前归属节点；为空表示由控制面按就近策略决定。</summary>
    public string? NodeId { get; init; }
}

/// <summary>公网入口（ngrok 侧的 tunnel/edge）。</summary>
public sealed class EdgeDto
{
    public required string Id { get; init; }

    public required string TenantId { get; init; }

    public required string DeviceId { get; init; }

    public EdgeProtocol Protocol { get; init; }

    /// <summary>完整对外主机名，已含租户命名空间（<c>api--acme.ft.example.com</c>）。</summary>
    public string? Hostname { get; init; }

    /// <summary>TCP/UDP 在节点上占用的公网端口。</summary>
    public int RemotePort { get; init; }

    /// <summary>回源地址，节点侧仅允许指向该设备的本地端口。</summary>
    public string? LocalAddr { get; init; }

    public bool RequireBasicAuth { get; init; }

    public string? BasicAuthUser { get; init; }

    /// <summary>Basic auth 口令的散列，节点自己校验用；绝不回传明文。</summary>
    public string? BasicAuthHash { get; init; }

    public string? Description { get; init; }
}

/// <summary>ACL 规则（tailscale ACL 的最小子集：src/dst/ports + 动作 + 优先级）。</summary>
/// <remarks>
/// 选择器语法由节点的 AclMatcher 解析，支持的写法：<c>*</c>、<c>tenant:&lt;slug&gt;</c>、
/// <c>user:&lt;email&gt;</c>、<c>group:&lt;name&gt;</c>、<c>tag:&lt;name&gt;</c>、设备 ID、
/// <c>&lt;设备名&gt;:&lt;端口&gt;</c> 以及 CIDR。
/// </remarks>
public sealed class AclRuleDto
{
    public required string Id { get; init; }

    public AclAction Action { get; init; }

    /// <summary>数字越小越先判定；Deny 与 Accept 同层时 Deny 胜出。</summary>
    public int Priority { get; init; }

    public bool Enabled { get; init; } = true;

    public string[] Src { get; init; } = [];

    public string[] Dst { get; init; } = [];

    /// <summary>形如 <c>22</c>、<c>8000-8100</c>、<c>*:443</c>。</summary>
    public string[] Ports { get; init; } = [];

    public string? Description { get; init; }
}

/// <summary>每租户配额。节点在登记隧道与放行会话前判定，控制面负责发放。</summary>
public sealed class TenantQuotaDto
{
    public int MaxDevices { get; init; } = 100;

    public int MaxEdges { get; init; } = 20;

    /// <summary>可占用的公网 TCP/UDP 端口总数。</summary>
    public int MaxTcpUdpPorts { get; init; } = 5;

    /// <summary>带宽上限，Mbps；0 表示不限。</summary>
    public int MaxBandwidthMbps { get; init; }

    /// <summary>自然月流量上限，字节；0 表示不限。</summary>
    public long MaxMonthlyBytes { get; init; }

    /// <summary>允许同时在线的会话数。</summary>
    public int MaxConcurrentSessions { get; init; } = 512;
}

/// <summary>一个租户在某节点上的完整策略切片。</summary>
public sealed class TenantPolicy
{
    public required string TenantId { get; init; }

    public required string Slug { get; init; }

    /// <summary>该租户的虚拟网段（CIDR），节点据此校验 L3 报文的目的地址。</summary>
    public string? Cidr { get; init; }

    public TenantQuotaDto Quota { get; init; } = new();

    public DeviceDto[] Devices { get; init; } = [];

    public EdgeDto[] Edges { get; init; } = [];

    public AclRuleDto[] Acl { get; init; } = [];
}
