using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using FastTunnel.Core.Mux;
using FastTunnel.Core.Forwarder.Streams;
using FastTunnel.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.P2P;

/// <summary>本端到某个组网成员的数据实际走了哪条路。</summary>
public enum MeshLinkMode
{
    /// <summary>UDP 打洞或 TCP/TLS 直达对端，流量不经过服务器。</summary>
    Direct,
    /// <summary>流量经服务器的 WSS 连接转发。</summary>
    Relay,
}

/// <summary>
/// 链路口径只写在这里一次：跨进程用 <see cref="MeshLinkModes.Token"/>，给人看用
/// <see cref="MeshLinkModes.Text"/>，免得桌面端、命令行、服务各留一份会互相漂移的文案。
/// </summary>
public static class MeshLinkModes
{
    internal const string DirectToken = "direct";
    internal const string RelayToken = "relay";

    /// <summary>写进管道协议（桌面端与服务之间、主进程与提权子进程之间）的稳定写法。</summary>
    public static string Token(this MeshLinkMode mode) => mode == MeshLinkMode.Direct ? DirectToken : RelayToken;

    /// <summary>界面与终端共用的说法。链路类型还没上报时只能说「通道就绪」，不猜直连还是中继。</summary>
    public static string Text(this MeshLinkMode? mode) => mode switch
    {
        MeshLinkMode.Direct => "P2P 直连",
        MeshLinkMode.Relay => "服务端中继",
        _ => "通道就绪",
    };

    /// <summary>管道里的写法换算成链路类型；旧版进程没上报或写法不认识时返回 null，界面就什么都不标。</summary>
    public static MeshLinkMode? Parse(string? token) => token switch
    {
        DirectToken => MeshLinkMode.Direct,
        RelayToken => MeshLinkMode.Relay,
        _ => null,
    };
}

/// <summary>
/// 某个成员通道的真实状态。目录里有地址、网卡已就绪，都不代表本端能把包交到这个人手上：
/// 通道没建起来时包会被直接丢弃，界面要把这两件事分开说。
/// </summary>
/// <param name="PeerId">成员编号。</param>
/// <param name="Ip">成员在组网里的虚拟地址。</param>
/// <param name="Ready">本端是否已有可用通道。</param>
/// <param name="Dropped">已连通时为本次连接的本地队列溢出包数，未连通时为因没有通道而丢弃的包数。</param>
/// <param name="Mode">通道实际走的链路；没有通道时为 null。</param>
public sealed record MeshLink(string PeerId, string Ip, bool Ready, long Dropped, MeshLinkMode? Mode = null);

/// <summary>
/// L3 状态上报。<paramref name="error"/> 为 null 表示本端已就绪，此时 <paramref name="links"/>
/// 给出每个成员的通道实况；<paramref name="roster"/> 为 null 表示连目录都没拿到。
/// </summary>
public delegate void MeshStatusAction(PeerNetworkRoster? roster, string? error, MeshLink[] links);

/// <summary>
/// L3 组网泵。本机虚拟网卡上发往网段的 IP 包按目的地址投给对应成员，成员送来的包再交回网卡；
/// TCP / UDP 状态仍由两端内核负责，这里只搬运完整的 IPv4 包。
/// 通道没就绪时直接丢包，让内核重传，避免为不在线的设备积压数据。
/// 发给自己的包（含组网 DNS）由内核就地处理，不经这里。
/// </summary>
internal sealed class PeerNetwork(PeerNetworkRoster roster, ITunDevice device, ILogger logger)
{
    /// <summary>IPv4 包的理论上限；虚拟网卡一次最多读这么多。</summary>
    private const int MaxRead = 65535;

    private readonly ConcurrentDictionary<string, Channel> channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> dropped = new(StringComparer.OrdinalIgnoreCase);
    private readonly PeerNetworkCidr cidr = PeerNetworkCidr.Parse(roster.Cidr)!;
    private readonly IPAddress? self = ParseOwn(roster);

    internal string SelfId => roster.Self;

    /// <summary>本端在网段里的地址，由服务端组网目录发放。</summary>
    internal string VirtualIp { get; } = FindOwn(roster);

    internal string DeviceName => device.Name;

    /// <summary>该成员是否已有可用通道。上层据此决定是补连还是复用。</summary>
    internal bool HasChannel(string peerId) => channels.ContainsKey(peerId);

    internal bool HasDatagrams(string peerId) =>
        channels.TryGetValue(peerId, out var channel) && channel.Datagrams is { Ready: true };

    /// <summary>网段里除自己之外的成员编号，上层按它为每个人维护一条通道。</summary>
    internal string[] Peers => [.. roster.Peers
        .Select(x => x.Id)
        .Where(id => !string.Equals(id, roster.Self, StringComparison.OrdinalIgnoreCase))];

