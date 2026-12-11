// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Config;
using FastTunnel.Core.Metrics;
using FastTunnel.Core.Models;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Core.Server;

public class FastTunnelServer
{
    public int ConnectedClientCount;
    public readonly IOptionsMonitor<DefaultServerConfig> ServerOption;
    private readonly ILogger<FastTunnelServer> logger;

    /// <summary>封禁黑名单。协议解析要用它判断「映射已摘除但 Host 仍被封」的请求。</summary>
    public BanRegistry? Bans { get; }

    /// <summary>按代理的流量计量与限速。端口转发调度器也通过它挂装饰器。</summary>
    public TrafficMeter? Traffic { get; }

    /// <summary>
    /// 待转发列表
    /// </summary>
    public ConcurrentDictionary<Guid, TaskCompletionSource<(Stream Stream, CancellationTokenSource Token)>> ResponseTasks { get; } = new();

    /// <summary>
    /// 域名路由表：host → 转发成员组。同组同口令的成员聚合进同一容器实现负载均衡，
    /// 无组配置的注册是单成员组，行为与旧版一致。
    /// </summary>
    public ConcurrentDictionary<string, WebHostGroup> WebList { get; private set; } = new();

    public ConcurrentDictionary<int, ForwardInfo<ForwardHandlerArg>> ForwardList { get; private set; }
        = new ConcurrentDictionary<int, ForwardInfo<ForwardHandlerArg>>();

    /// <summary>
    /// 在线客户端列表
    /// </summary>
    public IList<TunnelClient> Clients = new List<TunnelClient>();

    /// <summary>
    /// MuxId → 客户端会话。客户端登录时声明 MuxId，随后用同一个 id 建立 MUX 连接，
    /// 服务端靠这张表把匿名 TCP 连接绑定到已认证的登录会话上。
    /// </summary>
    public ConcurrentDictionary<Guid, TunnelClient> MuxClients { get; } = new();

    /// <summary>
    /// 云 mesh 在线名册：登录并持续心跳（周期性刷新 <c>/p2p/v1/network</c>）的设备在此登记，
    /// 与是否建立隧道控制会话无关。由 <c>FastTunnelClientHandler</c> 在解析云凭据时刷新，
    /// 在线聚合据此把「只登录、没跑隧道」的客户端也计入在线数。
    /// </summary>
    internal CloudMeshDirectory CloudMesh { get; } = new();

    /// <summary>
    /// P2P 中继与共享端口台账。由 <c>FastTunnelClientHandler</c> 在配对/发布时读写，
    /// 在线聚合据此展示每台客户端正在共享的 P2P 端口。
    /// </summary>
    internal PeerBroker Peers { get; } = new();

    /// <summary>客户端上下线可能来自不同连接的任务，列表读写需要串行化。</summary>
    private readonly object clientsLock = new();

    public FastTunnelServer(
        ILogger<FastTunnelServer> logger, IOptionsMonitor<DefaultServerConfig> serverSettings,
        BanRegistry? bans = null, TrafficMeter? traffic = null)
    {
        this.logger = logger;
        ServerOption = serverSettings;
        Bans = bans;
        Traffic = traffic;
    }

    /// <summary>
    /// Host 是否已被封禁。熔断会摘掉 WebList 映射，此时 FastTunelProtocol 靠这个方法
    /// 仍然生成 Feature，GuardMiddleware 才能返回 451 而不是退化成 404。
    /// </summary>
    public bool IsHostBanned(string? host) => Bans?.IsHostBanned(host) ?? false;

    /// <summary>在线会话快照。封禁按 token / host 反查主体时用，避免直接读写非线程安全的列表。</summary>
    public IReadOnlyList<TunnelClient> SnapshotClients()
    {
        lock (clientsLock)
        {
            return Clients.ToArray();
        }
    }

