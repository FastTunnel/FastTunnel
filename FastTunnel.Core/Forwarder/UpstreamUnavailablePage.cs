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
  body {{ margin: 0; min-height: 100svh; background: #f5f5f5; color: #171717; font-size: 14px; line-height: 1.7; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 48px 20px 24px; }}
  .brand {{ display: flex; align-items: center; gap: 10px; margin-bottom: 28px; color: #171717; text-decoration: none; font-size: 19px; font-weight: 600; letter-spacing: -.3px; }}
  .brand svg {{ width: 34px; height: 34px; flex: none; }}
  .card {{ background: #fff; border: 1px solid #e5e5e5; border-radius: 14px; width: 100%; max-width: 400px; padding: 20px 22px; }}
  .card + .card {{ margin-top: 16px; }}
  .badge {{ display: inline-block; background: #fef2f2; color: #b91c1c; border-radius: 999px; padding: 1px 10px; font-size: 12px; font-weight: 500; letter-spacing: .2px; }}
  .message {{ margin: 8px 0 0; color: #575757; overflow-wrap: anywhere; }}
  .detail {{ margin: 12px 0 0; padding: 8px 10px; background: #f5f5f5; border: 1px solid #e5e5e5; border-radius: 8px; font-family: ui-monospace, SFMono-Regular, Consolas, monospace; font-size: 12px; color: #171717; overflow-wrap: anywhere; }}
  h2 {{ margin: 0 0 6px; font-size: 13px; font-weight: 500; color: #171717; }}
  p {{ margin: 0 0 6px; color: #737373; font-size: 13px; }}
  p:last-child {{ margin-bottom: 0; }}
  section + section {{ margin-top: 14px; padding-top: 14px; border-top: 1px solid #f0f0f0; }}
  code {{ background: #f5f5f5; border: 1px solid #e5e5e5; border-radius: 5px; padding: 1px 5px; font-family: ui-monospace, SFMono-Regular, Consolas, monospace; font-size: 12px; color: #171717; }}
  a {{ color: #171717; text-decoration: underline; text-underline-offset: 4px; }}
  footer {{ margin-top: 32px; color: #a3a3a3; font-size: 12px; }}
  footer a {{ color: inherit; text-decoration: underline; text-underline-offset: 3px; text-decoration-color: #d4d4d4; }}
  footer a:hover {{ color: #171717; text-decoration-color: #171717; }}
</style>
</head>
<body>
<a class=""brand"" href=""https://github.com/SpringHgui/FastTunnel"" target=""_blank"" rel=""noreferrer"">
  <svg viewBox=""0 0 96 96"" aria-hidden=""true"" fill=""currentColor""><path d=""M6 73 39 21h51L79 38H48L26 73Zm33 0 15-24h24l-9 14H61l-6 10Z""/></svg>
  FastTunnel
</a>

<div class=""card"">
  <span class=""badge"">{ErrorCode}</span>
  <p class=""message"">隧道已连接，但客户端无法访问映射的内网服务：目标主动拒绝连接，通常是该端口没有程序监听。</p>
  <p class=""detail"">http://{endpoint}</p>
</div>

<div class=""card"">
  <section>
    <h2>如果你是站点所有者</h2>
    <p>在运行客户端的机器上启动服务，并确认它监听的端口与发布时指定的本机端口一致。</p>
    <p>可以先在本地验证：执行 <code>curl http://{endpoint}</code>，能拿到响应后再刷新本页。</p>
    <p>仍失败时检查服务是否只监听了 <code>127.0.0.1</code>、容器网络或防火墙是否放行了客户端进程。</p>
  </section>
  <section>
    <h2>如果你是访客</h2>
    <p>请稍后刷新重试；如果一直无法访问，请联系站点所有者启动服务。</p>
    <p>错误码说明见 <a href=""{TunnelErrors.DocUrl(ErrorCode)}"" target=""_blank"" rel=""noreferrer"">{ErrorCode}</a>。</p>
  </section>
</div>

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
