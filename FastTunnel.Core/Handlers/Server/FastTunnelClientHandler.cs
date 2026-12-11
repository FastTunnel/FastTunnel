// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Net;
using System.Net.WebSockets;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Forwarder.Kestrel.MiddleWare;
using FastTunnel.Core.Forwarder.Streams;
using FastTunnel.Core.Models;
using FastTunnel.Core.Models.Massage;
using FastTunnel.Core.Mux;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Security;
using FastTunnel.Core.Server;
using FastTunnel.Core.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Handlers.Server;

public class FastTunnelClientHandler
{
    private readonly ILogger<FastTunnelClientHandler> logger;
    private readonly FastTunnelServer fastTunnelServer;
    private readonly Version serverVersion;
    private readonly ILoginHandler loginHandler;
    private readonly BanRegistry? bans;
    private readonly ClientTokenDirectory? directory;
    private readonly PeerRegistry? registry;
    // P2P 中继与共享端口台账由 FastTunnelServer 统一持有（在线聚合要读它），这里只是转发引用。
    private PeerBroker peers => fastTunnelServer.Peers;
    // 云 mesh 在线名册由 FastTunnelServer 统一持有，供在线聚合读取；这里只是转发引用。
    private CloudMeshDirectory cloudMesh => fastTunnelServer.CloudMesh;

    public FastTunnelClientHandler(
        ILogger<FastTunnelClientHandler> logger, FastTunnelServer fastTunnelServer,
        ILoginHandler loginHandler, BanRegistry? bans = null, ClientTokenDirectory? directory = null,
        PeerRegistry? registry = null)
    {
        this.logger = logger;
        this.fastTunnelServer = fastTunnelServer;
        this.loginHandler = loginHandler;
        this.bans = bans;
        this.directory = directory;
        this.registry = registry;

        serverVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
    }

