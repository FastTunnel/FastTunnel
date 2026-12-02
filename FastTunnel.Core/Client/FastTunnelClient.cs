// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Config;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Handlers.Client;
using FastTunnel.Core.Models;
using FastTunnel.Core.Models.Massage;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Sockets;
using FastTunnel.Core.Tls;
using FastTunnel.Core.Utilitys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Core.Client;

public class FastTunnelClient : IFastTunnelClient
{
    /// <summary>心跳间隔。服务端空闲判定为 90s，可容忍连续两个心跳丢失。</summary>
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    /// <summary>连续这么久没收到服务端任何消息（含 Pong），判定下行假死并重连。</summary>
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(90);

    private ClientWebSocket socket;

    private long _lastReceiveTicks;

    protected readonly ILogger<FastTunnelClient> _logger;
    protected DefaultClientConfig ClientConfig { get; private set; }

    private readonly SwapHandler swapHandler;
    private readonly LogHandler logHandler;
    private readonly MuxClient muxClient;

    /// <summary>
    /// 服务端为该主体下发的隧道名册。登录前按 token 领取；为 null 表示节点没有该能力或本凭据无名册，
    /// 客户端完全沿用本地 <see cref="DefaultClientConfig"/>，既有部署行为不变。
    /// </summary>
    private volatile TunnelRoster? serverRoster;

    /// <summary>上一次领到的名册指纹，用于判断「管理员改了服务端配置」从而触发重登。</summary>
    private string rosterFingerprint = string.Empty;

    /// <summary>下次领取前的等待；领不到时由目录按退避设定，避免空问成洪水。</summary>
    private TimeSpan rosterWait = TimeSpan.FromSeconds(1);

    /// <summary>名册领取与 WebSocket 登录同端口、同 token、同证书规则，整条客户端生命周期复用一份。</summary>
    private TunnelRosterDirectory? rosterDirectory;

    /// <summary>
    /// 本客户端的多路复用标识，登录时上报给服务端，随后用同一个 id 建立 MUX 连接。
    /// </summary>
    public Guid MuxId { get; } = Guid.NewGuid();

    public SuiDaoServer Server { get; protected set; }

    /// <summary>多路复用数据通道的承载方式：tcp / websocket。</summary>
    public string MuxTransport => ClientConfig.MuxTransport;

    /// <summary>登录令牌。MUX 连接同样要带上，否则服务端会拒收。</summary>
    public string Token => ClientConfig.Token;

    /// <summary>Raised after an established control connection ends.</summary>
    public event Action? Disconnected;

    /// <summary>Raised when a connection attempt fails before the next retry.</summary>
    public event Action? ConnectionFailed;

    /// <summary>控制面登录报文已发出，终端状态面板据此显示 online。</summary>
    public event Action? Connected;

    /// <summary>心跳回显测得的端到端延迟。</summary>
    public event Action<TimeSpan>? LatencyMeasured;

    public FastTunnelClient(
        ILogger<FastTunnelClient> logger,
        SwapHandler newCustomerHandler,
        LogHandler logHandler,
        ILoggerFactory loggerFactory,
        IOptionsMonitor<DefaultClientConfig> configuration)
    {
        _logger = logger;
        swapHandler = newCustomerHandler;
        this.logHandler = logHandler;
        ClientConfig = configuration.CurrentValue;
        Server = ClientConfig.Server;
        muxClient = new MuxClient(this, newCustomerHandler, loggerFactory.CreateLogger<MuxClient>());
    }