    /// <summary>每个成员的通道就绪状态、链路类型与丢弃计数，供上层如实展示；目录顺序即返回顺序。</summary>
    internal MeshLink[] Links() => [.. roster.Peers
        .Where(peer => !string.Equals(peer.Id, roster.Self, StringComparison.OrdinalIgnoreCase))
        .Select(peer => channels.TryGetValue(peer.Id, out var channel)
            ? new MeshLink(peer.Id, peer.Ip, true, channel.Datagrams?.Dropped ?? 0, channel.Mode)
            : new MeshLink(peer.Id, peer.Ip, false, dropped.GetValueOrDefault(peer.Id)))];

    /// <summary>为某个成员开 MUX 流时要写的目标：把本端地址写在 Host 里，对端据此认领通道。</summary>
    internal SwapRequest NewTarget() => new()
    {
        Id = PeerProtocol.PrivateId,
        Host = PeerProtocol.IpService + "/" + VirtualIp,
        Port = 1,
    };

    /// <summary>
    /// 校验对端 SYN 里声明的地址并换算成成员编号。地址必须出现在组网目录里，
    /// 否则任何成员都能谎报身份，把流量塞进别人的地址。
    /// </summary>
    internal bool TryAdmit(SwapRequest target, out string peerId)
    {
        peerId = "";
        var prefix = PeerProtocol.IpService + "/";
        if (!target.Host.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var announced = target.Host[prefix.Length..];
        if (!IPAddress.TryParse(announced, out var address) || !cidr.Contains(address)
            || address.Equals(self))
        {
            return false;
        }

        var entry = Array.Find(roster.Peers, peer => string.Equals(peer.Ip, announced, StringComparison.OrdinalIgnoreCase));
        return entry != null && !string.Equals(peerId = entry.Id, roster.Self, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>网卡 → 成员通道。运行到设备关闭或 token 取消。</summary>
    internal async Task RunAsync(CancellationToken token)
    {
        var buffer = GC.AllocateArray<byte>(MaxRead, pinned: true);
        while (true)
        {
            var length = await device.ReadAsync(buffer, token);
            if (length <= 0)
            {
                return;
            }

            // 对端与内核送来的包都按不可信输入处理：解析失败、越界、发给自己的都不转发
            if (!PeerIpPacket.TryParse(buffer.AsMemory(0, length), out var packet)
                || packet.TotalLength > UdpDatagramFramer.MaxDatagramSize
                || packet.Destination.Equals(self) || !cidr.Contains(packet.Destination))
            {
                continue;
            }

            var peerId = PeerIdOf(packet.Destination);
            if (peerId.Length == 0)
            {
                continue;
            }

            if (!channels.TryGetValue(peerId, out var channel))
            {
                dropped.AddOrUpdate(peerId, 1, static (_, count) => count + 1);
                if (warned.TryAdd(peerId, 0))
                {
                    logger.LogInformation("P2P 组网到 {Peer} 的通道未就绪，先丢弃发往 {Host} 的包（内核会自动重传）",
                        peerId, packet.Destination);
                }

                continue;
            }

            warned.TryRemove(peerId, out _);
            try
            {
                // 整包发送，但只搬运首部声明的长度：以太网填充的尾部字节属于链路层
                var payload = buffer.AsMemory(0, packet.TotalLength);
                if (channel.Datagrams?.TrySend(payload) != true)
                    await channel.Stream.WriteDatagramAsync(payload, token);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException && !token.IsCancellationRequested)
            {
                Close(peerId, channel, ex);
            }
        }
    }

    /// <summary>承载一个成员的双向通道：对端送来的包写回网卡，本端发出的包由 <see cref="RunAsync"/> 投递。</summary>
    /// <param name="peerId">已通过身份校验的成员编号。</param>
    /// <param name="stream">已准入的组网流，协商完成前也用它转发数据。</param>
    /// <param name="mode">这条流是从直连还是会话中继上开出来的，界面据此说明流量有没有绕服务器。</param>
    /// <param name="token">通道生命周期。</param>
    /// <param name="datagrams">同一条云端 UDP 直连上的可选数据报通道。</param>
    internal async Task ServeAsync(string peerId, MuxStream stream, MeshLinkMode mode, CancellationToken token,
        PeerMeshDatagrams? datagrams = null)
    {
        var ip = IpOf(peerId);
        if (ip.Length == 0)
        {
            logger.LogWarning("组网目录里没有成员 {Peer}，拒绝建立通道", peerId);
            await stream.DisposeAsync();
            return;
        }

        var channel = new Channel(ip, stream, mode);
        if (!channels.TryAdd(peerId, channel))
        {
            // 两端同时主动连接时会出现第二条通道，保留先到的一条，避免同一对成员互相抢路由
            logger.LogDebug("P2P 组网成员 {Peer} 已有通道，丢弃重复连接", peerId);
            await stream.DisposeAsync();
            return;
        }

        dropped.TryRemove(peerId, out _);
        logger.LogInformation("P2P 组网通道已就绪：{Peer}（{Ip}）经 {Device}，{Mode}",
            peerId, ip, device.Name, MeshLinkModes.Text(mode));
        Exception? failure = null;
        try
        {
            if (mode != MeshLinkMode.Direct || datagrams == null || !datagrams.Attach())
            {
                await ReceiveAsync(peerId, channel, token);
                return;
            }
            channel.Datagrams = datagrams;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            var reliable = ReceiveAsync(peerId, channel, lifetime.Token);
            var packets = ReceivePacketsAsync(datagrams, ip, lifetime.Token);
            try { await await Task.WhenAny(reliable, packets); }
            finally
            {
                datagrams.Detach();
                lifetime.Cancel();
                await Task.WhenAll(reliable, packets).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException
            && !token.IsCancellationRequested)
        {
            failure = ex;
        }
        finally
        {
            Close(peerId, channel, failure);
            await stream.DisposeAsync();
        }
    }

    private async Task ReceivePacketsAsync(PeerMeshDatagrams datagrams, string ip, CancellationToken token)
    {
        await foreach (var packet in datagrams.Incoming.ReadAllAsync(token))
        {
            token.ThrowIfCancellationRequested();
            if (BelongsTo(ip, packet))
                await device.WriteAsync(packet, token);
        }
    }

    private async Task ReceiveAsync(string peerId, Channel channel, CancellationToken token)
    {
        var stream = channel.Stream;
        var scratch = ArrayPool<byte>.Shared.Rent(UdpDatagramFramer.MaxDatagramSize);
        try
        {
            while (true)
            {
                var result = await stream.Input.ReadAsync(token);
                var buffer = result.Buffer;
                var consumed = buffer.Start;
                try
                {
                    while (UdpDatagramFramer.TryRead(buffer, scratch, out var packet, out var total))
                    {
                        // 对端可以声明任何地址，但包里的源地址必须是它自己，否则等于让它冒充别的成员
                        if (BelongsTo(channel.Ip, packet))
                        {
                            await device.WriteAsync(packet, token);
                        }

                        buffer = buffer.Slice(total);
                        consumed = buffer.Start;
                    }
                }
                finally
                {
                    stream.Input.AdvanceTo(consumed, buffer.End);
                }

                if (result.IsCompleted)
                {
                    return;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
            stream.Input.Complete();
        }
    }

    /// <summary>只放行本通道对应成员发出、且确实属于本网段或发给自己的包。</summary>
    private bool BelongsTo(string peerIp, ReadOnlyMemory<byte> packet)
        => PeerIpPacket.TryParse(packet, out var parsed)
            && string.Equals(parsed.Source.ToString(), peerIp, StringComparison.OrdinalIgnoreCase)
            && (parsed.Destination.Equals(self) || cidr.Contains(parsed.Destination));

    private void Close(string peerId, Channel channel, Exception? error)
    {
        if (!channels.TryRemove(new KeyValuePair<string, Channel>(peerId, channel)))
        {
            return;
        }

        warned.TryRemove(peerId, out _);
        if (error is null)
            logger.LogInformation("P2P 组网通道 {Peer} 已关闭", peerId);
        else
            logger.LogInformation("P2P 组网通道 {Peer} 已关闭：{Message}", peerId, error.Message);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var channel in channels.Values)
        {
            await channel.Stream.DisposeAsync();
        }

        channels.Clear();
        await device.DisposeAsync();
    }

    private string PeerIdOf(IPAddress address) => Array
        .Find(roster.Peers, peer => string.Equals(peer.Ip, address.ToString(), StringComparison.OrdinalIgnoreCase))?.Id ?? "";

    private string IpOf(string peerId) => Array
        .Find(roster.Peers, peer => string.Equals(peer.Id, peerId, StringComparison.OrdinalIgnoreCase))?.Ip ?? "";

    /// <summary>目录里必须有自己，否则虚拟网卡无从配置。</summary>
    private static string FindOwn(PeerNetworkRoster roster) => IpOf(roster, roster.Self);

    private static IPAddress? ParseOwn(PeerNetworkRoster roster)
        => IPAddress.TryParse(IpOf(roster, roster.Self), out var address) ? address : null;

    private static string IpOf(PeerNetworkRoster roster, string peerId) => Array
        .Find(roster.Peers, peer => string.Equals(peer.Id, peerId, StringComparison.OrdinalIgnoreCase))?.Ip ?? "";

    private sealed class Channel(string ip, MuxStream stream, MeshLinkMode mode)
    {
        /// <summary>该成员在组网目录里的地址，用于校验对端送来的包的源地址。</summary>
        internal string Ip { get; } = ip;

        internal MuxStream Stream { get; } = stream;
        internal volatile PeerMeshDatagrams? Datagrams;

        /// <summary>这条通道建立时用的链路，之后不换：流量实际就从它上面走。</summary>
        internal MeshLinkMode Mode { get; } = mode;
    }
}
