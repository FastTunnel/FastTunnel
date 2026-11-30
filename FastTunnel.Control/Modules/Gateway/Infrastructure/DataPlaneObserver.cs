// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Control.Modules.Gateway.Infrastructure;

/// <summary>
/// 数据面在线观测：把域名页的两个状态接到线上真实情况，而不是停留在数据库默认值。
///
/// 设计要点：
///   - 一轮里先把所有外部 IO（数据面 WebList 拉取、各域名 HTTPS 证书握手）并发跑完拿到结果，
///     再串行落到 Scoped 的 <see cref="ControlDbContext"/> 上一次性保存——DbContext 不是线程安全的，
///     探测本身不碰库，避免并发写跟踪器；
///   - 拉取 WebList 失败时整轮跳过「使用状态」回写，绝不因为控制面这一侧瞬时不可达就把全部域名刷成离线；
///   - 证书探测只在确实拿到覆盖该域名、非 ingress 假证书、未临近过期的真证书时才置「可用」，
///     并把这张公网证书登记成一条 <see cref="TlsCertificate"/>，让详情页的到期时间来自实况而非臆造。
///
/// <see cref="ObservationOptions.DataPlaneBaseUrl"/> 为空即整块停用，standalone 私有模式不受影响。
/// </summary>
public sealed class DataPlaneObserver(
    IServiceScopeFactory scopes,
    ControlOptions options,
    IConfiguration configuration,
    IClock clock,
    ILogger<DataPlaneObserver> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    // 距过期不足此窗口即视为「不可用」，避免页面显示可用而访客很快吃到证书过期。
    private static readonly TimeSpan CertExpiryMargin = TimeSpan.FromDays(1);

    private readonly HttpClient http = new() { Timeout = ApiTimeout };

    // 数据面令牌缓存：登录一次用满有效期窗口，避免每轮都打 /api/Account/GetToken。
    private string? cachedToken;
    private DateTime tokenCachedAtUtc;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cfg = options.Observation;
        if (string.IsNullOrWhiteSpace(cfg.DataPlaneBaseUrl))
        {
            logger.LogInformation("未配置 Observation:DataPlaneBaseUrl，数据面在线观测停用");
            return;
        }
        var interval = TimeSpan.FromSeconds(Math.Max(cfg.IntervalSeconds, 5));
        // 启动先等一会：冷启动时数据面与网络未必就绪，让它先起来再观测，减少首轮误判。
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ObserveOnceAsync(cfg, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "数据面在线观测轮次失败");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }

    private async Task ObserveOnceAsync(ObservationOptions cfg, CancellationToken token)
    {
        var now = clock.UtcNow;
        var matchTenant = !string.IsNullOrWhiteSpace(configuration["TunnelAccess:NodeSecret"]);

        // 阶段一：拉取在线 Web 映射（数据面是唯一真相源；失败则本轮不动使用状态）。
        var webRows = await FetchMappingRowsAsync(cfg, "GetAllWebList", token);
        var onlineHosts = webRows?.EnumerateArray()
            .Where(row => row.TryGetProperty("host", out var host) && host.ValueKind == JsonValueKind.String)
            .Select(row => (row.GetProperty("host").GetString()!.Trim().TrimEnd('.').ToLowerInvariant(),
                matchTenant ? ReadString(row, "subject") : null)).ToHashSet();

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var domains = await db.DomainReservations
            .Where(d => d.State != DomainResourceState.Releasing && d.State != DomainResourceState.Released)
            .ToListAsync(token);
        var addresses = await db.TcpAddresses.Where(a => a.State == TcpAddressState.Reserved).ToListAsync(token);
        var forwardRows = addresses.Count == 0 ? null : await FetchMappingRowsAsync(cfg, "GetAllForwardList", token);
        var onlinePorts = forwardRows?.EnumerateArray()
            .Where(row => row.TryGetProperty("protocol", out var protocol) && protocol.ValueKind == JsonValueKind.String
                && string.Equals(protocol.GetString(), "TCP", StringComparison.OrdinalIgnoreCase)
                && row.TryGetProperty("remotePort", out var port) && port.ValueKind == JsonValueKind.Number)
            .Select(row => (row.GetProperty("remotePort").GetInt32(), matchTenant ? ReadString(row, "tenantId") : null)).ToHashSet();

        // 阶段二：对需要推进/核对资源状态的域名并发做 HTTPS 证书探测。只读，不碰 DbContext。
        var candidates = domains
            .Where(d => d.State is DomainResourceState.PendingIssuance
                or DomainResourceState.Available
                or DomainResourceState.NeedsAction)
            .Select(d => d.Hostname)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var probes = await ProbeCertificatesAsync(candidates, token);

        var changed = 0;
        var provenDomains = new List<string>();

        if (onlinePorts is not null)
        {
            foreach (var address in addresses)
            {
                var observed = onlinePorts.Contains((address.Port, matchTenant ? address.TenantId : null))
                    ? DomainUsageState.Online : DomainUsageState.Offline;
                if (address.UsageState != observed)
                {
                    address.SetUsageState(observed, now);
                    changed++;
                }
            }
        }

        // 阶段三：串行落库。
        if (onlineHosts is not null)
        {
            foreach (var domain in domains)
            {
                var observed = onlineHosts.Contains((domain.Hostname, matchTenant ? domain.TenantId : null))
                    ? DomainUsageState.Online
                    : DomainUsageState.Offline;
                if (domain.UsageState != observed)
                {
                    domain.SetUsageState(observed, now);
                    changed++;
                }
            }
        }

        foreach (var domain in domains)
        {
            if (!probes.TryGetValue(domain.Hostname, out var probe))
            {
                continue;
            }
            if (probe.Valid)
            {
                provenDomains.Add(domain.Id);
                var certId = await UpsertCertificateAsync(db, domain, probe, now, token);
                if (domain.State != DomainResourceState.Available || domain.CertificateId != certId)
                {
                    domain.MarkAvailable(certId, now);
                    changed++;
                }
            }
            else if (domain.State == DomainResourceState.Available)
            {
                // 之前可用、现在探测确认公网已拿不到有效证书：转「需处理」而不是假装还在服务。
                domain.MarkNeedsAction(probe.Reason ?? "公网 HTTPS 证书探测失败", now);
                changed++;
            }
        }

        // 公网实测已经拿到覆盖该域名的有效证书，同域名仍在排队的签发/续期作业就此失去意义：
        // 它们多是「在线观测」启用之前入队的，跑满重试后永久停在「失败」，让域名页同时出现
        // 「已部署」和一条平台内部配置项的报错，还把健康检查的失败计数一直抬着。
        // Running 的不碰——它正在写回结果，收了对账会被覆盖；本轮跑完下一轮自然接上。
        if (provenDomains.Count > 0)
        {
            await db.Operations
                .Where(o => o.TargetType == "domain" && o.TargetId != null && provenDomains.Contains(o.TargetId)
                    && (o.Kind == "issue_cert" || o.Kind == "renew_cert")
                    && (o.State == OperationState.Pending || o.State == OperationState.Failed))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.State, OperationState.Superseded)
                    .SetProperty(o => o.FinishedAt, now)
                    .SetProperty(o => o.UpdatedAt, now), token);
        }

        if (changed > 0)
        {
            await db.SaveChangesAsync(token);
            logger.LogInformation("在线观测更新 {Count} 条地址状态", changed);
        }
    }

    private static string? ReadString(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<JsonElement?> FetchMappingRowsAsync(ObservationOptions cfg, string action, CancellationToken token)
    {
        try
        {
            var jwt = await GetTokenAsync(cfg, token);
            if (jwt is null)
            {
                return null;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get,
                cfg.DataPlaneBaseUrl!.TrimEnd('/') + "/api/System/" + action);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var response = await http.SendAsync(request, token);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                cachedToken = null;
            }
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("拉取数据面映射 {Action} 失败 HTTP {Status}", action, (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return doc.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("rows", out var rows)
                && rows.ValueKind == JsonValueKind.Array
                ? rows.Clone()
                : null;
        }
        catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
        {
            logger.LogWarning(error, "拉取数据面映射 {Action} 异常", action);
            return null;
        }
    }

    private async Task<string?> GetTokenAsync(ObservationOptions cfg, CancellationToken token)
    {
        // 令牌在服务端默认 120 分钟有效；缓存到 100 分钟后主动重登，留足余量避免临界过期。
        if (cachedToken is not null && clock.UtcNow - tokenCachedAtUtc < TimeSpan.FromMinutes(100))
        {
            return cachedToken;
        }
        if (string.IsNullOrWhiteSpace(cfg.DataPlaneAccount) || string.IsNullOrWhiteSpace(cfg.DataPlanePassword))
        {
            logger.LogWarning("已配置 DataPlaneBaseUrl 但缺少 Observation:DataPlaneAccount/Password，无法取用在线映射");
            return null;
        }

        var body = JsonSerializer.Serialize(new { name = cfg.DataPlaneAccount, password = cfg.DataPlanePassword }, Json);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.PostAsync(
                cfg.DataPlaneBaseUrl!.TrimEnd('/') + "/api/Account/GetToken", content, token);
            var payload = await response.Content.ReadAsStringAsync(token);
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
            {
                cachedToken = data.GetString();
                tokenCachedAtUtc = clock.UtcNow;
                return cachedToken;
            }
            logger.LogWarning("数据面登录未返回令牌：{Error}",
                doc.RootElement.TryGetProperty("errorMessage", out var e) ? e.GetString() : "无错误信息");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "数据面登录异常");
        }
        return null;
    }

    private async Task<Dictionary<string, CertProbeResult>> ProbeCertificatesAsync(IReadOnlyList<string> hostnames, CancellationToken token)
    {
        var results = new Dictionary<string, CertProbeResult>(StringComparer.OrdinalIgnoreCase);
        if (hostnames.Count == 0)
        {
            return results;
        }
        var gate = new SemaphoreSlim(Math.Max(options.Observation.MaxConcurrency, 1));
        var tasks = hostnames.Select(async host =>
        {
            await gate.WaitAsync(token);
            try
            {
                var probe = await ProbeOneAsync(host, token);
                lock (results)
                {
                    results[host] = probe;
                }
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks);
        return results;
    }

    private static async Task<CertProbeResult> ProbeOneAsync(string hostname, CancellationToken token)
    {
        try
        {
            using var client = new TcpClient();
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectCts.CancelAfter(ConnectTimeout);
                await client.ConnectAsync(hostname, 443, connectCts.Token);
            }

            // 自己接管证书校验：目标是「拿到边缘实际下发的证书」并检查其内容，
            // 而不是用链可信度判定（内网/自签链可能不可信，但证书内容才是页面要展示的事实）。
            // 回调只在构造函数设置一次：SslClientAuthenticationOptions 再设会抛
            // "option was already set in the SslStream constructor"，导致握手整体失败、探测恒不通过。
            X509Certificate2? peer = null;
            using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false,
                (sender, cert, chain, errors) =>
                {
                    if (cert is X509Certificate2 c)
                    {
                        peer = X509CertificateLoader.LoadCertificate(c.RawData);
                    }
                    return true;
                });

            using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshakeCts.CancelAfter(ConnectTimeout);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = hostname,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, handshakeCts.Token);
            }

            if (peer is null)
            {
                return new CertProbeResult(false, null, null, null, null, "TLS 握手未返回证书");
            }
            using (peer)
            {
                if (IsIngressFakeCert(peer))
                {
                    return new CertProbeResult(false, null, null, null, null,
                        "边缘仍下发 ingress 默认证书，租户证书尚未生效");
                }
                var now = DateTime.UtcNow;
                if (!Covers(peer, hostname))
                {
                    return new CertProbeResult(false, peer.NotBefore.ToUniversalTime(), peer.NotAfter.ToUniversalTime(),
                        IssuerName(peer), null, $"证书可用名未覆盖 {hostname}");
                }
                if (peer.NotAfter - now <= CertExpiryMargin)
                {
                    return new CertProbeResult(false, peer.NotBefore.ToUniversalTime(), peer.NotAfter.ToUniversalTime(),
                        IssuerName(peer), null, $"证书将于 {peer.NotAfter:yyyy-MM-dd} UTC 过期");
                }
                // 导出 leaf 公钥证书 PEM（不含私钥）随结论带回，让证书记录忠实反映公网实际下发的那张。
                var pem = "-----BEGIN CERTIFICATE-----\n"
                    + Convert.ToBase64String(peer.RawData, Base64FormattingOptions.InsertLineBreaks)
                    + "\n-----END CERTIFICATE-----";
                return new CertProbeResult(true, peer.NotBefore.ToUniversalTime(), peer.NotAfter.ToUniversalTime(),
                    IssuerName(peer), pem, null);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new CertProbeResult(false, null, null, null, null, $"HTTPS 探测失败：{error.Message}");
        }
    }

    private static async Task<string> UpsertCertificateAsync(ControlDbContext db, DomainReservation domain, CertProbeResult probe, DateTime now, CancellationToken token)
    {
        var pem = probe.ChainPem ?? string.Empty;
        var existing = await db.Certificates.FirstOrDefaultAsync(c => c.Hostname == domain.Hostname, token);
        if (existing is not null)
        {
            existing.ChainPem = pem;
            existing.State = CertificateState.Deployed;
            existing.NotBefore = probe.NotBefore ?? existing.NotBefore;
            existing.NotAfter = probe.NotAfter ?? existing.NotAfter;
            existing.Issuer = probe.Issuer ?? existing.Issuer;
            existing.DeployedAt ??= now;
            existing.LastError = null;
            return existing.Id;
        }

        var row = new TlsCertificate
        {
            Id = Ids.New("crt"),
            TenantId = domain.TenantId,
            Hostname = domain.Hostname,
            ChainPem = pem,
            // 私钥由边缘 ingress/cert-manager 持有，控制面只观测公网下发的证书，从不接触私钥。
            PrivateKeyRef = "edge://ingress",
            Issuer = probe.Issuer ?? string.Empty,
            State = CertificateState.Deployed,
            NotBefore = probe.NotBefore ?? now,
            NotAfter = probe.NotAfter ?? now,
            DeployedAt = now,
            CreatedAt = now,
        };
        db.Certificates.Add(row);
        return row.Id;
    }

    /// <summary>识别 ingress-nginx 未命中租户证书时回落到那张内置假证书。</summary>
    private static bool IsIngressFakeCert(X509Certificate2 cert)
    {
        var subject = cert.Subject ?? string.Empty;
        var issuer = cert.Issuer ?? string.Empty;
        return subject.Contains("Kubernetes Ingress Controller Fake Certificate", StringComparison.OrdinalIgnoreCase)
            || issuer.Contains("Acme Co", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("ingress-nginx-default", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Covers(X509Certificate2 cert, string hostname)
    {
        var host = hostname.Trim().TrimEnd('.').ToLowerInvariant();
        var names = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(x => x.EnumerateDnsNames())
            .ToList();
        var common = cert.GetNameInfo(X509NameType.DnsName, false);
        if (!string.IsNullOrWhiteSpace(common))
        {
            names.Add(common);
        }
        foreach (var name in names.Select(n => n.Trim().TrimEnd('.').ToLowerInvariant()))
        {
            if (name.Length == 0)
            {
                continue;
            }
            if (name == host)
            {
                return true;
            }
            // 通配符只匹配一层标签，与浏览器判定一致。
            if (name.StartsWith("*.", StringComparison.Ordinal)
                && host.EndsWith(name[1..], StringComparison.Ordinal)
                && host[..^name.Length].IndexOf('.') < 0)
            {
                return true;
            }
        }
        return false;
    }

    private static string IssuerName(X509Certificate2 cert)
    {
        var cn = cert.GetNameInfo(X509NameType.SimpleName, true);
        return string.IsNullOrWhiteSpace(cn) ? cert.Issuer : cn;
    }

    /// <summary>单域名证书探测结论。<see cref="ChainPem"/> 仅为公网下发的 leaf 公钥证书，不含私钥。</summary>
    private sealed record CertProbeResult(
        bool Valid,
        DateTime? NotBefore,
        DateTime? NotAfter,
        string? Issuer,
        string? ChainPem,
        string? Reason);
}
