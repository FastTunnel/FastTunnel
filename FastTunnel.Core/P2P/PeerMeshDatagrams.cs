using System.Threading.Channels;

namespace FastTunnel.Core.P2P;

// One authenticated cloud link, one admitted MUX stream. No retransmission:
// inner TCP and real-time UDP applications decide which losses to recover.
internal sealed class PeerMeshDatagrams
{
    private readonly Channel<byte[]> outbound;
    private readonly Channel<byte[]> inbound;
    private long dropped;
    private readonly PeerIpReassembly fragments = new();
    private int attached;
    private volatile bool accepted;

    internal PeerMeshDatagrams()
    {
        outbound = Queue();
        inbound = Queue();
    }

    private Channel<byte[]> Queue() => Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest,
    }, packet =>
    {
        if (packet.Length != 0)
            Interlocked.Increment(ref dropped);
    });

    internal long Dropped => Interlocked.Read(ref dropped);
    internal bool Active => Volatile.Read(ref attached) == 1;
    internal bool Ready => Active && accepted;
    internal ChannelReader<byte[]> Incoming => inbound.Reader;

    internal bool Attach()
    {
        if (Interlocked.CompareExchange(ref attached, 1, 0) != 0)
            return false;
        Offer();
        return true;
    }

    internal void Detach() => Interlocked.Exchange(ref attached, 2);

    internal void Offer()
    {
        if (Active && !accepted)
            outbound.Writer.TryWrite([]);
    }

    internal bool TrySend(ReadOnlyMemory<byte> packet)
        => Ready && packet.Length is > 0 and <= 1500 && outbound.Writer.TryWrite(packet.ToArray());

    internal void Receive(PeerPacketType type, ulong id, ReadOnlySpan<byte> payload)
    {
        if (!Active)
            return;
        if (type == PeerPacketType.MeshAccept && id == 1 && payload.IsEmpty)
        {
            accepted = true;
            return;
        }
        byte[]? packet = type switch
        {
            PeerPacketType.MeshPacket when id != 0 && !payload.IsEmpty => payload.ToArray(),
            PeerPacketType.MeshHead or PeerPacketType.MeshTail =>
                fragments.Add(id, type == PeerPacketType.MeshTail, payload),
            _ => null,
        };
        if (packet != null)
            inbound.Writer.TryWrite(packet);
    }

    internal async Task PumpAsync(Func<PeerPacketType, ulong, ReadOnlyMemory<byte>, CancellationToken, Task> send,
        CancellationToken token)
    {
        ulong id = 0;
        await foreach (var packet in outbound.Reader.ReadAllAsync(token))
        {
            if (!Active)
                continue;
            if (packet.Length == 0)
                await send(PeerPacketType.MeshOffer, 1, packet, token);
            else if (packet.Length <= PeerUdpPacket.MaxPayload)
                await send(PeerPacketType.MeshPacket, ++id, packet, token);
            else
            {
                await send(PeerPacketType.MeshHead, ++id, packet.AsMemory(0, PeerUdpPacket.MaxPayload), token);
                await send(PeerPacketType.MeshTail, id, packet.AsMemory(PeerUdpPacket.MaxPayload), token);
            }
        }
    }
}
