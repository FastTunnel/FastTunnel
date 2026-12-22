using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Tests.Support;
using FastTunnel.Core.Config;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastTunnel.Core.Tests;

public class PeerUdpTests
{
    [Fact]
    public void EncryptedPacketsRejectTamperingAndReplay()
    {
        var (a, b, forward, backward) = Keys();
        using var outgoing = new PeerUdpPacket(forward, backward, a, b);
        using var incoming = new PeerUdpPacket(backward, forward, b, a);
        var data = outgoing.Write(PeerPacketType.Data, 12, [4, 5, 6]);
        var plaintext = new byte[PeerUdpPacket.MaxSize];
        data[^1] ^= 1;
        Assert.False(incoming.TryRead(data, plaintext, out _, out _));
        data[^1] ^= 1;
        Assert.True(incoming.TryRead(data, plaintext, out var type, out var sequence));
        Assert.Equal(PeerPacketType.Data, type);
        Assert.Equal(12UL, sequence);
        Assert.Equal(new byte[] { 4, 5, 6 }, plaintext[9..12]);
        Assert.False(incoming.TryRead(data, plaintext, out _, out _));
    }

    [Theory]
    [InlineData("203.0.113.12")]
    [InlineData("2001:db8::32")]
    public async Task StunDiscoveryUsesSharedSocketAndMatchesTransaction(string ip)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var hub = new PeerUdpHub(0);
        using var stun = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var lookup = hub.DiscoverAsync((IPEndPoint)stun.Client.LocalEndPoint!, timeout.Token);
        var request = await stun.ReceiveAsync(timeout.Token);
        var advertised = new IPEndPoint(IPAddress.Parse(ip), 43210);
        var response = CreateStunResponse(request.Buffer, advertised);
        response[8] ^= 1;
        await stun.SendAsync(response, request.RemoteEndPoint, timeout.Token);
        response[8] ^= 1;
        await stun.SendAsync(response, request.RemoteEndPoint, timeout.Token);
        Assert.Equal(advertised, await lookup);
    }

    [Theory]
    [InlineData("203.0.113.12")]
    [InlineData("2001:db8::32")]
    public void CoordinatorDiscoveryNeverAmplifiesRequests(string ip)
    {
        var source = new IPEndPoint(IPAddress.Parse(ip), 43210);
        var response = new byte[44];
        Assert.Equal(0, PeerStun.WriteCoordinatorResponse(PeerStun.CreateRequest(), source, response));

        var request = PeerStun.CreateRequest(coordinator: true);
        var size = PeerStun.WriteCoordinatorResponse(request, source, response);
        Assert.InRange(size, 1, request.Length);
        Assert.Equal(source, PeerStun.ReadMappedAddress(response.AsSpan(0, size), request));
    }

    [Fact]
    public async Task CoordinatorAnswersOnItsDefaultBinPort()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int port;
        using (var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;

        var options = new TestOptionsMonitor<DefaultServerConfig>(new() { EnableP2P = true, BinPort = port });
        using var service = new PeerDiscoveryService(options, NullLogger<PeerDiscoveryService>.Instance);
        await using var hub = new PeerUdpHub(0);
        await service.StartAsync(timeout.Token);
        try
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, port);
            var mapped = await hub.DiscoverAsync(endpoint, timeout.Token, coordinator: true);
            Assert.Equal(new IPEndPoint(IPAddress.Loopback, hub.Port), mapped);
        }
        finally { await service.StopAsync(timeout.Token); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GatewayMapperUsesPcpOrFallsBackToNatPmp(bool pcp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var gateway = new PeerGatewayMapper.Gateway(IPAddress.Loopback, (IPEndPoint)socket.Client.LocalEndPoint!);
        var external = IPAddress.Parse("203.0.113.41");
        var request = PeerGatewayMapper.TryMapAsync(gateway, 41234, null, timeout.Token);
        var first = await socket.ReceiveAsync(timeout.Token);
        Assert.Equal(2, first.Buffer[0]);
        if (pcp)
        {
            first.Buffer[1] = 129;
            BinaryPrimitives.WriteUInt16BigEndian(first.Buffer.AsSpan(42), 43210);
            external.MapToIPv6().TryWriteBytes(first.Buffer.AsSpan(44), out _);
            await socket.SendAsync(first.Buffer, first.RemoteEndPoint, timeout.Token);
        }
        else
        {
            var pcpUnsupported = new byte[24];
            pcpUnsupported[0] = 2;
            pcpUnsupported[1] = 129;
            pcpUnsupported[3] = 1;
            await socket.SendAsync(pcpUnsupported, first.RemoteEndPoint, timeout.Token);
            var addressRequest = await socket.ReceiveAsync(timeout.Token);
            Assert.Equal(new byte[2], addressRequest.Buffer);
            byte[] address = [0, 128, 0, 0, 0, 0, 0, 0, .. external.GetAddressBytes()];
            await socket.SendAsync(address, addressRequest.RemoteEndPoint, timeout.Token);
            var mapRequest = await socket.ReceiveAsync(timeout.Token);
            Assert.Equal(1, mapRequest.Buffer[1]);
            var mapResponse = new byte[16];
            mapResponse[1] = 129;
            mapRequest.Buffer.AsSpan(4, 2).CopyTo(mapResponse.AsSpan(8));
            BinaryPrimitives.WriteUInt16BigEndian(mapResponse.AsSpan(10), 43210);
            BinaryPrimitives.WriteUInt32BigEndian(mapResponse.AsSpan(12), 300);
            await socket.SendAsync(mapResponse, mapRequest.RemoteEndPoint, timeout.Token);
        }

        var result = Assert.IsType<PeerGatewayMapper.Mapping>(await request);
        Assert.Equal(new IPEndPoint(external, 43210), result.External);
        Assert.Equal(pcp, result.Nonce != null);
        Assert.True(result.Expires > result.RenewAfter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateRaceContinuesWhenFirstRespondingPathStopsConfirming(bool dropFinalConfirmation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var hub = new PeerUdpHub(0);
        var local = new IPEndPoint(IPAddress.Loopback, hub.Port);
        using var failing = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var working = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var visitor = new PeerUdpPacket(forward, backward, a, b);
        using var provider = new PeerUdpPacket(backward, forward, b, a);
        var log = new PeerAttemptLog(NullLogger.Instance, "UDP", "test", true, 1, 1);
        var path = PeerUdpConnection.FindPathAsync(hub, visitor, hub.Register(a),
            new ConcurrentDictionary<IPEndPoint, byte>(), visitor: true, timeout.Token, log);

        try
        {
            await SendAsync(failing, PeerPacketType.ProbeReply);
            await ReceiveAsync(failing, PeerPacketType.Select);
            ulong? oldCommit = null;
            if (dropFinalConfirmation)
            {
                await SendAsync(failing, PeerPacketType.Selected);
                oldCommit = await ReceiveAsync(failing, PeerPacketType.Commit);
            }
            await SendAsync(working, PeerPacketType.ProbeReply);
            await ReceiveAsync(working, PeerPacketType.Select);
            await SendAsync(working, PeerPacketType.Selected);
            var commit = await ReceiveAsync(working, PeerPacketType.Commit);
            if (oldCommit is { } stale)
            {
                Assert.True(commit > stale);
                await SendAsync(failing, PeerPacketType.Committed, stale);
            }
            await SendAsync(working, PeerPacketType.Committed, commit);
            Assert.Equal(working.Client.LocalEndPoint, await path);
            Assert.Equal(dropFinalConfirmation ? 1 : 0, log.CommitTimeouts);
        }
        finally
        {
            timeout.Cancel();
            await ((Task)path).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task SendAsync(UdpClient socket, PeerPacketType type, ulong number = 0)
            => await socket.SendAsync(provider.Write(type, number, []), local, timeout.Token);

        async Task<ulong> ReceiveAsync(UdpClient socket, PeerPacketType expected)
        {
            var plaintext = new byte[PeerUdpPacket.MaxSize];
            while (true)
            {
                var packet = await socket.ReceiveAsync(timeout.Token);
                if (provider.TryRead(packet.Buffer, plaintext, out var type, out var number) && type == expected)
                    return number;
            }
        }
    }

    [Fact]
    public async Task CandidateNegotiationWorksOverIpv6()
    {
        if (!Socket.OSSupportsIPv6)
            return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var a = new PeerUdpHub(0);
        await using var b = new PeerUdpHub(0);
        var aEndpoint = new IPEndPoint(IPAddress.IPv6Loopback, a.Port);
        var bEndpoint = new IPEndPoint(IPAddress.IPv6Loopback, b.Port);
        var (aId, bId, forward, backward) = Keys();
        using var aCodec = new PeerUdpPacket(forward, backward, aId, bId);
        using var bCodec = new PeerUdpPacket(backward, forward, bId, aId);
        var left = PeerUdpConnection.FindPathAsync(a, aCodec, a.Register(aId),
            new ConcurrentDictionary<IPEndPoint, byte> { [bEndpoint] = 0 }, true, timeout.Token);
        var right = PeerUdpConnection.FindPathAsync(b, bCodec, b.Register(bId),
            new ConcurrentDictionary<IPEndPoint, byte> { [aEndpoint] = 0 }, false, timeout.Token);
        var results = await Task.WhenAll(left, right);
        Assert.Equal(new[] { bEndpoint, aEndpoint }, results);
    }

    [Theory]
    [InlineData(false, "no_remote_candidates")]
    [InlineData(true, "no_probe_response")]
    public async Task UdpFailureDistinguishesMissingCandidatesFromMissingReplies(bool candidate, string reason)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await using var hub = new PeerUdpHub(0);
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var codec = new PeerUdpPacket(forward, backward, a, b);
        var candidates = new ConcurrentDictionary<IPEndPoint, byte>();
        if (candidate)
            candidates.TryAdd((IPEndPoint)silent.Client.LocalEndPoint!, 0);
        var failure = await Assert.ThrowsAsync<PeerPathException>(() =>
            PeerUdpConnection.FindPathAsync(hub, codec, hub.Register(a), candidates, true, timeout.Token));
        Assert.Equal(reason, failure.Reason);
    }

    [Fact]
    public void ReplayWindowAcceptsReorderingWithinAnExtendedFlightOnlyOnce()
    {
        var (a, b, forward, backward) = Keys();
        using var sender = new PeerUdpPacket(forward, backward, a, b);
        using var receiver = new PeerUdpPacket(backward, forward, b, a);
        var packets = Enumerable.Range(0, 600)
            .Select(i => sender.Write(PeerPacketType.Data, (ulong)i, [1])).ToArray();
        var plaintext = new byte[PeerUdpPacket.MaxSize];

        Assert.True(receiver.TryRead(packets[^1], plaintext, out _, out _));
        Assert.True(receiver.TryRead(packets[^192], plaintext, out _, out var delayed));
        Assert.Equal(408UL, delayed);
        Assert.False(receiver.TryRead(packets[^192], plaintext, out _, out _));
        Assert.False(receiver.TryRead(packets[^513], plaintext, out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtendedWindowRequiresAnAuthenticatedOfferResponse(bool acceptsExtendedWindow)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        await using var hub = new PeerUdpHub(0);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var sender = new PeerUdpPacket(forward, backward, a, b);
        using var receiver = new PeerUdpPacket(backward, forward, b, a);
        var transport = new PeerUdpTransport(hub, (IPEndPoint)remote.Client.LocalEndPoint!, sender, hub.Register(a), visitor: true);
        var loop = transport.RunAsync(token);
        var local = new IPEndPoint(IPAddress.Loopback, hub.Port);
        var plaintext = new byte[PeerUdpPacket.MaxSize];

        try
        {
            var offer = await remote.ReceiveAsync(token);
            Assert.True(receiver.TryRead(offer.Buffer, plaintext, out var type, out var offeredWindow));
            Assert.Equal(PeerPacketType.Ping, type);
            await remote.SendAsync(receiver.Write(PeerPacketType.Pong, acceptsExtendedWindow ? offeredWindow : 0, []),
                local, token);
            await transport.Pipe.Output.WriteAsync(new byte[256 * PeerUdpPacket.MaxPayload], token);

            const ulong lastAck = 96;
            var unacknowledged = new HashSet<ulong>();
            while (true)
            {
                var datagram = await remote.ReceiveAsync(token);
                if (!receiver.TryRead(datagram.Buffer, plaintext, out type, out var number) || type != PeerPacketType.Data)
                    continue;
                if (number < lastAck)
                    await remote.SendAsync(receiver.Write(PeerPacketType.Ack, number + 1, []), local, token);
                else if (!unacknowledged.Add(number))
                    break;
            }

            if (acceptsExtendedWindow)
                Assert.True(unacknowledged.Count > 32);
            else
                Assert.True(unacknowledged.Count <= 32);
        }
        finally
        {
            timeout.Cancel();
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [Fact]
    public async Task SeparateWritesFillWindowAndDuplicateAcksRepairGapBeforeTimeout()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        await using var hub = new PeerUdpHub(0);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var sender = new PeerUdpPacket(forward, backward, a, b);
        using var receiver = new PeerUdpPacket(backward, forward, b, a);
        var transport = new PeerUdpTransport(hub, (IPEndPoint)remote.Client.LocalEndPoint!, sender, hub.Register(a), visitor: false);
        var loop = transport.RunAsync(token);
        var local = new IPEndPoint(IPAddress.Loopback, hub.Port);
        var plaintext = new byte[PeerUdpPacket.MaxSize];
        try
        {
            // Force separate pipe reads. Withhold the first ACK as if packet 0 was lost.
            for (byte i = 0; i < 4; i++)
            {
                await transport.Pipe.Output.WriteAsync(new byte[] { i }, token);
                await ExpectAsync(i);
            }
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var i = 0; i < 3; i++)
                await remote.SendAsync(receiver.Write(PeerPacketType.Ack, 0, []), local, token);
            await ExpectAsync(0);
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 200,
                "Recovery waited for the initial 240 ms timeout.");
            await remote.SendAsync(receiver.Write(PeerPacketType.Ack, 4, []), local, token);
            await transport.Pipe.Output.WriteAsync(new byte[] { 4 }, token);
            await ExpectAsync(4);
        }
        finally
        {
            timeout.Cancel();
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        async Task ExpectAsync(byte expected)
        {
            var packet = await remote.ReceiveAsync(token);
            Assert.True(receiver.TryRead(packet.Buffer, plaintext, out var type, out var number));
            Assert.Equal(PeerPacketType.Data, type);
            Assert.Equal((ulong)expected, number);
            Assert.Equal(expected, plaintext[9]);
        }
    }

    [Fact]
    public async Task ASlowReceiverDoesNotBlockTrafficInTheOtherDirection()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        await using var a = new PeerUdpHub(0);
        await using var b = new PeerUdpHub(0);
        var (aId, bId, forward, backward) = Keys();
        using var aCodec = new PeerUdpPacket(forward, backward, aId, bId);
        using var bCodec = new PeerUdpPacket(backward, forward, bId, aId);
        var left = new PeerUdpTransport(a, new IPEndPoint(IPAddress.Loopback, b.Port), aCodec, a.Register(aId), visitor: true);
        var right = new PeerUdpTransport(b, new IPEndPoint(IPAddress.Loopback, a.Port), bCodec, b.Register(bId), visitor: false);
        var leftLoop = left.RunAsync(token);
        var rightLoop = right.RunAsync(token);
        var bulk = RandomNumberGenerator.GetBytes(PeerUdpTransport.PipePauseThreshold + 96 * 1024);
        var bulkWrite = left.Pipe.Output.WriteAsync(bulk, token).AsTask();

        try
        {
            // Keep the forward direction paused at the pipe's backpressure threshold.
            var unread = await right.Pipe.Input.ReadAtLeastAsync(PeerUdpTransport.PipePauseThreshold, token);
            right.Pipe.Input.AdvanceTo(unread.Buffer.Start);
            var input = RandomNumberGenerator.GetBytes(12 * 1024);
            await right.Pipe.Output.WriteAsync(input, token);
            Assert.Equal(input, await TestPipes.ReadExactAsync(left.Pipe.Input, input.Length, token));
            Assert.Equal(bulk, await TestPipes.ReadExactAsync(right.Pipe.Input, bulk.Length, token));
            await bulkWrite;
        }
        finally
        {
            timeout.Cancel();
            await Task.WhenAll(leftLoop, rightLoop, bulkWrite).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReliableStreamRecoversDroppedAndReorderedDatagrams(bool dropWindowTail)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var a = new PeerUdpHub(0);
        await using var b = new PeerUdpHub(0);
        using var bridge = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var aEndpoint = new IPEndPoint(IPAddress.Loopback, a.LocalCandidates().First().Port);
        var bEndpoint = new IPEndPoint(IPAddress.Loopback, b.LocalCandidates().First().Port);
        var via = (IPEndPoint)bridge.Client.LocalEndPoint!;
        var (aId, bId, forward, backward) = Keys();
        using var aCodec = new PeerUdpPacket(forward, backward, aId, bId);
        using var bCodec = new PeerUdpPacket(backward, forward, bId, aId);
        using var inspector = new PeerUdpPacket(backward, forward, bId, aId);
        var left = new PeerUdpTransport(a, via, aCodec, a.Register(aId), visitor: true);
        var right = new PeerUdpTransport(b, via, bCodec, b.Register(bId), visitor: false);
        var leftLoop = left.RunAsync(timeout.Token);
        var rightLoop = right.RunAsync(timeout.Token);
        var tailRetransmitted = false;
        var refilledBeforeRetransmit = false;
        var network = ForwardAsync();

        try
        {
            var payload = RandomNumberGenerator.GetBytes(48 * 1024);
            await left.Pipe.Output.WriteAsync(payload, timeout.Token);
            Assert.Equal(payload, await TestPipes.ReadExactAsync(right.Pipe.Input, payload.Length, timeout.Token));
            if (dropWindowTail)
                Assert.True(refilledBeforeRetransmit, "A delayed packet stalled every send in the next window.");
        }
        finally
        {
            timeout.Cancel();
            await Task.WhenAll(leftLoop, rightLoop, network).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task ForwardAsync()
        {
            var sent = 0;
            var acks = 0;
            var droppedTail = false;
            var plaintext = new byte[PeerUdpPacket.MaxSize];
            while (true)
            {
                var packet = await bridge.ReceiveAsync(timeout.Token);
                var fromLeft = aEndpoint.Equals(packet.RemoteEndPoint);
                if (dropWindowTail && fromLeft && inspector.TryRead(packet.Buffer, plaintext, out var type, out var sequence)
                    && type == PeerPacketType.Data)
                {
                    if (sequence == 3 && !droppedTail)
                    {
                        droppedTail = true;
                        continue;
                    }
                    if (sequence == 3)
                        tailRetransmitted = true;
                    if (sequence > 3 && !tailRetransmitted)
                        refilledBeforeRetransmit = true;
                }
                if (!dropWindowTail && (fromLeft && packet.Buffer.Length > PeerUdpPacket.Overhead && ++sent == 1
                    || !fromLeft && ++acks == 3))
                    continue;

                await bridge.SendAsync(packet.Buffer, fromLeft ? bEndpoint : aEndpoint, timeout.Token);
            }
        }
    }

    [Fact]
    public async Task OneSelectiveAckRepairsTwoHolesWithoutWaitingForAnIntermediateAck()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        await using var hub = new PeerUdpHub(0);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var sender = new PeerUdpPacket(forward, backward, a, b);
        using var receiver = new PeerUdpPacket(backward, forward, b, a);
        var transport = new PeerUdpTransport(hub, (IPEndPoint)remote.Client.LocalEndPoint!, sender, hub.Register(a), visitor: false);
        var loop = transport.RunAsync(token);
        var local = new IPEndPoint(IPAddress.Loopback, hub.Port);
        var plaintext = new byte[PeerUdpPacket.MaxSize];
        try
        {
            // Without negotiation the old sender only repairs the first hole.
            await remote.SendAsync(receiver.Write(PeerPacketType.Ping, 192, []), local, token);
            await ExpectAsync(PeerPacketType.Pong, 192);
            await ExpectAsync(PeerPacketType.SackOffer, 192);
            await transport.Pipe.Output.WriteAsync(new byte[12 * PeerUdpPacket.MaxPayload], token);
            for (ulong i = 0; i < 4; i++)
                await ExpectAsync(PeerPacketType.Data, i);
            await remote.SendAsync(receiver.Write(PeerPacketType.Ack, 4, []), local, token);
            for (ulong i = 4; i < 12; i++)
                await ExpectAsync(PeerPacketType.Data, i);
            var mask = new byte[24];
            mask[0] = 0b11111010; // missing 4 and 6
            await remote.SendAsync(receiver.Write(PeerPacketType.Sack, 4, mask), local, token);
            await ExpectAsync(PeerPacketType.Data, 4);
            await ExpectAsync(PeerPacketType.Data, 6);
            await remote.SendAsync(receiver.Write(PeerPacketType.Ack, 12, []), local, token);
        }
        finally
        {
            timeout.Cancel();
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        async Task ExpectAsync(PeerPacketType expected, ulong sequence)
        {
            var packet = await remote.ReceiveAsync(token);
            Assert.True(receiver.TryRead(packet.Buffer, plaintext, out var type, out var number));
            Assert.Equal(expected, type);
            Assert.Equal(sequence, number);
        }
    }

    [Fact]
    public async Task MeshOverloadDropsOldestPacketsAndCountsOnlyPayloads()
    {
        var mesh = new PeerMeshDatagrams();
        Assert.True(mesh.Attach());
        mesh.Receive(PeerPacketType.MeshAccept, 1, []);
        for (byte i = 1; i <= 70; i++)
        {
            Assert.True(mesh.TrySend(new byte[] { i }));
            mesh.Receive(PeerPacketType.MeshPacket, i, [i]);
        }
        Assert.Equal(12, mesh.Dropped);
        Assert.Equal(new byte[] { 7 }, await mesh.Incoming.ReadAsync());
        Assert.False(mesh.TrySend(new byte[1501]));
        mesh.Detach();
    }

    [Fact]
    public async Task MeshPacketsBypassMissingStreamDataAndIncompleteFragments()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        await using var hub = new PeerUdpHub(0);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var (a, b, forward, backward) = Keys();
        using var sender = new PeerUdpPacket(forward, backward, a, b);
        using var receiver = new PeerUdpPacket(backward, forward, b, a);
        var mesh = new PeerMeshDatagrams();
        var transport = new PeerUdpTransport(hub, (IPEndPoint)remote.Client.LocalEndPoint!, sender, hub.Register(a), false, mesh);
        var loop = transport.RunAsync(token);
        var local = new IPEndPoint(IPAddress.Loopback, hub.Port);
        try
        {
            mesh.Receive(PeerPacketType.MeshAccept, 1, []);
            Assert.True(mesh.Attach());
            Assert.False(mesh.TrySend(new byte[1400])); // old peer: continue on MUX
            await remote.SendAsync(receiver.Write(PeerPacketType.SackOffer, 192, []), local, token);
            await remote.SendAsync(receiver.Write(PeerPacketType.Data, 1, [7]), local, token);
            await remote.SendAsync(receiver.Write(PeerPacketType.MeshAccept, 1, []), local, token);
            await remote.SendAsync(receiver.Write(PeerPacketType.MeshHead, 1, new byte[PeerUdpPacket.MaxPayload]), local, token);
            await remote.SendAsync(receiver.Write(PeerPacketType.MeshPacket, 2, [8, 9]), local, token);
            Assert.Equal(new byte[] { 8, 9 }, await mesh.Incoming.ReadAsync(token));
            Assert.False(transport.Pipe.Input.TryRead(out _));
            Assert.True(mesh.Ready);
            var plaintext = new byte[PeerUdpPacket.MaxSize];
            while (true)
            {
                var packet = await remote.ReceiveAsync(token);
                Assert.True(receiver.TryRead(packet.Buffer, plaintext, out var type, out var number));
                if (type == PeerPacketType.MeshOffer)
                    continue;
                Assert.Equal(PeerPacketType.Sack, type);
                Assert.Equal(0UL, number);
                Assert.Equal(PeerUdpPacket.Overhead + 24, packet.Buffer.Length);
                Assert.Equal(2, plaintext[9]);
                break;
            }
            await remote.SendAsync(receiver.Write(PeerPacketType.Data, 0, [6]), local, token);
            Assert.Equal(new byte[] { 6, 7 }, await TestPipes.ReadExactAsync(transport.Pipe.Input, 2, token));
            mesh.Detach();
            Assert.False(mesh.TrySend(new byte[10]));
            Assert.False(mesh.Attach());
        }
        finally
        {
            timeout.Cancel();
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private static (Guid A, Guid B, byte[] Forward, byte[] Backward) Keys()
        => (Guid.NewGuid(), Guid.NewGuid(), RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));

    private static byte[] CreateStunResponse(byte[] request, IPEndPoint mapped)
    {
        var address = mapped.Address.GetAddressBytes();
        var response = new byte[28 + address.Length];
        request.CopyTo(response, 0);
        response[0] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2), (ushort)(response.Length - 20));
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(20), 0x0020);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(22), (ushort)(address.Length + 4));
        response[25] = (byte)(address.Length == 4 ? 1 : 2);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(26), (ushort)(mapped.Port ^ 0x2112));
        for (var i = 0; i < address.Length; i++)
            response[28 + i] = (byte)(address[i] ^ request[4 + i]);
        return response;
    }
}
