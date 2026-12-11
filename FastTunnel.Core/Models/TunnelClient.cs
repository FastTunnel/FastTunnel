// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Client;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Handlers.Server;
using FastTunnel.Core.Models.Massage;
using FastTunnel.Core.Mux;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Security;
using FastTunnel.Core.Server;
using FastTunnel.Core.Utilitys;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Models;

public class TunnelClient
{
    /// <summary>链路空闲超过该时长判定为假死，主动断开让客户端重连。</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan MonitorInterval = TimeSpan.FromSeconds(15);

    private long _lastActiveTicks;

    public WebSocket webSocket { get; private set; }

    /// <summary>
    /// 服务端端口号
    /// </summary>
    public int ConnectionPort { get; set; }

    /// <summary>
    /// 客户端声明的结构化协议版本；低于 <see cref="ControlProtocol.Version"/> 时按旧版文本下发。
    /// </summary>
    public int ProtocolVersion { get; set; } = ControlProtocol.LegacyVersion;

    /// <summary>
    /// 客户端登录时声明的多路复用会话标识。之后它会带同一个 id 建立一条 MUX 连接，
    /// 服务端据此把这条连接与当前登录会话绑定。
    /// </summary>
    public Guid MuxId { get; set; }

    private MuxSession? muxSession;

    /// <summary>当前生效的多路复用会话，未建立或已断开时为 null（此时回退到旧的回连模式）。</summary>
    public MuxSession? MuxSession => Volatile.Read(ref muxSession);

    /// <summary>是否可以走多路复用数据面。</summary>
    public bool MuxReady => muxSession is { IsClosed: false };

    internal void AttachMux(MuxSession session) => Volatile.Write(ref muxSession, session);

    internal void DetachMux(MuxSession session) => Interlocked.CompareExchange(ref muxSession, null, session);

    private readonly FastTunnelServer fastTunnelServer;
    private readonly ILoginHandler loginHandler;
    private readonly ILogger<TunnelClient> logger;

    public IPAddress RemoteIpAddress { get; private set; }

    /// <summary>
    /// 登录时校验通过的 token（未启用 token 校验时为 null）。
    /// 封禁与审计据此把一次访问定位到具体主体；日志里不要直接打印完整值。
    /// </summary>
    public string? Token { get; internal set; }

    /// <summary>
    /// 校验通过后的主体凭据。一户一 token 下指向 <c>Clients[]</c> 里的那一条；
    /// 旧版共享 Tokens 会得到一个 legacy 凭据；未启用 token 校验时为 null。
    /// </summary>
    public ClientCredential? Credential { get; internal set; }

    /// <summary>
    /// 归属主体 Id（<see cref="Credential"/>.Id，未认证时为 "anonymous"）。
    /// 封禁 / 审计 / 带宽统计统一按这个值聚合，不再依赖可共享的 token 明文。
    /// </summary>
    public string Subject => Credential?.Id ?? "anonymous";

    /// <summary>是否为可强制单会话的具名主体（旧版共享凭据不算）。</summary>
    public bool HasNamedCredential => Credential is { IsLegacy: false };

    /// <summary>是否为云控制面下发的凭据（携带租户授权）。</summary>
    internal bool IsCloudCredential => Credential?.CloudGrant is not null;

    /// <summary>
    /// 设备级标识：仅云 mesh 客户端在授权里带 <c>MeshDeviceId</c>；普通云 token / 旧版凭据为 null。
    /// 单会话强制据此区分「同一台设备重连」（顶号）与「同账号多设备」（共存）。
    /// </summary>
    public string? DeviceId => Credential?.CloudGrant?.MeshDeviceId;

    /// <summary>
    /// 下线幂等守卫：一条登录会话的在线计数与列表登记只允许回收一次。
    /// 强制断开（<c>TerminateClient</c>）与会话自身收尾的 <c>finally</c> 可能都触发登出，
    /// 靠这个标志保证第二次是空操作，既不重复减计数造成漂到 0，也不残留半开会话。
    /// </summary>
    private int loggedOutOnce;

