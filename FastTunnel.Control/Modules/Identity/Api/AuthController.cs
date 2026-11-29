// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Application;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FastTunnel.Control.Modules.Identity.Api;

/// <summary>
/// 认证入口。这一段刻意全部允许匿名，靠各自的限流策略与一次性令牌把门；
/// 邮箱验证前的能力边界由规范第 2 节限定：只能激活账号与恢复凭据，碰不到入口和设备。
/// </summary>
[ApiController]
[Route("v1/auth")]
public sealed class AuthController(
    AccountService accounts,
    SessionService sessions,
    TenantAccess access,
    IAntiforgery antiforgery,
    IHttpContextAccessor accessor) : ControllerBase
{
    public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName);

    public sealed record TokenRequest(string? Token);

    public sealed record LoginRequest(string? Email, string? Password, string? Code);

    public sealed record ForgotRequest(string? Email);

    public sealed record ResetPasswordRequest(string? Token, string? Password);

    public sealed record ChangePasswordRequest(string? CurrentPassword, string? Password);

    public sealed record TotpConfirmRequest(string? Code);

    public sealed record TotpDisableRequest(string? Password);

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Register)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken token)
    {
        var message = await accounts.RegisterAsync(request.Email, request.Password, request.DisplayName, Ip, token);
        return Accepted(new { Message = message });
    }

    /// <summary>验证链接落地即开会话；链接无效、过期、已用过统一按 400 返回，前端据此引导重新申请。</summary>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Verify)]
    public async Task<IActionResult> VerifyEmail([FromBody] TokenRequest request, CancellationToken token)
    {
        var plaintext = RequireToken(request.Token);
        var (account, tenant, firstTime) = await accounts.VerifyAsync(plaintext, token);
        var ticket = account.Status == AccountStatus.Active
            ? await sessions.StartAsync(account, token)
            : null;
        return Ok(new
        {
            Message = "邮箱已验证",
            TenantId = tenant.Id,
            TenantSlug = tenant.Slug,
            FirstTime = firstTime,
            Session = ticket is null ? null : TicketBody(ticket),
        });
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.SendVerify)]
    public async Task<IActionResult> ResendVerification([FromBody] ForgotRequest request, CancellationToken token)
    {
        var message = await accounts.ResendVerificationAsync(request.Email, Ip, token);
        return Accepted(new { Message = message });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Login)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken token)
    {
        var ticket = await sessions.LoginAsync(request.Email, request.Password, request.Code, token);
        return Ok(TicketBody(ticket));
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh(CancellationToken token) => Ok(TicketBody(await sessions.RefreshAsync(token)));

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken token)
    {
        await sessions.LogoutAsync(token);
        return NoContent();
    }

    [HttpPost("password/forgot")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Reset)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotRequest request, CancellationToken token)
    {
        var message = await accounts.RequestPasswordResetAsync(request.Email, Ip, token);
        return Accepted(new { Message = message });
    }

    [HttpPost("password/reset")]
    [AllowAnonymous]
    [EnableRateLimiting(RatePolicies.Reset)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken token)
    {
        var message = await accounts.ResetPasswordAsync(RequireToken(request.Token), request.Password, token);
        return Ok(new { Message = message });
    }

    [HttpPost("password/change")]
    [Authorize(Policy = AuthSchemes.Any)]
    [EnableRateLimiting(RatePolicies.Login)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken token)
    {
        await accounts.ChangePasswordAsync(new Caller(User).RequireSubject(), request.CurrentPassword, request.Password,
            new Caller(User).SessionId, token);
        return NoContent();
    }

    [HttpGet("sessions")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> Sessions(CancellationToken token) =>
        Ok(new { Items = await sessions.ListSessionsAsync(new Caller(User).RequireSubject(), token) });

    [HttpDelete("sessions/{sessionId}")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> RevokeSession(string sessionId, CancellationToken token)
    {
        await sessions.RevokeSessionAsync(new Caller(User).RequireSubject(), sessionId, token);
        return NoContent();
    }

    [HttpPost("totp/begin")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> BeginTotp(CancellationToken token) =>
        Ok(await sessions.BeginTotpAsync(new Caller(User).RequireSubject(), token));

    [HttpPost("totp/confirm")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> ConfirmTotp([FromBody] TotpConfirmRequest request, CancellationToken token)
    {
        await sessions.ConfirmTotpAsync(new Caller(User).RequireSubject(), request.Code, token);
        return Ok(new { Message = "验证器已启用" });
    }

    /// <summary>关闭 2FA 要提交口令，因此用 POST 而不是带请求体的 DELETE。</summary>
    [HttpPost("totp/disable")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> DisableTotp([FromBody] TotpDisableRequest request, CancellationToken token)
    {
        await sessions.DisableTotpAsync(new Caller(User).RequireSubject(), request.Password, new Caller(User).SessionId, token);
        return Ok(new { Message = "验证器已关闭，其他会话已下线" });
    }

    [HttpPost("account/delete")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> RequestDeletion(CancellationToken token) =>
        Accepted(new { Message = await accounts.RequestDeletionAsync(new Caller(User).RequireSubject(), token) });

    [HttpPost("account/delete/confirm")]
    [AllowAnonymous]
    public async Task<IActionResult> ConfirmDeletion([FromBody] TokenRequest request, CancellationToken token)
    {
        var message = await accounts.ConfirmDeletionAsync(RequireToken(request.Token), token);
        await sessions.LogoutAsync(token);
        return Ok(new { Message = message });
    }

    /// <summary>当前身份：账号资料与可访问的工作空间，控制台首屏与 CLI 都读这一个入口。</summary>
    [HttpGet("me")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> Me(CancellationToken token)
    {
        var caller = new Caller(User);
        var workspaces = await access.ListAccessibleAsync(caller, token);
        return Ok(new
        {
            AccountId = caller.Subject,
            ActorType = caller.ActorType,
            KeyId = caller.KeyId,
            Scopes = caller.Scopes,
            Workspaces = workspaces,
        });
    }

    /// <summary>当前账号画像：邮箱、状态、是否启用两步验证——安全页据此显示真实状态，不含任何凭据。</summary>
    [HttpGet("profile")]
    [Authorize(Policy = AuthSchemes.Any)]
    public async Task<IActionResult> Profile(CancellationToken token) =>
        Ok(await accounts.ProfileAsync(new Caller(User).RequireSubject(), token));

    /// <summary>
    /// 现签一枚 CSRF 令牌。antiforgery 会把令牌绑定到当前请求主体，所以只能在已认证的浏览器请求里签发 ——
    /// 登录响应给不出可用令牌（那时主体还是匿名的），前端拿到访问令牌后调一次，收到 csrf_failed 时重取。
    /// </summary>
    [HttpGet("csrf")]
    [Authorize(Policy = AuthSchemes.Any)]
    public IActionResult Csrf() => Ok(new { CsrfToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });

    private string? Ip => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private static string RequireToken(string? token) =>
        string.IsNullOrWhiteSpace(token) ? throw ControlException.Validation("缺少令牌") : token.Trim();

    private static object TicketBody(SessionTicket ticket) => new
    {
        AccountId = ticket.AccountId,
        SessionId = ticket.SessionId,
        ExpiresAt = ticket.ExpiresAt,
    };
}