    /// <summary>
    /// 强制断开一个客户端：在线计数、<c>Clients</c> 列表、<c>MuxClients</c> 绑定与映射清理
    /// 统一走幂等的 <see cref="OnClientLogout"/>，随后 Abort 控制面。
    /// <para>
    /// 之所以在此主动回收而不是只 Abort：经反向代理（ingress TLS 终结）接入的会话，
    /// 其 <c>Abort()</c> 触发的收尾回调可能丢失或延迟，旧实现把减计数完全交给被踢会话自己的
    /// <c>finally</c>，一旦回调没跑就会残留 <c>Clients</c> 条目、在线数虚高。幂等守卫保证
    /// 即便被踢会话稍后又跑到自己的 <c>OnClientLogout</c>，也不会二次递减。
    /// </para>
    /// </summary>
    /// <param name="client">要断开的会话。</param>
    /// <param name="reason">写进日志的断链原因（访问阻断 / 同设备重复登录）。</param>
    public void TerminateClient(TunnelClient client, string reason = "访问阻断")
    {
        // 幂等下线：减计数、摘 Clients / MuxClients、清映射只发生一次
        OnClientLogout(client);

        try
        {
            client.webSocket.Abort();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "熔断断开控制面时异常 {RemoteIp}", client.RemoteIpAddress);
        }

