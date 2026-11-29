// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Net.WebSockets;
using System.Threading;
using FastTunnel.Core.Handlers.Server;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 隧道客户端连接出错时的分界：对端消失 vs 服务端故障。判错方向的代价不对称——
/// 把正常退出记成错误，客户端每关一次窗就刷一条堆栈，真正的故障反而埋在噪声里。
/// </summary>
public class ClientDisconnectClassificationTests
{
    private static DefaultHttpContext Aborted()
    {
        var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        return new DefaultHttpContext { RequestAborted = cancelled.Token };
    }

    [Fact]
    public void 请求已中止时的取消属于客户端断开()
    {
        Assert.True(FastTunnelClientHandler.IsClientGone(Aborted(), new OperationCanceledException()));
    }

    [Fact]
    public void 对端未完成关闭握手属于客户端断开()
    {
        var error = new WebSocketException(WebSocketError.ConnectionClosedPrematurely,
            "The remote party closed the WebSocket connection without completing the close handshake.");
        Assert.True(FastTunnelClientHandler.IsClientGone(new DefaultHttpContext(), error));
    }

    [Fact]
    public void 连接仍在时的取消仍是服务端故障()
    {
        Assert.False(FastTunnelClientHandler.IsClientGone(new DefaultHttpContext(), new OperationCanceledException()));
    }

    [Fact]
    public void 连接仍在时的其它异常仍是服务端故障()
    {
        Assert.False(FastTunnelClientHandler.IsClientGone(
            new DefaultHttpContext(), new InvalidOperationException("帧解析崩溃")));
    }
}
