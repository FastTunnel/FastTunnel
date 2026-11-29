// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Modules.Gateway.Application;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Control.Modules.Gateway.Infrastructure;

/// <summary>
/// 用系统解析器探测归属。首版走 <see cref="Dns"/>：它跟随 CNAME 链并顺带拿到地址集合，
/// 判定同时依赖「链上出现过目标名」与「解析到目标同一批地址」，因为存根解析器在 Linux 上
/// 常常只回最终 A 记录而不回中间 CNAME。
///
/// 已知限制：结果受本机 <c>nscd</c>/hosts 与 TTL 缓存影响，用户刚改完记录可能几分钟后才判定通过，
/// 页面因此把「最近检查时间」与「上次原因」都展示出来，而不是让用户对着空状态猜。
/// </summary>
public sealed class SystemDnsVerifier(ILogger<SystemDnsVerifier> logger) : IDnsVerifier
{
    public async Task<DnsProbe> ProbeAsync(string hostname, CancellationToken token = default)
    {
        var name = hostname.Trim().TrimEnd('.');
        if (name.Length == 0)
        {
            return new DnsProbe(false, null, "域名为空");
        }

        try
        {
            var entry = await Dns.GetHostEntryAsync(name, token);
            var names = new List<string> { entry.HostName };
            names.AddRange(entry.Aliases);
            var addresses = entry.AddressList
                .Where(a => !IPAddress.IsLoopback(a))
                .Select(a => a.ToString().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var canonical = names.Select(n => n.Trim().TrimEnd('.')).LastOrDefault(n => n.Length > 0) ?? entry.HostName;
            return new DnsProbe(true, canonical, null,
                names.Select(n => n.Trim().TrimEnd('.')).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                addresses);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (SocketException error)
        {
            var reason = error.SocketErrorCode switch
            {
                SocketError.HostNotFound => "尚未查到该域名的解析记录",
                SocketError.TryAgain => "DNS 查询暂时失败，稍后重试",
                SocketError.NoData => "该域名存在但没有可用地址记录",
                _ => $"解析失败：{error.SocketErrorCode}",
            };
            logger.LogDebug(error, "DNS 探测失败 {Hostname}", name);
            return new DnsProbe(false, null, reason);
        }
        catch (Exception error)
        {
            logger.LogDebug(error, "DNS 探测异常 {Hostname}", name);
            return new DnsProbe(false, null, $"解析异常：{error.Message}");
        }
    }
}
