// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 域名写法的唯一收敛点。库里存的是规范化后的完整域名，边缘按它做 Host 匹配，
/// 大小写、尾点、协议前缀、端口若各写一处，就会出现「用户填的和路由用的不是同一个名字」。
/// </summary>
public static class Hostnames
{
    public const int MaxLength = 253;

    /// <summary>规范化并校验。允许用户直接粘贴 <c>https://api.example.org:8443/path</c>，只取主机名段。</summary>
    public static string Require(string? value, string field = "域名")
    {
        var text = Strip((value ?? string.Empty).Trim().ToLowerInvariant());
        if (text.Length is 0 or > MaxLength)
        {
            throw ControlException.Validation($"{field}长度需在 1-{MaxLength} 之间", value);
        }
        if (!text.Contains('.'))
        {
            throw ControlException.Validation($"{field}需要是完全限定域名，例如 api.example.org", value);
        }
        foreach (var label in text.Split('.'))
        {
            if (!IsValidLabel(label))
            {
                throw ControlException.Validation($"{field}写法无效：每段标签只能含小写字母、数字与连字符，且不以连字符开头或结尾", value);
            }
        }
        return text;
    }

    /// <summary>平台命名空间里的租户段用 <c>--</c> 分隔，自选名称带上它就能冒充别的工作空间。</summary>
    public static void RequireNoNamespaceSeparator(string hostname, string suffix)
    {
        if (!IsUnder(hostname, suffix))
        {
            return;
        }
        var label = hostname[..(hostname.Length - suffix.Length)];
        if (label.Contains("--", StringComparison.Ordinal))
        {
            throw ControlException.Validation("名称不能包含连续两个连字符，该写法保留给平台命名空间", hostname);
        }
    }

    /// <summary>后缀匹配：<c>api.example.org</c> 落在 <c>.example.org</c> 之下（后缀可带或不带前导点）。</summary>
    public static bool IsUnder(string hostname, string suffix)
    {
        var tail = suffix.StartsWith('.') ? suffix : "." + suffix;
        return hostname.Equals(tail[1..], StringComparison.Ordinal) || hostname.EndsWith(tail, StringComparison.Ordinal);
    }

    /// <summary>是否落在平台自己控制的任一区域（入口、控制台、代理、运营）之内。</summary>
    public static bool IsPlatformZone(string hostname, Hosting.GatewayOptions gateway)
    {
        var zones = new[] { gateway.EdgeDomain, gateway.ConsoleDomain, gateway.AgentDomain, gateway.OpsDomain }
            .Where(z => !string.IsNullOrWhiteSpace(z)).Cast<string>();
        foreach (var zone in zones)
        {
            if (IsUnder(hostname, zone))
            {
                return true;
            }
        }
        foreach (var suffix in gateway.PlatformDomainSuffixes)
        {
            if (IsUnder(hostname, suffix))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>取最靠近根的可申请后缀：平台后缀列表里能匹配上这一域名的那一项。</summary>
    public static string? MatchedSuffix(string hostname, Hosting.GatewayOptions gateway) =>
        gateway.PlatformDomainSuffixes.FirstOrDefault(suffix => IsUnder(hostname, suffix));

    private static string Strip(string value)
    {
        var scheme = value.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            value = value[(scheme + 3)..];
        }
        var cut = value.IndexOfAny(['/', '?', '#']);
        if (cut >= 0)
        {
            value = value[..cut];
        }
        var colon = value.LastIndexOf(':');
        if (colon > 0 && value[(colon + 1)..].Length > 0 && value[(colon + 1)..].All(char.IsDigit))
        {
            value = value[..colon];
        }
        return value.TrimEnd('.');
    }

    private static bool IsValidLabel(string label)
    {
        if (label.Length is 0 or > 63)
        {
            return false;
        }
        foreach (var c in label)
        {
            var ok = (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c is '-' or '_';
            if (!ok)
            {
                return false;
            }
        }
        return label[0] != '-' && label[^1] != '-';
    }
}
