// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Client;
using FastTunnel.Core.Forwarder;
using FastTunnel.Core.Forwarder.Streams;
using FastTunnel.Core.Mux;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Sockets;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Handlers.Client;

public class SwapHandler : IClientHandler
{
    private static readonly TimeSpan UdpIdleTimeout = TimeSpan.FromMinutes(2);

    private readonly ILogger<SwapHandler> _logger;

    public SwapHandler(ILogger<SwapHandler> logger)
    {
        _logger = logger;
    }

    public int SwapCount = 0;

    /// <summary>一条转发刚被接受/结束，终端状态面板据此统计连接数。</summary>
    public event Action? ConnectionStarted;

    public event Action? ConnectionEnded;

    public async Task HandlerMsgAsync(FastTunnelClient cleint, string msg, CancellationToken cancellationToken)
    {
        string requestId = null;
        try
        {
            Interlocked.Increment(ref SwapCount);
            ConnectionStarted?.Invoke();

            // 新版 JSON 与旧版竖线文本统一在这里解析，服务端降级下发时同样可用。
            var request = ControlProtocol.ParseSwapRequest(msg);
            requestId = request.Id;

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("========Swap Start:{RequestId} {Protocol}==========", requestId, DescribeProto(request));
            }

            using var serverStream = await createRemote(requestId, cleint, cancellationToken);
            await BridgeAsync(request, serverStream, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Swap error {requestId}");
        }
        finally
        {
            Interlocked.Decrement(ref SwapCount);
            ConnectionEnded?.Invoke();
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("========Swap End:{RequestId} {SwapCount}==========", requestId, SwapCount);
            }
        }
    }

    /// <summary>
    /// 把一条已经就绪的隧道流与内网目标对接。
    /// 旧路径的隧道流来自 PROXY 回连，多路复用的隧道流直接是 <see cref="Mux.MuxStream"/>，
    /// 两者都实现 <see cref="Stream"/>，因此桥接逻辑完全共用。
    /// </summary>
    public async Task BridgeAsync(SwapRequest request, Stream serverStream, CancellationToken cancellationToken)
    {
        if (string.Equals(request.Proto, "udp", StringComparison.OrdinalIgnoreCase))
        {
            await BridgeUdpAsync(request.Host, request.Port, serverStream, cancellationToken);
            return;
        }

        var localStream = await ConnectLocalOrWriteErrorAsync(request, serverStream, cancellationToken);
        if (localStream is null)
        {
            // 已沿隧道写回 502 错误页，结束即可；HandlerMsgAsync 会关闭隧道流。
            return;
        }

        using (localStream)
        {
            // 使用一个与双向拷贝联动的 CTS，任一方向结束后立即取消另一方向，避免半关闭后空转。
            using var swapCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // MuxStream 同时是 IDuplexPipe：直接拿管道做搬运，绕开 Stream.CopyToAsync 的
            // 81920 字节中转缓冲与随之而来的二次拷贝（这条路径在大文件下载时是纯浪费）。
            if (serverStream is MuxStream mux)
            {
                var downstream = mux.Input.CopyToAsync(localStream, swapCts.Token);
                var upstream = PipePumps.StreamToPipeAsync(localStream, mux.Output, swapCts.Token);

                try
                {
                    await Task.WhenAny(downstream, upstream);
                }
                finally
                {
                    swapCts.Cancel();
                }

                return;
            }

            var taskX = serverStream.CopyToAsync(localStream, swapCts.Token);
            var taskY = localStream.CopyToAsync(serverStream, swapCts.Token);

            try
            {
                await Task.WhenAny(taskX, taskY);
            }
            finally
            {
                swapCts.Cancel();
            }
        }
    }

    /// <summary>
    /// 连不上内网目标时不要静默关掉隧道流：沿已建立的流写回一个 502 页面，
    /// 让公网访客看到和 ngrok 一样可执行的提示。返回 null 表示错误页已处理，
    /// 调用方无需继续桥接。取消中的连接不写，避免误把取消当成服务不可用。
    /// </summary>
    private async Task<Stream?> ConnectLocalOrWriteErrorAsync(
        SwapRequest request, Stream serverStream, CancellationToken cancellationToken)
    {
        try
        {
            return await createLocal(request.Id, request.Host, request.Port, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var target = ControlProtocol.FormatAddress(request);
            _logger.LogError(ex, "{UpstreamError}", TunnelErrors.UpstreamUnavailableText(target));

            try
            {
                await serverStream.WriteAsync(
                    UpstreamUnavailablePage.RenderHttpResponse(target), cancellationToken);
                await serverStream.FlushAsync(cancellationToken);
            }
            catch (Exception writeEx)
            {
                // 访客已断开时写回失败属于正常竞态，保留 debug 日志即可。
                _logger.LogDebug(writeEx, "[Swap]写入上游不可用错误页失败 {RequestId}", request.Id);
            }

            return null;
        }
    }

    private static string DescribeProto(SwapRequest request)
        => string.Equals(request.Proto, "udp", StringComparison.OrdinalIgnoreCase) ? "UDP" : "TCP";

    /// <summary>
    /// UDP 桥接：服务端的 swap 流 ↔ 内网 UDP 端点
    /// 数据帧格式：[2 字节大端长度][数据]
    /// </summary>
    private async Task BridgeUdpAsync(string host, int port, Stream serverStream, CancellationToken cancellationToken)
    {
        // 目标可能是域名、IPv4 或 IPv6 字面量，统一走双栈解析
        var addresses = await NetUtil.ResolveAsync(host, cancellationToken);
        if (addresses.Length == 0)
        {
            throw new Exception($"无法解析 {host}");
        }

        var ip = NetUtil.OrderByPreference(addresses).First();
        var localTarget = new IPEndPoint(ip, port);

        // UDP socket 的 family 必须与目标一致，否则发不出去（v6 目标不能用 v4 socket）
        var bindAddress = ip.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        using var udp = new UdpClient(new IPEndPoint(bindAddress, 0));
        udp.Connect(localTarget);
        var socket = udp.Client;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var lastActive = DateTime.UtcNow;

        async Task SendToLocalAsync(ReadOnlyMemory<byte> payload)
        {
            lastActive = DateTime.UtcNow;
            try
            {
                await socket.SendAsync(payload, SocketFlags.None, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[UdpSwap]send to local error");
            }
        }

        async Task TunnelToLocalAsync()
        {
            if (serverStream is IDuplexPipe pipe)
            {
                var scratch = ArrayPool<byte>.Shared.Rent(UdpDatagramFramer.MaxDatagramSize);
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        var result = await pipe.Input.ReadAsync(cts.Token).ConfigureAwait(false);
                        var pipeBuffer = result.Buffer;
                        var consumed = pipeBuffer.Start;
                        try
                        {
                            while (UdpDatagramFramer.TryRead(pipeBuffer, scratch, out var payload, out var total))
                            {
                                await SendToLocalAsync(payload).ConfigureAwait(false);
                                pipeBuffer = pipeBuffer.Slice(total);
                                consumed = pipeBuffer.Start;
                            }
                        }
                        finally
                        {
                            pipe.Input.AdvanceTo(consumed, pipeBuffer.End);
                        }

                        if (result.IsCompleted)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[UdpSwap]read from tunnel error");
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                    cts.Cancel();
                }

                return;
            }

            var header = new byte[2];
            var buffer = ArrayPool<byte>.Shared.Rent(UdpDatagramFramer.MaxDatagramSize);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    if (!await UdpDatagramFramer.ReadExactAsync(serverStream, header, cts.Token).ConfigureAwait(false))
                        break;

                    var len = BinaryPrimitives.ReadUInt16BigEndian(header);
                    if (len > UdpDatagramFramer.MaxDatagramSize) break; // 协议异常，避免越界
                    if (len > 0 && !await UdpDatagramFramer.ReadExactAsync(
                        serverStream, buffer.AsMemory(0, len), cts.Token).ConfigureAwait(false))
                        break;

                    await SendToLocalAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[UdpSwap]read from tunnel error");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                cts.Cancel();
            }
        }

        async Task LocalToTunnelAsync()
        {
            // 已 Connect 到唯一内网目标，直接收进池化缓冲，避免 UdpClient.ReceiveAsync 每包 new byte[]。
            var buffer = ArrayPool<byte>.Shared.Rent(UdpDatagramFramer.MaxDatagramSize);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    int received;
                    try
                    {
                        received = await socket.ReceiveAsync(
                            buffer.AsMemory(0, UdpDatagramFramer.MaxDatagramSize),
                            SocketFlags.None, cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }

                    lastActive = DateTime.UtcNow;
                    await UdpDatagramFramer.WriteAsync(
                        serverStream, buffer.AsMemory(0, received), cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[UdpSwap]write to tunnel error");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                cts.Cancel();
            }
        }

        async Task IdleMonitorAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), cts.Token);
                    if (DateTime.UtcNow - lastActive > UdpIdleTimeout)
                    {
                        cts.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        await Task.WhenAny(TunnelToLocalAsync(), LocalToTunnelAsync(), IdleMonitorAsync());
    }

    private async Task<Stream> createLocal(string requestId, string host, int port, CancellationToken cancellationToken)
    {
        var socket = await DnsSocketFactory.ConnectAsync(host, port, cancellationToken);
        return new NetworkStream(socket, true) { ReadTimeout = 1000 * 60 * 10 };
    }

    private async Task<Stream> createRemote(string requestId, FastTunnelClient cleint, CancellationToken cancellationToken)
    {
        var socket = await DnsSocketFactory.ConnectAsync(
            cleint.Server.ServerAddr, cleint.Server.ServerPort, cancellationToken);
        Stream serverStream = new NetworkStream(socket, true) { ReadTimeout = 1000 * 60 * 10 };

        // 数据通道与服务端用同一个端口，服务端按首字节识别 TLS，因此这里透明加解密即可。
        if (cleint.Server.UseTls)
        {
            serverStream = await TunnelTlsClient.AuthenticateAsync(
                serverStream, cleint.Server, _logger, cancellationToken);
        }

        // IPv6 服务端要写成 [::1]:1270，裸拼会得到非法的 Host 头
        var host = NetUtil.FormatHost(cleint.Server.ServerAddr);
        var reverse = $"PROXY /{requestId} HTTP/1.1\r\nHost: {host}:{cleint.Server.ServerPort}\r\n\r\n";

        var requestMsg = Encoding.UTF8.GetBytes(reverse);
        await serverStream.WriteAsync(requestMsg, cancellationToken);
        return serverStream;
    }
}
