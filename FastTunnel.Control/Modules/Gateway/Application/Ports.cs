// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Modules.Gateway.Domain;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// DNS 探测端口。判定「用户把域名指向了我们给的目标」必须查权威解析链，
/// 抽象出来是为了让作业能替换实现（系统解析器、内置递归解析、测试桩），也让领域层不碰网络。
/// </summary>
public interface IDnsVerifier
{
    Task<DnsProbe> ProbeAsync(string hostname, CancellationToken token = default);
}

/// <param name="Resolved">查询是否成功拿到结果；失败时 <c>Error</c> 给出原因。</param>
/// <param name="Canonical">解析到的规范名（CNAME 链末端），解析失败时为空。</param>
/// <param name="Error">失败原因，直接进域名详情页，用户据此修 DNS。</param>
/// <param name="Names">解析链上可见的全部名称。存根解析器在各平台返回的字段不一致，
/// 判定要同时看 <c>HostName</c> 与 <c>Aliases</c>，不能只信其中一个。</param>
/// <param name="Addresses">该名称最终解析到的地址集合。</param>
public readonly record struct DnsProbe(bool Resolved, string? Canonical, string? Error, string[]? Names = null, string[]? Addresses = null)
{
    private static readonly string[] None = [];

    /// <summary>目标是否已生效：CNAME 指向我们给出的目标本身或它解析到的规范名。</summary>
    public bool Reaches(string target)
    {
        if (!Resolved)
        {
            return false;
        }
        var expected = Normalize(target);
        foreach (var name in Names ?? None)
        {
            var actual = Normalize(name);
            if (actual.Length > 0 && (actual == expected || actual.EndsWith("." + expected, System.StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 地址等价的归属证明：用户把域名直接 A 到目标解析出的地址，效果与 CNAME 相同
    /// ——能改写这条记录的人就是域名持有者。存根解析器看不到 CNAME 链时（Linux 常见）靠它兜底。
    /// </summary>
    public bool SharesAddress(DnsProbe target)
    {
        var mine = Addresses ?? None;
        var theirs = target.Addresses ?? None;
        return Resolved && target.Resolved && mine.Length > 0
            && System.Linq.Enumerable.Any(theirs, address => System.Array.IndexOf(mine, address) >= 0);
    }

    private static string Normalize(string value) => value.Trim().TrimEnd('.').ToLowerInvariant();
}

/// <summary>
/// 证书签发端口。平台域名走平台通配证书，自带域名走 ACME，两者由 <see cref="Applies"/> 分流，
/// 应用层只管「要一张能用的证书」，不关心签发方式。
/// </summary>
public interface ICertificateIssuer
{
    bool Applies(DomainKind kind);

    /// <summary>签发或复用证书。失败时返回原因，由后台作业按退避重试；私钥只落密钥库引用。</summary>
    Task<IssueOutcome> IssueAsync(ControlDbContext db, DomainReservation domain, CancellationToken token = default);
}

/// <param name="CertificateId">已落库的 <see cref="TlsCertificate"/> 主键。</param>
/// <param name="Error">失败原因；非空即视为本次签发未成功。</param>
public readonly record struct IssueOutcome(string? CertificateId, string? Error);
