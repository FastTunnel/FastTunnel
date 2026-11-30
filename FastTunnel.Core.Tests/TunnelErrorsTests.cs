// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Forwarder;
using FastTunnel.Core.Handlers.Client;
using FastTunnel.Core.Protocol;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastTunnel.Core.Tests;

public class TunnelErrorsTests
{
    [Fact]
    public void DomainNotRegisteredText_含域名工作空间错误码与文档链接()
    {
        var text = TunnelErrors.DomainNotRegisteredText("blog.example.com", "ws-1");

        Assert.Contains("blog.example.com", text);
        Assert.Contains("ws-1", text);
        Assert.Contains(TunnelErrors.DomainNotRegistered, text);
        Assert.Contains(TunnelErrors.DocUrl(TunnelErrors.DomainNotRegistered), text);
        Assert.Contains("控制台", text);
    }

    [Fact]
    public void UpstreamUnavailableText_含目标错误码与修复步骤()
    {
        var text = TunnelErrors.UpstreamUnavailableText("127.0.0.1:8080");

        Assert.Contains("127.0.0.1:8080", text);
        Assert.Contains(TunnelErrors.UpstreamUnavailable, text);
        Assert.Contains(TunnelErrors.DocUrl(TunnelErrors.UpstreamUnavailable), text);
        Assert.Contains("curl", text);
    }

    [Theory]
    [InlineData(TunnelErrors.DomainNotRegistered, true)]
    [InlineData(TunnelErrors.TunnelOffline, false)]
    [InlineData(TunnelErrors.UpstreamUnavailable, false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsFatal_只对启动类错误为真(string? code, bool expected)
        => Assert.Equal(expected, TunnelErrors.IsFatal(code));

    [Fact]
    public async Task LogHandler_致命错误码触发FatalErrorReceived()
    {
        var handler = new LogHandler(NullLogger<LogHandler>.Instance);
        var raised = 0;
        handler.FatalErrorReceived += _ => Interlocked.Increment(ref raised);

        var payload = new LogMessage
        {
            Text = TunnelErrors.DomainNotRegisteredText("blog.example.com", "ws-1"),
            Level = "error",
            Code = TunnelErrors.DomainNotRegistered,
        };
        var payloadJson = JsonSerializer.Serialize(payload, ControlProtocol.JsonOptions);

        await handler.HandlerMsgAsync(null!, payloadJson, CancellationToken.None);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task LogHandler_普通错误日志不触发FatalErrorReceived()
    {
        var handler = new LogHandler(NullLogger<LogHandler>.Instance);
        var raised = 0;
        handler.FatalErrorReceived += _ => Interlocked.Increment(ref raised);

        var payload = new LogMessage { Text = "  HTTP   | 端口已占用", Level = "error" };
        var payloadJson = JsonSerializer.Serialize(payload, ControlProtocol.JsonOptions);
        await handler.HandlerMsgAsync(null!, payloadJson, CancellationToken.None);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void UpstreamUnavailablePage_生成完整502响应且内容长度匹配()
    {
        var response = UpstreamUnavailablePage.RenderHttpResponse("127.0.0.1:8080");
        var text = Encoding.UTF8.GetString(response);

        Assert.StartsWith("HTTP/1.1 502 Bad Gateway\r\n", text);
        Assert.Contains("Content-Type: text/html; charset=utf-8", text);
        Assert.Contains("Cache-Control: no-store", text);
        Assert.Contains(TunnelErrors.UpstreamUnavailable, text);
        Assert.Contains("127.0.0.1:8080", text);

        var separator = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(separator > 0);
        var bodyBytes = Encoding.UTF8.GetByteCount(text[(separator + 4)..]);
        Assert.Contains($"Content-Length: {bodyBytes}", text);
    }

    [Fact]
    public async Task SwapHandler_本地端口无服务时沿隧道写回502错误页()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var output = new MemoryStream();
        var handler = new SwapHandler(NullLogger<SwapHandler>.Instance);

        await handler.BridgeAsync(
            new SwapRequest { Id = "req-1", Host = "127.0.0.1", Port = port, Proto = "tcp" },
            output,
            CancellationToken.None);

        var text = Encoding.UTF8.GetString(output.ToArray());
        Assert.StartsWith("HTTP/1.1 502 Bad Gateway", text);
        Assert.Contains(TunnelErrors.UpstreamUnavailable, text);
        Assert.Contains(port.ToString(), text);
    }
}
