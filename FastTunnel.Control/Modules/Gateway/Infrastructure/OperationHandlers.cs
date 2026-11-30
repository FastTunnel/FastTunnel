// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Control.Modules.Gateway.Infrastructure;

/// <summary>
/// DNS 归属校验作业。自带域名必须先把 CNAME 指到本次申请专属的目标，验证通过才排签发。
/// 校验依据以域名行上的当前目标为准，而不是作业负载里那份快照——用户重新申请过一次之后，
/// 旧作业若仍按旧目标判定，就会把没证明过的域名放行。
/// </summary>
public sealed class DnsCheckHandler(IDnsVerifier dns, ControlOptions options, IClock clock, ILogger<DnsCheckHandler> logger) : IOperationHandler
{
    public string Kind => "dns_check";

    public async Task<string?> HandleAsync(ControlDbContext db, BackgroundOperation operation, CancellationToken token)
    {
        var domain = await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == operation.TargetId, token);
        if (domain is null || domain.CnameTarget is not { Length: > 0 } target)
        {
            return null;
        }
        var expected = ReadPayload(operation, "expected");
        if (expected is { Length: > 0 } && expected != target)
        {
            logger.LogInformation("跳过过期的 DNS 校验作业 {Operation}，当前目标已变更", operation.Id);
            return null;
        }

        var now = clock.UtcNow;
        var probe = await dns.ProbeAsync(domain.Hostname, token);
        var reaches = probe.Reaches(target);
        if (!reaches && probe.Resolved)
        {
            // 存根解析器看不到 CNAME 链时（Linux 常见），用地址等价作二次判定。
            reaches = probe.SharesAddress(await dns.ProbeAsync(target, token));
        }
        domain.CnameCheckedAt = now;
        domain.LastDnsError = null;

        if (!reaches)
        {
            var reason = probe.Resolved
                ? $"未检测到 {domain.Hostname} 指向 {target}（当前解析：{Describe(probe)}）"
                : $"{domain.Hostname} 尚不可解析：{probe.Error}";
            domain.MarkDnsFailed(reason, now);
            return reason + $"。请在你的 DNS 添加 CNAME：{domain.Hostname} → {target}";
        }

        if (domain.State == DomainResourceState.PendingVerification)
        {
            domain.MarkDnsVerified(now);
        }
        // 与 DomainService.QueueCertAsync 同口径：开启在线观测时资源状态交给 DataPlaneObserver 实探测，
        // 不再排通配/ACME 签发作业，避免两个写者争抢 State 且签发作业永久空跑。
        if (string.IsNullOrWhiteSpace(options.Observation.DataPlaneBaseUrl))
        {
            _ = await OperationQueue.EnqueueAsync(db, clock, "issue_cert", domain.TenantId, "domain", domain.Id,
                $"issue_cert:{domain.Id}:{TargetGeneration(target)}", new { domainId = domain.Id }, token);
        }
        return null;
    }

    private static string Describe(DnsProbe probe)
    {
        var names = probe.Names ?? [];
        var addresses = probe.Addresses ?? [];
        var shown = names.Length > 0 ? string.Join("、", names.Take(3)) : "无名称记录";
        return addresses.Length > 0 ? shown + " / " + string.Join("、", addresses.Take(3)) : shown;
    }

    /// <summary>CNAME 目标本身就是一次申请的凭据，拿它当签发作业的幂等代次。</summary>
    private static string TargetGeneration(string target) => target.Split('.')[0];

    private static string? ReadPayload(BackgroundOperation operation, string field)
    {
        if (string.IsNullOrWhiteSpace(operation.Payload))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(operation.Payload);
            return document.RootElement.TryGetProperty(field, out var value) ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// 签发器报出的失败全是平台侧条件（通配证书未装载、ACME 未接入、证书不覆盖该域名），
/// 租户既改不动也不该看到配置键名。原文只进日志，作业与页面上留一句能行动的。
/// </summary>
internal static class CertificateFailures
{
    public const string Issue = "平台证书服务未能完成签发，请联系运营";
    public const string Renew = "平台证书服务未能完成续期，请联系运营";
}

/// <summary>
/// 证书签发作业。按域名类型分流到对应签发器，成功后把域名推进到「可用」，
/// 并顺手排下一次续期——续期时间挂在证书有效期上，因此新证书到手才有准确的下次时间。
/// </summary>
public sealed class CertIssueHandler(
    IEnumerable<ICertificateIssuer> issuers,
    ControlOptions options,
    IClock clock,
    ILogger<CertIssueHandler> logger) : IOperationHandler
{
    public string Kind => "issue_cert";

    public async Task<string?> HandleAsync(ControlDbContext db, BackgroundOperation operation, CancellationToken token)
    {
        var domain = await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == operation.TargetId, token);
        if (domain is null || domain.State is DomainResourceState.Releasing or DomainResourceState.Released)
        {
            return null;
        }
        if (domain.State == DomainResourceState.PendingVerification)
        {
            return "域名尚未通过归属验证，暂不签发";
        }

        var issuer = issuers.FirstOrDefault(i => i.Applies(domain.Kind))
            ?? throw new InvalidOperationException($"没有域名类型 {domain.Kind} 的证书签发器，请检查 Gateway 模块注册");
        var outcome = await issuer.IssueAsync(db, domain, token);
        if (outcome.Error is not null)
        {
            // 可自愈的问题（签发端限流、临时不可达）留在待签发按退避重试，不把域名直接下线。
            logger.LogWarning("证书签发失败 domain={Hostname}: {Error}", domain.Hostname, outcome.Error);
            return CertificateFailures.Issue;
        }
        if (outcome.CertificateId is null)
        {
            return "签发器返回了空证书引用";
        }

        var now = clock.UtcNow;
        domain.MarkAvailable(outcome.CertificateId, now);
        await CertRenewalQueue.QueueAsync(db, options, clock, domain, now, token);
        return null;
    }
}

