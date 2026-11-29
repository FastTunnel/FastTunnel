using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FastTunnel.Core.Config;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Security;
using FastTunnel.Core.Tests.Support;
using FastTunnel.Core.Tls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 默认隔离：「谁能连谁」只在服务端入网台账里维护一次。没有授权的设备对配不上对，
/// 撤销授权后进行中的通道会在复检时收口，客户端不用改配置也不用重启。
/// </summary>
public class PeerIsolationTests
{
    private const string EnrollKey = "0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0";

    private static PeerRegistry Registry(string? stateFile = null)
        => new(NullLogger<PeerRegistry>.Instance, stateFile, 0);

    private static PeerCredential Enroll(PeerRegistry registry, string name)
    {
        var issued = registry.CreateTicket(EnrollKey, name, 15);
        var credential = registry.Redeem(EnrollKey, issued.Code, name);
        Assert.NotNull(credential);
        return credential!;
    }

    [Fact]
    public void 未授权的设备对默认不通()
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");

        Assert.True(registry.IsEnrolled("home"));
        Assert.True(registry.IsEnrolled("HOME"));
        Assert.False(registry.IsEnrolled("ghost"));

        Assert.False(registry.HasGrant("home", "guest"));
        Assert.False(registry.AllowsNetwork("home", "guest"));
        Assert.Empty(registry.GrantsFrom("home"));
        Assert.Empty(registry.GrantsTo("guest"));
    }

    [Fact]
    public void 授权单向生效且大小写无关()
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");

        Assert.True(registry.Allow("home", "Guest", "22,3389"));

        Assert.True(registry.HasGrant("HOME", "guest"));
        Assert.False(registry.HasGrant("guest", "home"));
        Assert.Equal("22,3389", Assert.Single(registry.GrantsFrom("home")).Ports);
        Assert.Equal("home", Assert.Single(registry.GrantsTo("guest")).Peer);
    }

    [Theory]
    [InlineData("*", true)]
    [InlineData("1-65535", true)]
    [InlineData("22", false)]
    [InlineData("22,80,443", false)]
    [InlineData("8000-8100", false)]
    public void 只有覆盖全段的授权才放行三层组网(string ports, bool network)
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");
        registry.Allow("home", "guest", ports);

        Assert.True(registry.HasGrant("home", "guest"));
        Assert.Equal(network, registry.AllowsNetwork("home", "guest"));
    }

    [Fact]
    public void 撤销与吊销都让授权立刻失效()
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");
        registry.Allow("home", "guest");

        Assert.True(registry.Disallow("home", "guest"));
        Assert.False(registry.HasGrant("home", "guest"));
        Assert.False(registry.Disallow("home", "guest"));

        registry.Allow("home", "guest");
        Assert.True(registry.Revoke("guest"));
        Assert.False(registry.HasGrant("home", "guest"));
        Assert.Empty(registry.GrantsFrom("home"));
        Assert.Empty(registry.GrantsTo("guest"));
        Assert.False(registry.IsEnrolled("guest"));

        Assert.True(registry.Restore("guest"));
        Assert.True(registry.HasGrant("home", "guest"));

        registry.Revoke("home");
        Assert.False(registry.HasGrant("home", "guest"));
    }

    [Fact]
    public void 删除设备时连带清掉指向它的授权()
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");
        Enroll(registry, "nas");
        registry.Allow("home", "guest");
        registry.Allow("nas", "guest");
        registry.Allow("guest", "home");

        Assert.True(registry.Remove("guest"));
        Assert.Empty(registry.GrantsFrom("home"));
        Assert.Empty(registry.GrantsFrom("nas"));
        Assert.Empty(registry.GrantsTo("home"));
    }

    [Fact]
    public void 台账外的设备与自授权一律拒绝()
    {
        var registry = Registry();
        Enroll(registry, "home");
        Enroll(registry, "guest");

        Assert.Throws<InvalidOperationException>(() => registry.Allow("home", "home"));
        Assert.Throws<InvalidOperationException>(() => registry.Allow("home", "ghost"));
        Assert.Throws<InvalidOperationException>(() => registry.Allow("ghost", "home"));
        Assert.Throws<InvalidOperationException>(() => registry.Allow("home", "guest", "ssh"));
        Assert.Throws<InvalidOperationException>(() => registry.Allow("home", null));

        registry.Revoke("guest");
        Assert.Throws<InvalidOperationException>(() => registry.Allow("home", "guest"));
    }

    [Fact]
    public void 旧版台账没有授权字段也能读取并写回()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ft-peers-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """
                {"Peers":[
                  {"Id":"home","Name":"home","TokenFingerprint":"sha256:aa","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true},
                  {"Id":"guest","Name":"guest","TokenFingerprint":"sha256:bb","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true}
                ],"Tickets":[]}
                """);

            var registry = Registry(file);
            Assert.True(registry.IsEnrolled("home"));
            Assert.Empty(registry.GrantsFrom("home"));

            registry.Allow("home", "guest", "22");
            Assert.Equal("22", Assert.Single(Registry(file).GrantsFrom("home")).Ports);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void 手改台账里的重复与越权条目会被收敛()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ft-peers-{Guid.NewGuid():N}.json");
        try
        {
            var grants = string.Join(",", [
                """{"Visitor":"guest","Ports":"22"}""",
                """{"Visitor":"GUEST","Ports":"3389"}""",
                """{"Visitor":"home","Ports":"*"}""",
                """{"Visitor":"nas","Ports":"not-a-port"}""",
                """{"Visitor":"","Ports":"*"}""",
                """{"Visitor":"phone","Ports":null}""",
                """{"Visitor":"ghost","Ports":"*"}""",
            ]);
            File.WriteAllText(file, $$"""
                {"Peers":[
                  {"Id":"home","Name":"home","TokenFingerprint":"sha256:aa","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true,"Grants":[{{grants}}]},
                  {"Id":"guest","Name":"guest","TokenFingerprint":"sha256:bb","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true},
                  {"Id":"nas","Name":"nas","TokenFingerprint":"sha256:cc","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true},
                  {"Id":"phone","Name":"phone","TokenFingerprint":"sha256:dd","EnrolledAt":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Enabled":true}
                ],"Tickets":[]}
                """);

            var kept = Registry(file).GrantsFrom("home");
            // 保留首条有效授权；自授权、空编号、非法端口和台账外的设备都不会留下
            Assert.Equal(new[] { "guest", "phone" }, kept.Select(x => x.Peer).ToArray());
            Assert.Equal(new[] { "22", "*" }, kept.Select(x => x.Ports).ToArray());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void 授权随台账落盘并在重启后恢复()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ft-peers-{Guid.NewGuid():N}.json");
        try
        {
            var first = Registry(file);
            var home = Enroll(first, "home");
            var guest = Enroll(first, "guest");
            first.Allow("home", "guest", "8000-8100");

            var second = Registry(file);
            Assert.True(second.HasGrant("home", "guest"));
            Assert.False(second.AllowsNetwork("home", "guest"));
            Assert.True(second.Current.TryFind(home.Token, out _));
            Assert.Equal("guest", Assert.Single(second.GrantsFrom("home")).Peer);
            Assert.Equal("home", Assert.Single(second.GrantsTo("guest")).Peer);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task 未授权的设备对在服务端配不上对()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await using var server = await LedgerServer.StartAsync(timeout.Token);
        var home = Enroll(server.Registry, "home");
        var guest = Enroll(server.Registry, "guest");

        using var provider = await server.ConnectAsync(home.Token, service: "ssh", allowedId: "guest");
        using var visitor = await server.ConnectAsync(guest.Token, service: "ssh", providerId: "home");

        // 访客被以策略原因关闭，提供端的槽位也没被认领
        Assert.Null(await PeerProtocol.ReceiveTextAsync(visitor, timeout.Token));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, visitor.CloseStatus);
        Assert.False(await PairedAsync(provider, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task 云端加授权即打通撤销授权会收口()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var server = await LedgerServer.StartAsync(timeout.Token);
        var home = Enroll(server.Registry, "home");
        var guest = Enroll(server.Registry, "guest");

        using var provider = await server.ConnectAsync(home.Token, service: "ssh", allowedId: "guest");
        using var early = await server.ConnectAsync(guest.Token, service: "ssh", providerId: "home");

        // 提供端名单里写了 guest，但台账还没授权 → 配不上对
        Assert.Null(await PeerProtocol.ReceiveTextAsync(early, timeout.Token));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, early.CloseStatus);

        // 云端点一次允许，提供端不用重启就能被认领（等价于客户端按新策略重连了一次）
        server.Registry.Allow("home", "guest", "22");
        using var visitor = await server.ConnectAsync(guest.Token, service: "ssh", providerId: "home");
        Assert.True(await PairAsync(provider, timeout.Token));
        Assert.True(await PairAsync(visitor, timeout.Token));

        var payload = new byte[] { 7, 8, 9 };
        await provider.SendAsync(payload, WebSocketMessageType.Binary, true, timeout.Token);
        var received = new byte[payload.Length];
        var result = await visitor.ReceiveAsync(received, timeout.Token);
        Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
        Assert.Equal(payload, received);

        // 撤销后台账复检会在十秒级把两端一起关掉
        server.Registry.Disallow("home", "guest");
        var closed = await Task.WhenAll(PeerProtocol.ReceiveTextAsync(provider, timeout.Token),
            PeerProtocol.ReceiveTextAsync(visitor, timeout.Token));
        Assert.All(closed, message => Assert.Null(message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, provider.CloseStatus);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, visitor.CloseStatus);
    }

    [Fact]
    public async Task 策略端点只回与本机有关的授权()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await using var server = await LedgerServer.StartAsync(timeout.Token);
        var home = Enroll(server.Registry, "home");
        var guest = Enroll(server.Registry, "guest");
        var nas = Enroll(server.Registry, "nas");
        var outsider = Enroll(server.Registry, "outsider");
        server.Registry.Allow("home", guest.Id, "*");
        server.Registry.Allow(guest.Id, "home", "80");
        server.Registry.Allow("nas", "home", "*");
        // 与本机无关的一条授权，不该出现在本机策略里
        server.Registry.Allow("guest", "outsider");

        using var directory = new PeerPolicyDirectory(server.Node, home.Token, NullLogger.Instance);
        var policy = await directory.FetchAsync(timeout.Token);
        Assert.NotNull(policy);
        Assert.Equal("home", policy!.Self);
        Assert.Equal(guest.Id, Assert.Single(policy.Serve).Peer);
        Assert.Equal("*", Assert.Single(policy.Serve).Ports);
        Assert.Equal(new[] { "guest", "nas" }, policy.Reach.Select(x => x.Peer).OrderBy(x => x).ToArray());
        Assert.Equal("80", policy.Reach.First(x => x.Peer == "guest").Ports);
        // 别人的授权关系不出现在本机策略里
        Assert.DoesNotContain(policy.Serve, x => x.Peer == "outsider");
        Assert.DoesNotContain(policy.Reach, x => x.Peer == "outsider");
        Assert.Equal(TimeSpan.FromSeconds(15), directory.RefreshAfter);

        // 未入网的凭据领不到策略，并按「问了也没有」退到刻钟级
        using var denied = new PeerPolicyDirectory(server.Node, "not-an-enrolled-token", NullLogger.Instance);
        Assert.Null(await denied.FetchAsync(timeout.Token));
        Assert.Equal(TimeSpan.FromMinutes(15), denied.RefreshAfter);

        // 一条授权都没有的设备放宽到一分钟一轮：新授权最多一分钟自己长出来，闲置设备也不会把节点问爆
        var idle = Enroll(server.Registry, "idle");
        using var idlePolicy = new PeerPolicyDirectory(server.Node, idle.Token, NullLogger.Instance);
        var empty = await idlePolicy.FetchAsync(timeout.Token);
        Assert.NotNull(empty);
        Assert.Empty(empty!.Serve);
        Assert.Empty(empty.Reach);
        Assert.Equal(TimeSpan.FromMinutes(1), idlePolicy.RefreshAfter);
    }

    [Fact]
    public async Task 组网目录只收双向全段授权的设备()
    {
        using var server = await PeerNetworkTests.RosterServer.StartAsync();
        var home = Enroll(server.Peers, "home");
        var nas = Enroll(server.Peers, "nas");

        // 单向授权只放行那一台设备按端口访问，不进三层组网
        server.Peers.Allow("nas", "home", "*");
        Assert.Equal("home", Assert.Single((await RosterAsync(server, home.Token)).Peers).Id);

        // 双向且覆盖全端口段才建得了点对点链路（谁拨谁由设备编号决定，两端都得在表里）
        server.Peers.Allow("home", "nas", "*");
        Assert.Equal(new[] { "home", "nas" }, (await RosterAsync(server, home.Token)).Peers
            .Select(x => x.Id).OrderBy(x => x).ToArray());
        Assert.Equal(new[] { "home", "nas" }, (await RosterAsync(server, nas.Token)).Peers
            .Select(x => x.Id).OrderBy(x => x).ToArray());

        // 把其中一端收窄到指定端口，这条组网关系立刻消失，只剩自己；但 L4 定向隧道仍然有效
        server.Peers.Allow("home", "nas", "22");
        Assert.Equal("home", Assert.Single((await RosterAsync(server, home.Token)).Peers).Id);
        Assert.Equal("nas", Assert.Single((await RosterAsync(server, nas.Token)).Peers).Id);
        Assert.True(server.Peers.HasGrant("home", "nas"));
    }

    [Fact]
    public async Task 台账授权变更由两端自行重建隧道()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await using var node = await LedgerServer.StartAsync(timeout.Token);
        var home = Enroll(node.Registry, "home");
        var laptop = Enroll(node.Registry, "laptop");

        // 提供端的「内网服务」：一个回显监听，端口由访客在 SOCKS 请求里给出
        using var origin = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        origin.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        origin.Listen(16);
        var originPort = ((IPEndPoint)origin.LocalEndPoint!).Port;
        var echo = EchoAsync(origin, timeout.Token);

        var socksPort = SocksProbe.FreePort();
        // 两端都不写 Share/Connect：只提供端点与台账凭据，隧道全靠服务端授权长出来
        using var provider = StartPeer(home.Token, node.Node);
        using var visitor = StartPeer(laptop.Token, node.Node, socksPort);
        await provider.StartAsync(timeout.Token);
        await visitor.StartAsync(timeout.Token);

        // 默认隔离：台账没写这条授权时，两端连上了服务端也照样配不出隧道
        Assert.False(await ReachableAsync(socksPort, "home.ft", originPort, timeout.Token));

        // 授权：两端各自复检到策略变化后建道，全程不重启、不改配置
        node.Registry.Allow("home", "laptop", "*");
        // 访客端此刻还没有任何授权，服务端让它 60 秒再问一次，所以长出隧道的上限就是这个复检周期
        var opened = Stopwatch.StartNew();
        while (!await ReachableAsync(socksPort, "home.ft", originPort, timeout.Token)
               && opened.Elapsed < TimeSpan.FromSeconds(75))
            await Task.Delay(500, timeout.Token);
        Assert.True(opened.Elapsed < TimeSpan.FromSeconds(75), "云端授权后访客端没有自动长出隧道");

        // 撤销：下一次复检（有授权时 15 秒一轮）策略变空，两端整套重建，出口收口
        Assert.True(node.Registry.Disallow("home", "laptop"));
        var closed = Stopwatch.StartNew();
        while (await ReachableAsync(socksPort, "home.ft", originPort, timeout.Token)
               && closed.Elapsed < TimeSpan.FromSeconds(40))
            await Task.Delay(500, timeout.Token);
        Assert.True(closed.Elapsed < TimeSpan.FromSeconds(40), "撤销授权后访客端仍在往提供端送流量");

        timeout.Cancel();
        await echo.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static PeerClient StartPeer(string token, SuiDaoServer node, int socks5 = 0) => new(
        new TestOptionsMonitor<DefaultClientConfig>(new DefaultClientConfig
        {
            Token = token,
            Server = node,
            P2P = new PeerOptions { Enrolled = true, EnableDirect = false, Socks5 = socks5 },
        }), NullLogger<PeerClient>.Instance);

    /// <summary>提供端回显：访客发什么就原样收回什么，用来判断流量是否真的穿过了隧道。</summary>
    private static Task EchoAsync(Socket listener, CancellationToken token) => Task.Run(async () =>
    {
        while (!token.IsCancellationRequested)
        {
            Socket peer;
            try { peer = await listener.AcceptAsync(token); }
            catch (Exception) { return; }
            _ = Task.Run(async () =>
            {
                using (peer)
                {
                    await using var stream = new NetworkStream(peer, ownsSocket: false);
                    var buffer = new byte[8];
                    var read = await stream.ReadAsync(buffer, CancellationToken.None);
                    if (read > 0)
                        await stream.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None);
                }
            }, CancellationToken.None);
        }
    }, token);

    /// <summary>此刻 SOCKS 出口能不能把一条流送到提供端的这个端口（拒绝、切断、没有出口都算不通）。</summary>
    private static async Task<bool> ReachableAsync(int socksPort, string host, int targetPort, CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, socksPort), probe.Token);
            var offer = new List<byte>();
            offer.AddRange(SocksProbe.Greeting());
            offer.AddRange(SocksProbe.Request(host, targetPort));
            await socket.SendAsync(offer.ToArray(), SocketFlags.None, probe.Token);
            // 方法协商先回 2 字节，CONNECT 结果再回 10 字节，少读一截就会把回执当成业务数据
            if ((await SocksProbe.ReadExactAsync(socket, 2, probe.Token)).SequenceEqual(new byte[] { 5, 0 }) == false)
                return false;
            if ((await SocksProbe.ReadExactAsync(socket, 10, probe.Token))[1] != 0)
                return false;

            await socket.SendAsync(new byte[] { 7, 8, 9 }, SocketFlags.None, probe.Token);
            // 流式隧道不保证一次收齐，读满三个字节再比对回显内容
            var reply = await SocksProbe.ReadExactAsync(socket, 3, probe.Token);
            return reply.SequenceEqual(new byte[] { 7, 8, 9 });
        }
        catch (Exception) when (token.IsCancellationRequested == false)
        {
            return false;
        }
    }

    /// <summary>按客户端的方式领一次组网目录（路径、证书、Token 头都与线上一致）。</summary>
    private static async Task<PeerNetworkRoster> RosterAsync(PeerNetworkTests.RosterServer server, string token)
    {
        var answer = await server.SendAsync(token);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var roster = await answer.Content.ReadFromJsonAsync(
            AppJsonContext.Default.PeerNetworkRoster, server.Timeout.Token);
        Assert.NotNull(roster);
        return roster!;
    }

    /// <summary>等一次配对消息：收到 relay/direct 为 true，被关掉或超时为 false。</summary>
    private static async Task<bool> PairAsync(WebSocket socket, CancellationToken token)
    {
        try { return await PeerProtocol.ReceiveTextAsync(socket, token) is "relay" or "direct"; }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { return false; }
    }

    private static async Task<bool> PairedAsync(WebSocket socket, TimeSpan wait)
    {
        using var peek = new CancellationTokenSource(wait);
        try { return await PeerProtocol.ReceiveTextAsync(socket, peek.Token) != null; }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { return false; }
    }

    /// <summary>带入网台账的服务端实例：真实 Kestrel + HTTPS + 临时台账文件。</summary>
    private sealed class LedgerServer(TempDirectory directory, WebApplication app, X509Certificate2 certificate,
        Uri address, PeerRegistry registry) : IAsyncDisposable
    {
        internal PeerRegistry Registry { get; } = registry;

        internal SuiDaoServer Node { get; } = new()
        {
            Protocol = "wss",
            ServerAddr = address.Host,
            ServerPort = address.Port,
            CertificateFingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256),
            P2PDiscoveryPort = 0,
        };

        internal static async Task<LedgerServer> StartAsync(CancellationToken token)
        {
            var directory = new TempDirectory();
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = directory.Path });
            builder.Logging.ClearProviders();
            var config = new DefaultServerConfig
            {
                EnableP2P = true,
                P2PDiscoveryPort = 0,
                P2PEnrollment = new DefaultServerConfig.P2PEnrollmentOptions
                {
                    StateFile = Path.Combine(directory.Path, "peers.json"),
                },
            };
            var monitor = new TestOptionsMonitor<DefaultServerConfig>(config);
            var certificates = new ServerCertificateProvider(monitor, new TestHostEnvironment(directory.Path),
                NullLogger<ServerCertificateProvider>.Instance);
            var certificate = certificates.GetCertificate();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
                listen => listen.UseHttps(certificate)));
            builder.Services.AddFastTunnelServer(builder.Configuration.GetSection("FastTunnel"));
            builder.Services.AddSingleton<IOptionsMonitor<DefaultServerConfig>>(monitor);
            var app = builder.Build();
            app.UseFastTunnelServer();
            await app.StartAsync(token);
            var address = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            return new LedgerServer(directory, app, certificate,
                new UriBuilder(address) { Scheme = "wss", Path = PeerProtocol.Path }.Uri,
                app.Services.GetRequiredService<PeerRegistry>());
        }

        internal async Task<ClientWebSocket> ConnectAsync(string token, string service,
            string? providerId = null, string allowedId = "")
        {
            var socket = new ClientWebSocket();
            socket.Options.RemoteCertificateValidationCallback = (_, remote, _, _) =>
                remote?.GetCertHashString(HashAlgorithmName.SHA256)
                == Node.CertificateFingerprint;
            socket.Options.SetRequestHeader(ProtocolConst.FASTTUNNEL_VERSION, "3.0");
            socket.Options.SetRequestHeader(ProtocolConst.FASTTUNNEL_TOKEN, token);
            socket.Options.SetRequestHeader(PeerProtocol.Service, service);
            socket.Options.SetRequestHeader(PeerProtocol.Direct, providerId == null ? PeerProtocol.DirectVersion : "2");
            if (providerId != null)
                socket.Options.SetRequestHeader(PeerProtocol.Provider, providerId);
            else
                socket.Options.SetRequestHeader(PeerProtocol.Visitors, allowedId);
            try
            {
                await socket.ConnectAsync(address, CancellationToken.None);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync(CancellationToken.None);
            app.DisposeAsync();
            certificate.Dispose();
            directory.Dispose();
        }
    }
}
