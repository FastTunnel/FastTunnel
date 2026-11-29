using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Contracts;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FastTunnel.Control.Modules.Identity.Api;

[ApiController]
public sealed class TunnelAccessController(
    ControlDbContext db, TenantAccess access, IConfiguration configuration,
    ControlOptions options, PlatformFlags flags, AuditWriter audit, IClock clock) : ControllerBase
{
    internal const string Scope = "tunnel:connect";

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

        var id = KeyId(tenant.Id);
        var key = await db.AuthKeys.FindAsync([id], token);
        var now = clock.UtcNow;
        if (replace == false && key?.IsUsable(now) == true)
        {
            throw ControlException.Conflict("tunnel_access_exists", "已配置过客户端。使用原客户端，或在接入设置中更换配置。");
        }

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

    public sealed record ResolveRequest(string? Digest);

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
