using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using FastTunnel.Core.Config;
using FastTunnel.Core.Forwarder.Streams;
using FastTunnel.Core.Mux;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Security;
using FastTunnel.Core.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// L3 组网泵的转发决策：只搬运属于本网段的 IPv4 包，且只承认组网目录里成员自己声明的地址。
/// 用内存虚拟网卡 + 一对内存 MuxSession 驱动，不需要真实网卡和管理员权限。
/// </summary>
public class PeerNetworkPumpTests
{
    private const string Laptop = "laptop";
    private const string Nas = "nas";
    private const string LaptopIp = "100.64.0.1";
    private const string NasIp = "100.64.0.2";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task CloudAgentCanDiscoverAndPunchThroughToASharedTcpPort()
    {
        const string providerId = "mesh-000001";
        using var providerCertificate = MakeDeviceCertificate();
        using var visitorCertificate = MakeDeviceCertificate();
        using var otherCertificate = MakeDeviceCertificate();
        var grants = new TestCloudGrants();
        var providerToken = grants.Add('a', "tenant-a", "account-a", providerId, providerCertificate);
        var visitorToken = grants.Add('b', "tenant-b", "account-a", "mesh-000002", visitorCertificate);
        var otherToken = grants.Add('c', "tenant-a", "account-b", "mesh-000003", otherCertificate);
        using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: false, cloud: grants);
        var node = server.Node();
        node.P2PDiscoveryPort = 0;
        using var provider = new CloudPeerPorts(node, providerToken, providerCertificate, NullLogger.Instance, []);
        using var visitor = new CloudPeerPorts(node, visitorToken, visitorCertificate, NullLogger.Instance, []);
        using var outsider = new CloudPeerPorts(node, otherToken, otherCertificate, NullLogger.Instance, []);
        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        var port = ((IPEndPoint)target.LocalEndpoint).Port;
        var token = server.Timeout.Token;
        Assert.Empty(await provider.DiscoverDevicesAsync(token));
        Assert.Equal([providerId], await visitor.DiscoverDevicesAsync(token));
        Assert.Equal(["mesh-000002"], await provider.DiscoverDevicesAsync(token));
        Assert.Empty(await outsider.DiscoverDevicesAsync(token));
        Assert.Empty(await visitor.ListAsync(token));

        using var sharing = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var resharing = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(token);
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publication = provider.PublishAsync(port, online => { if (online) registered.TrySetResult(); }, sharing.Token);
        Task republication = Task.CompletedTask;
        Task connection = Task.CompletedTask;
        try
        {
            await registered.Task.WaitAsync(token);
            var entry = Assert.Single(await visitor.ListAsync(token));
            Assert.Equal(new CloudPeerPort(providerId, port), entry);
            Assert.Empty(await provider.ListAsync(token));
            Assert.Empty(await outsider.ListAsync(token));
            await Assert.ThrowsAsync<IOException>(() => outsider.ConnectAsync(entry, _ => Assert.Fail("Cross-account direct path"), token));

            var established = new TaskCompletionSource<CloudPeerConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reestablished = new TaskCompletionSource<CloudPeerConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var retry = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            var visitorPort = ((IPEndPoint)reservation.LocalEndpoint).Port;
            try
            {
                await Assert.ThrowsAsync<SocketException>(() =>
                    visitor.ConnectAsync(entry, visitorPort, _ => Assert.Fail("Occupied port was accepted"), token));
            }
            finally
            {
                reservation.Stop();
            }

            connection = visitor.ConnectAsync(entry, 0, connected =>
            {
                if (!established.TrySetResult(connected))
                    reestablished.TrySetResult(connected);
            }, (address, _) => retry.TrySetResult(address), connecting.Token);
            var result = await established.Task.WaitAsync(token);
            Assert.True(IPAddress.IsLoopback(result.LocalAddress.Address));
            Assert.NotEqual(0, result.LocalAddress.Port);
            Assert.NotEqual(0, result.RemoteUdpAddress.Port);
            using var local = new TcpClient();
            await local.ConnectAsync(result.LocalAddress, token);
            using var upstream = await target.AcceptTcpClientAsync(token);
            var sent = new byte[] { 2, 4, 6, 8 };
            var received = new byte[sent.Length];
            await local.GetStream().WriteAsync(sent, token);
            await upstream.GetStream().ReadExactlyAsync(received, token);
            Assert.Equal(sent, received);
            await upstream.GetStream().WriteAsync(new byte[] { 8, 6, 4, 2 }, token);
            await local.GetStream().ReadExactlyAsync(received, token);
            Assert.Equal(new byte[] { 8, 6, 4, 2 }, received);

            sharing.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publication);
            Assert.Equal(result.LocalAddress, await retry.Task.WaitAsync(token));
            var listed = await visitor.ListAsync(token);
            // The broker removes its publication after it finishes closing the paired session.
            for (var attempt = 0; listed.Length > 0 && attempt < 20; attempt++)
            {
                await Task.Delay(50, token);
                listed = await visitor.ListAsync(token);
            }
            Assert.Empty(listed);

