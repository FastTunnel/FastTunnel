// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Client;
using FastTunnel.Core.Handlers.Client;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace FastTunnel.Client;

/// <summary>
/// ngrok 风格的常驻终端状态面板。只展示客户端真实拿得到的数据：
/// 连接状态、节点、RTT、服务端回显的映射、连接数与日志。没有本地 inspect 面板或
/// HTTP 请求解析能力，就不伪造这两块内容。重定向输出/非交互环境自动退回普通控制台日志。
/// </summary>
internal sealed class StatusDashboard
{
    /// <summary>没有 TTY 时不要抢光标，保持原有日志流（CI、服务、管道场景）。</summary>
    internal static bool Enabled => Environment.UserInteractive && !Console.IsOutputRedirected;

    internal static StatusDashboard? Instance { get; private set; }

    private readonly IConfiguration _configuration;
    private readonly string _version;
    private readonly string _account;
    private readonly string _region;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<(string Level, string Text)> _logs = new();
    private readonly List<string> _mappings = new();
    private readonly object _gate = new();

    private string _status = "connecting";
    private TimeSpan? _latency;
    private long _connectionsTotal;
    private int _connectionsActive;
    private Task? _pump;

    private StatusDashboard(IConfiguration configuration, string version)
    {
        _configuration = configuration;
        _version = version;

        var token = configuration["FastTunnel:Token"] ?? string.Empty;
        _account = token.StartsWith(ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal)
            ? "cloud"
            : "self-hosted";
        var host = configuration["FastTunnel:Server:ServerAddr"] ?? "-";
        var port = configuration["FastTunnel:Server:ServerPort"] ?? "-";
        _region = $"{host}:{port}";
    }

    /// <summary>创建面板并接管终端；调用方需在宿主停止后调用 <see cref="Stop"/>。</summary>
    internal static StatusDashboard? Attach(IServiceProvider services)
    {
        if (!Enabled) return null;

        var dashboard = new StatusDashboard(
            services.GetRequiredService<IConfiguration>(), Cli.VersionText());
        Instance = dashboard;

        var logHandler = services.GetRequiredService<LogHandler>();
        logHandler.MessageReceived += dashboard.OnServerMessage;

        var swap = services.GetRequiredService<SwapHandler>();
        swap.ConnectionStarted += dashboard.OnConnectionStarted;
        swap.ConnectionEnded += dashboard.OnConnectionEnded;

        if (services.GetRequiredService<IFastTunnelClient>() is FastTunnelClient client)
        {
            client.Connected += () => dashboard.SetStatus("online");
            client.Disconnected += () => dashboard.SetStatus("reconnecting");
            client.ConnectionFailed += () => dashboard.SetStatus("offline");
            client.LatencyMeasured += latency => dashboard.SetLatency(latency);
        }

        Console.Clear();
        dashboard._pump = Task.Run(dashboard.RenderLoopAsync);
        return dashboard;
    }

    internal void Stop()
    {
        _stop.Cancel();
        try { _pump?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        if (Instance == this) Instance = null;
    }

    /// <summary>Serilog sink 把原本打到控制台的日志收进面板底部。</summary>
    internal void WriteLog(string level, string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var value = line.TrimEnd('\r');
            if (value.Length == 0) continue;
            _logs.Enqueue((level, value));
        }

        while (_logs.Count > 200 && _logs.TryDequeue(out _)) { }
    }

    private void OnServerMessage(LogMessage message)
    {
        foreach (var line in message.Text.Split('\n'))
        {
            var text = line.Trim();
            var separator = text.IndexOf("=>", StringComparison.Ordinal);
            if (separator < 0) continue;

            var left = text[..separator].Trim();
            var bar = left.IndexOf('|');
            if (bar >= 0) left = left[(bar + 1)..].Trim();
            if (!left.StartsWith("HTTP", StringComparison.OrdinalIgnoreCase)
                && !left.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)
                && !left.StartsWith("UDP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mapping = $"{left} => {text[(separator + 2)..].Trim()}";
            lock (_gate)
            {
                if (!_mappings.Contains(mapping)) _mappings.Add(mapping);
                if (_mappings.Count > 8) _mappings.RemoveAt(0);
            }
        }
    }

    private void OnConnectionStarted()
    {
        Interlocked.Increment(ref _connectionsTotal);
        Interlocked.Increment(ref _connectionsActive);
    }

    private void OnConnectionEnded() => Interlocked.Decrement(ref _connectionsActive);

    private void SetStatus(string status)
    {
        lock (_gate) _status = status;
    }

    private void SetLatency(TimeSpan latency)
    {
        lock (_gate) _latency = latency;
    }

    private async Task RenderLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                Render();
                await Task.Delay(500, _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // 面板是展示层：任何终端异常都不能把隧道进程带下去。
        }
    }