    /// <summary>
    /// 启动客户端
    /// </summary>
    public virtual async Task StartAsync(CancellationToken cancellationToken)
    {
        if (ClientConfig.P2P is { HasEndpoints: true }
            && ClientConfig.Webs?.Any() != true && ClientConfig.Forwards?.Any() != true)
            return;

        _logger.LogInformation("===== FastTunnel Client Start =====");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // 登录前先领一次服务端名册：拿到就把该主体该开的隧道并入本次声明；
                // 领不到（节点不支持、无下发、明文通道）则名册为空，声明完全回退本地，行为一字不变。
                await RefreshRosterAsync(cancellationToken);

                await loginAsync(cancellationToken);

                using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var receiving = ReceiveServerAsync(connectionCts.Token);
                var heartbeat = HeartbeatLoopAsync(connectionCts.Token);

                // 多路复用连接独立重连，失败不影响控制面；控制面断开时随 connectionCts 一起停止。
                if (ClientConfig.EnableMux)
                {
                    _ = muxClient.RunAsync(connectionCts.Token);
                }

                // 名册复检：管理员改了服务端配置就断开重登，让新增/删除的隧道自动生效，无需重启客户端。
                var rosterWatch = WatchRosterAsync(connectionCts.Token);

                // 任一任务结束（连接断开、心跳失败、收到取消、名册变更）都触发本连接收尾并重连。
                await Task.WhenAny(receiving, heartbeat, rosterWatch);

                connectionCts.Cancel();
                await AwaitQuietlyAsync(receiving, heartbeat, rosterWatch);
                Disconnected?.Invoke();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                ConnectionFailed?.Invoke();
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            }
        }

        _logger.LogInformation("===== FastTunnel Client End =====");
    }

    private async Task loginAsync(CancellationToken cancellationToken)
    {
        var logMsg = GetLoginMsg(cancellationToken);
        if (socket != null)
        {
            socket.Abort();
        }

        // 连接到的目标IP
        socket = new ClientWebSocket();

        // 与数据通道共用同一套证书策略：指纹固定 > 系统 CA > 显式允许不受信（仅开发）
        socket.Options.RemoteCertificateValidationCallback = TunnelCertificate.CreateCallback(Server, _logger);
        var version = AssemblyUtility.GetVersion().ToString();
        socket.Options.SetRequestHeader(FastTunnelConst.FASTTUNNEL_VERSION, version);
        socket.Options.SetRequestHeader(ProtocolConst.TunnelVersionHeader, version);
        socket.Options.SetRequestHeader(FastTunnelConst.FASTTUNNEL_TOKEN, ClientConfig.Token);
        socket.Options.SetRequestHeader(ProtocolConst.TunnelTokenHeader, ClientConfig.Token);
        Interlocked.Exchange(ref _lastReceiveTicks, Environment.TickCount64);

        if (!Server.UseTls)
        {
            _logger.LogWarning("控制通道以明文（ws）方式连接，隧道内容可被中间人读取，建议改用 wss");
        }

        _logger.LogInformation($"正在连接服务端 {Server.ServerAddr}:{Server.ServerPort}");

        // IPv6 字面量需要方括号：[::1]，否则 "wss://::1:1270" 无法解析
        var host = NetUtil.FormatHost(Server.ServerAddr);
        await socket.ConnectAsync(
            new Uri($"{Server.Protocol}://{host}:{Server.ServerPort}"), cancellationToken);

        _logger.LogDebug("连接服务端成功");

        // 登录
        await socket.SendCmdAsync(MessageType.LogIn, logMsg, cancellationToken);
        Connected?.Invoke();
    }

    protected virtual string GetLoginMsg(CancellationToken cancellationToken)
    {
        Server = ClientConfig.Server;
        return new LogInMassage
        {
            Webs = EffectiveWebs(),
            Forwards = EffectiveForwards(),
            ProtocolVersion = ControlProtocol.Version,
            MuxId = ClientConfig.EnableMux ? MuxId : Guid.Empty,
        }.ToJson();
    }

    /// <summary>
    /// 登录前领一次服务端名册并记下下次复检的等待。领不到（节点不支持 / 无下发 / 明文通道）时
    /// 置空名册，声明回退本地；地址非法（没配 Server）时安静跳过，绝不影响控制面连接。
    /// </summary>
    private async Task RefreshRosterAsync(CancellationToken cancellationToken)
    {
        if (!ClientConfig.UseServerTunnelRoster)
            return;

        if (rosterDirectory == null)
        {
            try
            {
                rosterDirectory = new TunnelRosterDirectory(Server, ClientConfig.Token, _logger);
            }
            catch (Exception ex)
            {
                _logger.LogDebug("跳过服务端隧道名册领取：{Message}", ex.Message);
                return;
            }
        }

        ApplyRoster(await rosterDirectory.FetchAsync(cancellationToken));
    }

    private void ApplyRoster(TunnelRoster? roster)
    {
        serverRoster = roster;
        Volatile.Write(ref rosterFingerprint, Fingerprint(roster));
        rosterWait = rosterDirectory?.RefreshAfter ?? rosterWait;
    }

    /// <summary>
    /// 连接存续期间按 <see cref="rosterWait"/> 轮询名册；内容变化即断开当前连接，
    /// 交由外层重连循环带新名册重登——与服务端改一次配置、客户端自动生效的语义对齐。
    /// </summary>
    private async Task WatchRosterAsync(CancellationToken cancellationToken)
    {
        var directory = rosterDirectory;
        if (directory == null)
        {
            // 连目录都建不起来（地址非法）：没有可追踪的服务端配置，静默等待控制面自身的重连
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(rosterWait, cancellationToken);
            var before = Volatile.Read(ref rosterFingerprint);
            ApplyRoster(await directory.FetchAsync(cancellationToken));
            if (!string.Equals(before, Volatile.Read(ref rosterFingerprint), StringComparison.Ordinal))
            {
                _logger.LogInformation("服务端隧道名册已变更，断开重登以应用新配置");
                try
                {
                    socket?.Abort();
                }
                catch (ObjectDisposedException)
                {
                    // 连接正在收尾，重连循环会自然接管
                }

                return;
            }
        }
    }

    /// <summary>本次登录声明的 Webs = 本地配置 ∪ 服务端名册（本地在前，名册补齐缺失项）。</summary>
    private List<WebConfig> EffectiveWebs()
    {
        var result = new List<WebConfig>(ClientConfig.Webs ?? Array.Empty<WebConfig>());
        foreach (var item in serverRoster?.Webs ?? Array.Empty<WebConfig>())
        {
            if (item != null && !result.Any(x => SameWeb(x, item)))
            {
                result.Add(item);
            }
        }

        return result;
    }

    /// <summary>本次登录声明的 Forwards = 本地配置 ∪ 服务端名册，去重口径同 <see cref="EffectiveWebs"/>。</summary>
    private List<ForwardConfig> EffectiveForwards()
    {
        var result = new List<ForwardConfig>(ClientConfig.Forwards ?? Array.Empty<ForwardConfig>());
        foreach (var item in serverRoster?.Forwards ?? Array.Empty<ForwardConfig>())
        {
            if (item != null && !result.Any(x => SameForward(x, item)))
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static bool SameWeb(WebConfig left, WebConfig right)
        => string.Equals(left.SubDomain, right.SubDomain, StringComparison.OrdinalIgnoreCase)
           && string.Equals(left.LocalIp, right.LocalIp, StringComparison.OrdinalIgnoreCase)
           && left.LocalPort == right.LocalPort;

    private static bool SameForward(ForwardConfig left, ForwardConfig right)
        => string.Equals(left.LocalIp, right.LocalIp, StringComparison.OrdinalIgnoreCase)
           && left.LocalPort == right.LocalPort
           && left.RemotePort == right.RemotePort
           && left.Protocol == right.Protocol;

    /// <summary>名册的稳定指纹，仅用于判定「服务端是否改过本主体的隧道」；null 名册返回空串。</summary>
    private static string Fingerprint(TunnelRoster? roster)
    {
        if (roster == null)
        {
            return string.Empty;
        }

        var webs = string.Join(";", (roster.Webs ?? Array.Empty<WebConfig>())
            .Where(x => x != null)
            .Select(x => $"{x.SubDomain}|{x.LocalIp}|{x.LocalPort}|{string.Join(",", x.WWW ?? Array.Empty<string>())}|{x.Group}|{x.GroupKey}"));
        var forwards = string.Join(";", (roster.Forwards ?? Array.Empty<ForwardConfig>())
            .Where(x => x != null)
            .Select(x => $"{x.LocalIp}|{x.LocalPort}|{x.RemotePort}|{x.Protocol}"));
        return $"{webs}#{forwards}";
    }

    /// <summary>
    /// 服务端回显的是客户端 Ping 里的时间戳。TickCount64 会回绕，用 unchecked 差值并只接受
    /// 合理区间；旧服务端回自己的时钟时差值离谱，直接忽略，状态面板显示 "-"。
    /// </summary>
    private void TryMeasureLatency(string payload)
    {
        if (!ControlProtocol.IsStructured(payload)) return;
        try
        {
            var pong = JsonSerializer.Deserialize<HeartbeatMessage>(payload, ControlProtocol.JsonOptions);
            if (pong == null || pong.SentAt <= 0) return;
            var elapsed = unchecked(Environment.TickCount64 - pong.SentAt);
            if (elapsed is >= 0 and < 60_000)
            {
                LatencyMeasured?.Invoke(TimeSpan.FromMilliseconds(elapsed));
            }
        }
        catch (JsonException) { }
    }

    /// <summary>
    /// 定时发送 Ping。发送失败或连接关闭即结束，交由 StartAsync 触发重连，
    /// 避免 NAT 静默回收连接后客户端长时间无感知。
    /// </summary>
    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                // 双向看门狗：能发出 Ping 不代表能收到 Pong，下行假死时靠这层发现。
                var idleMs = Environment.TickCount64 - Interlocked.Read(ref _lastReceiveTicks);
                if (idleMs > ReceiveTimeout.TotalMilliseconds)
                {
                    _logger.LogWarning("控制通道 {Idle}s 未收到服务端消息，断开重连", idleMs / 1000);
                    socket.Abort();
                    return;
                }

                await socket.SendMessageAsync(
                    MessageType.Ping,
                    new HeartbeatMessage { SentAt = Environment.TickCount64 },
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    protected async Task ReceiveServerAsync(CancellationToken cancellationToken)
    {
        var utility = new WebSocketUtility(socket, ProcessLine);
        await utility.ProcessLinesAsync(cancellationToken);
    }

    private void ProcessLine(ReadOnlySequence<byte> line, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _lastReceiveTicks, Environment.TickCount64);
        _ = HandleServerRequestAsync(line, cancellationToken);
    }

    private async Task HandleServerRequestAsync(ReadOnlySequence<byte> line, CancellationToken cancellationToken)
    {
        try
        {
            if (line.Length == 0)
            {
                return;
            }

            var cmd = line.FirstSpan[0];
            var content = Encoding.UTF8.GetString(line.Slice(1));

            switch ((MessageType)cmd)
            {
                case MessageType.SwapMsg:
                case MessageType.Forward:
                    await swapHandler.HandlerMsgAsync(this, content, cancellationToken);
                    break;

                case MessageType.Log:
                    await logHandler.HandlerMsgAsync(this, content, cancellationToken);
                    break;

                case MessageType.Ping:
                    await socket.SendMessageAsync(
                        MessageType.Pong,
                        new HeartbeatMessage { SentAt = Environment.TickCount64 },
                        cancellationToken);
                    break;

                case MessageType.Pong:
                    TryMeasureLatency(content);
                    break;

                default:
                    throw new Exception($"未处理的消息：cmd={cmd}");
            }
        }
        catch (OperationCanceledException)
        {
            // 连接关闭时的正常路径
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[HandleServerRequest Error]");
        }
    }

    private static async Task AwaitQuietlyAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // 断线、取消都是预期路径
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("===== FastTunnel Client Stoping =====");
        if (socket != null)
        {
            socket.Abort();
        }

        rosterDirectory?.Dispose();

        await Task.CompletedTask;
    }
}
