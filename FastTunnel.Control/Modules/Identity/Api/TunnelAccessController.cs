using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Contracts;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Modules.Network.Application;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FastTunnel.Control.Modules.Identity.Api;

[ApiController]
public sealed class TunnelAccessController(
    ControlDbContext db, TenantAccess access, IConfiguration configuration,
    ControlOptions options, PlatformFlags flags, AuditWriter audit, IClock clock,
    DomainService domains, DeviceService devices) : ControllerBase
{
    internal const string Scope = "tunnel:connect";
    private const string MeshScope = "mesh:connect";

    /// <summary>配对码等待浏览器确认的窗口。超过就要在客户端重新发起，不给挂着不管的挑战续期。</summary>
    private static readonly TimeSpan PairingLifetime = TimeSpan.FromMinutes(5);

    [Authorize(Policy = AuthSchemes.Any)]
    [HttpGet("v1/tenants/{tenantId}/tunnel-access")]
    public async Task<IActionResult> Status(string tenantId, CancellationToken token)
    {
        var tenant = await RequireOwnerAsync(tenantId);
        var id = KeyId(tenant.Id);
        var key = await db.AuthKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == id, token);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { available = TrySettings(out _, out _), active = key?.IsUsable(clock.UtcNow) == true });
    }

    /// <summary>
    /// 客户端登录后取服务端已就绪的配置：工作空间名与可发布的域名标签。域名归服务端管，
    /// 本机端口归命令行管（ngrok 式 <c>http &lt;本地端口&gt;</c>），这里刻意不回端口。
    /// 这条通道只认接入令牌本身（按摘要查表），不让它进控制面的凭据体系：
    /// 那类令牌的用途是连节点转发流量，不该拿到任何管理台身份。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("v1/tunnel-access/config")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> ClientConfig([FromBody] AccessCredential request, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        if (!TrySettings(out var agentUrl, out _))
        {
            return NotFound(new { code = "tunnel_access_unavailable" });
        }
        var key = await db.AuthKeys.AsNoTracking().SingleOrDefaultAsync(
            k => k.SecretDigest == CredentialDigests.Of(request.Token ?? string.Empty), token);
        if (key?.TenantId is not { Length: > 0 } tenantId || key.Kind != AuthKeyKind.Agent
            || !key.Scopes.Contains(Scope) || !key.IsUsable(clock.UtcNow))
        {
            return Unauthorized(new { code = "access_token_invalid", message = "接入令牌无效，请在客户端重新登录" });
        }
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId
            && t.Status == TenantStatus.Active && t.Owner!.Status == AccountStatus.Active, token);
        if (tenant is null)
        {
            return Unauthorized(new { code = "access_token_invalid", message = "接入令牌无效，请在客户端重新登录" });
        }
        var profile = await ProfileAsync(tenant, token);
        return Ok(new { profile.Workspace, profile.Root, profile.Hosts, profile.Reserved,
            agentUrl, mesh = key.Scopes.Contains(MeshScope) });
    }


    [Authorize(Policy = AuthSchemes.Any)]
    [HttpPost("v1/tenants/{tenantId}/tunnel-access")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Issue(string tenantId, [FromQuery] bool? replace, CancellationToken token)
    {
        var tenant = await RequireOwnerAsync(tenantId);
        if (!TrySettings(out var agentUrl, out _))
        {
            throw new ControlException("tunnel_access_unavailable", "平台尚未配置客户端接入节点", 503);
        }

        var key = await db.AuthKeys.FindAsync([KeyId(tenant.Id)], token);
        if (replace == false && key?.IsUsable(clock.UtcNow) == true)
        {
            throw ControlException.Conflict("tunnel_access_exists", "已配置过客户端。使用原客户端，或在接入设置中更换配置。");
        }

        var secret = await MintAsync(tenant, token);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { token = secret, agentUrl });
    }

    [Authorize(Policy = AuthSchemes.Any)]
    [HttpDelete("v1/tenants/{tenantId}/tunnel-access")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> Revoke(string tenantId, CancellationToken token)
    {
        var tenant = await RequireOwnerAsync(tenantId);
        var key = await db.AuthKeys.FindAsync([KeyId(tenant.Id)], token);
        if (key is not null && key.RevokedAt is null)
        {
            key.RevokedAt = clock.UtcNow;
            audit.Record("tunnel_access.revoke", tenant.Id, "auth_key", key.Id, null);
            try
            {
                await db.SaveChangesAsync(token);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw ControlException.Conflict("tunnel_access_changed", "接入令牌已被其他操作修改，请重试");
            }
        }
        return NoContent();
    }

    [AllowAnonymous]
    [HttpPost("internal/tunnel-access/resolve")]
    public async Task<IActionResult> Resolve([FromBody] ResolveRequest request, CancellationToken token)
    {
        if (!TrySettings(out _, out var secret))
        {
            return NotFound();
        }
        var supplied = Request.Headers["X-FastTunnel-Node-Secret"].ToString();
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(secret)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
        {
            return Unauthorized();
        }
        if (request.Digest?.Length != 64)
        {
            return BadRequest();
        }
        var key = await db.AuthKeys.AsNoTracking().SingleOrDefaultAsync(k => k.SecretDigest == request.Digest, token);
        if (key is null || key.TenantId is null || key.Kind != AuthKeyKind.Agent || !key.Scopes.Contains(Scope) || !key.IsUsable(clock.UtcNow))
        {
            return NotFound();
        }
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == key.TenantId && t.Status == TenantStatus.Active
            && t.OwnerAccountId == key.OwnerAccountId && t.Owner!.Status == AccountStatus.Active, token);
        if (tenant is null)
        {
            return NotFound();
        }

        var hosts = await flags.IsEnabledAsync("https_enabled", options.Features.HttpsEnabled, tenant.Id, token)
            ? await db.DomainReservations.AsNoTracking().Where(d => d.TenantId == tenant.Id
                && (d.State == DomainResourceState.Available || (d.Kind != DomainKind.BringYourOwn && d.State == DomainResourceState.PendingIssuance)))
                .OrderBy(d => d.Hostname).Select(d => new { d.Hostname, d.Kind }).ToArrayAsync(token)
            : [];
        var ports = tenant.TcpEnabled && await flags.IsEnabledAsync("tcp_enabled", options.Features.TcpEnabled, tenant.Id, token)
            ? await db.TcpAddresses.AsNoTracking().Where(a => a.TenantId == tenant.Id && a.State == TcpAddressState.Reserved)
                .OrderBy(a => a.Port).Select(a => a.Port).ToArrayAsync(token)
            : [];
        var fingerprint = key.Scopes.Contains(MeshScope)
            ? await db.DeviceChallenges.AsNoTracking().Where(c => c.Id == key.UsedDeviceId
                && c.ApprovedByAccountId == key.OwnerAccountId && c.State == ChallengeState.Consumed)
                .Select(c => c.SessionPublicKey).SingleOrDefaultAsync(token)
            : null;
        Response.Headers.CacheControl = "no-store";
        return Ok(new { tenantId = tenant.Id, hosts = hosts.Select(d => d.Hostname), ports, maxEndpoints = tenant.MaxEdges,
            meshAccountId = fingerprint is null ? null : key.OwnerAccountId,
            meshDeviceId = fingerprint is null ? null : key.Id,
            meshFingerprint = fingerprint,
            defaultHost = hosts.FirstOrDefault(d => d.Kind == DomainKind.Development)?.Hostname,
            bandwidthLimit = tenant.MaxBandwidthMbps > 0 ? (long?)tenant.MaxBandwidthMbps * 125_000 : null });
    }

    /// <summary>
    /// 桌面客户端登录第一步：匿名申请一次性配对挑战。明文只回给发起的应用，库里留摘要；
    /// 深链落点是门户 <c>/client/pair</c> 独立确认页，用户在浏览器里登录后确认，应用再轮询兑换。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("v1/pairing/start")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> StartPairing(
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] PairingStart? request,
        CancellationToken token)
    {
        if (!TrySettings(out _, out _))
        {
            throw new ControlException("tunnel_access_unavailable", "平台尚未配置客户端接入节点", 503);
        }

        var fingerprint = request?.Fingerprint;
        if (fingerprint is not null && (fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit)))
            return BadRequest();

        var now = clock.UtcNow;
        var pairing = Ids.Secret(32);
        db.DeviceChallenges.Add(new DeviceChallenge
        {
            Id = Ids.New("chal"),
            TokenDigest = CredentialDigests.Of(pairing),
            ExpiresAt = now + PairingLifetime,
            CreatedAt = now,
            SessionPublicKey = fingerprint,
            ClientIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
        });
        await db.SaveChangesAsync(token);

        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            pairing,
            verifyUrl = AntiEnumeration.Link($"https://{options.Gateway.ConsoleDomain}", "client/pair", pairing),
            expiresIn = (int)PairingLifetime.TotalSeconds,
        });
    }

    /// <summary>浏览器里由工作空间所有者批准配对。批准只把挑战绑到工作空间，令牌要等应用兑换时才签发。</summary>
    [Authorize(Policy = AuthSchemes.Any)]
    [HttpPost("v1/tenants/{tenantId}/pairing/approve")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> ApprovePairing(string tenantId, [FromBody] PairingRequest request, CancellationToken token)
    {
        var tenant = await RequireOwnerAsync(tenantId);
        var challenge = await FindPairingAsync(request.Pairing, token);
        challenge.Approve(tenant.OwnerAccountId, clock.UtcNow);
        challenge.TenantId = tenant.Id;
        audit.Record("tunnel_access.pairing", tenant.Id, "device_challenge", challenge.Id, null);
        await db.SaveChangesAsync(token);
        return Ok(new { approved = true });
    }

    /// <summary>
    /// 应用轮询兑换：未批准回 202 让客户端继续等，批准后签发接入令牌并立刻消费挑战，
    /// 同一条配对码第二次兑换拿不到任何东西。过期、失效、工作空间停用统一回 410，
    /// 不让轮询方通过状态码区分挑战是「还没批准」还是「已经作废」。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("v1/pairing/poll")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> PollPairing([FromBody] PairingRequest request, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        var challenge = await db.DeviceChallenges
            .FirstOrDefaultAsync(c => c.TokenDigest == CredentialDigests.Of(request.Pairing ?? string.Empty), token);
        var now = clock.UtcNow;
        if (challenge is null || challenge.ConsumedAt is not null || challenge.State is ChallengeState.Cancelled or ChallengeState.Consumed)
        {
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }
        if (challenge.State == ChallengeState.Pending)
        {
            if (challenge.ExpiresAt > now)
            {
                return StatusCode(StatusCodes.Status202Accepted);
            }
            challenge.State = ChallengeState.Cancelled;
            await db.SaveChangesAsync(token);
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }
        if (challenge.ExpiresAt <= now || challenge.TenantId is null || !TrySettings(out var agentUrl, out _))
        {
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == challenge.TenantId
            && t.Status == TenantStatus.Active && t.Owner!.Status == AccountStatus.Active, token);
        if (tenant is null || challenge.ApprovedByAccountId != tenant.OwnerAccountId)
        {
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }

        var mesh = challenge.SessionPublicKey is not null;
        if (mesh && !VerifyDevice(challenge.SessionPublicKey!, request))
            return Unauthorized();

        string secret;
        string enrollKeyId;
        if (mesh)
        {
            var credential = await RedeemMeshAsync(challenge, tenant, token);
            if (credential is null)
                return StatusCode(StatusCodes.Status410Gone, Expired);
            (secret, enrollKeyId) = credential.Value;
        }
        else
        {
            secret = await MintAsync(tenant, token);
            enrollKeyId = KeyId(tenant.Id);
            challenge.State = ChallengeState.Consumed;
            challenge.ConsumedAt = clock.UtcNow;
            audit.Record("tunnel_access.pairing_redeem", tenant.Id, "device_challenge", challenge.Id, null);
            await db.SaveChangesAsync(token);
        }

        // 落/刷新设备台账行（C 端「客户端管理」的数据源）：有设备指纹才登记，按指纹确定性派生设备号，
        // 同一台机器重复登录更新同一行。兑换已提交，这里独立一次写入，属于旁路观测数据，不参与令牌成败。
        var deviceId = await EnrollDeviceAsync(tenant.Id, challenge.SessionPublicKey, enrollKeyId, request, token);
        // workspace 与令牌一起回：门户右上角显示的就是工作空间名，客户端不报身份的话，
        // 用户拿 A 账号的令牌配 B 账号的门户页面，只会把「离线」当成故障。
        // 域名列表一起回：不写 --domain 的发布落在开发域名上，客户端开多路隧道时也从这里挑标签。
        var profile = await ProfileAsync(tenant, token);
        return Ok(new
        {
            token = secret, agentUrl, workspace = profile.Workspace, mesh,
            root = profile.Root, hosts = profile.Hosts, reserved = profile.Reserved,
            deviceId,
        });
    }

    public sealed record ResolveRequest(string? Digest);

    public sealed record PairingStart(string? Fingerprint);

    /// <summary>
    /// 配对兑换请求。<c>Hostname/Os/Arch/ClientVersion</c> 是客户端自报的台账信息，
    /// 仅用于「客户端管理」页展示；旧客户端不发送时留空，不影响登录。
    /// </summary>
    public sealed record PairingRequest(string? Pairing, string? Certificate = null, string? Proof = null,
        string? Hostname = null, string? Os = null, string? Arch = null, string? ClientVersion = null);

    /// <summary>
    /// 有设备指纹才登记台账。指纹即挑战绑定的设备证书 SHA-256（StartPairing 已校验格式）；
    /// 无指纹的历史/异常配对不伪造设备行。返回登记出的设备号（供客户端心跳），未登记时为 null。
    /// </summary>
    private async Task<string?> EnrollDeviceAsync(string tenantId, string? fingerprint, string enrollKeyId,
        PairingRequest request, CancellationToken token)
    {
        if (fingerprint is not { Length: 64 } || !fingerprint.All(Uri.IsHexDigit))
        {
            return null;
        }
        var metadata = new DeviceService.DeviceMetadata(request.Hostname, request.Os, request.Arch, request.ClientVersion);
        var device = await devices.RecordLoginAsync(tenantId, fingerprint.ToLowerInvariant(), enrollKeyId, metadata, clock.UtcNow, token);
        await db.SaveChangesAsync(token);
        return device.Id;
    }

    private async Task<(string Secret, string KeyId)?> RedeemMeshAsync(DeviceChallenge challenge, Tenant tenant, CancellationToken token)
    {
        await domains.EnsureDevelopmentAsync(tenant, token);
        var now = clock.UtcNow;
        var secret = NewSecret();
        // The key ID reserves an address offset for the lifetime of this credential.
        string id;
        do { id = $"mesh-{RandomNumberGenerator.GetInt32(1, 0x3fffff):x6}"; }
        while (await db.AuthKeys.AnyAsync(k => k.Id == id, token));

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var claimed = await db.DeviceChallenges.Where(c => c.Id == challenge.Id && c.State == ChallengeState.Approved
                && c.ConsumedAt == null && c.ExpiresAt > now)
            .ExecuteUpdateAsync(change => change.SetProperty(c => c.State, ChallengeState.Consumed)
                .SetProperty(c => c.ConsumedAt, now).SetProperty(c => c.DeviceId, id), token);
        if (claimed == 0)
            return null;

        db.AuthKeys.Add(new AuthKey
        {
            Id = id, TenantId = tenant.Id, Kind = AuthKeyKind.Agent, Label = id,
            SecretDigest = KeyFormats.Digest(secret), SecretHint = secret[..16],
            Scopes = [Scope, MeshScope], SingleUse = false, CreatedAt = now,
            OwnerAccountId = challenge.ApprovedByAccountId, CreatedByAccountId = challenge.ApprovedByAccountId,
            UsedDeviceId = challenge.Id,
        });
        audit.Record("tunnel_access.pairing_redeem", tenant.Id, "device_challenge", challenge.Id, null);
        try
        {
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateException error) when (DbConflicts.IsUniqueViolation(error))
        {
            throw ControlException.Conflict("tunnel_access_changed", "接入令牌已被其他操作修改，请重试");
        }
        return (secret, id);
    }

    private static bool VerifyDevice(string fingerprint, PairingRequest request)
    {
        if (request.Certificate is not { Length: > 0 and <= 4096 }
            || request.Proof is not { Length: > 0 and <= 256 })
            return false;

        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(request.Certificate));
            using var key = cert.GetECDsaPublicKey();
            return string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256), fingerprint, StringComparison.OrdinalIgnoreCase)
                && key?.VerifyData(Encoding.UTF8.GetBytes(request.Pairing!), Convert.FromBase64String(request.Proof),
                    HashAlgorithmName.SHA256) == true;
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return false;
        }
    }

    private static string NewSecret() =>
        KeyFormats.AgentPrefix + "tunnel_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public sealed record AccessCredential(string? Token);

    [AllowAnonymous]
    [HttpPost("v1/pairing/logout")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> Logout([FromBody] AccessCredential request, CancellationToken token)
    {
        var digest = CredentialDigests.Of(request.Token ?? string.Empty);
        var key = await db.AuthKeys.SingleOrDefaultAsync(k => k.SecretDigest == digest, token);
        if (key is { RevokedAt: null } && key.Scopes.Contains(MeshScope))
        {
            key.Revoke("Agent 退出登录", clock.UtcNow);
            await db.SaveChangesAsync(token);
        }
        return NoContent();
    }

    private static readonly object Expired = new { code = "pairing_expired", message = "配对已失效，请在客户端重新登录" };

    private async Task<string> MintAsync(Tenant tenant, CancellationToken token)
    {
        // 节点要按 defaultHost 给没填 SubDomain 的客户端分配地址，所以签发令牌时就得有这条域名记录，
        // 不能等用户先进门户。
        await domains.EnsureDevelopmentAsync(tenant, token);
        var id = KeyId(tenant.Id);
        var key = await db.AuthKeys.FindAsync([id], token);
        var now = clock.UtcNow;
        var secret = NewSecret();
        if (key is null)
        {
            key = new AuthKey
            {
                Id = id, TenantId = tenant.Id, Kind = AuthKeyKind.Agent, Label = "公网隧道",
                SecretDigest = KeyFormats.Digest(secret), SecretHint = secret[..16],
                Scopes = [Scope], SingleUse = false, CreatedAt = now,
            };
            db.AuthKeys.Add(key);
        }
        else
        {
            key.SecretDigest = KeyFormats.Digest(secret);
            key.SecretHint = secret[..16];
            key.RevokedAt = null;
            key.RevokedReason = null;
        }
        key.OwnerAccountId = tenant.OwnerAccountId;
        key.CreatedByAccountId = tenant.OwnerAccountId;
        audit.Record("tunnel_access.issue", tenant.Id, "auth_key", id, null);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || DbConflicts.IsUniqueViolation(error))
        {
            throw ControlException.Conflict("tunnel_access_changed", "接入令牌已被其他操作修改，请重试");
        }
        return secret;
    }

    private async Task<DeviceChallenge> FindPairingAsync(string? pairing, CancellationToken token)
    {
        var digest = CredentialDigests.Of(pairing ?? string.Empty);
        var challenge = await db.DeviceChallenges.FirstOrDefaultAsync(c => c.TokenDigest == digest, token);
        if (challenge is null)
        {
            throw ControlException.Validation("配对码无效，请在客户端重新发起登录");
        }
        return challenge;
    }

    /// <summary>
    /// 工作空间可用的公网子域名标签，与 <c>internal/tunnel-access/resolve</c> 的 hosts 同一口径：
    /// 客户端一条 <c>http 3000</c> 不带标签时节点就落在开发域名上，带标签时只能落在这里列出的域名里。
    /// 只给标签不给完整域名：节点是按 <c>${SubDomain}.${WebDomain}</c> 拼的，标签才是客户端要填的那一段。
    /// 自带域名（BringYourOwn）不在列表里，它走的是 WWW 声明与 DNS 归属验证，不是这条简单通道。
    /// </summary>
    private async Task<ClientTunnelProfile> ProfileAsync(Tenant tenant, CancellationToken token)
    {
        var root = options.Gateway.EdgeDomain?.Trim().TrimStart('.').ToLowerInvariant();
        var suffix = string.IsNullOrEmpty(root) ? null : "." + root;
        var rows = await db.DomainReservations.AsNoTracking().Where(d => d.TenantId == tenant.Id
            && d.Kind != DomainKind.BringYourOwn
            && (d.State == DomainResourceState.Available || d.State == DomainResourceState.PendingIssuance))
            // 枚举顺序即优先级：开发域名排在最前，客户端默认落点就是它。
            .OrderBy(d => d.Kind).ThenBy(d => d.Hostname)
            .Select(d => new { d.Hostname, d.Kind }).ToArrayAsync(token);
        if (suffix is null)
        {
            return new ClientTunnelProfile(tenant.Name, null, [], null);
        }
        var labels = rows.Where(d => d.Hostname.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Hostname[..^suffix.Length]).ToArray();
        var reserved = rows.FirstOrDefault(d => d.Kind == DomainKind.Development
            && d.Hostname.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        return new ClientTunnelProfile(tenant.Name, root, labels, reserved is null
            ? null
            : reserved.Hostname[..^suffix.Length]);
    }

    /// <param name="Workspace">工作空间名，客户端用它证明「这条令牌属于哪个门户」。</param>
    /// <param name="Root">平台公网根域，公网地址 = <c>标签.Root</c>。</param>
    /// <param name="Hosts">该工作空间已预留、客户端可用的子域名标签。</param>
    /// <param name="Reserved">默认落点标签（开发域名），门户没预留时为 null。</param>
    public sealed record ClientTunnelProfile(string Workspace, string? Root, string[] Hosts, string? Reserved);

    private async Task<Tenant> RequireOwnerAsync(string tenantId)
    {
        var caller = new Caller(User);
        if (!caller.IsBrowser)
        {
            throw ControlException.Forbidden("请在控制台登录后管理接入令牌");
        }
        var (tenant, _) = await access.RequireAsync(caller, tenantId, MemberAction.CreateAgentKey);
        if (tenant.OwnerAccountId != caller.RequireSubject())
        {
            throw ControlException.Forbidden("只有工作空间所有者可以管理接入令牌");
        }
        return tenant;
    }

    private bool TrySettings(out string agentUrl, out string secret)
    {
        agentUrl = configuration["TunnelAccess:AgentUrl"] ?? string.Empty;
        secret = configuration["TunnelAccess:NodeSecret"] ?? string.Empty;
        return secret.Length >= 32 && Uri.TryCreate(agentUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.AbsolutePath == "/" && uri.UserInfo.Length == 0
            && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }

    private static string KeyId(string tenantId) => "key_" + KeyFormats.Digest("tunnel:" + tenantId)[..32];
}
