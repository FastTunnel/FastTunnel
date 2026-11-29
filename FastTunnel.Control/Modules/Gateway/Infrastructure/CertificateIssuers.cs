// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Gateway.Infrastructure;

/// <summary>
/// 平台通配证书签发器：开发域名与平台预留域名共用 <c>*.EdgeDomain</c> 一张证书，
/// 「签发」实际是把部署在节点上的通配证书登记成资源，因此不产生私钥。
///
/// 配置缺失或证书覆盖不到该域名时直接返回原因，让作业按退避重试并在页面显示，
/// 绝不返回一张「看起来能用」的假证书记录。
/// </summary>
public sealed class WildcardCertificateIssuer(ControlOptions options, IClock clock) : ICertificateIssuer
{
    public bool Applies(DomainKind kind) => kind is DomainKind.Development or DomainKind.PlatformReserved;

    public async Task<IssueOutcome> IssueAsync(ControlDbContext db, DomainReservation domain, CancellationToken token = default)
    {
        var edgeDomain = (options.Gateway.EdgeDomain ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (edgeDomain.Length == 0)
        {
            return new IssueOutcome(null, "Gateway:EdgeDomain 未配置，平台域名无通配证书可用");
        }
        var certPath = Resolve(options.Gateway.WildcardCertPath);
        var keyPath = Resolve(options.Gateway.WildcardKeyPath);
        if (certPath is null || keyPath is null)
        {
            return new IssueOutcome(null, "未配置 Gateway:WildcardCertPath 与 Gateway:WildcardKeyPath，平台通配证书无法装载（开发域名与预留域名都依赖它）");
        }
        if (!File.Exists(certPath) || !File.Exists(keyPath))
        {
            return new IssueOutcome(null, $"通配证书文件不存在：{certPath} / {keyPath}");
        }

        var chainPem = await File.ReadAllTextAsync(certPath, token);
        var keyPem = await File.ReadAllTextAsync(keyPath, token);
        using var certificate = X509Certificate2.CreateFromPem(chainPem, keyPem);
        var wildcardHost = "*." + edgeDomain;
        if (!Covers(certificate, domain.Hostname) && !string.Equals(domain.Hostname, edgeDomain, StringComparison.OrdinalIgnoreCase))
        {
            return new IssueOutcome(null, $"配置的通配证书不覆盖 {domain.Hostname}（证书可用名：{string.Join("、", DnsNames(certificate))}）");
        }

        var thumbprint = certificate.Thumbprint;
        var existing = await db.Certificates.FirstOrDefaultAsync(c => c.Hostname == wildcardHost && c.Issuer == thumbprint, token);
        if (existing is not null)
        {
            if (existing.NotAfter <= clock.UtcNow)
            {
                return new IssueOutcome(null, $"{wildcardHost} 对应的证书已于 {existing.NotAfter:u} 过期，请更新节点上的证书文件");
            }
            // 文件没变就复用同一行：每个域名复制一份 PEM 会把库撑大，续期时也无法判定哪张在用。
            existing.State = CertificateState.Deployed;
            existing.DeployedAt ??= clock.UtcNow;
            return new IssueOutcome(existing.Id, null);
        }

        var now = clock.UtcNow;
        if (certificate.NotAfter <= now)
        {
            return new IssueOutcome(null, $"通配证书已于 {certificate.NotAfter:u} 过期，请更新 {certPath}");
        }
        var row = new TlsCertificate
        {
            Id = Ids.New("crt"),
            // 通配证书由平台持有、跨租户共用，不挂到某个租户名下。
            TenantId = null,
            Hostname = wildcardHost,
            ChainPem = chainPem,
            PrivateKeyRef = "file://" + keyPath,
            Issuer = thumbprint,
            State = CertificateState.Deployed,
            NotBefore = certificate.NotBefore.ToUniversalTime(),
            NotAfter = certificate.NotAfter.ToUniversalTime(),
            DeployedAt = now,
            CreatedAt = now,
        };
        db.Certificates.Add(row);
        return new IssueOutcome(row.Id, null);
    }

    /// <summary>
    /// 配置里的相对路径按当前工作目录展开成绝对路径再报错，否则「证书文件不存在」
    /// 在 systemd 与 dotnet run 下会指向两个不同位置，运维无从判断找的是哪个文件。
    /// </summary>
    private static string? Resolve(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);

    /// <summary>证书是否覆盖该主机名：通配项只匹配一层标签，与浏览器判定保持一致。</summary>
    private static bool Covers(X509Certificate2 certificate, string hostname)
    {
        var host = hostname.Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var name in DnsNames(certificate))
        {
            if (name.Length == 0)
            {
                continue;
            }
            if (name == host)
            {
                return true;
            }
            if (name.StartsWith("*.", StringComparison.Ordinal)
                && host.EndsWith(name[1..], StringComparison.Ordinal)
                && host[..^name.Length].IndexOf('.') < 0)
            {
                return true;
            }
        }
        return false;
    }

    private static string[] DnsNames(X509Certificate2 certificate)
    {
        var names = certificate.Extensions
            .OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(x => x.EnumerateDnsNames())
            .ToList();
        var common = certificate.GetNameInfo(X509NameType.DnsName, false);
        if (!string.IsNullOrWhiteSpace(common))
        {
            names.Add(common);
        }
        return names.Select(n => n.Trim().TrimEnd('.').ToLowerInvariant()).Distinct().ToArray();
    }
}

/// <summary>
/// 自带域名的 ACME 签发器。当前版本只做配置校验与状态推进，真正的 ACME 客户端（订单、挑战、
/// JWS 签名）还未接入，因此统一返回可读的未完成原因：域名停在「待签发」并持续重试，
/// 页面能显示卡在哪一步，而不是把域名标成可用却拿不到证书。
/// </summary>
public sealed class AcmeCertificateIssuer(ControlOptions options) : ICertificateIssuer
{
    public bool Applies(DomainKind kind) => kind == DomainKind.BringYourOwn;

    public Task<IssueOutcome> IssueAsync(ControlDbContext db, DomainReservation domain, CancellationToken token = default)
    {
        var gateway = options.Gateway;
        if (string.IsNullOrWhiteSpace(gateway.AcmeRoot) || string.IsNullOrWhiteSpace(gateway.AcmeEmail))
        {
            return Task.FromResult(new IssueOutcome(null,
                "自带域名需要 ACME 签发，但 Gateway:AcmeRoot / Gateway:AcmeEmail 未配置"));
        }
        return Task.FromResult(new IssueOutcome(null,
            $"ACME 自动签发尚未接入（目标 {gateway.AcmeRoot}），自带域名 {domain.Hostname} 暂由运营预置证书"));
    }
}