    internal bool ClaimLogoutOnce() => Interlocked.Exchange(ref loggedOutOnce, 1) == 0;

    /// <summary>控制面已登出。域名重连时据此判断旧映射是否可被接管。</summary>
    private volatile bool isOffline;

    public bool IsOffline => isOffline;

    private readonly object mappingsLock = new();
    private readonly List<WebInfo> webInfos = new();
    private readonly List<ForwardInfo<ForwardHandlerArg>> forwardInfos = new();

    public TunnelClient(
        WebSocket webSocket, FastTunnelServer fastTunnelServer,
        ILoginHandler loginHandler, IPAddress remoteIpAddress, ILogger<TunnelClient> logger)
    {
        this.logger = logger;
        this.webSocket = webSocket;
        this.fastTunnelServer = fastTunnelServer;
        this.loginHandler = loginHandler;
        this.RemoteIpAddress = remoteIpAddress;
        this._lastActiveTicks = Environment.TickCount64;
    }

    internal void AddWeb(WebInfo info)
    {
        lock (mappingsLock)
        {
            webInfos.Add(info);
        }
    }

    internal void AddForward(ForwardInfo<ForwardHandlerArg> forwardInfo)
    {
        lock (mappingsLock)
        {
            forwardInfos.Add(forwardInfo);
        }
    }

    internal int MappingCount
    {
        get
        {
            lock (mappingsLock)
                return webInfos.Count + forwardInfos.Count;
        }
    }

    /// <summary>本会话登记的 Web 站点（host + 后端），供在线视图展示「这台客户端开了哪些站点」。</summary>
    internal (string Host, string LocalIp, int LocalPort)[] SnapshotWebs()
    {
        lock (mappingsLock)
            return [.. webInfos.Select(w => (
                w.Host ?? string.Empty, w.WebConfig?.LocalIp ?? string.Empty, w.WebConfig?.LocalPort ?? 0))];
    }

    /// <summary>本会话登记的端口转发，供在线视图展示「这台客户端开了哪些转发」。</summary>
    internal (int RemotePort, string Protocol, string LocalIp, int LocalPort)[] SnapshotForwards()
    {
        lock (mappingsLock)
            return [.. forwardInfos.Select(f => (
                f.SSHConfig?.RemotePort ?? 0, f.SSHConfig?.Protocol.ToString() ?? string.Empty,
                f.SSHConfig?.LocalIp ?? string.Empty, f.SSHConfig?.LocalPort ?? 0))];
    }

    /// <summary>
    /// 本会话当前占用的去重转发端口数，供 MaxPortsPerClient 判定。
    /// 同一端口重新登记（顶替旧监听）时传入 <paramref name="excludingPort"/>，
    /// 避免把要替换的旧条目重复计入。
    /// </summary>
    public int CountForwardPorts(int? excludingPort = null)
    {
        lock (mappingsLock)
        {
            var ports = new HashSet<int>();
            foreach (var item in forwardInfos)
            {
                var port = item.SSHConfig.RemotePort;
                if (port != excludingPort)
                {
                    ports.Add(port);
                }
            }

            return ports.Count;
        }
    }

    /// <summary>
    /// 接收客户端的消息
    /// </summary>
    public async Task ReviceAsync(CancellationToken cancellationToken)
    {
        var utility = new WebSocketUtility(webSocket, ProcessLine);
        await utility.ProcessLinesAsync(cancellationToken);
    }

