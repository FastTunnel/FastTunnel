using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace FastTunnel.Core.P2P;

// A bounded, cumulative-ACK byte stream for the existing MUX protocol.
// Refill the send window as ACKs advance and retransmit the oldest unacknowledged packet after loss.
internal sealed class PeerUdpTransport(PeerUdpHub hub, IPEndPoint endpoint, PeerUdpPacket codec,
    ChannelReader<UdpReceiveResult> incoming, bool visitor)
{
    private const int LegacyWindow = 32;
    private const int ExtendedWindow = 192;
    internal const int PipePauseThreshold = 384 * 1024;
    private int sendLimit = LegacyWindow;
    private readonly Channel<ulong> acknowledgements = Channel.CreateBounded<ulong>(
        new BoundedChannelOptions(ExtendedWindow) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    internal PeerPipe Pipe { get; } = new(new PipeOptions(
        pauseWriterThreshold: PipePauseThreshold, resumeWriterThreshold: PipePauseThreshold / 2, useSynchronizationContext: false));

    internal async Task RunAsync(CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        var io = Pipe.RunAsync((writer, ct) => ReceiveAsync(writer, lifetime, ct), SendAsync, lifetime.Token);
        var ping = KeepAliveAsync(lifetime.Token);
        try { await await Task.WhenAny(io, ping); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && lifetime.IsCancellationRequested)
        {
            throw new IOException("UDP 直连 15 秒内未收到对端数据或保活响应。", error);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(io, ping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ReceiveAsync(PipeWriter writer, CancellationTokenSource lifetime, CancellationToken token)
    {
        var plaintext = new byte[PeerUdpPacket.MaxSize];
        var reordered = new Dictionary<ulong, byte[]>();
        ulong expected = 0;
        Task<FlushResult>? pendingFlush = null;
        await foreach (var packet in incoming.ReadAllAsync(token))
        {
            if (!packet.RemoteEndPoint.Equals(endpoint)
                || !codec.TryRead(packet.Buffer, plaintext, out var type, out var number))
                continue;
            lifetime.CancelAfter(TimeSpan.FromSeconds(15));
            if (pendingFlush is { IsCompleted: true })
            {
                var flush = await pendingFlush;
                pendingFlush = null;
                if (flush.IsCompleted || flush.IsCanceled)
                    return;
            }

            var size = packet.Buffer.Length - PeerUdpPacket.Overhead;
            switch (type)
            {
                case PeerPacketType.Data when size > 0:
                    if (number == expected && pendingFlush is null)
                    {
                        writer.Write(plaintext.AsSpan(9, size));
                        expected++;
                        while (reordered.Remove(expected, out var data))
                        {
                            writer.Write(data);
                            expected++;
                        }
                        // Backpressure pauses inbound data, but ACKs and keepalives must still be read.
                        pendingFlush = writer.FlushAsync(token).AsTask();
                    }
                    else if (number > expected && number - expected < ExtendedWindow && !reordered.ContainsKey(number))
                        reordered.Add(number, plaintext.AsSpan(9, size).ToArray());
                    await SendPacketAsync(PeerPacketType.Ack, expected, ReadOnlyMemory<byte>.Empty, token);
                    break;
                case PeerPacketType.Ack when size == 0:
                    acknowledgements.Writer.TryWrite(number);
                    break;
                case PeerPacketType.Ping when size == 0:
                    if (number == ExtendedWindow)
                        Volatile.Write(ref sendLimit, ExtendedWindow);
                    await SendPacketAsync(PeerPacketType.Pong, number == ExtendedWindow ? number : 0, ReadOnlyMemory<byte>.Empty, token);
                    break;
                case PeerPacketType.Pong when size == 0 && number == ExtendedWindow:
                    // Older peers reply with zero and keep using the legacy window.
                    Volatile.Write(ref sendLimit, ExtendedWindow);
                    break;
            }
        }
    }

    private async Task SendAsync(PipeReader reader, CancellationToken token)
    {
        ulong sequence = 0;
        var window = 4;
        var credit = 0;
        var slowStartLimit = ExtendedWindow;
        var chunk = new byte[PeerUdpPacket.MaxPayload];

        while (true)
        {
            var read = await reader.ReadAsync(token);
            var buffer = read.Buffer;
            var consumed = buffer.Start;
            try
            {
                if (read.IsCanceled)
                    return;

                if (!buffer.IsEmpty)
                {
                    var count = (buffer.Length - 1) / chunk.Length + 1;
                    long acked = 0;
                    long sent = 0;
                    var retries = 0;
                    while (acked < count)
                    {
                        var limit = Math.Min(count, acked + window);
                        while (sent < limit)
                        {
                            await SendChunkAsync(sent++);
                            if (sent % 16 == 0 && sent < limit)
                                await Task.Delay(1, token);
                        }

                        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                        wait.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(240 * (1 << retries), 2400)));
                        try
                        {
                            var next = acked;
                            while (next == acked)
                            {
                                var ack = await acknowledgements.Reader.ReadAsync(wait.Token);
                                if (ack > sequence + (ulong)acked && ack <= sequence + (ulong)sent)
                                    next = (long)(ack - sequence);
                            }
                            while (acknowledgements.Reader.TryRead(out var ack))
                                if (ack > sequence + (ulong)next && ack <= sequence + (ulong)sent)
                                    next = (long)(ack - sequence);

                            retries = 0;
                            var acknowledgedNow = (int)(next - acked);
                            var maxWindow = Volatile.Read(ref sendLimit);
                            if (maxWindow == ExtendedWindow && window < slowStartLimit)
                            {
                                window = Math.Min(window + acknowledgedNow, slowStartLimit);
                            }
                            else
                            {
                                credit += acknowledgedNow;
                                if (credit >= window)
                                {
                                    credit -= window;
                                    window = Math.Min(window + 1, maxWindow);
                                }
                            }
                            acked = next;
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            if (++retries > 6)
                                throw new IOException("UDP 数据重传后仍未收到新的确认。");
                            window = Math.Max(window / 2, 1);
                            slowStartLimit = window;
                            credit = 0;
                            await SendChunkAsync(acked);
                        }
                    }

                    sequence += (ulong)count;
                    consumed = buffer.End;

                    Task SendChunkAsync(long index)
                    {
                        var offset = index * chunk.Length;
                        var size = (int)Math.Min(chunk.Length, buffer.Length - offset);
                        buffer.Slice(offset, size).CopyTo(chunk);
                        return SendPacketAsync(PeerPacketType.Data, sequence + (ulong)index, chunk.AsMemory(0, size), token);
                    }
                }
            }
            finally { reader.AdvanceTo(consumed, consumed); }

            if (read.IsCompleted && consumed.Equals(buffer.End))
                return;
        }
    }

    private async Task KeepAliveAsync(CancellationToken token)
    {
        if (visitor)
            await SendPacketAsync(PeerPacketType.Ping, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(token))
            await SendPacketAsync(PeerPacketType.Ping, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
    }

    private Task SendPacketAsync(PeerPacketType type, ulong number, ReadOnlyMemory<byte> payload, CancellationToken token)
        => hub.SendAsync(codec.Write(type, number, payload.Span), endpoint, token);
}