    private void Render()
    {
        var width = SafeWidth();
        var lines = BuildLines();
        try { Console.SetCursorPosition(0, 0); }
        catch (Exception) { return; }

        foreach (var line in lines)
        {
            WriteLine(line.Text, line.Color, width);
        }

        // 残留行（窗口变大后再变小）用空行盖掉。
        for (var i = lines.Count; i < 22; i++)
        {
            WriteLine(string.Empty, null, width);
        }
    }

    private List<(string Text, ConsoleColor? Color)> BuildLines()
    {
        string status;
        TimeSpan? latency;
        string[] mappings;
        lock (_gate)
        {
            status = _status;
            latency = _latency;
            mappings = _mappings.ToArray();
        }

        var lines = new List<(string, ConsoleColor?)>
        {
            ("FastTunnel                                          (Ctrl+C to quit)", null),
            (string.Empty, null),
            (Field("Session Status", status), status == "online" ? ConsoleColor.Green
                : status == "offline" ? ConsoleColor.Red : ConsoleColor.Yellow),
            (Field("Account", _account), null),
            (Field("Version", _version), null),
            (Field("Region", _region), null),
            (Field("Latency", latency.HasValue ? $"{latency.Value.TotalMilliseconds:0}ms" : "-"),
                latency.HasValue && latency.Value.TotalMilliseconds > 500 ? ConsoleColor.Red : null),
            (string.Empty, null),
            ("Forwarding", null),
        };

        if (mappings.Length == 0)
        {
            lines.Add(("  (等待服务端回显公网地址)", ConsoleColor.DarkGray));
        }
        else
        {
            foreach (var mapping in mappings) lines.Add(("  " + mapping, null));
        }

        lines.Add((string.Empty, null));
        lines.Add(("Connections", null));
        lines.Add(("  " + Field("ttl", Interlocked.Read(ref _connectionsTotal).ToString())
                  + Field("opn", Volatile.Read(ref _connectionsActive).ToString()), null));
        lines.Add((string.Empty, null));
        lines.Add(("Tunnel Logs", null));
        lines.Add(("-------------------------", null));

        var logs = _logs.ToArray();
        var start = Math.Max(0, logs.Length - 8);
        for (var i = start; i < logs.Length; i++)
        {
            ConsoleColor? color = logs[i].Level.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                ? ConsoleColor.Red
                : logs[i].Level.Equals("WARNING", StringComparison.OrdinalIgnoreCase)
                    ? ConsoleColor.Yellow
                    : (ConsoleColor?)null;
            lines.Add(("  " + logs[i].Text, color));
        }

        return lines;
    }

    private static string Field(string name, string value) => $"{name,-22} {value}";

    private static void WriteLine(string text, ConsoleColor? color, int width)
    {
        var old = Console.ForegroundColor;
        if (color.HasValue) Console.ForegroundColor = color.Value;
        try
        {
            var padding = width - text.Length - 1;
            Console.WriteLine(padding > 0 ? text + new string(' ', padding) : text);
        }
        finally
        {
            Console.ForegroundColor = old;
        }
    }

    private static int SafeWidth()
    {
        try { return Math.Max(60, Console.WindowWidth); }
        catch (Exception) { return 80; }
    }
}

/// <summary>把 Serilog 输出改写到状态面板，而不是与光标定位互相打架。</summary>
internal sealed class DashboardSink : ILogEventSink
{
    public void Emit(LogEvent logEvent)
    {
        var text = logEvent.RenderMessage();
        if (logEvent.Exception != null) text += "\n" + logEvent.Exception;
        StatusDashboard.Instance?.WriteLog(logEvent.Level.ToString().ToUpperInvariant(), text);
    }
}
