// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;

namespace FastTunnel.Core.Protocol;

/// <summary>
/// 面向最终用户的错误码。31xx 是隧道启动/配置失败，32xx 是运行期访问失败。
/// 编号稳定、可检索，日志与文档共用同一份定义。
/// </summary>
public static class TunnelErrors
{
    /// <summary>域名不在当前工作空间已注册（含已验证）的域名清单里。</summary>
    public const string DomainNotRegistered = "ERR_FASTTUNNEL_3101";

    /// <summary>隧道没有在线映射，公网访客看到离线页。</summary>
    public const string TunnelOffline = "ERR_FASTTUNNEL_3200";

    /// <summary>客户端在线，但映射的内网目标拒绝连接或不可达。</summary>
    public const string UpstreamUnavailable = "ERR_FASTTUNNEL_3201";

    /// <summary>错误码文档地址（连字符全部小写）。</summary>
    public static string DocUrl(string code) => "https://docs.suidao.io/errors/" + code.ToLowerInvariant();

    /// <summary>
    /// 这类错误意味着本次发布从一开始就不可能成功，CLI 应像 ngrok 那样失败退出，
    /// 而不是挂一条永远没有映射的连接让人误以为在线。
    /// </summary>
    public static bool IsFatal(string? code)
        => string.Equals(code, DomainNotRegistered, StringComparison.Ordinal);

    /// <summary>
    /// ngrok 风格的多行错误说明：先讲发生了什么，再给可执行的修复步骤，最后附错误码与文档。
    /// 每行由客户端按 error 级别输出；桌面端把整段文本作为 Rejected 展示。
    /// </summary>
    public static string DomainNotRegisteredText(string host, string workspace)
    {
        var safeHost = string.IsNullOrWhiteSpace(host) ? "(未指定域名)" : host.Trim();
        var safeWorkspace = string.IsNullOrWhiteSpace(workspace) ? "当前工作空间" : workspace.Trim();
        return string.Join('\n',
            $"failed to start tunnel: 域名 '{safeHost}' 不在 {safeWorkspace} 已注册的域名中。",
            $"Failed to create an endpoint with the host '{safeHost}' for this workspace.",
            "请先在控制台「域名」页添加并验证这个域名，或用 --domain 指定一个已注册的域名。",
            string.Empty,
            DomainNotRegistered,
            DocUrl(DomainNotRegistered));
    }

    /// <summary>
    /// 运行期错误说明：隧道是通的，问题出在客户端本机没有服务监听映射端口。
    /// 客户端记 error 日志，公网访客看到同码的 502 页面。
    /// </summary>
    public static string UpstreamUnavailableText(string target)
    {
        var safeTarget = string.IsNullOrWhiteSpace(target) ? "(未指定目标)" : target.Trim();
        return string.Join('\n',
            $"Tunnel is online, but the upstream service at {safeTarget} refused the connection.",
            $"隧道已连接，但客户端无法连接内网服务 {safeTarget}。",
            "请在运行客户端的机器上启动该服务，或检查映射端口是否正确；可在客户端机器执行 curl 验证。",
            string.Empty,
            UpstreamUnavailable,
            DocUrl(UpstreamUnavailable));
    }
}
