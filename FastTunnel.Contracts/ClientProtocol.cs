#pragma warning disable CS1591

using System;
using System.Security.Cryptography;
using System.Text;

namespace FastTunnel.Contracts;

/// <summary>
/// 钥匙格式与指纹口径。控制面、节点、客户端必须算出同一个值，所以放在共享契约里。
/// </summary>
public static class KeyFormats
{
    /// <summary>一次性入网码前缀，沿用 v3 的 <c>fte1.</c> 自包含 HMAC 格式。</summary>
    public const string EnrollPrefix = "fte1.";

    /// <summary>长效 agent key（ngrok authtoken 的对应物）。</summary>
    public const string AgentPrefix = "ftk_";

    /// <summary>节点接入钥匙。</summary>
    public const string NodePrefix = "ftn_";

    /// <summary>开放 API 令牌。</summary>
    public const string ApiPrefix = "fta_";

    /// <summary>设备长期凭据（入网码兑换后下发，或 enroll 响应里返回）。</summary>
    public const string DevicePrefix = "ftd_";

    public static string PrefixOf(AuthKeyKind kind) => kind switch
    {
        AuthKeyKind.Enroll => EnrollPrefix,
        AuthKeyKind.Agent => AgentPrefix,
        AuthKeyKind.Node => NodePrefix,
        AuthKeyKind.Api => ApiPrefix,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static AuthKeyKind? KindOf(string? secret) => secret switch
    {
        null or "" => null,
        var s when s.StartsWith(AgentPrefix, StringComparison.Ordinal) => AuthKeyKind.Agent,
        var s when s.StartsWith(NodePrefix, StringComparison.Ordinal) => AuthKeyKind.Node,
        var s when s.StartsWith(ApiPrefix, StringComparison.Ordinal) => AuthKeyKind.Api,
        var s when s.StartsWith(EnrollPrefix, StringComparison.Ordinal) || s.StartsWith(DevicePrefix, StringComparison.Ordinal)
            => AuthKeyKind.Enroll,
        _ => null,
    };

    /// <summary>
    /// 与 <c>FastTunnel.Core.Security.BanRegistry.Fingerprint</c> 同口径：SHA-256 前 8 字节的
    /// 小写十六进制。快照里只带这个值，节点据此比对客户端上报的凭据，无需持有明文。
    /// </summary>
    public static string Fingerprint(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return string.Empty;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return "sha256:" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>完整摘要（十六进制），用于节点密钥与设备凭据在服务端的存储形态。</summary>
    public static string Digest(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return string.Empty;
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();
    }

    /// <summary>生成带前缀的随机钥匙，返回明文（仅此一次可见）。</summary>
    public static string Create(AuthKeyKind kind, int payloadBytes = 24)
    {
        Span<byte> buffer = stackalloc byte[payloadBytes];
        RandomNumberGenerator.Fill(buffer);
        return PrefixOf(kind) + Convert.ToBase64String(buffer).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

/// <summary>客户端向控制面登录：用入网码或 agent key 换设备身份与接入节点。</summary>
public sealed class ClientLoginRequest
{
    public required string Key { get; init; }

    public required string Hostname { get; init; }

    public string? Os { get; init; }

    public string? Arch { get; init; }

    public string? ClientVersion { get; init; }

    /// <summary>会话结束后设备自动回收（tailscale ephemeral 的对应物）。</summary>
    public bool Ephemeral { get; init; }

    /// <summary>要求分配租户网段内的虚拟地址（L3 组网）。</summary>
    public bool RequestVirtualIp { get; init; }
}

public sealed class ClientLoginResponse
{
    public required string DeviceId { get; init; }

    public required string TenantId { get; init; }

    public required string TenantSlug { get; init; }

    /// <summary>设备凭据明文，仅在新建设备时返回一次；老设备重连不会再次下发。</summary>
    public string? DeviceSecret { get; init; }

    public string? VirtualIp { get; init; }

    public string? Cidr { get; init; }

    /// <summary>被指派的数据面节点地址；客户端随后用 wss 连它。</summary>
    public required string NodePublicAddr { get; init; }

    public int NodeBinPort { get; init; }

    /// <summary>节点侧用于校验该设备凭据的指纹。</summary>
    public string? TokenFingerprint { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>租户内成员名后缀，客户端把 <c>&lt;设备&gt;.ft</c> 交给本地解析。</summary>
    public string DnsSuffix { get; init; } = ".ft";
}

/// <summary>客户端周期性领取的组网名册（零配置接入的数据源）。</summary>
public sealed class ClientRosterRequest
{
    public required string DeviceId { get; init; }

    /// <summary>设备凭据；控制面按摘要校验，不回传明文。</summary>
    public required string DeviceSecret { get; init; }

    public long KnownPolicyVersion { get; init; }
}

public sealed class PeerAddressDto
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string VirtualIp { get; init; }

    /// <summary>对端当前所在节点，跨节点时由本端经中继汇聚。</summary>
    public string? NodeId { get; init; }
}

public sealed class ClientRosterResponse
{
    public long PolicyVersion { get; init; }

    /// <summary>无变化时为 true，客户端继续用缓存。</summary>
    public bool NotModified { get; init; }

    public string Cidr { get; init; } = string.Empty;

    public string OwnVirtualIp { get; init; } = string.Empty;

    public PeerAddressDto[] Members { get; init; } = [];

    /// <summary>本设备被授权发布的服务（provider 视角）。</summary>
    public PeerServiceDto[] Serve { get; init; } = [];

    /// <summary>本设备被允许访问的对端服务（visitor 视角）。</summary>
    public PeerReachDto[] Reach { get; init; } = [];
}

public sealed class PeerServiceDto
{
    public required string Service { get; init; }

    /// <summary>允许的端口段原文，形如 <c>22,80-90</c>。</summary>
    public required string Ports { get; init; }
}

public sealed class PeerReachDto
{
    public required string Provider { get; init; }

    public required string Service { get; init; }

    public required string Ports { get; init; }
}
