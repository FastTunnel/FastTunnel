using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using FastTunnel.Core.Security;

namespace FastTunnel.Core.P2P;

internal sealed class CloudMeshDirectory
{
    internal const int RefreshSeconds = 10;
    private static readonly PeerNetworkCidr Subnet = PeerNetworkCidr.Parse("100.64.0.0/10")!;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(35);
    private readonly ConcurrentDictionary<string, Member> members = new(StringComparer.Ordinal);
    private long lastCleanup = Environment.TickCount64;

    internal PeerNetworkRoster? Refresh(CloudTunnelGrant grant)
    {
        if (grant is not { MeshAccountId.Length: > 0, MeshDeviceId: { } id, MeshFingerprint.Length: 64 }
            || AddressOf(id) is not { } address)
            return null;

        var now = Environment.TickCount64;
        var previous = Volatile.Read(ref lastCleanup);
        if (now - previous > Lease.TotalMilliseconds && Interlocked.CompareExchange(ref lastCleanup, now, previous) == previous)
        {
            foreach (var item in members)
                if (item.Value.Expires <= now)
                    members.TryRemove(item);
        }

        var entry = new PeerNetworkEntry
        {
            Id = id, Name = id, Ip = address.ToString(),
            CertificateFingerprint = grant.MeshFingerprint,
        };
        members[id] = new Member(grant.MeshAccountId, entry, now + (long)Lease.TotalMilliseconds);
        return new PeerNetworkRoster
        {
            Cidr = Subnet.Text, Self = id,
            Peers = [.. members.Values.Where(m => m.AccountId == grant.MeshAccountId && m.Expires > now)
                .Select(m => m.Entry).OrderBy(e => e.Id, StringComparer.Ordinal)],
        };
    }

    internal static IPAddress? AddressOf(string id) =>
        id.Length == 11 && id.StartsWith("mesh-", StringComparison.Ordinal)
        && uint.TryParse(id.AsSpan(5), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var offset)
        && offset > 0 && offset <= Subnet.Capacity
            ? PeerNetworkCidr.ToAddress(Subnet.FirstAddress + offset - 1)
            : null;

    internal bool Contains(PeerIdentity identity) =>
        identity.MeshAccountId != null && members.TryGetValue(identity.Id, out var member)
        && member.Expires > Environment.TickCount64 && member.AccountId == identity.MeshAccountId;

    /// <summary>
    /// 当前在线的云 mesh 设备（登录并持续心跳、租约未过期者）。以设备号 + 归属账号返回，
    /// 供在线聚合把「只登录、没跑隧道」的客户端也计入在线数。过期项在下次 <see cref="Refresh"/> 时回收。
    /// </summary>
    internal IEnumerable<(string DeviceId, string AccountId, string Ip)> OnlineMembers()
    {
        var now = Environment.TickCount64;
        foreach (var item in members)
            if (item.Value.Expires > now)
                yield return (item.Key, item.Value.AccountId, item.Value.Entry.Ip);
    }

    private sealed record Member(string AccountId, PeerNetworkEntry Entry, long Expires);
}
