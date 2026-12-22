using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace FastTunnel.Core.P2P;

// A bounded, cumulative-ACK byte stream for the existing MUX protocol.
// Refill the send window as ACKs advance and retransmit the oldest unacknowledged packet after loss.
internal sealed class PeerUdpTransport(PeerUdpHub hub, IPEndPoint endpoint, PeerUdpPacket codec,
    ChannelReader<UdpReceiveResult> incoming, bool visitor, PeerMeshDatagrams? datagrams = null)
{
    private const int LegacyWindow = 32;
    private const int ExtendedWindow = 192;
    internal const int PipePauseThreshold = 384 * 1024;
    private int sendLimit = LegacyWindow;
    private readonly record struct Feedback(ulong Next, byte[]? Bitmap = null);
    private readonly Channel<Feedback> acknowledgements = Channel.CreateBounded<Feedback>(
        new BoundedChannelOptions(ExtendedWindow) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    internal PeerPipe Pipe { get; } = new(new PipeOptions(
        pauseWriterThreshold: PipePauseThreshold, resumeWriterThreshold: PipePauseThreshold / 2, useSynchronizationContext: false));

    internal async Task RunAsync(CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        var io = Pipe.RunAsync((writer, ct) => ReceiveAsync(writer, lifetime, ct), SendAsync, lifetime.Token);
        var ping = KeepAliveAsync(lifetime.Token);
        var mesh = datagrams?.PumpAsync(SendPacketAsync, lifetime.Token);
        try { await await (mesh is null ? Task.WhenAny(io, ping) : Task.WhenAny(io, ping, mesh)); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && lifetime.IsCancellationRequested)
        {
            throw new IOException("UDP 直连 15 秒内未收到对端数据或保活响应。", error);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(io, ping, mesh ?? Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ReceiveAsync(PipeWriter writer, CancellationTokenSource lifetime, CancellationToken token)
    {
        var plaintext = new byte[PeerUdpPacket.MaxSize];
        var reordered = new Dictionary<ulong, byte[]>();
        var bitmap = new byte[ExtendedWindow / 8];
        var selective = false;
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
                case PeerPacketType.MeshOffer when number == 1 && size == 0 && datagrams is { Active: true }:
                    await SendPacketAsync(PeerPacketType.MeshAccept, 1, ReadOnlyMemory<byte>.Empty, token);
                    break;
                case PeerPacketType.MeshAccept or PeerPacketType.MeshPacket or PeerPacketType.MeshHead or PeerPacketType.MeshTail:
                    datagrams?.Receive(type, number, plaintext.AsSpan(9, size));
                    break;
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
                    if (selective && reordered.Count > 0 && pendingFlush is not { IsCompleted: false })
                    {
                        // Bit i acknowledges expected+i. Only the cumulative prefix
                        // releases send buffers, so delayed maps cannot skip data.
                        Array.Clear(bitmap);
                        foreach (var received in reordered.Keys)
                        {
                            var bit = (int)(received - expected);
                            bitmap[bit >> 3] |= (byte)(1 << (bit & 7));
                        }
                        await SendPacketAsync(PeerPacketType.Sack, expected, bitmap, token);
                    }
                    else
                        await SendPacketAsync(PeerPacketType.Ack, expected, ReadOnlyMemory<byte>.Empty, token);
                    break;
                case PeerPacketType.Ack when size == 0:
                    acknowledgements.Writer.TryWrite(new Feedback(number));
                    break;
                case PeerPacketType.SackOffer when size == 0 && number == ExtendedWindow:
                    selective = true;
                    break;
                case PeerPacketType.Sack when size == ExtendedWindow / 8:
                    acknowledgements.Writer.TryWrite(new Feedback(number, plaintext.AsSpan(9, size).ToArray()));
                    break;
                case PeerPacketType.Ping when size == 0:
                    if (number == ExtendedWindow)
                        Volatile.Write(ref sendLimit, ExtendedWindow);
                    await SendPacketAsync(PeerPacketType.Pong, number == ExtendedWindow ? number : 0, ReadOnlyMemory<byte>.Empty, token);
                    if (number == ExtendedWindow)
                        await SendPacketAsync(PeerPacketType.SackOffer, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
                    break;
                case PeerPacketType.Pong when size == 0 && number == ExtendedWindow:
                    // Older peers reply with zero and keep using the legacy window.
                    Volatile.Write(ref sendLimit, ExtendedWindow);
                    await SendPacketAsync(PeerPacketType.SackOffer, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
                    break;
            }
        }
    }

    // Keep copies only for the bounded flight. A new pipe write can use spare
    // window space immediately, even while earlier writes are awaiting ACKs.
    private sealed class Segment
    {
        internal readonly byte[] Data = new byte[PeerUdpPacket.MaxPayload];
        internal int Length;
        internal long SentAt;
        internal bool Received;
        internal bool Retransmitted;
    }

    private async Task SendAsync(PipeReader reader, CancellationToken token)
    {
        var flight = new Segment[ExtendedWindow];
        var rto = new PeerUdpRto();
        ulong acked = 0, sent = 0;
        ulong recoveryEnd = 0;
        var window = 4;
        var credit = 0;
        var slowStartLimit = ExtendedWindow;
        var retries = 0;
        long firstTransmission = 0;
        var duplicates = 0;
        var completed = false;
        Task<ReadResult>? input = null;
        Task<bool>? feedback = null;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (feedback is { IsCompleted: true })
            {
                await feedback;
                feedback = null;
            }

            var gotMap = false;
            while (acknowledgements.Reader.TryRead(out var report))
            {
                var next = report.Next;
                if (next < acked || next > sent || sent == acked)
                    continue;
                if (report.Bitmap is { } map)
                {
                    gotMap = true;
                    for (var i = 1; i < (int)(sent - next); i++)
                        if ((map[i >> 3] & (1 << (i & 7))) != 0)
                            At(next + (ulong)i).Received = true;
                }
                if (next == acked)
                {
                    if (report.Bitmap == null && retries == 0 && sent - acked >= 4)
                        duplicates++;
                    continue;
                }

                // Karn's rule: skip ambiguous samples after retransmission.
                if (retries == 0 && acked >= recoveryEnd && !At(next - 1).Retransmitted)
                    rto.Observe(Stopwatch.GetElapsedTime(At(next - 1).SentAt).TotalMilliseconds);
                retries = duplicates = 0;
                var acknowledgedNow = (int)(next - acked);
                acked = next;
                var maxWindow = Volatile.Read(ref sendLimit);
                if (maxWindow == ExtendedWindow && window < slowStartLimit)
                    window = Math.Min(window + acknowledgedNow, slowStartLimit);
                else
                {
                    credit += acknowledgedNow;
                    if (credit >= window)
                    {
                        credit -= window;
                        window = Math.Min(window + 1, maxWindow);
                    }
                }
            }

            if (gotMap && acked < sent)
            {
                // Three distinct later packets are evidence of a hole, even
                // if earlier ACKs were lost. Limit repair bursts on noisy links.
                var later = 0;
                var repairBefore = sent;
                while (repairBefore > acked)
                    if (At(--repairBefore).Received && ++later == 3)
                        break;
                var repaired = 0;
                for (var i = acked; i < repairBefore && repaired < 8; i++)
                {
                    var segment = At(i);
                    if (segment.Received || segment.Retransmitted)
                        continue;
                    if (acked >= recoveryEnd)
                    {
                        recoveryEnd = sent;
                        window = slowStartLimit = Math.Max(window / 2, 1);
                        credit = 0;
                    }
                    await TransmitAsync(i, true);
                    repaired++;
                }
            }

            if (acked < sent)
            {
                var elapsed = Stopwatch.GetElapsedTime(At(acked).SentAt);
                if ((duplicates >= 3 && !At(acked).Retransmitted) || elapsed.TotalMilliseconds >= rto.TimeoutMilliseconds(retries))
                {
                    // A paused receiver also repeats its cumulative ACK. Keep the
                    // old 10.8 s minimum grace period even on low-RTT paths.
                    if (retries == 0)
                        firstTransmission = At(acked).SentAt;
                    if (retries >= 6 && Stopwatch.GetElapsedTime(firstTransmission).TotalMilliseconds >= 10_800)
                        throw new IOException("UDP 数据重传后仍未收到新的确认。");
                    // Only one fast retransmit per hole. A burst of duplicate
                    // ACKs must not exhaust the timeout retry budget.
                    retries = Math.Min(6, retries + 1);
                    duplicates = credit = 0;
                    window = slowStartLimit = Math.Max(window / 2, 1);
                    recoveryEnd = sent;
                    await TransmitAsync(acked, true);
                    continue;
                }
            }

            if (!completed && sent - acked < (ulong)window)
            {
                input ??= reader.ReadAsync(token).AsTask();
                if (input.IsCompleted || acked == sent)
                {
                    var read = await input;
                    input = null;
                    var buffer = read.Buffer;
                    try
                    {
                        if (read.IsCanceled)
                            return;
                        var burst = 0;
                        while (!buffer.IsEmpty && sent - acked < (ulong)window)
                        {
                            var segment = At(sent);
                            segment.Length = (int)Math.Min(segment.Data.Length, buffer.Length);
                            buffer.Slice(0, segment.Length).CopyTo(segment.Data);
                            buffer = buffer.Slice(segment.Length);
                            await TransmitAsync(sent++);
                            if (++burst == 16)
                            {
                                await Task.Yield();
                                break;
                            }
                        }
                        completed = read.IsCompleted && buffer.IsEmpty;
                    }
                    finally { reader.AdvanceTo(buffer.Start); }
                    continue;
                }
            }

            if (acked == sent)
                return;

            // Keep at most one pending read per source across timer wakes.
            feedback ??= acknowledgements.Reader.WaitToReadAsync(token).AsTask();
            var remaining = TimeSpan.FromMilliseconds(rto.TimeoutMilliseconds(retries))
                - Stopwatch.GetElapsedTime(At(acked).SentAt);
            if (remaining <= TimeSpan.Zero)
                continue;
            Task ready = input is null || sent - acked >= (ulong)window
                ? feedback : Task.WhenAny(input, feedback);
            try { await ready.WaitAsync(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), token); }
            catch (TimeoutException) { /* Recheck queued ACKs before retransmitting. */ }
        }

        Segment At(ulong number) => flight[number % ExtendedWindow] ??= new Segment();

        Task TransmitAsync(ulong number, bool retry = false)
        {
            var segment = At(number);
            segment.Received = false;
            segment.Retransmitted = retry;
            segment.SentAt = Stopwatch.GetTimestamp();
            return SendPacketAsync(PeerPacketType.Data, number, segment.Data.AsMemory(0, segment.Length), token);
        }
    }

    private async Task KeepAliveAsync(CancellationToken token)
    {
        if (visitor)
            await SendPacketAsync(PeerPacketType.Ping, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(token))
        {
            datagrams?.Offer();
            await SendPacketAsync(PeerPacketType.Ping, ExtendedWindow, ReadOnlyMemory<byte>.Empty, token);
        }
    }

    private Task SendPacketAsync(PeerPacketType type, ulong number, ReadOnlyMemory<byte> payload, CancellationToken token)
        => hub.SendAsync(codec.Write(type, number, payload.Span), endpoint, token);
}