        logger.LogWarning("已强制断开客户端 {RemoteIp}（{Reason}）", client.RemoteIpAddress, reason);
    }

    /// <summary>
    /// 登记一条在线会话。
    /// <para>
    /// 顶号键值随凭据类型而变：
    /// <list type="bullet">
    /// <item><b>云凭据且带设备号（mesh）</b>：只在「同租户 + 同 <c>MeshDeviceId</c>」时顶掉旧会话，
    /// 让一台设备重连收敛为单条；<b>不同设备并存</b>——一个账号两个客户端应各自在线。</item>
    /// <item><b>云凭据但无设备号（普通隧道 token）</b>：一律共存，不再按主体互踢。多实例 / 多机器
    /// 用同一 token 曾会被彼此顶下线、在线数在 0/1 抖动，这里是根因所在。</item>
    /// <item><b>非云具名凭据</b>：维持原语义，按 <see cref="TunnelClient.Subject"/> 去重，
    /// 且仅当 <paramref name="enforceSingleSession"/>（来自 <c>EnforceSingleSession</c> 配置）为真时生效。</item>
    /// </list>
    /// </para>
    /// <paramref name="enforceSingleSession"/> 在 clientsLock 内原子地找出应被顶掉的旧会话并返回给调用方去断开——
    /// 两个并发登录不可能同时都认为自己是唯一会话。断链放在锁外执行，避免 Abort 触发的回调重入这把锁。
    /// </summary>
    /// <returns>被顶掉的旧会话；没有则为 null。</returns>
    internal TunnelClient? OnClientLogin(TunnelClient client, bool enforceSingleSession = false)
    {
        TunnelClient? displaced = null;
        lock (clientsLock)
        {
            displaced = FindDisplaceable(client, enforceSingleSession);
            Clients.Add(client);
        }

        Interlocked.Increment(ref ConnectedClientCount);
        logger.LogInformation("客户端连接 {RemoteIp}（主体 {Subject}／设备 {Device}）当前在线数：{Count}",
            client.RemoteIpAddress, client.Subject, client.DeviceId ?? "-", ConnectedClientCount);
        return displaced;
    }

    /// <summary>
    /// 判定新登录应顶掉哪条既有在线会话。见 <see cref="OnClientLogin"/> 的键值规则。
    /// 调用方须持有 <c>clientsLock</c>。
    /// </summary>
    private TunnelClient? FindDisplaceable(TunnelClient client, bool enforceSingleSession)
    {
        if (!client.HasNamedCredential)
        {
            // 旧版共享凭据 / 未认证：无可信主体身份，绝不参与顶号（与历史一致）。
            return null;
        }

        if (client.IsCloudCredential)
        {
            var device = client.DeviceId;
            if (string.IsNullOrEmpty(device))
            {
                // 普通云 token 多设备/多实例：允许共存，不按主体互踢。
                return null;
            }

            return Clients.FirstOrDefault(x =>
                !x.IsOffline
                && !ReferenceEquals(x, client)
                && string.Equals(x.Subject, client.Subject, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.DeviceId, device, StringComparison.Ordinal));
        }

        if (!enforceSingleSession)
        {
            return null;
        }

        return Clients.FirstOrDefault(x =>
            !x.IsOffline
            && !ReferenceEquals(x, client)
            && string.Equals(x.Subject, client.Subject, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 登录消息解析完成后登记 MuxId（此时才知道客户端声明的会话标识）。
    /// </summary>
    internal void RegisterMuxClient(TunnelClient client)
    {
        if (client.MuxId == Guid.Empty)
        {
            return;
        }

        MuxClients.AddOrUpdate(client.MuxId, client, (_, _) => client);
    }

    /// <summary>
    /// 客户端退出：回收在线计数与所有登记。以 <see cref="TunnelClient.ClaimLogoutOnce"/> 保证幂等——
    /// 强制断开与会话自身收尾的 <c>finally</c> 都会调用它，只有第一次真正减计数与摘表，
    /// 避免重复递减把在线数压到实际的 0 以下 / 误显示为 0。
    /// </summary>
    /// <param name="client"></param>
    /// <exception cref="NotImplementedException"></exception>
    internal void OnClientLogout(TunnelClient client)
    {
        if (!client.ClaimLogoutOnce())
        {
            return;
        }

        Interlocked.Decrement(ref ConnectedClientCount);
        logger.LogInformation($"客户端关闭  {client.RemoteIpAddress} 当前在线数：{ConnectedClientCount}");
        lock (clientsLock)
        {
            Clients.Remove(client);
        }

        if (client.MuxId != Guid.Empty)
        {
            MuxClients.TryRemove(client.MuxId, out _);
        }

        client.Logout();
    }

    /// <summary>
    /// 两层在线聚合：一个在线「用户」（云凭据按登录账号 <c>MeshAccountId</c> 归组，其余按
    /// <see cref="TunnelClient.Subject"/>）名下可有多个在线「客户端」会话。既统计已建立隧道控制会话的
    /// 客户端，也并入只在云 mesh 名册里心跳、没跑隧道的登录设备（按设备号去重，不重复计）。
    /// 全部以当前 <see cref="SnapshotClients"/> 快照与 <see cref="CloudMesh"/> 在线成员为准，
    /// 不依赖可能漂移的 <see cref="ConnectedClientCount"/>。
    /// </summary>
    public OnlineSummaryView BuildOnlineSummary()
    {
        var byUser = new Dictionary<string, List<ClientSessionView>>(StringComparer.OrdinalIgnoreCase);
        var clientsOnline = 0;
        var countedDevices = new HashSet<string>(StringComparer.Ordinal);

        // P2P 共享端口：按设备号聚合，供在线视图展示每台客户端正在共享的端口。
        var p2pByDevice = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var (_, deviceId, port) in Peers.SharedPorts())
        {
            if (deviceId.Length == 0)
            {
                continue;
            }

            if (!p2pByDevice.TryGetValue(deviceId, out var ports))
            {
                p2pByDevice[deviceId] = ports = new List<int>();
            }

            if (!ports.Contains(port))
            {
                ports.Add(port);
            }
        }

        // L3 在线成员：设备号 → 虚拟 IP（只有登录并心跳、在 mesh 名册里的设备才算已入网）。
        var meshByDevice = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (deviceId, _, ip) in CloudMesh.OnlineMembers())
        {
            meshByDevice[deviceId] = ip;
        }

        foreach (var client in SnapshotClients())
        {
            if (client.IsOffline)
            {
                continue;
            }

            clientsOnline++;
            var device = client.DeviceId;
            if (device is { Length: > 0 })
            {
                countedDevices.Add(device);
            }

            var user = UserKey(client);
            if (!byUser.TryGetValue(user, out var sessions))
            {
                byUser[user] = sessions = new List<ClientSessionView>();
            }

            sessions.Add(new ClientSessionView(
                device,
                client.RemoteIpAddress?.ToString() ?? string.Empty,
                client.ProtocolVersion,
                BuildServices(device, client, p2pByDevice, meshByDevice)));
        }

        // 并入云 mesh 在线存在：已登录并持续心跳、但没有隧道会话的设备。按设备号去重，
        // 已在隧道会话里数过的设备不再重复计入。
        foreach (var (deviceId, accountId, ip) in CloudMesh.OnlineMembers())
        {
            if (!countedDevices.Add(deviceId))
            {
                continue;
            }

            clientsOnline++;
            if (!byUser.TryGetValue(accountId, out var sessions))
            {
                byUser[accountId] = sessions = new List<ClientSessionView>();
            }

            sessions.Add(new ClientSessionView(deviceId, string.Empty, 0,
                new ClientServiceView([], [], P2pPortsOf(deviceId, p2pByDevice), ip)));
        }

        var users = new OnlineUserView[byUser.Count];
        var i = 0;
        foreach (var (user, sessions) in byUser)
        {
            users[i++] = new OnlineUserView(user, sessions.Count, sessions.ToArray());
        }

        return new OnlineSummaryView(byUser.Count, clientsOnline, users);
    }

    /// <summary>汇总一台在线客户端会话当前打开的服务：Web 站点、端口转发、P2P 共享端口、L3 虚拟 IP。</summary>
    private static ClientServiceView BuildServices(string? device, TunnelClient client,
        Dictionary<string, List<int>> p2pByDevice, Dictionary<string, string> meshByDevice)
    {
        var webs = client.SnapshotWebs();
        var forwards = client.SnapshotForwards();
        var hasDevice = device is { Length: > 0 };
        return new ClientServiceView(
            [.. webs.Select(w => w.Host)],
            [.. forwards.Select(f => new ForwardServiceView(f.RemotePort, f.Protocol, f.LocalIp, f.LocalPort))],
            hasDevice ? P2pPortsOf(device!, p2pByDevice) : [],
            hasDevice && meshByDevice.TryGetValue(device!, out var ip) ? ip : null);
    }

    private static IReadOnlyList<int> P2pPortsOf(string device, Dictionary<string, List<int>> p2pByDevice) =>
        p2pByDevice.TryGetValue(device, out var ports)
            ? [.. ports.Order()]
            : [];

    /// <summary>在线「用户」归组键：云凭据按登录账号（MeshAccountId），其余按主体 Id。</summary>
    private static string UserKey(TunnelClient client) =>
        client.Credential?.CloudGrant?.MeshAccountId is { Length: > 0 } account ? account : client.Subject;

    /// <summary>当前在线「用户」数（不同主体的在线会话数），供 /healthz 与 /metrics 聚合上报。</summary>
    public int CountOnlineUsers() => BuildOnlineSummary().UsersOnline;

    /// <summary>
    /// MUX 连接可能与 LogIn 消息并发到达（客户端拿到登录成功就建连，
    /// 服务端还在处理登录），这里给一个短暂的等待窗口，避免无谓的建连失败。
    /// </summary>
    public async Task<TunnelClient?> WaitMuxClientAsync(Guid muxId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;

        while (true)
        {
            if (MuxClients.TryGetValue(muxId, out var client))
            {
                return client;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return null;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    /// <summary>全部在线映射的成员快照。封禁按 client 反查域名用。</summary>
    public WebInfo[] SnapshotWebs()
    {
        return WebList.Values.SelectMany(g => g.SnapshotMembers()).ToArray();
    }

    internal bool TryGetWebProxyByHost(string host, out WebInfo web)
    {
        web = null!;
        return WebList.TryGetValue(host, out var group)
            && (web = group.PickMember()!) != null;
    }

    /// <summary>
    /// 登记一条域名映射。三种情况：
    /// <list type="bullet">
    /// <item>同组同口令且入口一致 → 并入组做负载均衡（frp loadBalancer.group 语义）；</item>
    /// <item>同客户端重复注册（重连刷新）→ 原地替换成员；</item>
    /// <item>其余冲突（组名/口令不一致、旧版无组的他人在线占用）→ 拒绝，
    /// 杜绝通过 WWW 声明覆盖他人域名或混入别人的组。</item>
    /// </list>
    /// </summary>
    internal bool TryRegisterWeb(string host, WebInfo info, out string reason)
    {
        while (true)
        {
            if (!WebList.TryGetValue(host, out var group))
            {
                var incoming = info.WebConfig?.Group;
                var created = new WebHostGroup(host, incoming, info.WebConfig?.GroupKey);
                if (WebList.TryAdd(host, created))
                {
                    created.Add(info);
                    info.GroupRef = created;
                    reason = string.Empty;
                    return true;
                }

                // 并发下别的线程先建了组，重走合并逻辑
                continue;
            }

            if (!group.CanJoin(info, out reason))
            {
                return false;
            }

            group.Add(info);
            info.GroupRef = group;
            reason = string.Empty;
            return true;
        }
    }

    /// <summary>
    /// 摘除指定成员。按 (host, 实例) 一起比较，避免旧客户端下线时误删同名域名的新归属；
    /// 组内最后一个成员退出时路由条目一并摘除。
    /// 封禁服务也可复用该方法立即撤销路由。
    /// </summary>
    internal void RemoveWeb(WebInfo info)
    {
        if (string.IsNullOrEmpty(info.Host))
        {
            return;
        }

        if (!WebList.TryGetValue(info.Host, out var group))
        {
            return;
        }

        if (group.Remove(info))
        {
            WebList.TryRemove(new KeyValuePair<string, WebHostGroup>(info.Host, group));
        }
    }

    /// <summary>会话下线时一并摘除端口转发记录；监听已由 <see cref="TunnelClient"/> 停止。</summary>
    internal void RemoveForward(ForwardInfo<ForwardHandlerArg> info)
    {
        var port = info.SSHConfig?.RemotePort ?? 0;
        if (port <= 0)
        {
            return;
        }

        ForwardList.TryRemove(new KeyValuePair<int, ForwardInfo<ForwardHandlerArg>>(port, info));
    }
}

/// <summary>一条端口转发服务：公网端口/协议 → 本机地址端口。</summary>
public sealed record ForwardServiceView(int RemotePort, string Protocol, string LocalIp, int LocalPort);

/// <summary>一台在线客户端当前打开的服务清单。</summary>
public sealed record ClientServiceView(
    IReadOnlyList<string> Webs,
    IReadOnlyList<ForwardServiceView> Forwards,
    IReadOnlyList<int> P2pPorts,
    string? L3Address);

/// <summary>单个在线客户端会话的视图（不含 token 明文，只给归属主体/设备/来源与其打开的服务，供运营查看）。</summary>
public sealed record ClientSessionView(string? DeviceId, string RemoteIp, int ProtocolVersion, ClientServiceView Services);

/// <summary>一个在线「用户」（按主体聚合）及其名下在线客户端会话。</summary>
public sealed record OnlineUserView(
    string Subject,
    int Clients,
    IReadOnlyList<ClientSessionView> Sessions);

/// <summary>两层在线聚合结果：在线用户数 + 在线客户端会话总数 + 每个用户的客户端明细。</summary>
public sealed record OnlineSummaryView(
    int UsersOnline,
    int ClientsOnline,
    IReadOnlyList<OnlineUserView> Users);