            using var reconnected = new TcpClient();
            await reconnected.ConnectAsync(result.LocalAddress, token);
            republication = provider.PublishAsync(port, _ => { }, resharing.Token);
            Assert.Equal(result.LocalAddress, (await reestablished.Task.WaitAsync(token)).LocalAddress);
            using var upstreamAfterRetry = await target.AcceptTcpClientAsync(token);
            await reconnected.GetStream().WriteAsync(sent, token);
            await upstreamAfterRetry.GetStream().ReadExactlyAsync(received, token);
            Assert.Equal(sent, received);
        }
        finally
        {
            sharing.Cancel();
            resharing.Cancel();
            connecting.Cancel();
            await Task.WhenAll(publication, republication, connection).WaitAsync(Timeout)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task CloudAgentsExchangePacketsOverDirectUdpOrRelay(bool direct, bool interruptDirect)
    {
        const string first = "mesh-000001";
        const string second = "mesh-000002";
        const string outsider = "mesh-000003";
        using var firstCert = MakeDeviceCertificate();
        using var secondCert = MakeDeviceCertificate();
        var cloud = new TestCloudGrants();
        var firstToken = cloud.Add('a', "tenant-a", "account-a", first, firstCert);
        var secondToken = cloud.Add('b', "tenant-b", "account-a", second, secondCert);
        var outsiderToken = cloud.Add('c', "tenant-a", "account-b", outsider, secondCert);
        var legacyToken = cloud.Add('d', "tenant-a");
        using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: false, cloud: cloud);
        var token = server.Timeout.Token;
        Assert.Single((await FetchRosterAsync(outsiderToken)).Peers);
        Assert.Single((await FetchRosterAsync(firstToken)).Peers);
        var roster2 = await FetchRosterAsync(secondToken);
        var roster1 = await FetchRosterAsync(firstToken);
        Assert.Equal(new[] { first, second }, roster1.Peers.Select(p => p.Id));
        Assert.Equal(new[] { first, second }, roster2.Peers.Select(p => p.Id));
        using var legacy = await server.SendAsync(legacyToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacy.StatusCode);

        using var peer = new PeerClient(new TestOptionsMonitor<DefaultClientConfig>(new()), NullLogger<PeerClient>.Instance);
        using var provider = await peer.ConnectAsync(server.Node(), secondToken, PeerProtocol.MeshService, null, [first, outsider], true, token);
        using (var untrusted = await peer.ConnectAsync(server.Node(), outsiderToken, PeerProtocol.MeshService, second, null, true, token))
            Assert.Null(await PeerProtocol.ReceiveTextAsync(untrusted, token));
        // 被打断的直连要在同一个会话里重打几轮才建得起来，比服务端的目录窗口更长，单独给时间
        using var lifetime = interruptDirect ? new CancellationTokenSource(TimeSpan.FromSeconds(45))
            : CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var left = new FakeTun();
        await using var right = new FakeTun();
        await using var a = new PeerNetwork(roster1, left, NullLogger.Instance);
        await using var b = new PeerNetwork(roster2, right, NullLogger.Instance);
        await using var leftUdp = direct || interruptDirect ? new PeerUdpHub(0) : null;
        await using var rightUdp = direct || interruptDirect ? new PeerUdpHub(0) : null;
        using var visitor = interruptDirect ? null : await peer.ConnectAsync(server.Node(), firstToken,
            PeerProtocol.MeshService, second, null, direct, token);
        var diallerLink = visitor is null
            ? peer.MaintainCloudLinkAsync(new DefaultClientConfig { Token = firstToken }, server.Node(),
                roster1.Peers[1], firstCert, a, direct: true, lifetime.Token)
            : Task.CompletedTask;
        var work = diallerLink;
        try
        {
            var mode = direct || interruptDirect ? "direct" : "relay";
            Assert.Equal(mode, await PeerProtocol.ReceiveTextAsync(provider, token));
            if (visitor is not null)
            {
                Assert.Equal(mode, await PeerProtocol.ReceiveTextAsync(visitor, token));
                diallerLink = RunLinkAsync(visitor, true, roster1.Peers[1], firstCert, a, leftUdp);
            }
            work = Task.WhenAll(a.RunAsync(lifetime.Token), b.RunAsync(lifetime.Token), diallerLink, RunProviderAsync());
            // 直连被打断后要先重打几轮，所以等通的时间比一轮打洞窗口更长
            Assert.True(await PumpFixture.WaitUntilAsync(() => a.HasChannel(second) && b.HasChannel(first),
                interruptDirect ? TimeSpan.FromSeconds(40) : Timeout));
            // 上报的链路类型要说真话：绕服务器中继的不能标成直连，反之也一样
            var expected = direct || interruptDirect ? MeshLinkMode.Direct : MeshLinkMode.Relay;
            Assert.All(new[] { a.Links().Single(), b.Links().Single() }, link =>
            {
                Assert.True(link.Ready);
                Assert.Equal(expected, link.Mode);
            });
            if (expected == MeshLinkMode.Direct)
                Assert.True(await PumpFixture.WaitUntilAsync(() => a.HasDatagrams(second) && b.HasDatagrams(first), Timeout));
            else
                Assert.False(a.HasDatagrams(second) || b.HasDatagrams(first));
            var outbound = TestPackets.Ipv4(PeerIpPacket.ProtocolUdp, a.VirtualIp, b.VirtualIp, new byte[1380]);
            var inbound = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, b.VirtualIp, a.VirtualIp, [0x00, 0x35, 0x04, 0xb0]);
            await left.SendFromKernelAsync(outbound);
            await right.SendFromKernelAsync(inbound);
            Assert.Equal(outbound, await right.ReceiveFromNetworkAsync(Timeout));
            Assert.Equal(inbound, await left.ReceiveFromNetworkAsync(Timeout));
        }
        finally
        {
            lifetime.Cancel();
            await work.WaitAsync(Timeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task RunProviderAsync()
        {
            if (!interruptDirect)
            {
                await RunLinkAsync(provider, false, roster2.Peers[0], secondCert, b, rightUdp);
                return;
            }

            await provider.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, lifetime.Token);
            using var replacement = await peer.ConnectAsync(server.Node(), secondToken, PeerProtocol.MeshService,
                null, [first], true, lifetime.Token);
            Assert.Equal("direct", await PeerProtocol.ReceiveTextAsync(replacement, lifetime.Token));
            // 拨号方一轮打空不会马上让位中继，被叫方重连时仍是直连，由下一轮打洞把通道真正建起来
            await RunLinkAsync(replacement, false, roster2.Peers[0], secondCert, b, rightUdp);
        }

        Task RunLinkAsync(ClientWebSocket socket, bool dialer, PeerNetworkEntry entry, X509Certificate2 certificate,
            PeerNetwork network, PeerUdpHub? udp) => udp is null
            ? peer.RunCloudLinkAsync(socket, dialer, entry, certificate, network, lifetime.Token)
            : peer.RunCloudDirectLinkAsync(socket, dialer, entry, certificate, network, udp, server.Node(), [], lifetime.Token);

        async Task<PeerNetworkRoster> FetchRosterAsync(string credential)
        {
            using var response = await server.SendAsync(credential);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync(AppJsonContext.Default.PeerNetworkRoster, token))!;
        }
    }

    /// <summary>
    /// 一次打洞失败不算数：拨号方要在同一个信令会话里换生成号重打，轮次用完才把失败交回外层。
    /// 对端用假握手把每一轮当场判死，免得真的等满打洞窗口。
    /// </summary>
    [Fact]
    public async Task CloudDialerPunchesSeveralRoundsBeforeGivingUp()
    {
        const string visitorId = "mesh-000001";
        const string providerId = "mesh-000002";
        using var visitorCert = MakeDeviceCertificate();
        using var providerCert = MakeDeviceCertificate();
        var cloud = new TestCloudGrants();
        var visitorToken = cloud.Add('a', "tenant-a", "account-a", visitorId, visitorCert);
        var providerToken = cloud.Add('b', "tenant-b", "account-a", providerId, providerCert);
        using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: false, cloud: cloud);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = lifetime.Token;
        using var peer = new PeerClient(new TestOptionsMonitor<DefaultClientConfig>(new()), NullLogger<PeerClient>.Instance);
        // 两边都要先领一次目录把设备登记进台账，否则服务端不认这条组网信令连接
        using var enrolled = await server.SendAsync(providerToken);
        enrolled.EnsureSuccessStatusCode();
        using var rosterResponse = await server.SendAsync(visitorToken);
        rosterResponse.EnsureSuccessStatusCode();
        var roster = (await rosterResponse.Content.ReadFromJsonAsync(AppJsonContext.Default.PeerNetworkRoster, token))!;
        using var provider = await peer.ConnectAsync(server.Node(), providerToken, PeerProtocol.MeshService, null, [visitorId], true, token);
        using var visitor = await peer.ConnectAsync(server.Node(), visitorToken, PeerProtocol.MeshService, providerId, null, true, token);
        Assert.Equal("direct", await PeerProtocol.ReceiveTextAsync(provider, token));
        Assert.Equal("direct", await PeerProtocol.ReceiveTextAsync(visitor, token));
        await using var tun = new FakeTun();
        await using var network = new PeerNetwork(roster, tun, NullLogger.Instance);
        await using var hub = new PeerUdpHub(0);
        var generations = new List<string>();
        var noise = RejectEveryRoundAsync(provider, generations, lifetime.Token);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => peer.RunCloudDirectLinkAsync(visitor, true,
                roster.Peers[1], visitorCert, network, hub, server.Node(), [], lifetime.Token));
            // 每一轮都换了新的生成号，用完 DirectPunchRounds 轮才把失败交回外层
            Assert.Equal(Enumerable.Range(1, PeerClient.DirectPunchRounds).Select(static round => round.ToString()), generations);
        }
        finally
        {
            lifetime.Cancel();
            await noise;
        }
    }

    /// <summary>
    /// 假对端：每一轮只回一个不合法的握手，把打洞当场判死，测试就不用真的等满打洞窗口。
    /// 服务端配对时发的模式文本没有生成号前缀，需要的话交给 <paramref name="onMode"/> 记下来。
    /// </summary>
    private static async Task RejectEveryRoundAsync(WebSocket socket, List<string> generations, CancellationToken token,
        Action<string>? onMode = null)
    {
        try
        {
            while (true)
            {
                var signal = await PeerProtocol.ReceiveTextAsync(socket, token);
                if (signal is null)
                    return;
                var split = signal.IndexOf('\n');
                if (split <= 0)
                {
                    onMode?.Invoke(signal);
                    continue;
                }
                if (!signal.AsSpan(split + 1).StartsWith('K'))
                    continue;
                generations.Add(signal[..split]);
                await PeerProtocol.SendTextAsync(socket, signal[..split] + "\nXX", token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException) { }
    }

    /// <summary>
    /// 拨号方一轮都打不通时也不能死磕直连：同一个会话打满 DirectPunchRounds 轮、连续
    /// DirectFallbackRounds 个会话都没结果，才让服务端改派中继。失败是从异常里抛出来的，
    /// 记账必须照样发生，否则这台机器永远要不回中继，成员一直停在「未连通」。
    /// </summary>
    [Fact]
    public async Task CloudDialerFallsBackToRelayAfterExhaustingPunchSessions()
    {
        const string visitorId = "mesh-000001";
        const string providerId = "mesh-000002";
        using var visitorCert = MakeDeviceCertificate();
        using var providerCert = MakeDeviceCertificate();
        var cloud = new TestCloudGrants();
        var visitorToken = cloud.Add('a', "tenant-a", "account-a", visitorId, visitorCert);
        var providerToken = cloud.Add('b', "tenant-b", "account-a", providerId, providerCert);
        using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: false, cloud: cloud);
        using var enrolled = await server.SendAsync(providerToken);
        enrolled.EnsureSuccessStatusCode();
        using var rosterResponse = await server.SendAsync(visitorToken);
        rosterResponse.EnsureSuccessStatusCode();
        var roster = (await rosterResponse.Content.ReadFromJsonAsync(AppJsonContext.Default.PeerNetworkRoster, server.Timeout.Token))!;
        using var peer = new PeerClient(new TestOptionsMonitor<DefaultClientConfig>(new()), NullLogger<PeerClient>.Instance);
        await using var tun = new FakeTun();
        await using var network = new PeerNetwork(roster, tun, NullLogger.Instance);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var modes = new ConcurrentQueue<string>();
        var provider = AnswerAsBrokenPeerAsync();
        var dialler = peer.MaintainCloudLinkAsync(new DefaultClientConfig { Token = visitorToken }, server.Node(),
            roster.Peers[1], visitorCert, network, direct: true, lifetime.Token);
        try
        {
            Assert.True(await PumpFixture.WaitUntilAsync(() => modes.Count > PeerClient.DirectFallbackRounds),
                $"拨号方耗尽直连机会后没换成中继，实际收到 {string.Join(',', modes)}");
            Assert.All(modes.Take(PeerClient.DirectFallbackRounds), mode => Assert.Equal("direct", mode));
            Assert.Equal("relay", modes.ToArray()[PeerClient.DirectFallbackRounds]);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(provider, dialler).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task AnswerAsBrokenPeerAsync()
        {
            var ignored = new List<string>();
            while (!lifetime.IsCancellationRequested)
            {
                using var socket = await peer.ConnectAsync(server.Node(), providerToken, PeerProtocol.MeshService,
                    null, [visitorId], true, lifetime.Token);
                // 一个台账槽位只服务一次配对，会话结束就得重新登记，拨号方才配对得上下一轮
                await RejectEveryRoundAsync(socket, ignored, lifetime.Token, modes.Enqueue);
            }
        }
    }

    /// <summary>
    /// 直连让位中继的口径：拨号方要连续几轮打不通才改派中继，而承载过流量的断开属于偶发，不记失败轮次。
    /// </summary>
    [Fact]
    public void CloudDirectLinkKeepsPreferringPunchesAfterASingleFailure()
    {
        Assert.True(PeerClient.DirectPunchRounds > 1, "同一个会话里要重打几轮洞");
        Assert.True(PeerClient.DirectFallbackRounds > 1, "一次失败不能让位中继");
        for (var misses = 0; misses < PeerClient.DirectFallbackRounds; misses++)
            Assert.True(PeerClient.PreferDirect(true, misses), $"拨号方连续失败 {misses} 轮后仍应争取直连");
        Assert.False(PeerClient.PreferDirect(true, PeerClient.DirectFallbackRounds));
        Assert.All(new[] { 0, 1, 99 }, misses => Assert.True(PeerClient.PreferDirect(false, misses), "被叫方始终按直连注册"));
        Assert.Equal(1, PeerClient.DirectMissesAfter(0, TimeSpan.FromSeconds(3)));
        Assert.Equal(PeerClient.DirectFallbackRounds, PeerClient.DirectMissesAfter(PeerClient.DirectFallbackRounds - 1, TimeSpan.Zero));
        Assert.Equal(0, PeerClient.DirectMissesAfter(PeerClient.DirectFallbackRounds - 1, PeerClient.DirectCarryingWindow));
    }

    private static X509Certificate2 MakeDeviceCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=FastTunnel test device", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    private sealed class TestCloudGrants : ICloudTunnelAccess
    {
        private readonly Dictionary<string, CloudTunnelGrant> grants = [];
        public bool RequiresAuthentication => false;

        internal string Add(char secret, string tenant, string? account = null, string? device = null, X509Certificate2? certificate = null)
        {
            var token = ICloudTunnelAccess.TokenPrefix + new string(secret, 48);
            grants.Add(token, new CloudTunnelGrant(tenant, [], [], 1, null, null, account, device,
                certificate?.GetCertHashString(HashAlgorithmName.SHA256)));
            return token;
        }

        public Task<CloudTunnelGrant?> ResolveAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult(grants.GetValueOrDefault(token));
    }

    private static PeerNetworkRoster Roster() => new()
    {
        Cidr = "100.64.0.0/16",
        Self = Laptop,
        Peers =
        [
            new PeerNetworkEntry { Id = Laptop, Name = "笔记本", Ip = LaptopIp },
            new PeerNetworkEntry { Id = Nas, Name = "群晖", Ip = NasIp },
        ],
    };

    [Fact]
    public void 目录给出本端地址与其余成员()
    {
        using var fixture = new PumpFixture();

        Assert.Equal(LaptopIp, fixture.Network.VirtualIp);
        Assert.Equal(new[] { Nas }, fixture.Network.Peers);
        Assert.Equal(PeerProtocol.PrivateId, fixture.Network.NewTarget().Id);
        Assert.Equal("ip/" + LaptopIp, fixture.Network.NewTarget().Host);
        Assert.False(fixture.Network.HasChannel(Nas));
    }

    [Fact]
    public void 只接受目录内成员的地址声明()
    {
        using var fixture = new PumpFixture();

        Assert.True(fixture.Network.TryAdmit(Target(NasIp), out var peerId));
        Assert.Equal(Nas, peerId);

        // 前缀不对、地址不在目录里、谎报本端地址、地址不在网段里，都不能认领通道
        Assert.False(fixture.Network.TryAdmit(new SwapRequest { Id = PeerProtocol.PrivateId, Host = "8080", Port = 1 }, out _));
        Assert.False(fixture.Network.TryAdmit(Target("100.64.0.9"), out _));
        Assert.False(fixture.Network.TryAdmit(Target(LaptopIp), out _));
        Assert.False(fixture.Network.TryAdmit(Target("10.0.0.5"), out _));
    }

    [Fact]
    public async Task 发往成员地址的包走它的通道()
    {
        await using var fixture = new PumpFixture();
        await fixture.ConnectAsync();
        var packet = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, NasIp, [0x04, 0xB0, 0x01, 0xBB]);

        await fixture.Tun.SendFromKernelAsync(packet);

        Assert.Equal(packet, await fixture.ReceiveFromPeerAsync(Timeout));
    }

    [Fact]
    public async Task 通道未就绪时静默丢包不影响后续转发()
    {
        await using var fixture = new PumpFixture();
        await fixture.Tun.SendFromKernelAsync(
            TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, NasIp, [0x04, 0xB0, 0x01, 0xBB]));

        Assert.False(fixture.Network.HasChannel(Nas));
        await Task.Delay(Quiet);
        Assert.False(fixture.PumpRun.IsCompleted);

        await fixture.ConnectAsync();
        var packet = TestPackets.Ipv4(PeerIpPacket.ProtocolUdp, LaptopIp, NasIp, [0x04, 0xB0, 0x00, 0x35]);
        await fixture.Tun.SendFromKernelAsync(packet);

        Assert.Equal(packet, await fixture.ReceiveFromPeerAsync(Timeout));
    }

    /// <summary>
    /// 上报的通道实况要区分「目录里有这台设备」和「本机真能把包交到它手上」：
    /// 没通道时计数递增、链路类型留空，通道就绪后清零并说清走的是直连还是中继。
    /// </summary>
    [Theory]
    [InlineData(MeshLinkMode.Direct)]
    [InlineData(MeshLinkMode.Relay)]
    public async Task 通道实况按成员给出就绪状态丢弃计数与链路类型(MeshLinkMode incoming)
    {
        await using var fixture = new PumpFixture(incoming);
        Assert.Equal([new MeshLink(Nas, NasIp, Ready: false, Dropped: 0)], fixture.Network.Links());

        for (var attempt = 0; attempt < 3; attempt++)
        {
            await fixture.Tun.SendFromKernelAsync(
                TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, NasIp, [0x04, 0xB0, 0x01, 0xBB]));
        }

        Assert.True(await PumpFixture.WaitUntilAsync(() => fixture.Network.Links()[0].Dropped >= 3),
            "未就绪成员的丢弃包没有计入上报");
        Assert.False(fixture.Network.Links()[0].Ready);
        // 没通道时不能凭空说它走中继，界面才不会把「还没建起来」显示成「绕了服务器」
        Assert.Null(fixture.Network.Links()[0].Mode);

        await fixture.ConnectAsync();
        var link = Assert.Single(fixture.Network.Links());
        Assert.True(link.Ready);
        Assert.Equal(0, link.Dropped);
        Assert.Equal(incoming, link.Mode);
    }

    /// <summary>
    /// 链路类型只有一个口径来源：管道里的写法、界面文案、换算回去三者必须自洽，
    /// 旧进程没上报或写了不认识的值时一律换算成 null，由界面什么都不标。
    /// </summary>
    [Fact]
    public void 链路类型的管道写法与界面文案同源()
    {
        Assert.Equal("direct", MeshLinkMode.Direct.Token());
        Assert.Equal("relay", MeshLinkMode.Relay.Token());
        // 界面与终端只认这一份文案；还没上报链路类型时只能说就绪，不能凭空说它绕了服务器或走了直连
        Assert.Equal("P2P 直连", MeshLinkModes.Text(MeshLinkMode.Direct));
        Assert.Equal("服务端中继", MeshLinkModes.Text(MeshLinkMode.Relay));
        Assert.Equal("通道就绪", MeshLinkModes.Text((MeshLinkMode?)null));
        Assert.Equal(MeshLinkMode.Direct, MeshLinkModes.Parse(MeshLinkMode.Direct.Token()));
        Assert.Equal(MeshLinkMode.Relay, MeshLinkModes.Parse(MeshLinkMode.Relay.Token()));
        Assert.Null(MeshLinkModes.Parse(null));
        Assert.Null(MeshLinkModes.Parse(""));
        Assert.Null(MeshLinkModes.Parse("P2P 直连"));
        Assert.Null(MeshLinkModes.Parse("unknown"));
    }

    [Fact]
    public async Task 成员送来的包交回网卡()
    {
        await using var fixture = new PumpFixture();
        await fixture.ConnectAsync();
        var packet = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, NasIp, LaptopIp, [0x01, 0xBB, 0x04, 0xB0]);

        await fixture.SendFromPeerAsync(packet);

        Assert.Equal(packet, await fixture.Tun.ReceiveFromNetworkAsync(Timeout));
    }

    [Fact]
    public async Task 丢弃源地址冒充他人或目的地越界的包()
    {
        await using var fixture = new PumpFixture();
        await fixture.ConnectAsync();

        // 源地址不是本通道成员（哪怕它在自己网段里），或目的地根本不在网段内
        await fixture.SendFromPeerAsync(TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, "100.64.0.9", LaptopIp, [0x01, 0xBB, 0x04, 0xB0]));
        await fixture.SendFromPeerAsync(TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, NasIp, "8.8.8.8", [0x01, 0xBB, 0x04, 0xB0]));

        Assert.Null(await fixture.Tun.ReceiveFromNetworkAsync(Quiet));
        Assert.False(fixture.PumpRun.IsCompleted);
    }

    [Fact]
    public async Task 非网段地址与自己地址不投递给成员()
    {
        await using var fixture = new PumpFixture();
        await fixture.ConnectAsync();

        await fixture.Tun.SendFromKernelAsync(TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, "8.8.8.8", [0x04, 0xB0, 0x00, 0x50]));
        await fixture.Tun.SendFromKernelAsync(TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, LaptopIp, [0x04, 0xB0, 0x00, 0x50]));
        await fixture.Tun.SendFromKernelAsync([0x60, 0x00, 0x00, 0x00]);

        Assert.Null(await fixture.ReceiveFromPeerAsync(Quiet));
        Assert.False(fixture.PumpRun.IsCompleted);
    }

    [Fact]
    public async Task 同一成员重复建通道只保留先到的一条()
    {
        await using var fixture = new PumpFixture();
        await fixture.ConnectAsync();
        var duplicate = (await fixture.OpenAsync(NasIp)).Local;

        Assert.True(await PumpFixture.WaitUntilAsync(() => duplicate.IsDisposed));
        Assert.False(fixture.First!.IsDisposed);
        Assert.True(fixture.Network.HasChannel(Nas));

        var packet = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, NasIp, [0x04, 0xB0, 0x01, 0xBB]);
        await fixture.Tun.SendFromKernelAsync(packet);

        Assert.Equal(packet, await fixture.ReceiveFromPeerAsync(Timeout));
    }

    [Fact]
    public async Task 谎报目录外地址的通道直接关闭()
    {
        await using var fixture = new PumpFixture();
        var stranger = (await fixture.OpenAsync("100.64.0.77")).Local;

        Assert.True(await PumpFixture.WaitUntilAsync(() => stranger.IsDisposed));
        Assert.False(fixture.Network.HasChannel(Nas));
    }

    private static SwapRequest Target(string ip)
        => new() { Id = PeerProtocol.PrivateId, Host = PeerProtocol.IpService + "/" + ip, Port = 1 };

    [Fact]
    public void 每对成员只由编号较小的一侧拨组网速流()
    {
        Assert.True(PeerClient.IsDialer(Laptop, Nas));
        Assert.False(PeerClient.IsDialer(Nas, Laptop));
        // 大小写不敏感：服务端把主体编号统一成大写比较，两侧不能因为写法不同都去拨号
        Assert.True(PeerClient.IsDialer("NAS", "nas1"));
        Assert.False(PeerClient.IsDialer("nas1", "NAS"));
    }

    /// <summary>
    /// 用 PeerClient 的真实接线跑一对成员：拨号方开完流也要把同一条流交给自己的泵，
    /// 被叫方靠 CreateMux 的接受回调按声明地址认领，这样两侧的通道键才一致、双向都通。
    /// </summary>
    [Fact]
    public async Task 两端各自的生产接线把包送到对方网卡()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (dialerPipe, answerPipe) = TestPipes.CreatePair();
        await using var dialerTun = new FakeTun();
        await using var answerTun = new FakeTun();
        await using var dialerSide = new PeerNetwork(Roster(), dialerTun, NullLogger.Instance);
        await using var answerSide = new PeerNetwork(NasRoster(), answerTun, NullLogger.Instance);
        var dialer = PeerClient.CreateMux(dialerPipe, null, null, MeshLinkMode.Direct, NullLogger.Instance);
        var answer = PeerClient.CreateMux(answerPipe, null, answerSide, MeshLinkMode.Direct, NullLogger.Instance);
        var loops = new[] { dialer.RunAsync(), answer.RunAsync(),
            dialerSide.RunAsync(cts.Token), answerSide.RunAsync(cts.Token) };
        try
        {
            var stream = await dialer.OpenStreamAsync(dialerSide.NewTarget(), cts.Token);
            _ = dialerSide.ServeAsync(Nas, stream, MeshLinkMode.Direct, cts.Token);
            Assert.True(await PumpFixture.WaitUntilAsync(() => answerSide.HasChannel(Laptop) && dialerSide.HasChannel(Nas)));
            // 被叫方的通道是 CreateMux 的接受回调建的，链路类型要跟着会话一起传到底，不能只在本机侧说直连
            Assert.Equal(MeshLinkMode.Direct, dialerSide.Links().Single().Mode);
            Assert.Equal(MeshLinkMode.Direct, answerSide.Links().Single().Mode);

            var outbound = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, LaptopIp, NasIp, [0x04, 0xB0, 0x01, 0xBB]);
            await dialerTun.SendFromKernelAsync(outbound);
            Assert.Equal(outbound, await answerTun.ReceiveFromNetworkAsync(Timeout));

            var inbound = TestPackets.Ipv4(PeerIpPacket.ProtocolTcp, NasIp, LaptopIp, [0x01, 0xBB, 0x04, 0xB0]);
            await answerTun.SendFromKernelAsync(inbound);
            Assert.Equal(inbound, await dialerTun.ReceiveFromNetworkAsync(Timeout));
        }
        finally
        {
            // 会话不先关掉，搬运循环就永远等在管道上
            await dialer.DisposeAsync();
            await answer.DisposeAsync();
            cts.Cancel();
            await Task.WhenAny(Task.WhenAll(loops), Task.Delay(Timeout));
        }
    }

    /// <summary>被叫方不接受目录外的地址声明，也不会因此影响会话本身。</summary>
    [Fact]
    public async Task 接线拒绝目录外的地址声明()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (dialerPipe, answerPipe) = TestPipes.CreatePair();
        await using var dialerTun = new FakeTun();
        await using var answerTun = new FakeTun();
        await using var dialerSide = new PeerNetwork(Roster(), dialerTun, NullLogger.Instance);
        await using var answerSide = new PeerNetwork(NasRoster(), answerTun, NullLogger.Instance);
        var dialer = PeerClient.CreateMux(dialerPipe, null, null, MeshLinkMode.Direct, NullLogger.Instance);
        var answer = PeerClient.CreateMux(answerPipe, null, answerSide, MeshLinkMode.Direct, NullLogger.Instance);
        var loops = new[] { dialer.RunAsync(), answer.RunAsync(),
            dialerSide.RunAsync(cts.Token), answerSide.RunAsync(cts.Token) };
        try
        {
            // 地址不在目录里：不认通道，也不能把整条会话带崩
            _ = await dialer.OpenStreamAsync(Target("100.64.0.9"), cts.Token);
            await Task.Delay(Quiet);
            Assert.False(answerSide.HasChannel(Laptop) || answerSide.HasChannel(Nas));

            var stream = await dialer.OpenStreamAsync(dialerSide.NewTarget(), cts.Token);
            _ = dialerSide.ServeAsync(Nas, stream, MeshLinkMode.Direct, cts.Token);
            Assert.True(await PumpFixture.WaitUntilAsync(() => answerSide.HasChannel(Laptop) && dialerSide.HasChannel(Nas)));
        }
        finally
        {
            await dialer.DisposeAsync();
            await answer.DisposeAsync();
            cts.Cancel();
            await Task.WhenAny(Task.WhenAll(loops), Task.Delay(Timeout));
        }
    }

    /// <summary>同一对成员里 nas 视角的目录：网段和成员不变，只是「自己」换了。</summary>
    private static PeerNetworkRoster NasRoster()
    {
        var roster = Roster();
        roster.Self = Nas;
        return roster;
    }

    /// <summary>
    /// 客户端从真实服务端领目录：开关、指纹、入网台账任一处不满足都只留日志，不抛异常。
    /// </summary>
    public class DirectoryFetch
    {
        [Fact]
        public async Task 入网设备领到本网段目录()
        {
            using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: true);
            server.Enroll("laptop", server.Config.P2PInviteKey);

            using var directory = new PeerNetworkDirectory(server.Node(), "device-token", NullLogger.Instance);
            var roster = await directory.FetchAsync(default);

            Assert.NotNull(roster);
            Assert.Equal("100.64.0.0/16", roster!.Cidr);
            Assert.Equal(Laptop, roster.Self);
            Assert.Equal(LaptopIp, Assert.Single(roster.Peers).Ip);
        }

        [Fact]
        public async Task 服务端未开启或凭据无效时只留日志()
        {
            using var off = await PeerNetworkTests.RosterServer.StartAsync(enableL3: false);
            using (var disabled = new PeerNetworkDirectory(off.Node(), "device-token", NullLogger.Instance))
            {
                Assert.Null(await disabled.FetchAsync(default));
            }

            using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: true);
            using (var outsider = new PeerNetworkDirectory(server.Node(), "other-token", NullLogger.Instance))
            {
                Assert.Null(await outsider.FetchAsync(default));
            }

            using (var anonymous = new PeerNetworkDirectory(server.Node(), "", NullLogger.Instance))
            {
                Assert.Null(await anonymous.FetchAsync(default));
            }
        }

        [Fact]
        public async Task 指纹不匹配时拒绝领取()
        {
            using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: true);
            server.Enroll("laptop", server.Config.P2PInviteKey);
            var node = server.Node();
            node.CertificateFingerprint = new string('F', 64);

            using var directory = new PeerNetworkDirectory(node, "device-token", NullLogger.Instance);

            Assert.Null(await directory.FetchAsync(default));
        }

        [Fact]
        public async Task 网段配置无效时不返回半截目录()
        {
            using var server = await PeerNetworkTests.RosterServer.StartAsync(enableL3: true, cidr: "100.64.0.0/33");
            server.Enroll("laptop", server.Config.P2PInviteKey);

            using var directory = new PeerNetworkDirectory(server.Node(), "device-token", NullLogger.Instance);

            Assert.Null(await directory.FetchAsync(default));
        }
    }

    /// <summary>从对端那条流里取一条数据报；超时或流结束返回 null。</summary>
    private static async Task<byte[]?> ReadDatagramAsync(MuxStream stream, TimeSpan limit, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        var scratch = new byte[UdpDatagramFramer.MaxDatagramSize];
        try
        {
            while (true)
            {
                var result = await stream.Input.ReadAsync(timeout.Token);
                var buffer = result.Buffer;
                if (UdpDatagramFramer.TryRead(buffer, scratch, out var payload, out var total))
                {
                    stream.Input.AdvanceTo(buffer.GetPosition(total));
                    return payload.ToArray();
                }

                stream.Input.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted)
                {
                    return null;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>内存虚拟网卡：一边是「内核发给网卡的包」，一边是「泵交给内核的包」。</summary>
    private sealed class FakeTun : ITunDevice
    {
        private readonly Channel<byte[]> fromKernel = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<byte[]> toKernel = Channel.CreateUnbounded<byte[]>();

        public string Name => "ft-test";

        internal Task SendFromKernelAsync(byte[] packet)
        {
            fromKernel.Writer.TryWrite(packet);
            return Task.CompletedTask;
        }

        internal async Task<byte[]?> ReceiveFromNetworkAsync(TimeSpan limit)
        {
            using var timeout = new CancellationTokenSource(limit);
            try
            {
                return await toKernel.Reader.ReadAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (!await fromKernel.Reader.WaitToReadAsync(token))
            {
                return 0;
            }

            var packet = await fromKernel.Reader.ReadAsync(token);
            packet.CopyTo(buffer);
            return packet.Length;
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
            => await toKernel.Writer.WriteAsync(packet.ToArray(), token);

        public ValueTask DisposeAsync()
        {
            fromKernel.Writer.TryComplete();
            toKernel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// 虚拟网卡 + 组网泵 + 与生产接线一致的接受路径：先按 SYN 声明的地址认领成员，再交给泵。
    /// 每条被接受的流都留在 <see cref="Local"/> 里，方便断言「哪条被关掉了」。
    /// </summary>
    /// <param name="incoming">成员连进来时走的是直连还是会话中继，生产里由建会话的那一侧决定。</param>
    private sealed class PumpFixture : IDisposable, IAsyncDisposable
    {
        private readonly CancellationTokenSource cts = new();
        private readonly TestMuxPair pair;
        private MuxStream? peer;

        internal PumpFixture(MeshLinkMode incoming = MeshLinkMode.Direct)
        {
            Network = new PeerNetwork(Roster(), Tun, NullLogger.Instance);
            pair = new TestMuxPair((stream, request) =>
            {
                Local.Add(stream);
                if (Network.TryAdmit(request, out var peerId))
                {
                    _ = Network.ServeAsync(peerId, stream, incoming, cts.Token);
                }
                else
                {
                    _ = stream.DisposeAsync();
                }

                return Task.CompletedTask;
            });
            PumpRun = Network.RunAsync(cts.Token);
            PumpRun.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        internal FakeTun Tun { get; } = new();

        internal PeerNetwork Network { get; }

        internal Task PumpRun { get; }

        internal List<MuxStream> Local { get; } = [];

        /// <summary>第一条被接受的流，即通道实际使用的那条。</summary>
        internal MuxStream? First => Local.Count > 0 ? Local[0] : null;

        /// <summary>成员主动连进来，建立一条可用通道。</summary>
        internal async Task ConnectAsync()
        {
            peer = (await OpenAsync(NasIp)).Remote;
            Assert.True(await WaitUntilAsync(() => Network.HasChannel(Nas)));
        }

        /// <summary>对端开一条流，返回发起方与本端两侧的火把。</summary>
        internal async Task<(MuxStream Remote, MuxStream Local)> OpenAsync(string announcedIp)
        {
            var index = Local.Count;
            var remote = await pair.Server.OpenStreamAsync(Target(announcedIp), cts.Token);
            Assert.True(await WaitUntilAsync(() => Local.Count > index), $"本端未处理 {announcedIp} 的连接");
            return (remote, Local[index]);
        }

        internal Task<byte[]?> ReceiveFromPeerAsync(TimeSpan limit)
            => peer == null
                ? throw new InvalidOperationException("尚未建立通道")
                : ReadDatagramAsync(peer, limit, cts.Token);

        internal Task SendFromPeerAsync(byte[] packet)
            => peer == null
                ? throw new InvalidOperationException("尚未建立通道")
                : peer.WriteDatagramAsync(packet, cts.Token).AsTask();

        internal static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan? within = null)
        {
            var deadline = DateTime.UtcNow + (within ?? Timeout);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                {
                    return true;
                }

                await Task.Delay(20);
            }

            return false;
        }

        public void Dispose()
        {
            cts.Cancel();
            cts.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            Dispose();
            await Network.DisposeAsync();
            if (peer != null)
            {
                await peer.DisposeAsync();
            }

            await pair.DisposeAsync();
            await Task.WhenAny(PumpRun, Task.Delay(TimeSpan.FromSeconds(2)));
        }
    }
}
