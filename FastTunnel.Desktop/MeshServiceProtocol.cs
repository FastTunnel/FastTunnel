using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FastTunnel.Core.P2P;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace FastTunnel.Desktop;

internal static class MeshServiceProtocol
{
    internal const string ServiceName = "FastTunnelMesh";
    internal const string PipeName = "FastTunnel.Mesh.v1";
    internal const string RegistryPath = @"Software\FastTunnel\MeshService";
    internal const string OwnerValue = "OwnerSid";
    internal const string StateValue = "UnattendedState";
    internal const int MaxFrame = 32 * 1024;

    [SupportedOSPlatform("windows")]
    internal static RegistryKey? OpenRegistry(bool writable = false)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return root.OpenSubKey(RegistryPath, writable);
    }

    internal static async Task<T?> ReadAsync<T>(Stream pipe, JsonTypeInfo<T> type, CancellationToken token)
    {
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxFrame)
            throw new InvalidDataException("Invalid mesh message length.");
        var payload = new byte[length];
        await pipe.ReadExactlyAsync(payload, token);
        try { return JsonSerializer.Deserialize(payload, type); }
        finally { Array.Clear(payload); }
    }

    internal static async Task WriteAsync<T>(Stream pipe, T value, JsonTypeInfo<T> type, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, type);
        try
        {
            if (payload.Length > MaxFrame)
                throw new InvalidDataException("Mesh message is too large.");
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            await pipe.WriteAsync(header, token);
            await pipe.WriteAsync(payload, token);
        }
        finally { Array.Clear(payload); }
    }

    internal sealed record Settings(string Host, int Port, string Token, string? Certificate, string? NodeFingerprint,
        bool Unattended);
    internal sealed record Request(string Operation, Settings? Settings = null);

    /// <summary>
    /// 组网目录里的一个成员，桌面端据此维护在线列表。<c>Hostname</c> 是虚拟网卡上可用的主机名。
    /// <c>Ready</c> 表示通道是否可用，<c>Dropped</c> 在连通时统计本次本地队列溢出，未连通时统计因无通道而丢弃的包数，
    /// <c>Mode</c> 是流量走 <c>direct</c>（直连）还是 <c>relay</c>（经服务器）；两者为 null 表示对端进程还没上报
    /// （本机自身也从不标注），界面宁可什么都不标，也不能把它说成未连通或服务端中继。
    /// </summary>
    internal sealed record MeshPeer(string Id, string Hostname, string Ip, bool Local, bool? Ready = null,
        long? Dropped = null, string? Mode = null);

    /// <summary><c>Peers</c> 为当前成员表：<c>null</c> 表示本条消息不改动列表，空数组表示清空。</summary>
    internal sealed record Reply(bool Ok, string Status, bool Unattended = false, MeshPeer[]? Peers = null);

    /// <summary>
    /// 目录给出成员和虚拟地址，通道实况给出这台机器此刻能不能把包交到对方手上、走的是哪条链路，
    /// 三者合成界面要显示的一行。
    /// </summary>
    internal static MeshPeer[] MeshPeersOf(PeerNetworkRoster roster, MeshLink[] links)
    {
        var state = new Dictionary<string, MeshLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in links)
            state[link.PeerId] = link;
        return [.. roster.Peers.Select(peer =>
        {
            var link = state.GetValueOrDefault(peer.Id);
            return new MeshPeer(peer.Id, $"{peer.Name}.ft", peer.Ip,
                string.Equals(peer.Id, roster.Self, StringComparison.OrdinalIgnoreCase), link?.Ready, link?.Dropped,
                link?.Mode is { } mode ? mode.Token() : null);
        })];
    }
}

[JsonSerializable(typeof(MeshServiceProtocol.Request))]
[JsonSerializable(typeof(MeshServiceProtocol.Reply))]
[JsonSerializable(typeof(MeshServiceProtocol.MeshPeer[]))]
internal sealed partial class MeshProtocolJsonContext : JsonSerializerContext;