    public async Task Handle(HttpContext context, Func<Task> next)
    {
        try
        {
            if (context.Request.Path == PeerProtocol.NetworkPath)
            {
                await WriteNetworkRosterAsync(context);
                return;
            }

            if (context.Request.Path == PeerProtocol.CloudPortsPath)
            {
                await WriteCloudPortsAsync(context);
                return;
            }

            if (context.Request.Path == PeerProtocol.PolicyPath)
            {
                await WritePeerPolicyAsync(context);
                return;
            }

            if (context.Request.Path == ProtocolConst.TUNNEL_ROSTER_PATH)
            {
                await WriteTunnelRosterAsync(context);
                return;
            }

            if (context.Request.Path == PeerProtocol.Path && context.WebSockets.IsWebSocketRequest
                && ProtocolConst.TryGetTunnelVersion(context.Request.Headers, out _))
            {
                if (!fastTunnelServer.ServerOption.CurrentValue.EnableP2P)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                if (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() == null)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                var supplied = ProtocolConst.GetTunnelToken(context.Request.Headers);
                PeerIdentity? identity = null;
                var mesh = PeerProtocol.IsCloudService(PeerProtocol.GetService(context.Request.Headers));
                if (mesh)
                {
                    var (_, _, cloud) = await ResolveTunnelCredentialAsync(context);
                    if (cloud?.CloudGrant is { MeshAccountId: { } account, MeshDeviceId: { } device, MeshFingerprint: { } fingerprint } grant)
                    {
                        if (PeerProtocol.TryCloudPort(PeerProtocol.GetService(context.Request.Headers), out _))
                            cloudMesh.Refresh(grant);
                        identity = new PeerIdentity(device, supplied, MeshAccountId: account, MeshFingerprint: fingerprint);
                    }
                }
                else if (PeerInvites.IsInvite(supplied))
                {
                    var key = fastTunnelServer.ServerOption.CurrentValue.P2PInviteKey;
                    if (PeerInvites.Verify(supplied, key, DateTimeOffset.UtcNow) is { } invite)
                        identity = new PeerIdentity(invite.Id, supplied, invite);
                }
                else if (checkToken(context, out _, out var credential) && credential is { IsLegacy: false })
                {
                    identity = new PeerIdentity(credential.Id, credential.Token);
                }

                if (identity == null || !IsPeerAuthorized(identity))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                await peers.RunAsync(context, identity, IsPeerAuthorized, IsPairGranted);
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest
                || !ProtocolConst.TryGetTunnelVersion(context.Request.Headers, out var version))
            {
                await next();
                return;
            };

            // /mux/{muxId}：多路复用数据通道的 WebSocket 承载。
            // 与 TCP 版承载的是同一套 MUX 帧，只是用 HTTP Upgrade 穿防火墙 / 反代。
            if (context.Request.Path.StartsWithSegments(ProtocolConst.MUX_PATH, out var remaining))
            {
                await handleMux(context, remaining);
                return;
            }

            await handleClient(context, version);
        }
        catch (Exception ex) when (IsClientGone(context, ex))
        {
            // 隧道客户端说断就断是常态（进程被杀、登录被拒后立刻退出、反代重启）。
            // 记成错误会让每一次正常退出都刷一条堆栈，真正的故障反而被埋在里面。
            logger.LogDebug(ex, "隧道客户端连接已断开 {RemoteIp}", context.Connection.RemoteIpAddress);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "处理隧道客户端连接异常");
        }
    }

    /// <summary>异常是否只说明「对端没走完关闭流程」——这类断开不需要告警。</summary>
    internal static bool IsClientGone(HttpContext context, Exception error) =>
        context.RequestAborted.IsCancellationRequested
        || error is WebSocketException { WebSocketErrorCode: WebSocketError.ConnectionClosedPrematurely };

    /// <summary>
    /// WebSocket 承载的多路复用数据通道。
    ///
    /// 为什么要有它：TCP 承载要求客户端能直连服务端端口，遇到只放行 HTTP(S) 的网络
    /// （企业出口防火墙、只暴露 443 的反代）就没法用。WebSocket 是一次标准 HTTP Upgrade，
    /// 握手之后承载的仍是同一套 <see cref="MuxSession"/> 帧，能力与 TCP 版完全一致。
    /// </summary>
    private async Task handleMux(HttpContext context, PathString remaining)
    {
        if (!fastTunnelServer.ServerOption.CurrentValue.EnableMux)
        {
            logger.LogWarning("收到 WebSocket 多路复用连接，但服务端未启用多路复用（FastTunnel:EnableMux=false）");
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var (allowed, _, credential) = await ResolveTunnelCredentialAsync(context);
        if (!allowed)
        {
            logger.LogWarning("WebSocket 多路复用连接 Token 校验失败 {RemoteIp}", context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!Guid.TryParse(remaining.Value?.Trim('/'), out var muxId))
        {
            logger.LogWarning("WebSocket 多路复用连接缺少合法的会话标识：{Path}", context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();

        // MUX 连接与 LogIn 消息可能并发到达，给一个短暂等待窗口
        var client = await fastTunnelServer.WaitMuxClientAsync(
            muxId, TimeSpan.FromSeconds(5), context.RequestAborted);

        if (client == null || (client.Credential?.CloudGrant is not null || credential?.CloudGrant is not null)
            && (credential?.CloudGrant is null || client.Credential?.CloudGrant is null
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(credential.Token), Encoding.UTF8.GetBytes(client.Credential.Token))))
        {
            logger.LogWarning("未知的 MUX 会话 {MuxId}（WebSocket），拒绝建立多路复用连接", muxId);
            await webSocket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "unknown session", CancellationToken.None);
            return;
        }

        await using var duplex = new WebSocketDuplexPipe(webSocket);
        var session = new MuxSession(duplex, isServer: true, logger);
        client.AttachMux(session);
        logger.LogInformation("客户端 {RemoteIp} 建立多路复用连接（WebSocket）", client.RemoteIpAddress);

        try
        {
            await session.RunAsync();
        }
        finally
        {
            client.DetachMux(session);
            logger.LogInformation("客户端 {RemoteIp} 多路复用连接已关闭（WebSocket）", client.RemoteIpAddress);
            await session.DisposeAsync();
        }
    }

    private async Task handleClient(HttpContext context, string clientVersion)
    {
        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();

        if (Version.Parse(clientVersion).Major != serverVersion.Major)
        {
            await Close(webSocket, $"客户端版本{clientVersion}与服务端版本{serverVersion}不兼容，请升级。");
            return;
        }

        var (allowed, token, credential) = await ResolveTunnelCredentialAsync(context);
        if (!allowed)
        {
            await Close(webSocket, "Token验证失败");
            return;
        }

        var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
        var log = loggerFactory.CreateLogger<TunnelClient>();

        // 双栈监听下 IPv4 客户端显示为 ::ffff:x.x.x.x，还原成正常写法便于排查
        var remoteIp = NetUtil.Unmap(context.Connection.RemoteIpAddress) ?? IPAddress.None;
        var client = new TunnelClient(webSocket, fastTunnelServer, loginHandler, remoteIp, log);
        client.ConnectionPort = context.Connection.LocalPort;

        // 把命中的凭据与主体挂到会话上：封禁 / 审计 / 带宽统计都按 Subject 归属，
        // 而不是靠可被多人共用的 token 明文反查。
        client.Token = token;
        client.Credential = credential;

        var loggedIn = false;
        try
        {
            // 顶号键值由 OnClientLogin 依凭据类型决定：云凭据按设备去重（不同设备共存、同设备重连顶号），
            // 非云具名凭据沿用 EnforceSingleSession 配置按主体去重。这里只透传配置，不再对云凭据恒开。
            var displaced = fastTunnelServer.OnClientLogin(
                client, fastTunnelServer.ServerOption.CurrentValue.EnforceSingleSession);
            loggedIn = true;

            if (displaced != null)
            {
                logger.LogWarning("主体 {Subject} 同设备重复登录：断开旧会话 {OldIp}，保留新会话 {NewIp}",
                    client.Subject, displaced.RemoteIpAddress, client.RemoteIpAddress);
                fastTunnelServer.TerminateClient(displaced, "同设备重复登录");
            }

            using var clientCts = new CancellationTokenSource();
            var receiving = client.ReviceAsync(clientCts.Token);
            var monitoring = client.MonitorAsync(clientCts.Token);

            // 接收循环或心跳看门狗任一结束，都认为该客户端离线。
            var authorization = credential?.CloudGrant is not null
                ? MonitorCloudGrantAsync(context.RequestServices.GetRequiredService<ICloudTunnelAccess>(), credential, clientCts.Token)
                : null;
            await (authorization is null ? Task.WhenAny(receiving, monitoring) : Task.WhenAny(receiving, monitoring, authorization));
            clientCts.Cancel();
            await AwaitQuietlyAsync(receiving, monitoring);
            if (authorization is not null)
                await AwaitQuietlyAsync(authorization, Task.CompletedTask);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "客户端连接异常结束 {RemoteIp}", context.Connection.RemoteIpAddress);
        }
        finally
        {
            if (loggedIn)
            {
                fastTunnelServer.OnClientLogout(client);
            }
        }
    }

    private async Task<(bool Allowed, string? Token, ClientCredential? Credential)> ResolveTunnelCredentialAsync(HttpContext context)
    {
        var token = ProtocolConst.GetTunnelToken(context.Request.Headers);
        var access = context.RequestServices.GetService<ICloudTunnelAccess>();
        if (!token.StartsWith(ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal))
        {
            var allowed = checkToken(context, out var matched, out var local);
            return (allowed && (access?.RequiresAuthentication != true || matched is not null), matched, local);
        }

        if (access is null || (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() is null)
            || bans?.IsTokenBanned(token) == true)
        {
            return (false, null, null);
        }

        var grant = await access.ResolveAsync(token, context.RequestAborted);
        return grant is null || bans?.IsAccountBanned(grant.TenantId) == true
            || grant.MeshAccountId is { } account && bans?.IsAccountBanned(account) == true
            ? (false, null, null)
            : (true, token, ClientCredential.FromCloud(token, grant));
    }

    private static async Task MonitorCloudGrantAsync(ICloudTunnelAccess access, ClientCredential credential, CancellationToken token)
    {
        var original = credential.CloudGrant!;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(token))
        {
            var current = await access.ResolveAsync(credential.Token, token);
            if (current is null || current.TenantId != original.TenantId || current.MaxEndpoints != original.MaxEndpoints
                || current.BandwidthLimit != original.BandwidthLimit || current.DefaultHost != original.DefaultHost
                || !current.Hosts.SequenceEqual(original.Hosts)
                || !current.Ports.SequenceEqual(original.Ports))
            {
                return;
            }
        }
    }

    private bool IsPeerAuthorized(PeerIdentity identity)
    {
        var options = fastTunnelServer.ServerOption.CurrentValue;
        if (!options.EnableP2P || bans?.IsTokenBanned(identity.Token) == true || bans?.IsAccountBanned(identity.Id) == true)
            return false;
        if (identity.MeshAccountId is { } account)
            return bans?.IsAccountBanned(account) != true && cloudMesh.Contains(identity);
        if (identity.Invite is { } invite)
            return PeerInvites.Verify(identity.Token, options.P2PInviteKey, DateTimeOffset.UtcNow) == invite;
        return directory?.TryFind(identity.Token, out var current) == true
            && current is { IsLegacy: false }
            && string.Equals(current.Id, identity.Id, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 台账授权判定：默认隔离，管理员没在台账里点过允许的一对设备配不上对，
    /// 客户端 <c>Share</c> 名单只是提供端自己的二次收紧。L3 组网额外要求端口覆盖全段——
    /// 三层通道一旦建成就能送到任意端口，按端口授权的设备只放行定向隧道。
    /// 配对时访客要连哪个端口还没送到服务端，端口粒度由提供端按同一份台账把关。
    /// </summary>
    private bool IsPairGranted(PeerIdentity provider, PeerIdentity visitor, string service)
    {
        if (PeerProtocol.IsCloudService(service) || provider.MeshAccountId != null || visitor.MeshAccountId != null)
            return PeerProtocol.IsCloudService(service) && provider.MeshAccountId is { } account
                && account == visitor.MeshAccountId && provider.Id != visitor.Id;

        // 一次性测试邀请在签发时就双边绑定了主体，不占用台账
        if (provider.Invite is not null || visitor.Invite is not null)
            return true;

        // 未注入台账时（例如直接构造本类的测试替身）退化成只看提供端自己声明的名单
        if (registry == null)
            return true;

        // 默认隔离只管入网设备：提供端不在台账里（服务端 Clients 手写的老客户端），继续沿用它上传的名单
        if (!registry.IsEnrolled(provider.Id))
            return true;

        return string.Equals(service, PeerProtocol.IpService, StringComparison.OrdinalIgnoreCase)
            ? registry.AllowsNetwork(provider.Id, visitor.Id)
            : registry.HasGrant(provider.Id, visitor.Id);
    }

    private async Task WriteCloudPortsAsync(HttpContext context)
    {
        if (!fastTunnelServer.ServerOption.CurrentValue.EnableP2P || !HttpMethods.IsGet(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var (_, _, credential) = await ResolveTunnelCredentialAsync(context);
        if (credential?.CloudGrant is not { MeshAccountId: { } account, MeshDeviceId: { } device } grant
            || cloudMesh.Refresh(grant) is null)
        {
            context.Response.StatusCode = credential is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            return;
        }

        var ports = peers.CloudPorts(account, device, IsPeerAuthorized);
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await System.Text.Json.JsonSerializer.SerializeAsync(context.Response.Body, ports,
            AppJsonContext.Default.CloudPeerPortArray, context.RequestAborted);
    }

    /// <summary>
    /// 下发本设备的 P2P 授权策略。客户端拿它自动生成服务与出口，所以「云端改一次授权，
    /// 两端都不用重新配置、不用重启」。只回与本机有关的条目，别人之间的授权不外泄。
    /// </summary>
    private async Task WritePeerPolicyAsync(HttpContext context)
    {
        if (!fastTunnelServer.ServerOption.CurrentValue.EnableP2P || registry == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // 策略里是全网拓扑，与信令同一门槛：必须走 TLS
        if (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() == null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!checkToken(context, out _, out var credential) || credential is not { IsLegacy: false })
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        registry.RefreshFromDisk();
        var policy = new PeerPolicy
        {
            Self = credential.Id,
            Serve = [.. registry.GrantsFrom(credential.Id)
                .Select(x => new PeerPolicyEntry { Peer = x.Peer, Ports = x.Ports })],
            Reach = [.. registry.GrantsTo(credential.Id)
                .Select(x => new PeerPolicyEntry { Peer = x.Peer, Ports = x.Ports })],
        };

        context.Response.ContentType = "application/json; charset=utf-8";
        // 授权改动要尽快生效：有授权的设备 15 秒一轮，一条授权都没有的放宽到一分钟，
        // 免得大批闲置设备一起盯着节点问
        context.Response.Headers.CacheControl =
            $"private, max-age={(policy.Serve.Length + policy.Reach.Length == 0 ? 60 : 15)}";
        await System.Text.Json.JsonSerializer.SerializeAsync(
            context.Response.Body, policy, AppJsonContext.Default.PeerPolicy, context.RequestAborted);
    }

    /// <summary>
    /// 下发本主体的隧道名册（Webs/Forwards）。客户端登录前按 token 领取，自动补齐自己该开的隧道，
    /// 于是「服务端配一次，客户端零手写」。没为该凭据配置名册时回空数组，客户端回退本地配置——
    /// 所以没启用本特性的节点上，行为一字不变。名册只描述这一个主体的隧道，与 P2P 策略同样只走 TLS。
    /// </summary>
    private async Task WriteTunnelRosterAsync(HttpContext context)
    {
        // 名册来自「一户一 token」的主体目录；没启用目录（例如直接构造的测试替身）时这里就是 404
        if (directory == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // 与 P2P 策略同一门槛：名册里是某主体的隧道拓扑，明文通道不回收
        if (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() == null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // 只认得出主体的凭据下发名册：旧版共享 token 没有稳定主体，无法界定该发哪条配置
        if (!checkToken(context, out _, out var credential) || credential is not { IsLegacy: false })
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var roster = new TunnelRoster
        {
            Webs = [.. credential.Webs],
            Forwards = [.. credential.Forwards],
        };

        context.Response.ContentType = "application/json; charset=utf-8";
        // 名册是低频状态：给一个短缓存窗口，管理员改动尽快生效，又不至于让闲置客户端一直追问
        context.Response.Headers.CacheControl = "private, max-age=30";
        await System.Text.Json.JsonSerializer.SerializeAsync(
            context.Response.Body, roster, AppJsonContext.Default.TunnelRoster, context.RequestAborted);
    }

    /// <summary>
    /// L3 组网目录。默认关闭：没开 <c>FastTunnel:P2PNetwork:Enabled</c> 时这里就是 404，
    /// 客户端只会记一条日志，不会创建虚拟网卡。开启用后按入网台账发放虚拟 IP。
    /// </summary>
    private async Task WriteNetworkRosterAsync(HttpContext context)
    {
        var options = fastTunnelServer.ServerOption.CurrentValue;
        var network = options.P2PNetwork;
        if (!options.EnableP2P)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // 目录里是内网拓扑，只走 TLS，与 P2P 信令同一门槛
        if (!context.Request.IsHttps && context.Features.Get<TunnelTlsFeature>() == null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (ProtocolConst.GetTunnelToken(context.Request.Headers).StartsWith(ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal))
        {
            var (_, _, cloud) = await ResolveTunnelCredentialAsync(context);
            if (cloud?.CloudGrant is not { } grant || cloudMesh.Refresh(grant) is not { } meshRoster)
            {
                context.Response.StatusCode = cloud is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
                return;
            }

            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers.CacheControl = $"private, max-age={CloudMeshDirectory.RefreshSeconds}";
            await System.Text.Json.JsonSerializer.SerializeAsync(context.Response.Body, meshRoster,
                AppJsonContext.Default.PeerNetworkRoster, context.RequestAborted);
            return;
        }

        if (network is not { Enabled: true } || registry == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!checkToken(context, out _, out var credential) || credential is not { IsLegacy: false })
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var cidr = PeerNetworkCidr.Parse(network.Cidr);
        if (cidr == null)
        {
            logger.LogWarning("FastTunnel:P2PNetwork:Cidr「{Cidr}」不是可分配的 IPv4 私有网段，组网目录不可用", network.Cidr);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        registry.RefreshFromDisk();
        IReadOnlyList<PeerAddress> members;
        try
        {
            members = registry.RefreshNetwork(cidr);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "组网目录发放地址失败");
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (!members.Any(x => string.Equals(x.Id, credential.Id, StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogWarning("主体 {Id} 不在入网台账里，无法领取虚拟地址", credential.Id);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var roster = new PeerNetworkRoster
        {
            Cidr = cidr.Text,
            Self = credential.Id,
            // 默认隔离：成员表只留「互相授权且端口覆盖全段」的设备。L3 通道一旦建成就能送到任意端口，
            // 比按端口的定向授权宽得多，所以不吃单向授权；单向授权走 L4 隧道即可。
            Peers = [.. members
                .Where(x => string.Equals(x.Id, credential.Id, StringComparison.OrdinalIgnoreCase)
                    || registry.AllowsNetwork(x.Id, credential.Id) && registry.AllowsNetwork(credential.Id, x.Id))
                .Select(x => new PeerNetworkEntry { Id = x.Id, Name = x.Name, Ip = x.Ip })],
        };

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = $"private, max-age={Math.Clamp(network.DirectorySeconds, 10, 3600)}";
        await System.Text.Json.JsonSerializer.SerializeAsync(
            context.Response.Body, roster, AppJsonContext.Default.PeerNetworkRoster, context.RequestAborted);
    }

    private static async Task AwaitQuietlyAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // 连接断开时两条任务都会抛异常，这里统一吞掉
        }
    }

    private static async Task Close(WebSocket webSocket, string reason)
    {
        await webSocket.SendMessageAsync(MessageType.Log, new LogMessage { Text = reason, Level = "error" }, CancellationToken.None);
        await webSocket.CloseAsync(WebSocketCloseStatus.Empty, string.Empty, CancellationToken.None);
        return;
    }

    /// <summary>
    /// 控制面 token 校验。优先走一户一 token 的主体目录；未注入目录时（例如直接构造的测试替身）
    /// 回退到旧版共享 Tokens 校验。封禁判定在两处承载上共用。
    /// </summary>
    private bool checkToken(HttpContext context, out string? matched, out ClientCredential? credential)
    {
        matched = null;
        credential = null;
        var supplied = ProtocolConst.GetTunnelToken(context.Request.Headers);
        if (PeerInvites.IsInvite(supplied) || supplied.StartsWith(ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal))
            return false;

        if (directory != null)
        {
            if (!directory.TryResolve(context, out credential))
            {
                return false;
            }

            matched = credential?.Token;
        }
        else if (!ClientTokenValidator.TryValidate(
                     context, fastTunnelServer.ServerOption.CurrentValue.Tokens, out matched))
        {
            return false;
        }

        // 封禁的凭据不能重新接入：控制面与 WebSocket MUX 承载共用这一处校验
        if (matched != null && bans?.IsTokenBanned(matched) == true)
        {
            logger.LogWarning("已被封禁的凭据尝试接入 {RemoteIp}", context.Connection.RemoteIpAddress);
            matched = null;
            credential = null;
            return false;
        }

        // 入网设备的最后上线时间只在内存里累加，随台账下一次结构性变更一起落盘
        registry?.Touch(credential?.Id);
        return true;
    }
}
