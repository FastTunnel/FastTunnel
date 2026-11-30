// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Net;
using System.Text;

namespace FastTunnel.Core.Forwarder;

/// <summary>
/// 客户端未启动 / 域名没有在线映射时给公网访客看的页面。
/// 不依赖外部 CDN：隧道本身就离线，外链样式只会让页面更难看。
/// </summary>
public static class OfflinePage
{
    /// <summary>离线页展示的错误码，便于用户反馈问题时检索。</summary>
    public const string ErrorCode = "ERR_FASTTUNNEL_3200";

    /// <summary>渲染离线页。Host 来自请求头，必须转义后再放进 HTML。</summary>
    public static string Render(string? host)
    {
        var endpoint = WebUtility.HtmlEncode(Normalize(host));
        return $@"<!DOCTYPE html>
<html lang=""zh-CN"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1"">
<title>隧道离线 · FastTunnel</title>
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
  <p class=""message"">端点 <strong>{endpoint}</strong> 当前离线。</p>
</div>

<div class=""card"">
  <section>
    <h2>如果你是站点所有者</h2>
    <p>在电脑上启动客户端并运行 <code>ftp http &lt;本地端口&gt;</code>，看到公网地址后刷新本页。</p>
    <p>命令未找到？先在终端粘贴门户「客户端」页给出的终端设置启用 <code>ftp</code>，再发布。</p>
  </section>
  <section>
    <h2>如果你是访客</h2>
    <p>请稍后刷新重试；如果一直离线，请联系站点所有者。</p>
  </section>
</div>

<footer>Powered by <a href=""https://github.com/SpringHgui/FastTunnel"" target=""_blank"" rel=""noreferrer"">FastTunnel</a></footer>
</body>
</html>
";
    }

    /// <summary>UTF-8 编码后的离线页，供连接层与 ASP.NET Core 响应共用。</summary>
    public static byte[] RenderBytes(string? host) => Encoding.UTF8.GetBytes(Render(host));

    private static string Normalize(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "该端点";
        var value = host.Trim();
        return value.Length <= 253 ? value : value[..253] + "…";
    }
}
