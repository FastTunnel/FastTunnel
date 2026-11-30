using System;
using System.Linq;
using System.Security.Cryptography;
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
    DomainService domains) : ControllerBase
{
    internal const string Scope = "tunnel:connect";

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
        return Ok(new { available = TrySettings(out _, out _), active = key?.IsUsable(clock.UtcNow) == true,
            port = tenant.ClientLocalPort });
    }

    /// <summary>
    /// 门户保存「这个工作空间的客户端该转发哪个本机端口」。端口记在服务端而不是电脑上，
    /// 客户端才可能在打开的瞬间自己起隧道；留空等于回到手工填端口的老用法。
    /// </summary>
    [Authorize(Policy = AuthSchemes.Any)]
    [HttpPut("v1/tenants/{tenantId}/tunnel-access/config")]
    [EnableRateLimiting(RatePolicies.Write)]
    public async Task<IActionResult> SaveConfig(string tenantId, [FromBody] ConfigDraft draft, CancellationToken token)
    {
        if (draft.Port is not { } port || port is < 1 or > 65535)
        {
            throw ControlException.Validation("本地端口要是 1 到 65535 之间的整数");
        }
        var tenant = await RequireOwnerAsync(tenantId);
        if (tenant.ClientLocalPort == port)
        {
            return Ok(new { port });
        }
        tenant.ClientLocalPort = port;
        audit.Record("tunnel_access.config", tenant.Id, "tenant", tenant.Id, new { port });
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ControlException.Conflict("tunnel_access_changed", "配置已被其他操作修改，请重试");
        }
        return Ok(new { port });
    }

    /// <summary>
    /// 桌面客户端取服务端保存的发布配置。这条通道只认接入令牌本身（按摘要查表），
    /// 不让它进控制面的凭据体系：那类令牌的用途是连节点转发流量，不该拿到任何管理台身份。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("v1/tunnel-access/config")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> ClientConfig([FromBody] AccessCredential request, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        if (!TrySettings(out _, out _))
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
        return Ok(new { workspace = tenant.Name, port = tenant.ClientLocalPort });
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
        Response.Headers.CacheControl = "no-store";
        return Ok(new { tenantId = tenant.Id, hosts = hosts.Select(d => d.Hostname), ports, maxEndpoints = tenant.MaxEdges,
            defaultHost = hosts.FirstOrDefault(d => d.Kind == DomainKind.Development)?.Hostname,
            bandwidthLimit = tenant.MaxBandwidthMbps > 0 ? (long?)tenant.MaxBandwidthMbps * 125_000 : null });
    }

    /// <summary>
    /// 桌面客户端登录第一步：匿名申请一次性配对挑战。明文只回给发起的应用，库里留摘要；
    /// 深链落点是门户 <c>/client</c>，用户在浏览器里登录后确认，应用再轮询兑换。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("v1/pairing/start")]
    [EnableRateLimiting(RatePolicies.Public)]
    public async Task<IActionResult> StartPairing(CancellationToken token)
    {
        if (!TrySettings(out _, out _))
        {
            throw new ControlException("tunnel_access_unavailable", "平台尚未配置客户端接入节点", 503);
        }

        var now = clock.UtcNow;
        var pairing = Ids.Secret(32);
        db.DeviceChallenges.Add(new DeviceChallenge
        {
            Id = Ids.New("chal"),
            TokenDigest = CredentialDigests.Of(pairing),
            ExpiresAt = now + PairingLifetime,
            CreatedAt = now,
            ClientIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
        });
        await db.SaveChangesAsync(token);

        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            pairing,
            verifyUrl = AntiEnumeration.Link($"https://{options.Gateway.ConsoleDomain}", "client", pairing),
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
        if (challenge.TenantId is null || !TrySettings(out var agentUrl, out _))
        {
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == challenge.TenantId
            && t.Status == TenantStatus.Active && t.Owner!.Status == AccountStatus.Active, token);
        if (tenant is null)
        {
            return StatusCode(StatusCodes.Status410Gone, Expired);
        }

        var secret = await MintAsync(tenant, token);
        challenge.State = ChallengeState.Consumed;
        challenge.ConsumedAt = clock.UtcNow;
        audit.Record("tunnel_access.pairing_redeem", tenant.Id, "device_challenge", challenge.Id, null);
        await db.SaveChangesAsync(token);
        // workspace 与令牌一起回：门户右上角显示的就是工作空间名，客户端不报身份的话，
        // 用户拿 A 账号的令牌配 B 账号的门户页面，只会把「离线」当成故障。
        // 端口也一起回，登录确认完的那一次启动就不用再等一次配置请求。
        return Ok(new { token = secret, agentUrl, workspace = tenant.Name, port = tenant.ClientLocalPort });
    }

    public sealed record ResolveRequest(string? Digest);

    public sealed record PairingRequest(string? Pairing);

    public sealed record ConfigDraft(int? Port);

    public sealed record AccessCredential(string? Token);

    private static readonly object Expired = new { code = "pairing_expired", message = "配对已失效，请在客户端重新登录" };

    private async Task<string> MintAsync(Tenant tenant, CancellationToken token)
    {
        // 节点要按 defaultHost 给没填 SubDomain 的客户端分配地址，所以签发令牌时就得有这条域名记录，
        // 不能等用户先进门户。
        await domains.EnsureDevelopmentAsync(tenant, token);
        var id = KeyId(tenant.Id);
        var key = await db.AuthKeys.FindAsync([id], token);
        var now = clock.UtcNow;
        var secret = KeyFormats.AgentPrefix + "tunnel_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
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
