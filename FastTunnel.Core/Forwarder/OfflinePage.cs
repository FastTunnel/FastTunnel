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
  body {{ margin: 0; background: #f7f7f8; color: #1f2328; font-size: 14px; line-height: 1.7; }}
  main {{ max-width: 760px; margin: 48px auto 80px; padding: 0 20px; }}
  .card {{ background: #fff; border: 1px solid #e3e5e8; border-left: 4px solid #d1242f; border-radius: 8px; padding: 18px 20px; box-shadow: 0 1px 3px rgba(0,0,0,.04); }}
  .code {{ margin: 0; font-weight: 700; font-size: 15px; letter-spacing: .2px; }}
  .message {{ margin: 6px 0 0; color: #57606a; overflow-wrap: anywhere; }}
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
    <p class=""message"">端点 <strong>{endpoint}</strong> 当前离线。</p>
  </div>

  <h2>如果你是站点所有者</h2>
  <p>在电脑上启动客户端并运行 <code>ftp http &lt;本地端口&gt;</code>，看到公网地址后刷新本页。</p>
  <p>命令未找到？先在终端粘贴门户「客户端」页给出的终端设置启用 <code>ftp</code>，再发布。</p>

  <h2>如果你是访客</h2>
  <p>请稍后刷新重试；如果一直离线，请联系站点所有者。</p>
</main>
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
