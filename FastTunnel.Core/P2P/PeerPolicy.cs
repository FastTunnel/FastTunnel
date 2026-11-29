namespace FastTunnel.Core.P2P;

/// <summary>
/// 一台设备的 P2P 策略：台账里跟它有关的全部授权，由服务端在
/// <see cref="PeerProtocol.PolicyPath"/> 下发。客户端据此自己决定该发布哪些服务、
/// 该开哪些出口，用户不必在客户端写任何 P2P 配置——改授权只要云端改一次。
/// </summary>
public sealed class PeerPolicy
{
    /// <summary>本设备的主体编号（台账里已归一化）。</summary>
    public string Self { get; set; } = "";

    /// <summary>本设备作为提供端，已开放给哪些访客与端口。</summary>
    public PeerPolicyEntry[] Serve { get; set; } = [];

    /// <summary>本设备作为访客，可以访问哪些提供端与端口。</summary>
    public PeerPolicyEntry[] Reach { get; set; } = [];
}

/// <summary>策略里的一条对端授权。</summary>
public sealed class PeerPolicyEntry
{
    public string Peer { get; set; } = "";

    /// <summary>允许的端口写法，同客户端 <c>Share</c> 的 Ports。</summary>
    public string Ports { get; set; } = "*";
}
