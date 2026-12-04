using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FastTunnel.Core.Config;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.P2P;

/// <summary>A TCP service its owner has shared with their other signed-in devices.</summary>
public sealed record CloudPeerPort(string DeviceId, int Port);

/// <summary>Addresses of an established UDP path and its loopback TCP entry.</summary>
public sealed record CloudPeerConnection(CloudPeerPort Target, IPEndPoint LocalAddress, IPEndPoint RemoteUdpAddress);

/// <summary>Discovers and connects to shared ports independently of the virtual network adapter.</summary>
public sealed class CloudPeerPorts(SuiDaoServer server, string credential, X509Certificate2 certificate, ILogger logger,
    string[]? stunServers = null) : IDisposable
{
    private const int ProviderLimit = 8;
    private readonly HttpClient http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = (_, remote, _, errors) =>
            TunnelCertificate.Validate(remote, errors, server, logger),
    }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string[] stun = stunServers ?? [CloudMeshClient.DefaultStunServer];

    public async Task<CloudPeerPort[]> ListAsync(CancellationToken token)
    {
        using var response = await GetDirectoryAsync(PeerProtocol.CloudPortsPath, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(AppJsonContext.Default.CloudPeerPortArray, token) ?? [];
    }

    /// <summary>Announces this device and returns the other online devices on the same account.</summary>
    public async Task<string[]> DiscoverDevicesAsync(CancellationToken token)
    {
        using var response = await GetDirectoryAsync(PeerProtocol.NetworkPath, token);
        response.EnsureSuccessStatusCode();
        var roster = await response.Content.ReadFromJsonAsync(AppJsonContext.Default.PeerNetworkRoster, token);
        return roster is null ? [] : [.. roster.Peers.Where(peer => peer.Id != roster.Self).Select(peer => peer.Id)];
    }

    private async Task<HttpResponseMessage> GetDirectoryAsync(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new UriBuilder("https", server.ServerAddr, server.ServerPort, path).Uri);
        request.Headers.Add(ProtocolConst.TunnelTokenHeader, credential);
        return await http.SendAsync(request, token);
    }

    public async Task PublishAsync(int port, Action<bool> status, CancellationToken token)
    {
        if (!PeerProtocol.IsPort(port))
            throw new ArgumentOutOfRangeException(nameof(port));

        var service = PeerProtocol.CloudPortService(port);
        var sessions = new HashSet<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                sessions.RemoveWhere(task => task.IsCompleted);
                if (sessions.Count >= ProviderLimit)
                    await Task.WhenAny(sessions).WaitAsync(token);
                ClientWebSocket? socket = null;
                try
                {
                    socket = await OpenAsync(service, null, token);
                    using var registration = CancellationTokenSource.CreateLinkedTokenSource(token);
                    registration.CancelAfter(TimeSpan.FromSeconds(10));
                    if (await PeerProtocol.ReceiveTextAsync(socket, registration.Token) != "published")
                        throw new IOException("协调节点未确认端口共享");
                    status(true);
                    var introduction = await PeerProtocol.ReceiveTextAsync(socket, token);
                    if (introduction is not null)
                    {
                        var peer = ParseIntroduction(introduction);
                        sessions.Add(ServeAsync(socket, port, peer, token));
                        socket = null;
                        continue;
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested
                    && error is IOException or WebSocketException or OperationCanceledException)
                {
                    logger.LogDebug(error, "P2P 端口 {Port} 注册中断，正在重试", port);
                    status(false);
                }
                finally { socket?.Dispose(); }
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        finally { await Task.WhenAll(sessions).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); }
    }

    public Task ConnectAsync(CloudPeerPort target, Action<CloudPeerConnection> onConnected, CancellationToken token) =>
        ConnectAsync(target, 0, onConnected, token);

    /// <summary>Connects with a fixed loopback port, or an automatically assigned port if zero.</summary>
    public Task ConnectAsync(CloudPeerPort target, int localPort, Action<CloudPeerConnection> onConnected, CancellationToken token) =>
        ConnectAsync(target, localPort, onConnected, null, token);

    /// <summary>When a retry callback is supplied, retains the loopback listener across reconnects.</summary>
    public async Task ConnectAsync(CloudPeerPort target, int localPort, Action<CloudPeerConnection> onConnected,
        Action<IPEndPoint, string>? onRetry, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(localPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(localPort, 65535);
        if (!PeerProtocol.IsName(target.DeviceId) || !PeerProtocol.IsPort(target.Port))
            throw new ArgumentException("选择的端口无效", nameof(target));

        var service = PeerProtocol.CloudPortService(target.Port);
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, localPort));
        listener.Listen(128);
        var local = (IPEndPoint)listener.LocalEndPoint!;
        while (true)
        {
            var reason = "UDP 直连已结束。";
            try
            {
                await ConnectOnceAsync();
            }
            catch (Exception error) when (onRetry is not null && !token.IsCancellationRequested &&
                error is IOException or SocketException or WebSocketException or OperationCanceledException)
            {
                reason = error switch
                {
                    IOException => error.Message,
                    OperationCanceledException => "等待协调节点响应超时。",
                    _ => "与协调节点的连接中断。",
                };
                logger.LogDebug(error, "P2P 端口 {Port} 连接中断，将使用同一本机入口重试", target.Port);
            }

            if (onRetry is null)
                return;
            token.ThrowIfCancellationRequested();
            onRetry(local, reason);
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }

        async Task ConnectOnceAsync()
        {
            using var socket = await OpenAsync(service, target.DeviceId, token);
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
            handshake.CancelAfter(TimeSpan.FromSeconds(8));
            var introduction = await PeerProtocol.ReceiveTextAsync(socket, handshake.Token);
            if (introduction is null)
                throw new IOException("对端共享暂未就绪，等待重新登记。");
            var peer = ParseIntroduction(introduction);
            if (peer.Id != target.DeviceId)
                throw new IOException("协调节点返回了不同的目标设备。");
            await RunDirectAsync(socket, target.Port, peer, listener, endpoint =>
                onConnected(new CloudPeerConnection(target, local, endpoint)), token);
        }
    }

    private Task<ClientWebSocket> OpenAsync(string service, string? provider, CancellationToken token) =>
        PeerClient.OpenPeerSocketAsync(server, credential, service, provider, null, direct: false, logger, token);

    private async Task ServeAsync(ClientWebSocket socket, int port, (string Id, string Fingerprint) peer, CancellationToken token)
    {
        using (socket)
        {
            try { await RunDirectAsync(socket, port, peer, null, null, token); }
            catch (Exception error) when (error is IOException or WebSocketException or
                OperationCanceledException or SocketException or CryptographicException or FormatException)
            {
                logger.LogDebug(error, "端口 {Port} 的 P2P 连接已结束", port);
            }
        }
    }

    private async Task RunDirectAsync(ClientWebSocket socket, int port, (string Id, string Fingerprint) peer, Socket? listener,
        Action<IPEndPoint>? connected, CancellationToken token)
    {
        var visitor = listener is not null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var pairDeadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        pairDeadline.CancelAfter(TimeSpan.FromSeconds(18));
        using var relay = new PeerWebSocket(socket);
        await using var udp = new PeerUdpHub(0);
        var controls = new PeerDirectControl(visitor);
        IPEndPoint? remote = null;
        var signalling = relay.RunAsync(controls.Receive, lifetime.Token);
        var direct = RunAttemptAsync();
        try
        {
            var first = await Task.WhenAny(signalling, direct);
            await first;
            if (first == signalling && !token.IsCancellationRequested && connected is not null)
                throw new IOException(relay.PolicyClosed ? "协调节点关闭了会话授权。" :
                    remote is null ? "打洞完成前对端已断开。" : "协调信令已断开，UDP 直连已结束。");
        }
        catch (PeerPathException error)
        {
            throw new IOException("UDP 打洞失败，请检查两端网络是否可直连。", error);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new IOException(remote is null ? "UDP 打洞超时。" : "UDP 直连未收到对端响应，连接超时。", error);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(signalling, direct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task RunAttemptAsync()
        {
            var attempt = visitor ? controls.Start() : await StartAsProviderAsync();
            var diagnostic = new PeerAttemptLog(logger, "UDP", PeerProtocol.CloudPortService(port), visitor, 1, attempt.Generation);
            await PeerUdpConnection.RunAsync(udp, attempt, relay, stun, [server], null, visitor, diagnostic,
                ForwardAsync, lifetime.Token, lifetime.Token,
                new PeerUdpAuthentication(certificate, peer.Fingerprint, CloudMeshDirectory.AddressOf(peer.Id)),
                endpoint => remote = endpoint);
        }

        async Task<PeerDirectControl.Attempt> StartAsProviderAsync()
        {
            await foreach (var attempt in controls.ReadAttemptsAsync(pairDeadline.Token))
                return attempt;
            throw new IOException("对端未发起 UDP 打洞。");
        }

        async Task ForwardAsync(PeerPipe pipe, Task wire)
        {
            await using var mux = PeerClient.CreateMux(pipe, visitor ? null : new PeerServiceOptions { LocalPort = port },
                null, MeshLinkMode.Direct, logger);
            var loop = mux.RunAsync();
            try
            {
                if (listener is null)
                {
                    await await Task.WhenAny(wire, loop);
                }
                else
                {
                    connected?.Invoke(remote!);
                    using var acceptLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    var accept = PeerManualPair.AcceptAsync(listener, mux, acceptLifetime.Token);
                    try { await await Task.WhenAny(wire, loop, accept); }
                    finally
                    {
                        acceptLifetime.Cancel();
                        await accept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                }

                lifetime.Token.ThrowIfCancellationRequested();
                // The UDP pipe can report EOF to MUX just before the transport publishes its exception.
                if (await Task.WhenAny(wire, Task.Delay(250, lifetime.Token)) == wire)
                {
                    await wire;
                    throw new IOException("UDP 传输已结束。");
                }
                throw new IOException("直连的 TCP 转发会话已关闭。");
            }
            finally
            {
                await mux.DisposeAsync();
                await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static (string Id, string Fingerprint) ParseIntroduction(string value)
    {
        var fields = value.Split('\n');
        if (fields is not ["direct", var id, var fingerprint] || !PeerProtocol.IsName(id)
            || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
            throw new IOException("对端的设备身份无效。");
        return (id, fingerprint);
    }

    public void Dispose() => http.Dispose();
}