    /// <summary>
    /// 心跳看门狗。NAT 静默回收连接时 TCP 可能长时间不报错，
    /// 靠应用层活跃时间兜底，避免控制通道假死导致隧道一直不可用。
    /// </summary>
    public async Task MonitorAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(MonitorInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var idleMs = Environment.TickCount64 - Interlocked.Read(ref _lastActiveTicks);
                if (idleMs <= IdleTimeout.TotalMilliseconds)
                {
                    continue;
                }

                logger.LogWarning("客户端 {RemoteIp} 心跳超时 {Idle}s，断开连接", RemoteIpAddress, idleMs / 1000);
                webSocket.Abort();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    private async void ProcessLine(ReadOnlySequence<byte> line, CancellationToken cancellationToken)
    {
        if (line.Length == 0)
        {
            return;
        }

        Interlocked.Exchange(ref _lastActiveTicks, Environment.TickCount64);

        var cmd = Encoding.UTF8.GetString(line);
        await HandleCmdAsync(this, cmd, cancellationToken);
    }

    private async Task<bool> HandleCmdAsync(TunnelClient tunnelClient, string lineCmd, CancellationToken cancellationToken)
    {
        try
        {
            if (lineCmd.Length == 0)
            {
                return false;
            }

            var type = (MessageType)lineCmd[0];
            var payload = lineCmd.Substring(1);

            switch (type)
            {
                case MessageType.LogIn:
                    return await loginHandler.HandlerMsg(fastTunnelServer, tunnelClient, payload, cancellationToken);

                case MessageType.Ping:
                    // 回显客户端的时间戳，客户端才能算端到端 RTT；旧客户端发裸文本时退回服务端时间戳。
                    // 两端 TickCount64 起点不同，绝不能直接用服务端自己的时钟做差值。
                    long pongTicks = Environment.TickCount64;
                    if (ControlProtocol.IsStructured(payload))
                    {
                        try
                        {
                            var ping = JsonSerializer.Deserialize<HeartbeatMessage>(payload, ControlProtocol.JsonOptions);
                            if (ping != null && ping.SentAt > 0) pongTicks = ping.SentAt;
                        }
                        catch (JsonException) { }
                    }
                    await webSocket.SendMessageAsync(
                        MessageType.Pong, new HeartbeatMessage { SentAt = pongTicks }, cancellationToken);
                    return true;

                case MessageType.Pong:
                    return true;

                default:
                    logger.LogDebug("忽略未处理的控制消息 {Type}", type);
                    return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"处理客户端消息失败：cmd={lineCmd} {ex}");
            return false;
        }
    }

    internal void Logout()
    {
        // 先标记离线：退出流程与新会话登录可能并发，旧映射不能继续挡住同名域名
        isOffline = true;

        WebInfo[] webs;
        ForwardInfo<ForwardHandlerArg>[] forwards;
        lock (mappingsLock)
        {
            webs = webInfos.ToArray();
            forwards = forwardInfos.ToArray();
        }

        // 必须在这里按 (host, 实例) 精确摘除路由表，否则重连会被判成「域名已被占用」。
        // 旧的 WebInfo.LogOut() 是空实现，已删除；会话级清理只此一处。
        foreach (var web in webs)
        {
            fastTunnelServer.RemoveWeb(web);
        }

        // 控制面断开后，多路复用连接即使还没察觉也应主动收掉，避免残留半开连接
        var mux = Interlocked.Exchange(ref muxSession, null);
        if (mux != null)
        {
            _ = DisposeMuxAsync(mux);
        }

        // forward监听终止，并摘除路由表里的转发记录
        foreach (var item in forwards)
        {
            try
            {
                item.Listener.Stop();
            }
            catch { }

            fastTunnelServer.RemoveForward(item);
        }

        try
        {
            if (webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                _ = webSocket.CloseAsync(WebSocketCloseStatus.Empty, "", CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
            // 已被 Abort 或对端先关闭，忽略
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
            // 尚未建立连接的 WebSocket（含测试替身）调用 CloseAsync 会抛此异常，不影响清理
        }
    }

    private static async Task DisposeMuxAsync(MuxSession mux)
    {
        try
        {
            await mux.DisposeAsync();
        }
        catch
        {
            // 关闭失败不影响登出流程
        }
    }
}
