using System.IO.Pipelines;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FastTunnel.Core.Config;
using FastTunnel.Core.Forwarder.Streams;
using FastTunnel.Core.Mux;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Refs;
using FastTunnel.Core.Sockets;
using FastTunnel.Core.Tls;
using FastTunnel.Core.Utilitys;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Core.P2P;

internal sealed class PeerClient(IOptionsMonitor<DefaultClientConfig> options, ILogger<PeerClient> logger)
    : BackgroundService
{
    internal static readonly SwapRequest PrivateStream = new() { Id = PeerProtocol.PrivateId, Host = "private", Port = 1 };
    private static readonly TimeSpan DirectDisconnectGrace = TimeSpan.FromSeconds(5);

    /// <summary>目录领取失败的退避上限（秒）、网卡建不起来或停止收发后的重试间隔、服务端明确拒绝组网时的轮询间隔。</summary>
    private const double MaxRetrySeconds = 300;
    private static readonly TimeSpan DeviceRetry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BlockedRetry = TimeSpan.FromMinutes(15);

    /// <summary>单个台账服务一次放行的访客数上限，与 <see cref="Validate"/> 里的名单上限一致。</summary>
    private const int MaxLedgerVisitors = 60;

    private readonly SemaphoreSlim providerSessions = new(96);
    private PeerUdpHub? udp;
    private PeerTcpHub? tcp;
    private IPEndPoint? tcpEndpoint;
    private SuiDaoServer[] discoveryNodes = [];
    private PeerGatewayMapper? gateway;

    /// <summary>上一次领取台账策略后得到的下次等待。</summary>
    private TimeSpan policyWait = TimeSpan.FromSeconds(1);

    /// <summary>策略驱动的 SOCKS5 默认端口；用户显式配置 <c>P2P:Socks5</c> 时以配置为准。</summary>
    private const int DefaultSocks5Port = 1080;

    internal async Task RunCloudAsync(X509Certificate2 certificate, Action<PeerNetworkRoster?, string?> status, CancellationToken token)
    {
        var config = options.CurrentValue;
        if (config.P2P is { EnableDirect: true, EnableUdpDirect: true })
        {
            try { udp = new PeerUdpHub(config.P2P.DirectUdpPort); }
            catch (SocketException ex) { logger.LogWarning("P2P UDP 端口无法绑定 Socket错误={SocketError}", ex.SocketErrorCode); }
        }
        await using var udpLifetime = udp;
        if (udp != null && config.P2P.AutoMapPort)
            gateway = new PeerGatewayMapper(udp.Port, logger, token);
        await using var gatewayLifetime = gateway;
        await RunL3Async(config, [config.Server], udp != null, token, certificate, status);
    }

    internal Task RunManagedL3Async(DefaultClientConfig config, Action<PeerNetworkRoster?, string?> status, CancellationToken token) =>
        RunAsync(config, [config.Server, .. config.P2P.AdditionalRelays], policy: null, token, status);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var config = options.CurrentValue;
        var peer = config.P2P;
        // 用户显式配了 P2P 端点，或本机持台账凭据（默认隔离下由服务端授权决定这台设备要不要真的跑起来）
        if (peer is not { HasEndpoints: true } && !peer.Enrolled)
            return;

        var servers = new[] { config.Server }.Concat(peer.AdditionalRelays).ToArray();
        PeerPolicy? policy = null;
        while (!token.IsCancellationRequested)
        {
            if (peer.Enrolled)
            {
                // 策略只在主节点领取：台账是服务端全局状态，各节点读到的本来就是同一份
                var fetched = await FetchPolicyAsync(servers, config.Token, token);
                if (fetched == null)
                {
                    logger.LogDebug("台账策略暂未领到，本机授权改动最长 {Wait} 秒后再试", policyWait.TotalSeconds);
                    if (!peer.HasEndpoints)
                    {
                        // 服务端没开 P2P、凭据不在台账或网络故障：这台设备暂时还没事可做
                        await Task.Delay(policyWait, token);
                        continue;
                    }
                }
                else
                {
                    policy = fetched;
                }
            }

            // 跑一轮隧道；台账授权变了就整套重建，等价于重新配置 Share/Connect，管理员不必重启客户端
            if (!await RunAsync(config, servers, policy, token))
                return;

            policy = null;
        }
    }

    /// <summary>领一次台账策略；失败时按服务端语义给出下次尝试的等待，不让重试打成洪水。</summary>
    private async Task<PeerPolicy?> FetchPolicyAsync(SuiDaoServer[] servers, string credential, CancellationToken token)
    {
        if (Primary(servers) is not { } server)
        {
            logger.LogDebug("P2P 没有可用的 wss 主节点，暂不领取台账授权");
            policyWait = BlockedRetry;
            return null;
        }

        using var directory = new PeerPolicyDirectory(server, credential, logger);
        try
        {
            var policy = await directory.FetchAsync(token);
            policyWait = directory.RefreshAfter;
            return policy;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            policyWait = TimeSpan.Zero;
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            policyWait = directory.RefreshAfter;
            logger.LogDebug("领取 P2P 授权策略异常：{Message}", ex.Message);
            return null;
        }
    }

    /// <summary>组网目录与授权策略都只向第一个可用的 wss 协调节点领取。</summary>
    private static SuiDaoServer? Primary(SuiDaoServer[] servers) => servers.FirstOrDefault(x => x != null
        && !string.IsNullOrWhiteSpace(x.ServerAddr)
        && string.Equals(x.Protocol, "wss", StringComparison.OrdinalIgnoreCase));

    /// <summary>按当前配置与台账策略跑一轮 P2P 隧道。返回 true 表示授权变了，需要整套重建。</summary>
    private async Task<bool> RunAsync(DefaultClientConfig config, SuiDaoServer[] servers, PeerPolicy? policy,
        CancellationToken token, Action<PeerNetworkRoster?, string?>? status = null)
    {
        var peer = config.P2P;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (PeerInvites.IsInvite(config.Token))
        {
            var remaining = PeerInvites.ReadExpiry(config.Token) - DateTimeOffset.UtcNow;
            if (remaining is not { } duration || duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(PeerInvites.MaxMinutes + 1))
            {
                logger.LogWarning("P2P 测试邀请无效或已过期");
                return false;
            }
            lifetime.CancelAfter(duration);
        }

        var services = peer.GetServices();
        var visitors = peer.GetVisitors();
        var socks5 = peer.Socks5;
        var exits = peer.Socks5 != 0 ? PeerSocks5.ResolveExits(peer, visitors) : [];
        if (policy != null)
            (services, exits, socks5) = ApplyLedger(policy, services, exits, socks5);
        // 台账说了算时，「还没授权」就等于没有出口：既不判非法也不开监听，等复检拿到授权再整套重建
        if (peer.Enrolled && socks5 != 0 && exits.Length == 0)
            socks5 = 0;
        Validate(config, servers, services, visitors, exits, socks5);
        discoveryNodes = servers;
        if (peer.EnableDirect)
        {
            if (peer.EnableUdpDirect)
            {
                try { udp = new PeerUdpHub(peer.DirectUdpPort); }
                catch (SocketException ex) { logger.LogWarning("P2P UDP 端口无法绑定 Socket错误={SocketError}", ex.SocketErrorCode); }
            }
            tcp = new PeerTcpHub(peer.DirectTcpPort, logger);
            if (peer.DirectTcpEndpoint != null)
                tcpEndpoint = IPEndPoint.Parse(peer.DirectTcpEndpoint);
        }
        await using var udpLifetime = udp;
        await using var tcpLifetime = tcp;
        var direct = udp != null || tcp != null;
        if (udp != null && peer.AutoMapPort)
            gateway = new PeerGatewayMapper(udp.Port, logger, token);
        await using var gatewayLifetime = gateway;

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 每个「提供端/服务」只维护一条通道：连接器建一次，本机监听端口和 SOCKS5 出口在同一条路上开流
        var channels = new Dictionary<string, PeerChannel>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in visitors.Select(visitor => (visitor.Provider, visitor.Service))
                     .Concat(exits.Select(exit => (exit.Provider, exit.Service))))
            channels[PeerChannel.Key(target.Provider, target.Service)] =
                new PeerChannel(target.Provider, target.Service, servers.Length);

        var tasks = servers.SelectMany((server, index) => services.Select(service =>
                RunProviderAsync(config, server, service, direct, index, lifetime.Token)))
            .Concat(channels.Values.SelectMany(channel => servers.Select((server, index) =>
                MaintainVisitorAsync(config, server, channel, direct, index, lifetime.Token))))
            .Concat(visitors.Select(visitor => RunVisitorAsync(config,
                channels[PeerChannel.Key(visitor.Provider, visitor.Service)], visitor, lifetime.Token)))
            .Concat(socks5 != 0
                ? new[] { RunSocks5Async(config, socks5, peer.Socks5 != 0, exits, channels, lifetime.Token) }
                : [])
            .Concat(peer.EnableL3 ? new[] { RunL3Async(config, servers, direct, lifetime.Token, status: status) } : [])
            .Concat(policy != null && Primary(servers) is { } node
                ? new[] { WatchLedgerAsync(config, node, policy, changed, lifetime.Token) }
                : [])
            .ToArray();
        // changed.Task 只用来唤醒这一轮，不进 tasks：finally 里的 WhenAll 要等的是真正的隧道任务
        try { await await Task.WhenAny([.. tasks, changed.Task]); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            if (!token.IsCancellationRequested)
                logger.LogInformation("P2P 测试邀请已过期，已停止测试隧道");
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (!changed.Task.IsCompleted || token.IsCancellationRequested)
            return false;

        logger.LogInformation("台账授权已变更，按新策略重建 P2P 通道");
        return true;
    }

    /// <summary>
    /// 轮询台账授权，内容变了就通知上层整套重建。轮询周期由服务端按本机有没有授权决定
    /// （闲置设备放宽到分钟级），新加的授权最多一分钟就能自己长出来，不用重启客户端。
    /// </summary>
    private async Task WatchLedgerAsync(DefaultClientConfig config, SuiDaoServer server, PeerPolicy current,
        TaskCompletionSource changed, CancellationToken token)
    {
        using var directory = new PeerPolicyDirectory(server, config.Token, logger);
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(directory.RefreshAfter, token);
            var policy = await directory.FetchAsync(token);
            logger.LogDebug("P2P 台账授权复检：提供 {Serve} 条、可访问 {Reach} 条，{Wait} 秒后再问",
                policy?.Serve.Length ?? -1, policy?.Reach.Length ?? -1, directory.RefreshAfter.TotalSeconds);
            if (policy != null && !SameLedger(current, policy))
                changed.TrySetResult();
        }
    }

    /// <summary>两份策略是否等价：只看与本机相关的授权条目，顺序无关。</summary>
    private static bool SameLedger(PeerPolicy left, PeerPolicy right)
        => string.Equals(left.Self, right.Self, StringComparison.OrdinalIgnoreCase)
            && SameEntries(left.Serve, right.Serve) && SameEntries(left.Reach, right.Reach);

    private static bool SameEntries(PeerPolicyEntry[] left, PeerPolicyEntry[] right)
        => left.Length == right.Length && left.All(entry => Array.Find(right, x =>
            string.Equals(x.Peer, entry.Peer, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Ports, entry.Ports, StringComparison.Ordinal)) != null);

    /// <summary>
    /// 台账授权翻译成端点：Serve 变成提供端服务（同一服务名下按端口段分组，各自带自己的访客名单），
    /// Reach 变成 SOCKS5 出口。手工写过的 Share/Connect 照样保留，两边取并集。
    /// </summary>
    private static (PeerServiceOptions[] Services, PeerSocks5.Exit[] Exits, int Socks5) ApplyLedger(
        PeerPolicy policy, PeerServiceOptions[] services, PeerSocks5.Exit[] exits, int socks5)
    {
        var serve = policy.Serve
            .Where(x => PeerProtocol.IsName(x.Peer) && PeerPortPolicy.Parse(x.Ports) != null)
            .GroupBy(x => x.Ports, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PeerServiceOptions
            {
                Name = PeerProtocol.GrantService,
                Ports = group.Key,
                AllowVisitors = [.. group.Select(x => x.Peer).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxLedgerVisitors)],
            });

        var reach = policy.Reach.Where(x => PeerProtocol.IsName(x.Peer))
            .Select(x => new PeerSocks5.Exit(x.Peer, PeerProtocol.GrantService))
            .Distinct()
            .Take(PeerSocks5.MaxExits)
            .ToArray();

        if (socks5 == 0 && reach.Length != 0)
            socks5 = DefaultSocks5Port;

        return (services.Concat(serve).ToArray(), exits.Concat(reach).Distinct().ToArray(), socks5);
    }

    private static void Validate(DefaultClientConfig config, SuiDaoServer[] servers,
        PeerServiceOptions[] services, PeerVisitorOptions[] visitors, PeerSocks5.Exit[] exits, int socks5)
    {
        var peer = config.P2P;
        if (servers.Length > 4 || servers.Any(server => server == null
            || !string.Equals(server.Protocol, "wss", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(server.ServerAddr) || !PeerProtocol.IsPort(server.ServerPort)
            || server.P2PDiscoveryPort is < 0 or > 65535)
            || string.IsNullOrWhiteSpace(config.Token)
            || servers.Select(server => (server.ServerAddr.ToUpperInvariant(), server.ServerPort)).Distinct().Count() != servers.Length)
            throw new InvalidOperationException("P2P 要求 WSS 服务端和独立客户端 Token");

        // 台账授权会为同一服务名生成多条不同端口段的条目（服务端把同名槽位取并集），
        // 所以唯一性按「服务名 + 端口 + 名单」判定，而不是只看名字
        if (services.Length * servers.Length > 64
            || services.Select(service => (service.Name, service.Ports ?? service.LocalPort.ToString(),
                string.Join(',', service.AllowVisitors))).Distinct().Count() != services.Length
            || services.Any(service => !PeerProtocol.IsName(service.Name) || !HasPorts(service)
                || string.IsNullOrWhiteSpace(service.LocalHost) || service.AllowVisitors.Length is 0 or > 60
                || !service.AllowVisitors.All(PeerProtocol.IsName)))
            throw new InvalidOperationException("P2P Services/Share 的服务名称、端口或访客名单无效");

        if (visitors.Any(visitor => !PeerProtocol.IsName(visitor.Provider) || !PeerProtocol.IsName(visitor.Service)
            || !PeerProtocol.IsPort(visitor.ListenPort) || visitor.RemotePort != 0 && !PeerProtocol.IsPort(visitor.RemotePort)
            || !IPAddress.TryParse(visitor.ListenAddress, out var address)
            || !IPAddress.IsLoopback(NetUtil.Unmap(address)!)))
            throw new InvalidOperationException("P2P Visitors/Connect 要求有效的服务名、主体、端口和本机回环监听地址");

        // 出口数为空说明既没写 Socks5Via/Connect，云端也没给它授权，SOCKS5 无从指向
        if (socks5 is < 0 or > 65535 || socks5 != 0 && (exits.Length is 0 or > PeerSocks5.MaxExits
                || exits.Length * servers.Length > 64))
            throw new InvalidOperationException(
                $"P2P Socks5 需要 1–{PeerSocks5.MaxExits} 个出口（Socks5Via、Connect 或云端授权），且出口数乘以节点数不超过 64");

        if (peer.StunServers.Length > 8 || peer.StunServers.Any(server =>
            !server.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) || server.Length > 256 || server.Contains('\0')))
            throw new InvalidOperationException("P2P StunServers 最多接受 8 个 stun: URI");

        if (peer.DirectUdpPort != 0 && peer.DirectUdpPort is <= 1024 or > 65535)
            throw new InvalidOperationException("P2P DirectUdpPort 必须为 0 或处于 1025–65535");

        if (peer.DirectTcpPort is < 0 or > 65535
            || peer.DirectTcpEndpoint != null && (peer.DirectTcpPort == 0
                || !IPEndPoint.TryParse(peer.DirectTcpEndpoint, out var endpoint) || endpoint.Port == 0
                || !PeerUdpHub.IsCandidate(endpoint.Address)))
            throw new InvalidOperationException("P2P DirectTcpEndpoint 要求有效的 IP:端口和非零 DirectTcpPort");
    }

    /// <summary>要么固定一个 LocalPort，要么给出一段访客可选的 Ports 白名单。</summary>
    private static bool HasPorts(PeerServiceOptions service)
        => service.Ports is null ? PeerProtocol.IsPort(service.LocalPort) : PeerPortPolicy.Parse(service.Ports) != null;

    private async Task RunProviderAsync(DefaultClientConfig config, SuiDaoServer server, PeerServiceOptions service, bool direct,
        int index, CancellationToken token)
    {
        var sessions = new HashSet<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                await providerSessions.WaitAsync(token);
                ClientWebSocket? socket = null;
                var transferred = false;
                try
                {
                    socket = await ConnectAsync(server, config.Token, service.Name, null, service.AllowVisitors, direct, token);
                    var mode = await PeerProtocol.ReceiveTextAsync(socket, token);
                    if (mode is "direct" or "relay")
                    {
                        sessions.RemoveWhere(task => task.IsCompleted);
                        sessions.Add(RunProviderSessionAsync(socket, service, config.P2P, mode == "direct", index, token));
                        transferred = true;
                        continue;
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "P2P 服务 {Service} 注册中断", service.Name);
                }
                finally
                {
                    if (!transferred)
                    {
                        socket?.Dispose();
                        providerSessions.Release();
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        finally { await Task.WhenAll(sessions); }
    }

    private async Task RunProviderSessionAsync(ClientWebSocket socket, PeerServiceOptions service,
        PeerOptions options, bool direct, int index, CancellationToken token)
    {
        using (socket)
        {
            try { await RunSessionAsync(socket, options, service.Name, direct, service, null, null, index, token); }
            catch (Exception ex) { logger.LogDebug(ex, "P2P 服务 {Service} 会话结束", service.Name); }
            finally { providerSessions.Release(); }
        }
    }

    private async Task RunVisitorAsync(DefaultClientConfig config, PeerChannel channel, PeerVisitorOptions visitor,
        CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var address = NetUtil.Unmap(IPAddress.Parse(visitor.ListenAddress))!;
        using var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(address, visitor.ListenPort));
        listener.Listen(128);
        logger.LogInformation("P2P 访客 {Provider}/{Service} 在 {Address}:{Port} 监听",
            visitor.Provider, visitor.Service, visitor.ListenAddress, visitor.ListenPort);
        var target = NewTarget(visitor.RemotePort);
        var active = new HashSet<Task>();
        using var permits = new SemaphoreSlim(256);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await permits.WaitAsync(lifetime.Token);
                Socket local;
                try { local = await listener.AcceptAsync(lifetime.Token); }
                catch { permits.Release(); throw; }
                active.RemoveWhere(task => task.IsCompleted);
                active.Add(ForwardVisitorAsync(local, channel.Path, target, permits, config.P2P.LogConnectionPath, lifetime.Token));
            }
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task MaintainVisitorAsync(DefaultClientConfig config, SuiDaoServer server, PeerChannel channel,
        bool direct, int index, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var socket = await ConnectAsync(server, config.Token, channel.Service, channel.Provider, null, direct, token);
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
                handshake.CancelAfter(TimeSpan.FromSeconds(5));
                var mode = await PeerProtocol.ReceiveTextAsync(socket, handshake.Token);
                if (mode is "direct" or "relay")
                    await RunSessionAsync(socket, config.P2P, channel.Name,
                        mode == "direct", null, channel.Path, null, index, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogDebug(ex, "P2P 访客 {Provider}/{Service} 在 {Server}:{Port} 的会话中断",
                    channel.Provider, channel.Service, server.ServerAddr, server.ServerPort);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(500, 1000)), token);
        }
    }

    /// <summary>
    /// L3 组网总控：领取目录、创建虚拟网卡、按成员维护通道，成员表变化时整套重建。
    /// 只要客户端还在跑，本任务就不结束——其他任务结束即停止整个 PeerClient，
    /// 而 L3 建不起来不应该影响已经在用的 Web / TCP 穿透。
    /// </summary>
    private async Task RunL3Async(DefaultClientConfig config, SuiDaoServer[] servers, bool direct, CancellationToken token,
        X509Certificate2? certificate = null, Action<PeerNetworkRoster?, string?>? status = null)
    {
        // 网段和台账是服务端的全局状态，只向主节点领取
        using var directory = new PeerNetworkDirectory(servers[0], config.Token, logger);
        PeerNetworkRoster? roster = null;
        var retry = TimeSpan.FromSeconds(1);
        while (!token.IsCancellationRequested)
        {
            roster ??= await directory.FetchAsync(token);
            if (roster is null)
            {
                // 服务端没开组网时按刻钟轮询，管理员打开后本端能自动跟上；网络故障则退避到分钟级
                status?.Invoke(null, "暂时无法获取私网成员，正在重试。");
                await Task.Delay(certificate is not null ? TimeSpan.FromSeconds(10) : directory.Blocked ? BlockedRetry : retry, token);
                if (!directory.Blocked)
                    retry = TimeSpan.FromSeconds(Math.Min(retry.TotalSeconds * 2, MaxRetrySeconds));
                continue;
            }

            retry = TimeSpan.FromSeconds(1);
            (roster, retry) = await RunNetworkAsync(config, servers, direct, roster, directory, token, certificate, status);
            if (roster is null && certificate is not null)
                await Task.Delay(TimeSpan.FromSeconds(10), token);
        }
    }

    /// <summary>跑一套组网，直到成员表变化或本端停用；返回下一份目录（为 null 时重新领取）和下次尝试前的等待。</summary>
    private async Task<(PeerNetworkRoster? Roster, TimeSpan Delay)> RunNetworkAsync(DefaultClientConfig config,
        SuiDaoServer[] servers, bool direct, PeerNetworkRoster roster, PeerNetworkDirectory directory, CancellationToken token,
        X509Certificate2? certificate, Action<PeerNetworkRoster?, string?>? status)
    {
        // 默认隔离：成员表里只有自己时不建网卡，免得这台机器凭空多出网段路由。
        // 台账里加上授权后，下一轮领取目录就会带上成员。
        if (certificate is null && !roster.Peers.Any(x => !string.Equals(x.Id, roster.Self, StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogDebug("台账尚未授权本机访问任何组网成员，暂不创建虚拟网卡");
            return (null, DeviceRetry);
        }

        var device = PeerTun.Open(roster, config.P2P, logger, memberRoutes: certificate is not null);
        if (device is null)
        {
            status?.Invoke(roster, "无法启用虚拟网卡（原因见上方提示），处理后会自动重试。");
            return (null, DeviceRetry);
        }

        await using var tun = device;
        await using var network = new PeerNetwork(roster, device, logger);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var changed = new TaskCompletionSource<PeerNetworkRoster?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var members = network.Peers;
        var links = new List<Task>();
        foreach (var peer in members)
        {
            if (certificate is not null)
            {
                var entry = Array.Find(roster.Peers, item => item.Id == peer)!;
                links.Add(MaintainCloudLinkAsync(config, servers[0], entry, certificate, network, udp, lifetime.Token));
                continue;
            }
            if (IsDialer(roster.Self, peer))
            {
                // 每对成员只由编号较小的一侧开流：两侧都开时后到的一条会被当成重复通道丢弃，
                // 结果两边各留一条单向通道，谁都不通
                var channel = new PeerChannel(peer, PeerProtocol.IpService, servers.Length);
                links.AddRange(servers.Select((server, index) =>
                    MaintainVisitorAsync(config, server, channel, direct, index, lifetime.Token)));
                links.Add(MaintainIpChannelAsync(channel.Path, peer, network, config.P2P.LogConnectionPath, lifetime.Token));
            }
            else
            {
                links.AddRange(servers.Select((server, index) =>
                    PublishIpSlotAsync(config, server, peer, network, direct, index, lifetime.Token)));
            }
        }

        links.Add(WatchDirectoryAsync(directory, roster, changed, lifetime.Token, certificate is not null));
        if (config.P2P.L3Dns)
            links.Add(PeerDns.RunAsync(roster, network.VirtualIp, logger, lifetime.Token));
        var pump = network.RunAsync(lifetime.Token);
        try
        {
            status?.Invoke(roster, null);
            logger.LogInformation("P2P 组网已启用：{Device} = {Address}（{Cidr}），成员 {Peers}",
                device.Name, network.VirtualIp, roster.Cidr, members.Length == 0 ? "无" : string.Join(", ", members));
            if (await Task.WhenAny(pump, changed.Task) != changed.Task)
            {
                if (!token.IsCancellationRequested)
                    logger.LogWarning("虚拟网卡 {Device} 已停止收发，稍后重建", device.Name);
                return (null, DeviceRetry);
            }

            return (changed.Task.Result, TimeSpan.FromSeconds(1));
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(links).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>按服务端给出的新鲜度刷新目录，成员表变了就通知上层重建组网。</summary>
    private async Task WatchDirectoryAsync(PeerNetworkDirectory directory, PeerNetworkRoster current,
        TaskCompletionSource<PeerNetworkRoster?> changed, CancellationToken token, bool cloud)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(directory.RefreshAfter, token);
            var roster = await directory.FetchAsync(token);
            if (cloud && roster is null)
            {
                changed.TrySetResult(null);
                return;
            }
            if (roster != null && !SameRoster(current, roster))
            {
                changed.TrySetResult(roster);
                return;
            }
        }
    }

    internal async Task MaintainCloudLinkAsync(DefaultClientConfig config, SuiDaoServer server, PeerNetworkEntry peer,
        X509Certificate2 certificate, PeerNetwork network, PeerUdpHub? hub, CancellationToken token)
    {
        var dialer = IsDialer(network.SelfId, peer.Id);
        var relayNext = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var socket = await ConnectAsync(server, config.Token, PeerProtocol.MeshService,
                    dialer ? peer.Id : null, dialer ? null : [peer.Id],
                    hub is not null && peer.CertificateFingerprint is not null && (!dialer || !relayNext), token);
                using var registration = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (dialer)
                    registration.CancelAfter(TimeSpan.FromSeconds(5));
                var mode = await PeerProtocol.ReceiveTextAsync(socket, registration.Token);
                if (mode == "direct" && hub is not null)
                {
                    relayNext = true;
                    await RunCloudDirectLinkAsync(socket, dialer, peer, certificate, network, hub, server,
                        config.P2P.StunServers, token);
                }
                else if (mode == "relay")
                {
                    relayNext = false;
                    await RunCloudLinkAsync(socket, dialer, peer, certificate, network, token);
                }
            }
            catch (Exception error) when (error is IOException or WebSocketException or AuthenticationException
                or OperationCanceledException or SocketException or CryptographicException or FormatException)
            {
                logger.LogDebug(error, "个人私网到 {Peer} 的连接已断开", peer.Id);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(750, 1500)), token);
        }
    }

    internal async Task RunCloudDirectLinkAsync(ClientWebSocket socket, bool dialer, PeerNetworkEntry peer,
        X509Certificate2 certificate, PeerNetwork network, PeerUdpHub hub, SuiDaoServer server,
        string[] stunServers, CancellationToken token)
    {
        if (peer.CertificateFingerprint is not { } fingerprint)
            throw new IOException("对端组网成员缺少设备证书指纹");

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var signalling = new PeerWebSocket(socket);
        var control = new PeerDirectControl(dialer);
        var signals = signalling.RunAsync(control.Receive, lifetime.Token);
        var directLink = EstablishAsync();
        try { await await Task.WhenAny(signals, directLink); }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(signals, directLink).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task EstablishAsync()
        {
            using var start = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            start.CancelAfter(TimeSpan.FromSeconds(5));
            if (dialer)
                await RunAttemptAsync(control.Start());
            else
                await foreach (var attempt in control.ReadAttemptsAsync(start.Token))
                {
                    await RunAttemptAsync(attempt);
                    break;
                }
        }

        async Task RunAttemptAsync(PeerDirectControl.Attempt attempt)
        {
            var diagnostic = new PeerAttemptLog(logger, "UDP", PeerProtocol.MeshService, dialer, 1, attempt.Generation);
            var authentication = new PeerUdpAuthentication(certificate, fingerprint, IPAddress.Parse(peer.Ip));
            await PeerUdpConnection.RunAsync(hub, attempt, signalling, stunServers, [server], gateway, dialer,
                diagnostic, async (pipe, wire) =>
                {
                    using var link = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    var traffic = RunCloudMuxAsync(pipe, dialer, peer, network, link.Token);
                    try { await await Task.WhenAny(traffic, wire); }
                    finally
                    {
                        link.Cancel();
                        await traffic.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                }, lifetime.Token, lifetime.Token, authentication,
                _ => logger.LogInformation("个人私网到 {Peer} 使用 UDP 直连", peer.Id));
        }
    }

    internal async Task RunCloudLinkAsync(ClientWebSocket socket, bool dialer, PeerNetworkEntry peer,
        X509Certificate2 certificate, PeerNetwork network, CancellationToken token)
    {
        await using var wire = new WebSocketDuplexPipe(socket);
        using var bytes = new DuplexPipeStream(wire.Input, wire.Output, throwOnCancelled: true);
        await using var tls = new SslStream(bytes, leaveInnerStreamOpen: true, (_, remote, _, _) =>
            remote is not null && peer.CertificateFingerprint is not null
            && string.Equals(remote.GetCertHashString(HashAlgorithmName.SHA256), peer.CertificateFingerprint,
                StringComparison.OrdinalIgnoreCase));
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(10));
        if (dialer)
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = peer.Id, ClientCertificates = new X509CertificateCollection { certificate },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, AllowTlsResume = false,
            }, handshake.Token);
        }
        else
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate, ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, AllowTlsResume = false,
            }, handshake.Token);
        }

        var transport = new TlsDuplexPipe(PipeReader.Create(tls, new StreamPipeReaderOptions(leaveOpen: true)),
            PipeWriter.Create(tls, new StreamPipeWriterOptions(leaveOpen: true)));
        logger.LogInformation("个人私网到 {Peer} 使用 WSS 中继", peer.Id);
        await RunCloudMuxAsync(transport, dialer, peer, network, token);
    }

    private async Task RunCloudMuxAsync(IDuplexPipe transport, bool dialer, PeerNetworkEntry peer,
        PeerNetwork network, CancellationToken token)
    {
        await using var mux = new MuxSession(transport, isServer: dialer, logger, dialer ? null : async (stream, target) =>
        {
            await using var incoming = stream;
            if (network.TryAdmit(target, out var source) && source == peer.Id)
                await network.ServeAsync(peer.Id, incoming, incoming.ConnectionClosed);
        });
        var run = mux.RunAsync();
        try
        {
            if (dialer)
            {
                await using var stream = await mux.OpenStreamAsync(network.NewTarget(), token);
                await network.ServeAsync(peer.Id, stream, token);
            }
            else
            {
                await run.WaitAsync(token);
            }
        }
        finally
        {
            await mux.DisposeAsync();
            await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed record TlsDuplexPipe(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    /// <summary>为主动连进来的成员占一个席位：一个席位只服务一个访客，断开后重新排队。</summary>
    private async Task PublishIpSlotAsync(DefaultClientConfig config, SuiDaoServer server, string peerId,
        PeerNetwork network, bool direct, int index, CancellationToken token)
    {
        var sessions = new HashSet<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                await providerSessions.WaitAsync(token);
                ClientWebSocket? socket = null;
                var transferred = false;
                try
                {
                    socket = await ConnectAsync(server, config.Token, PeerProtocol.IpService, null, [peerId], direct, token);
                    var mode = await PeerProtocol.ReceiveTextAsync(socket, token);
                    if (mode is "direct" or "relay")
                    {
                        sessions.RemoveWhere(task => task.IsCompleted);
                        sessions.Add(RunIpSessionAsync(socket, network, config.P2P, mode == "direct", index, token));
                        transferred = true;
                        continue;
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "P2P 组网席位 {Peer} 注册中断", peerId);
                }
                finally
                {
                    if (!transferred)
                    {
                        socket?.Dispose();
                        providerSessions.Release();
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        finally { await Task.WhenAll(sessions); }
    }

    private async Task RunIpSessionAsync(ClientWebSocket socket, PeerNetwork network, PeerOptions options,
        bool direct, int index, CancellationToken token)
    {
        using (socket)
        {
            try { await RunSessionAsync(socket, options, PeerProtocol.IpService, direct, null, null, network, index, token); }
            catch (Exception ex) { logger.LogDebug(ex, "P2P 组网会话结束"); }
            finally { providerSessions.Release(); }
        }
    }

    /// <summary>开一条长驻组网流交给泵；流结束后隔一秒重来，空档里由内核自行重传。</summary>
    private async Task MaintainIpChannelAsync(PeerPath path, string peerId, PeerNetwork network,
        bool logConnectionPath, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            MuxStream? stream = null;
            try
            {
                stream = await OpenVisitorStreamAsync(path, network.NewTarget(), logConnectionPath, token, preferDirect: true);
                if (stream != null)
                    await network.ServeAsync(peerId, stream, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // 会话被拆掉时流可能直接报错，这里只留日志，重连由下面的循环负责
                logger.LogDebug(ex, "P2P 组网到 {Peer} 的通道中断", peerId);
                if (stream != null)
                    await stream.DisposeAsync().AsTask().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
    }

    /// <summary>虚拟地址和成员表都没变就不用重建网卡。</summary>
    private static bool SameRoster(PeerNetworkRoster left, PeerNetworkRoster right)
        => string.Equals(left.Cidr, right.Cidr, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Self, right.Self, StringComparison.OrdinalIgnoreCase)
            && left.Peers.Length == right.Peers.Length
            && left.Peers.All(entry => Array.Find(right.Peers,
                other => string.Equals(other.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) is { } match
                && string.Equals(match.Ip, entry.Ip, StringComparison.OrdinalIgnoreCase)
                && string.Equals(match.CertificateFingerprint, entry.CertificateFingerprint, StringComparison.OrdinalIgnoreCase));

    /// <summary>每对成员固定由编号较小的一侧负责拨组网速流，另一侧只占席位。</summary>
    internal static bool IsDialer(string self, string peer)
        => string.Compare(self, peer, StringComparison.OrdinalIgnoreCase) < 0;

    private async Task RunSocks5Async(DefaultClientConfig config, int port, bool configured, PeerSocks5.Exit[] exits,
        Dictionary<string, PeerChannel> channels, CancellationToken token)
    {
        // 两个回环族都监听，应用填 localhost 不会因为解析到 ::1 而连不上
        var listeners = new List<Task> { RunSocks5ListenerAsync(config, port, configured, IPAddress.Loopback, exits, channels, token) };
        if (Socket.OSSupportsIPv6)
            listeners.Add(RunSocks5ListenerAsync(config, port, configured, IPAddress.IPv6Loopback, exits, channels, token));
        await Task.WhenAll(listeners);
    }

    private async Task RunSocks5ListenerAsync(DefaultClientConfig config, int port, bool configured, IPAddress address,
        PeerSocks5.Exit[] exits, Dictionary<string, PeerChannel> channels, CancellationToken token)
    {
        using var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            listener.Bind(new IPEndPoint(address, port));
        }
        catch (SocketException ex) when (!address.Equals(IPAddress.Loopback))
        {
            // 监听不了 ::1 不算故障，127.0.0.1 已经在工作
            logger.LogDebug("P2P SOCKS5 跳过 {Address} 监听 Socket错误={SocketError}", address, ex.SocketErrorCode);
            return;
        }
        catch (SocketException ex) when (!configured)
        {
            // 端口是台账模式自动选的，被别的代理占用就不开出口，不能连带把隧道也停掉
            logger.LogWarning("P2P SOCKS5 端口 {Port} 已被占用，本机代理出口未启用；要用代理请配置 FastTunnel:P2P:Socks5 换端口", port);
            return;
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException($"P2P SOCKS5 无法监听 {address}:{port}（{ex.SocketErrorCode}）");
        }

        listener.Listen(128);
        if (address.Equals(IPAddress.Loopback))
            logger.LogInformation("P2P SOCKS5 出口已就绪：把代理设为 {Address}:{Port}，目标写 提供端ID.ft:端口",
                address, port);

        var active = new HashSet<Task>();
        using var permits = new SemaphoreSlim(256);
        try
        {
            while (!token.IsCancellationRequested)
            {
                await permits.WaitAsync(token);
                Socket local;
                try { local = await listener.AcceptAsync(token); }
                catch { permits.Release(); throw; }
                active.RemoveWhere(task => task.IsCompleted);
                active.Add(HandleSocks5Async(local, exits, channels, config.P2P.LogConnectionPath, permits, token));
            }
        }
        finally
        {
            await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task HandleSocks5Async(Socket local, PeerSocks5.Exit[] exits, Dictionary<string, PeerChannel> channels,
        bool logConnectionPath, SemaphoreSlim permits, CancellationToken token)
    {
        using (local)
        {
            try
            {
                var (host, port) = await PeerSocks5.ReadRequestAsync(local, token);
                if (!PeerSocks5.TryResolve(host, exits, out var index)
                    || !channels.TryGetValue(PeerChannel.Key(exits[index].Provider, exits[index].Service), out var channel))
                {
                    await PeerSocks5.WriteHostUnreachableAsync(local, token);
                    return;
                }

                MuxStream? stream;
                try { stream = await OpenVisitorStreamAsync(channel.Path, NewTarget(port), logConnectionPath, token); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException && !token.IsCancellationRequested)
                {
                    await PeerSocks5.WriteRefusedAsync(local, token);
                    return;
                }

                if (stream == null)
                {
                    await PeerSocks5.WriteRefusedAsync(local, token);
                    return;
                }

                await PeerSocks5.WriteSuccessAsync(local, token);
                await using (stream)
                    await BridgeAsync(local, stream, token);
            }
            catch (Exception ex) { logger.LogDebug(ex, "P2P SOCKS5 连接结束"); }
            finally { permits.Release(); }
        }
    }

    internal async Task<ClientWebSocket> ConnectAsync(SuiDaoServer server, string credential, string service,
        string? provider, string[]? visitors, bool direct, CancellationToken token)
        => await OpenPeerSocketAsync(server, credential, service, provider, visitors, direct, logger, token);

    internal static async Task<ClientWebSocket> OpenPeerSocketAsync(SuiDaoServer server, string credential, string service,
        string? provider, string[]? visitors, bool direct, ILogger logger, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
            socket.Options.RemoteCertificateValidationCallback = TunnelCertificate.CreateCallback(server, logger);
            var mesh = PeerProtocol.IsCloudService(service);
            socket.Options.SetRequestHeader(mesh ? ProtocolConst.TunnelVersionHeader : ProtocolConst.FASTTUNNEL_VERSION,
                AssemblyUtility.GetVersion().ToString());
            socket.Options.SetRequestHeader(mesh ? ProtocolConst.TunnelTokenHeader : ProtocolConst.FASTTUNNEL_TOKEN, credential);
            socket.Options.SetRequestHeader(mesh ? PeerProtocol.MeshServiceHeader : PeerProtocol.Service, service);
            if (provider != null)
                socket.Options.SetRequestHeader(mesh ? PeerProtocol.MeshProviderHeader : PeerProtocol.Provider, provider);
            if (visitors != null)
                socket.Options.SetRequestHeader(mesh ? PeerProtocol.MeshVisitorsHeader : PeerProtocol.Visitors, string.Join(',', visitors));
            if (direct)
                socket.Options.SetRequestHeader(mesh ? PeerProtocol.MeshDirectHeader : PeerProtocol.Direct, PeerProtocol.DirectVersion);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var uri = new UriBuilder("wss", server.ServerAddr, server.ServerPort, PeerProtocol.Path).Uri;
            await socket.ConnectAsync(uri, timeout.Token);
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private async Task RunSessionAsync(ClientWebSocket socket, PeerOptions options, string serviceName, bool direct,
        PeerServiceOptions? service, PeerPath? path, PeerNetwork? network, int index, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var directLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var transport = new PeerWebSocket(socket);
        // 直连的探测由拨号方发起：提供端和组网被动方都只应答
        var visitor = service is null && network is null;
        var udpControl = direct && udp != null ? new PeerDirectControl(visitor) : null;
        var tcpControl = direct && tcp != null ? new PeerDirectControl(visitor) : null;
        var relay = CreateMux(transport.Pipe, service, network, logger);
        var relayIo = transport.RunAsync(message =>
        {
            if (message.StartsWith('T'))
                tcpControl?.Receive(message[1..]);
            else
                udpControl?.Receive(message);
        }, lifetime.Token);
        var relayMux = relay.RunAsync();
        path?.SetRelay(index, relay, probing: udpControl != null || tcpControl != null);
        logger.LogInformation("P2P WSS 中继已就绪");
        var udpMux = udpControl == null ? Task.CompletedTask
            : MaintainDirectAsync(udpControl, transport, options, serviceName, service, network, path, index, false,
                lifetime.Token, directLifetime.Token);
        var tcpMux = tcpControl == null ? Task.CompletedTask
            : MaintainDirectAsync(tcpControl, transport, options, serviceName, service, network, path, index, true,
                lifetime.Token, directLifetime.Token);
        try { await await Task.WhenAny(relayIo, relayMux); }
        finally
        {
            path?.SetRelay(index, null);
            if (transport.PolicyClosed)
                directLifetime.Cancel();
            else
                directLifetime.CancelAfter(DirectDisconnectGrace);
            lifetime.Cancel();
            await relay.DisposeAsync();
            await Task.WhenAll(relayIo, relayMux, udpMux, tcpMux).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task MaintainDirectAsync(PeerDirectControl control, PeerWebSocket relay,
        PeerOptions options, string serviceName, PeerServiceOptions? service, PeerNetwork? network, PeerPath? path,
        int index, bool useTcp, CancellationToken token, CancellationToken directToken)
    {
        if (service != null || network != null)
        {
            await foreach (var attempt in control.ReadAttemptsAsync(token))
                if (await RunDirectAttemptAsync(attempt, relay, options, serviceName, service, network, null,
                    index, useTcp, token, directToken) == null)
                    return;
            return;
        }

        var delay = 2;
        while (!token.IsCancellationRequested)
        {
            var connected = await RunDirectAttemptAsync(control.Start(), relay, options, serviceName, null,
                network, path, index, useTcp, token, directToken);
            if (connected == null)
                return;
            await Task.Delay(TimeSpan.FromSeconds(delay + Random.Shared.NextDouble()), token);
            delay = connected.Value ? 2 : Math.Min(delay * 2, 30);
        }
    }

    private async Task<bool?> RunDirectAttemptAsync(PeerDirectControl.Attempt attempt, PeerWebSocket relay,
        PeerOptions options, string serviceName, PeerServiceOptions? service, PeerNetwork? network, PeerPath? path,
        int index, bool useTcp, CancellationToken token, CancellationToken directToken)
    {
        var connected = false;
        var transport = useTcp ? "TCP/TLS" : "UDP";
        var diagnostics = new PeerAttemptLog(logger, transport, serviceName, service == null && network == null, index + 1, attempt.Generation);
        try
        {
            if (useTcp)
                await PeerTcpConnection.RunAsync(tcp!, attempt, relay, tcpEndpoint, service == null && network == null,
                    diagnostics, UseTransportAsync, token, directToken);
            else
                await PeerUdpConnection.RunAsync(udp!, attempt, relay, options.StunServers, discoveryNodes, gateway,
                    service == null && network == null, diagnostics, UseTransportAsync, token, directToken);
        }
        catch (PeerPathException ex) when (ex.Reason == "no_tcp_candidates" && !token.IsCancellationRequested)
        {
            diagnostics.Failed(ex);
            return null;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            diagnostics.Failed(ex);
        }
        finally
        {
            attempt.Signals.Writer.TryComplete();
        }
        return connected;

        async Task UseTransportAsync(PeerPipe pipe, Task wire)
        {
            connected = true;
            var mux = CreateMux(pipe, service, network, logger);
            var loop = mux.RunAsync();
            path?.SetDirect(index, useTcp, mux);
            logger.LogInformation("P2P {Transport} 直连已就绪，新 TCP 连接使用直连", transport);
            try { await await Task.WhenAny(wire, loop); }
            finally
            {
                path?.SetDirect(index, useTcp, null);
                await mux.DisposeAsync();
                await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    internal static MuxSession CreateMux(IDuplexPipe transport, PeerServiceOptions? service, PeerNetwork? network, ILogger logger)
    {
        if (service == null && network == null)
            return new MuxSession(transport, isServer: true, logger);

        return new MuxSession(transport, isServer: false, logger, async (stream, target) =>
        {
            if (network != null)
            {
                // 组网速流只认目录里成员自己声明的虚拟地址，认领成功后整条流交给泵
                if (!network.TryAdmit(target, out var peerId))
                {
                    logger.LogWarning("P2P 组网拒绝 {Host} 的通道：地址不在组网目录里", target.Host);
                    await stream.DisposeAsync();
                    return;
                }

                await network.ServeAsync(peerId, stream, stream.ConnectionClosed);
                return;
            }

            await using var mux = stream;
            if (!TryPickPort(service, target, out var port))
            {
                logger.LogWarning("P2P 拒绝访问本机端口 {Port}：不在 Share 放行范围内，或访客端过旧未指定端口", target.Port);
                return;
            }

            using var connect = CancellationTokenSource.CreateLinkedTokenSource(stream.ConnectionClosed);
            connect.CancelAfter(TimeSpan.FromSeconds(5));
            // 主机名只取提供端自己的配置，放开的只有端口；否则一条凭据就能横向扫内网。
            using var socket = await DnsSocketFactory.ConnectAsync(service.LocalHost, port, connect.Token);
            await BridgeAsync(socket, stream, stream.ConnectionClosed);
        });
    }

    /// <summary>这条流该连到提供端的哪个端口。未放行、或旧版访客端只带占位端口时返回 false。</summary>
    internal static bool TryPickPort(PeerServiceOptions service, SwapRequest target, out int port)
    {
        // 没写 Ports 的写法端口固定在 LocalPort，访客说了不算；旧版客户端连端口都不带，也只能按配置连。
        if (service.Ports is null)
        {
            port = service.LocalPort;
            return PeerProtocol.IsPort(port);
        }

        // 写了 Ports（含台账授权）后访客的端口才是目标。单端口授权也不能当成固定端口，
        // 否则访客要 3389 却被送到别的端口，越界与偷换都失去意义。
        port = target.Port;
        return port != PrivateStream.Port && PeerPortPolicy.Parse(service.Ports)?.Allows(port) == true;
    }

    /// <summary>访客开流时带的目标；未写远端端口时保留占位端口，由提供端按自己的 LocalPort 连接。</summary>
    internal static SwapRequest NewTarget(int remotePort) => new()
    {
        Id = PrivateStream.Id,
        Host = PrivateStream.Host,
        Port = remotePort == 0 ? PrivateStream.Port : remotePort,
    };

    private async Task ForwardVisitorAsync(Socket local, PeerPath path, SwapRequest target, SemaphoreSlim permits,
        bool logConnectionPath, CancellationToken token)
    {
        using (local)
        {
            try
            {
                var stream = await OpenVisitorStreamAsync(path, target, logConnectionPath, token);
                if (stream == null)
                    return;
                await using (stream)
                    await BridgeAsync(local, stream, token);
            }
            catch (Exception ex) { logger.LogDebug(ex, "P2P 访客 TCP 连接结束"); }
            finally { permits.Release(); }
        }
    }

    /// <summary>按 UDP 直连 → TCP/TLS 直连 → WSS 中继的顺序开一条流；一条都开不出时返回 null。</summary>
    private async Task<MuxStream?> OpenVisitorStreamAsync(PeerPath path, SwapRequest target,
        bool logConnectionPath, CancellationToken token, bool preferDirect = false)
    {
        var routes = preferDirect ? await path.GetAsync(token, preferDirect: true) : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        routes ??= await path.GetAsync(timeout.Token);
        for (var i = 0; i < routes.Length; i++)
        {
            var route = routes[i];
            using var open = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            if (i < routes.Length - 1)
                open.CancelAfter(TimeSpan.FromMilliseconds(750));

            MuxStream stream;
            try { stream = await route.Session.OpenStreamAsync(target, open.Token); }
            catch (Exception ex) when (i < routes.Length - 1 && !timeout.IsCancellationRequested
                && ex is IOException or OperationCanceledException or InvalidOperationException)
            {
                continue;
            }

            logger.Log(logConnectionPath ? LogLevel.Information : LogLevel.Debug,
                preferDirect ? "P2P L3 通道使用 {Path}" : "P2P TCP 连接使用 {Path}", route.Transport);
            return stream;
        }

        return null;
    }

    internal static async Task BridgeAsync(Socket socket, MuxStream stream, CancellationToken token)
    {
        socket.NoDelay = true;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, stream.ConnectionClosed);
        using var network = new NetworkStream(socket, ownsSocket: false);
        var fromLocal = UploadAsync();
        var toLocal = DownloadAsync();
        try
        {
            await await Task.WhenAny(fromLocal, toLocal);
            await Task.WhenAll(fromLocal, toLocal);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(fromLocal, toLocal).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task UploadAsync()
        {
            await network.CopyToAsync(stream, PeerProtocol.ChunkSize, lifetime.Token);
            await stream.CompleteOutputAsync();
        }

        async Task DownloadAsync()
        {
            await stream.Input.CopyToAsync(network, lifetime.Token);
            socket.Shutdown(SocketShutdown.Send);
        }
    }

    /// <summary>到「提供端/服务」的一条通道：连接器维护 PeerPath，本机监听端口与 SOCKS5 出口共用它。</summary>
    private sealed class PeerChannel(string provider, string service, int servers)
    {
        internal string Provider { get; } = provider;
        internal string Service { get; } = service;
        internal PeerPath Path { get; } = new(servers);
        internal string Name => Key(Provider, Service);

        internal static string Key(string provider, string service) => provider + "/" + service;
    }

    private sealed class PeerPath(int count)
    {
        private readonly object gate = new();
        private readonly MuxSession?[] relays = new MuxSession?[count];
        private readonly MuxSession?[] direct = new MuxSession?[count];
        private readonly MuxSession?[] tcpDirect = new MuxSession?[count];
        private readonly long[] probeUntil = new long[count];
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void SetRelay(int index, MuxSession? session, bool probing = false)
        {
            lock (gate)
            {
                relays[index] = session;
                // UDP 打洞最长 12 秒，给 L3 长连接留出一轮探测时间。
                probeUntil[index] = probing ? Environment.TickCount64 + 12_000 : 0;
                if (session == null)
                {
                    direct[index] = null;
                    tcpDirect[index] = null;
                }
                SignalChange();
            }
        }

        internal void SetDirect(int index, bool useTcp, MuxSession? session)
        {
            lock (gate)
            {
                (useTcp ? tcpDirect : direct)[index] = IsOpen(relays[index]) ? session : null;
                if (session != null)
                    probeUntil[index] = 0;
                SignalChange();
            }
        }

        internal async Task<(MuxSession Session, string Transport)[]> GetAsync(CancellationToken token, bool preferDirect = false)
        {
            while (true)
            {
                Task waiting;
                long delay = 0;
                lock (gate)
                {
                    if (relays.Any(IsOpen))
                    {
                        if (preferDirect && !direct.Any(IsOpen) && !tcpDirect.Any(IsOpen))
                            delay = Enumerable.Range(0, relays.Length).Where(i => IsOpen(relays[i]))
                                .Select(i => probeUntil[i]).DefaultIfEmpty(0).Max() - Environment.TickCount64;
                        var routes = direct.Select(session => (Session: session, Transport: "UDP 直连"))
                            .Concat(tcpDirect.Select(session => (Session: session, Transport: "TCP/TLS 直连")))
                            .Concat(relays.Select(session => (Session: session, Transport: "WSS")))
                            .Where(route => IsOpen(route.Session))
                            .Select(route => (route.Session!, route.Transport)).ToArray();
                        if (delay <= 0 && routes.Length != 0)
                            return routes;
                    }

                    waiting = changed.Task;
                }
                try
                {
                    await waiting.WaitAsync(delay > 0 ? TimeSpan.FromMilliseconds(delay) : Timeout.InfiniteTimeSpan, token);
                }
                catch (TimeoutException) { }
            }
        }

        private void SignalChange()
        {
            changed.TrySetResult();
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static bool IsOpen(MuxSession? session) => session is { IsClosed: false };
    }
}
