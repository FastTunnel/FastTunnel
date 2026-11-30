// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Net;
using System.Text;
using FastTunnel.Core.Protocol;

namespace FastTunnel.Core.Forwarder;

/// <summary>
/// 客户端在线、但内网目标没有服务监听时给公网访客看的页面。
/// 客户端已经拿到隧道流，所以直接沿隧道写回一个完整的 HTTP 502 响应，
/// 服务端只做字节搬运；这样回连与 MUX 两条数据面表现一致。
/// </summary>
public static class UpstreamUnavailablePage
{
    /// <summary>错误码与 <see cref="TunnelErrors.UpstreamUnavailable"/> 共用。</summary>
    public const string ErrorCode = TunnelErrors.UpstreamUnavailable;

    /// <summary>渲染页面。target 来自客户端配置，必须转义后再放进 HTML。</summary>
    public static string Render(string? target)
    {
        var endpoint = WebUtility.HtmlEncode(Normalize(target));
        return $@"<!DOCTYPE html>
<html lang=""zh-CN"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1"">
<title>上游服务不可用 · FastTunnel</title>
<style>
  :root {{ color-scheme: light; font-family: -apple-system, BlinkMacSystemFont, ""Segoe UI"", ""Microsoft YaHei"", sans-serif; }}
  * {{ box-sizing: border-box; }}
  body {{ margin: 0; background: #f7f7f8; color: #1f2328; font-size: 14px; line-height: 1.7; }}
  main {{ max-width: 760px; margin: 48px auto 80px; padding: 0 20px; }}
  .card {{ background: #fff; border: 1px solid #e3e5e8; border-left: 4px solid #d1242f; border-radius: 8px; padding: 18px 20px; box-shadow: 0 1px 3px rgba(0,0,0,.04); }}
  .code {{ margin: 0; font-weight: 700; font-size: 15px; letter-spacing: .2px; color: #0969da; }}
  .message {{ margin: 6px 0 0; color: #57606a; overflow-wrap: anywhere; }}
  .detail {{ margin: 10px 0 0; padding: 8px 10px; background: #f0f1f3; border-radius: 4px; font-family: ui-monospace, SFMono-Regular, Consolas, monospace; overflow-wrap: anywhere; }}
  h2 {{ margin: 32px 0 8px; font-size: 15px; font-weight: 600; }}
  p {{ margin: 0 0 8px; color: #57606a; }}
  code {{ background: #f0f1f3; border-radius: 4px; padding: 1px 5px; font-family: ui-monospace, SFMono-Regular, Consolas, monospace; color: #1f2328; }}
  a {{ color: #0969da; }}
  footer {{ max-width: 760px; margin: 0 auto 24px; padding: 16px 20px 0; border-top: 1px solid #e3e5e8; color: #8c959f; font-size: 12px; }}
</style>
</head>
<body>
<main>
  <div class=""card"">
    <p class=""code"">{ErrorCode}</p>
    <p class=""message"">隧道已连接，但客户端无法访问映射的内网服务。目标主动拒绝连接，通常是因为该端口没有程序监听。</p>
    <p class=""detail"">http://{endpoint}</p>
  </div>

  <h2>如果你是站点所有者</h2>
  <p>在运行客户端的机器上启动服务，并确认它监听的端口与发布时指定的本机端口一致。</p>
  <p>可以先在本地验证：执行 <code>curl http://{endpoint}</code>，能拿到响应后再刷新本页。</p>
  <p>仍失败时检查服务是否只监听了 <code>127.0.0.1</code>、容器网络或防火墙是否放行了客户端进程。</p>

  <h2>如果你是访客</h2>
  <p>请稍后刷新重试；如果一直无法访问，请联系站点所有者启动服务。</p>
  <p>错误码说明见 <a href=""{TunnelErrors.DocUrl(ErrorCode)}"" target=""_blank"" rel=""noreferrer"">{ErrorCode}</a>。</p>
</main>
<footer>Powered by <a href=""https://github.com/SpringHgui/FastTunnel"" target=""_blank"" rel=""noreferrer"">FastTunnel</a></footer>
</body>
</html>
";
    }

    /// <summary>UTF-8 编码后的页面，供连接层直接写回隧道流。</summary>
    public static byte[] RenderBytes(string? target) => Encoding.UTF8.GetBytes(Render(target));

    /// <summary>
    /// 完整的 HTTP/1.1 502 响应：客户端把它写进隧道流，服务端与访客都无需感知错误来源。
    /// </summary>
    public static byte[] RenderHttpResponse(string? target)
    {
        var body = RenderBytes(target);
        var header = Encoding.ASCII.GetBytes(
            "HTTP/1.1 502 Bad Gateway\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n" +
            "\r\n");

        var response = new byte[header.Length + body.Length];
        Buffer.BlockCopy(header, 0, response, 0, header.Length);
        Buffer.BlockCopy(body, 0, response, header.Length, body.Length);
        return response;
    }

    private static string Normalize(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return "localhost:8080";
        var value = target.Trim();
        return value.Length <= 253 ? value : value[..253] + "…";
    }
}
