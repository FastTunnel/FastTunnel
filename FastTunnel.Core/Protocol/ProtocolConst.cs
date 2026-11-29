// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

namespace FastTunnel.Core.Protocol;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

public class ProtocolConst
{
    public const string FASTTUNNEL_VERSION = "FT_VERSION";
    public const string FASTTUNNEL_MSGID = "FT_MSGID";
    public const string FASTTUNNEL_TOKEN = "FT_TOKEN";
    internal const string TunnelVersionHeader = "X-FastTunnel-Version";
    internal const string TunnelTokenHeader = "X-FastTunnel-Token";

    internal static bool TryGetTunnelVersion(IHeaderDictionary headers, out StringValues version)
        => headers.TryGetValue(TunnelVersionHeader, out version) || headers.TryGetValue(FASTTUNNEL_VERSION, out version);

    internal static string GetTunnelToken(IHeaderDictionary headers)
        => (headers.TryGetValue(TunnelTokenHeader, out var token) ? token : headers[FASTTUNNEL_TOKEN]).ToString();
    public const string HTTP_METHOD_SWAP = "PROXY";

    /// <summary>
    /// 多路复用会话的握手方法：<c>MUX /{sessionId} HTTP/1.1</c>。
    /// 握手之后该连接上的字节流全部是 <see cref="Mux.MuxFrame"/> 帧，不再有 HTTP 语义。
    /// </summary>
    public const string HTTP_METHOD_MUX = "MUX";

    /// <summary>
    /// WebSocket 承载的多路复用端点：<c>wss://{server}:{port}/mux/{muxId}</c>。
    /// 用于只能过 HTTP(S) 的网络环境（企业防火墙、nginx 反代、CDN）。
    /// 路径固定，方便反代按前缀转发。
    /// </summary>
    public const string MUX_PATH = "/mux";

    /// <summary>
    /// 隧道名册端点：<c>GET /tunnel/v1/roster</c>。客户端按 <see cref="FASTTUNNEL_TOKEN"/> 领取
    /// 该主体应当建立的 Webs/Forwards，把「配置放在服务端」落到数据面，复用登录同一端口与鉴权。
    /// </summary>
    public const string TUNNEL_ROSTER_PATH = "/tunnel/v1/roster";
}