/// <summary>
/// 续期作业的排队入口。签发成功和每一次续期成功都要重新排下一次，
/// 否则证书走过一轮续期窗口之后就再没人替它续命，直到过期才在页面上暴露出来。
/// </summary>
internal static class CertRenewalQueue
{
    public static async Task QueueAsync(ControlDbContext db, ControlOptions options, IClock clock, DomainReservation domain, DateTime now, CancellationToken token)
    {
        var certificate = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == domain.CertificateId, token);
        if (certificate is null)
        {
            return;
        }
        var next = certificate.NotAfter - TimeSpan.FromDays(Math.Max(options.Gateway.CertificateRenewDays, 1));
        var renewal = await OperationQueue.EnqueueAsync(db, clock, "renew_cert", domain.TenantId, "domain", domain.Id,
            $"renew_cert:{domain.Id}:{certificate.NotAfter:yyyyMMdd}", new { domainId = domain.Id, certificateId = certificate.Id }, token);
        // 续期不是立刻要做的事，把下次执行时间挂到到期窗口上，否则每轮都会空跑一次。
        if (renewal is not null)
        {
            renewal.NextAttemptAt = next > now ? next : now;
        }
    }
}

/// <summary>
/// 证书续期作业。续期成功沿用同一状态机把域名保持在「可用」；失败只标「需处理」并告警，
/// 已经能用的证书不会因为一次续期失败就下线。
/// </summary>
public sealed class CertRenewHandler(
    IEnumerable<ICertificateIssuer> issuers,
    ControlOptions options,
    IClock clock,
    ILogger<CertRenewHandler> logger) : IOperationHandler
{
    public string Kind => "renew_cert";

    public async Task<string?> HandleAsync(ControlDbContext db, BackgroundOperation operation, CancellationToken token)
    {
        var domain = await db.DomainReservations.FirstOrDefaultAsync(d => d.Id == operation.TargetId, token);
        if (domain is null || domain.State is DomainResourceState.Releasing or DomainResourceState.Released or DomainResourceState.PendingVerification)
        {
            return null;
        }
        if (domain.CertificateId is null)
        {
            // 没有证书引用的域名不该有续期作业（排队时证书就在手）。真出现了说明状态被改过，
            // 空跑一次「成功」会把下一轮续期也一起吞掉，所以直接报失败让运营看得见。
            return $"域名 {domain.Hostname} 没有关联证书，无法续期";
        }

        var issuer = issuers.FirstOrDefault(i => i.Applies(domain.Kind));
        if (issuer is null)
        {
            return $"没有域名类型 {domain.Kind} 的证书签发器";
        }
        var outcome = await issuer.IssueAsync(db, domain, token);
        if (outcome.Error is not null)
        {
            var now = clock.UtcNow;
            domain.MarkNeedsAction(CertificateFailures.Renew, now);
            var certificate = await db.Certificates.FirstOrDefaultAsync(c => c.Id == domain.CertificateId, token);
            if (certificate is not null)
            {
                certificate.State = CertificateState.Failed;
                certificate.LastError = CertificateFailures.Renew;
                // 按剩余有效期压缩重试间隔，避免临近到期还在按默认退避慢悠悠重试。
                var window = certificate.NotAfter - now;
                var retry = window > TimeSpan.Zero ? window / 4 : TimeSpan.FromHours(6);
                certificate.NextRetryAt = now + Min(retry, TimeSpan.FromDays(Math.Max(options.Gateway.CertificateRenewDays, 1)));
            }
            logger.LogWarning("证书续期失败 domain={Hostname}: {Error}", domain.Hostname, outcome.Error);
            return outcome.Error;
        }

        var issued = clock.UtcNow;
        // 续期器可能复用原证书记录（返回空引用），此时域名上的引用要原样保留，
        // 写成 null 会把下一次续期连同证书归属一起弄丢。
        domain.MarkAvailable(outcome.CertificateId ?? domain.CertificateId, issued);
        await db.Certificates.Where(c => c.Id == domain.CertificateId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RenewedAt, issued), token);
        await CertRenewalQueue.QueueAsync(db, options, clock, domain, issued, token);
        return null;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
