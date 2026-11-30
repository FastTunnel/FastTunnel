// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using System;
using FastTunnel.Core.Client;
using FastTunnel.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Handlers.Client;

public class LogHandler : IClientHandler
{
    private readonly ILogger<LogHandler> _logger;

    /// <summary>Receives decoded messages from the server.</summary>
    public event Action<LogMessage>? MessageReceived;

    /// <summary>
    /// 服务端下发了不可恢复的启动错误（如域名未注册）。CLI 据此以失败码退出，
    /// 不再挂着一条永远没有映射的连接；桌面端仍走 <see cref="MessageReceived"/> 的 Rejected 分支。
    /// </summary>
    public event Action<LogMessage>? FatalErrorReceived;

    public LogHandler(ILogger<LogHandler> logger)
    {
        _logger = logger;
    }

    public async Task HandlerMsgAsync(FastTunnelClient cleint, string msg, CancellationToken cancellationToken)
    {
        var message = new LogMessage { Text = msg };

        // 新版为 {"text":"...","level":"..."}；旧服务端下发的是裸文本，直接透传。
        if (ControlProtocol.IsStructured(msg))
        {
            try
            {
                var payload = System.Text.Json.JsonSerializer.Deserialize<LogMessage>(msg, ControlProtocol.JsonOptions);
                if (payload != null && !string.IsNullOrEmpty(payload.Text))
                {
                    message = payload;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // 结构异常时按原文输出，不影响主流程
            }
        }

        // 一行一条消息是 ngrok 风格的错误块：逐行按级别输出，print 时每行都带 ERROR 前缀，
        // 而不是把多行压成一行让关键信息淹没在日志里。
        var level = message.Level?.ToLowerInvariant();
        foreach (var line in message.Text.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.Length == 0)
            {
                continue;
            }

            switch (level)
            {
                case "error":
                    _logger.LogError("{Message}", text);
                    break;
                case "warn":
                case "warning":
                    _logger.LogWarning("{Message}", text);
                    break;
                default:
                    _logger.LogInformation("{Message}", text);
                    break;
            }
        }

        MessageReceived?.Invoke(message);
        if (TunnelErrors.IsFatal(message.Code))
        {
            FatalErrorReceived?.Invoke(message);
        }
        await Task.CompletedTask;
    }
}
