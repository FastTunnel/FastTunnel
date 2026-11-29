// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// 登录成功后的会话材料：访问令牌走短期 host-only Cookie，刷新令牌只在刷新接口出现。
/// CSRF 令牌不在会话材料里 —— 它由已认证的请求现签，见 <c>AuthController.Csrf</c>。
/// </summary>
public sealed record SessionTicket(string AccountId, string SessionId, string AccessToken, DateTime ExpiresAt);

/// <summary>
/// 浏览器会话用例：口令登录、刷新轮换、登出、会话清单与撤销、TOTP 启用。
///
/// 刷新令牌采用「一次性轮换 + 一步宽限」：命中宽限期外的旧令牌即视为重放，整个令牌族立刻撤销，
/// 因此被盗令牌无法在不被察觉的情况下持续使用。
/// </summary>
public sealed class SessionService(
    ControlDbContext db,
    UserManager<Account> users,
    IPasswordHasher<Account> hasher,
    ITokenService tokens,
    ControlOptions options,
    IClock clock,
    IHttpContextAccessor accessor,
    AuditWriter audit)
{
    /// <summary>账号不存在时也做一次真实哈希校验，避免用响应时间差枚举已注册邮箱。</summary>
    private static readonly Account TimingEqualizer = new()
    {
        Id = "timing-equalizer",
        Email = "timing@invalid.local",
        NormalizedEmail = "timing@invalid.local",
        PasswordHash = new PasswordHasher<Account>().HashPassword(
            new Account { Id = "timing-equalizer", Email = "timing@invalid.local", NormalizedEmail = "timing@invalid.local" },
            Ids.Secret(24)),
    };

    public async Task<SessionTicket> LoginAsync(string? email, string? password, string? twoFactorCode, CancellationToken token = default)
    {
        var normalized = Emails.Normalize(email ?? string.Empty);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedEmail == normalized, token);
        if (account is null)
        {
            hasher.VerifyHashedPassword(TimingEqualizer, TimingEqualizer.PasswordHash!, password ?? string.Empty);
            throw ControlException.Forbidden(AntiEnumeration.GenericLoginFailure, "invalid_credentials");
        }

        var now = clock.UtcNow;
        if (!account.CanSignIn(now))
        {
            // 停用与锁定给出不同文案：前者要申诉，后者只需等待，用户需要知道下一步做什么。
            throw account.Status switch
            {
                AccountStatus.Suspended => ControlException.Forbidden("账号已停用，请通过帮助渠道申诉"),
                AccountStatus.Deleted => ControlException.Forbidden("账号已删除"),
                _ => ControlException.RateLimited($"尝试过于频繁，{account.LockoutEnd?.ToUniversalTime():HH:mm} UTC 后可重试"),
            };
        }

        if (!await users.CheckPasswordAsync(account, password ?? string.Empty))
        {
            await users.AccessFailedAsync(account);
            await db.SaveChangesAsync(token);
            throw ControlException.Forbidden(AntiEnumeration.GenericLoginFailure, "invalid_credentials");
        }

        if (account.TwoFactorEnabled)
        {
            // 缺码与错码返回同一个 code：前端据此决定是显示输入框还是报错，服务端不区分两种失败。
            if (!Totp.Verify(account.AuthenticatorKey ?? string.Empty, twoFactorCode, new DateTimeOffset(now, TimeSpan.Zero)))
            {
                await users.AccessFailedAsync(account);
                await db.SaveChangesAsync(token);
                throw ControlException.Forbidden("需要验证器动态码", "mfa_required");
            }
        }

        await users.ResetAccessFailedCountAsync(account);
        account.LastLoginAt = now;
        var ticket = await OpenSessionAsync(account, token);
        audit.Record("auth.login", null, "account", account.Id, new { session = ticket.SessionId });
        await db.SaveChangesAsync(token);
        return ticket;
    }

    /// <summary>刷新：接受当前刷新令牌，或宽限期内的上一个令牌（并发刷新）；命中重放则整族撤销。</summary>
    public async Task<SessionTicket> RefreshAsync(CancellationToken token = default)
    {
        var http = Http;
        if (!http.Request.Cookies.TryGetValue(AuthSchemes.RefreshCookie, out var plaintext) || string.IsNullOrEmpty(plaintext))
        {
            throw ControlException.Unauthorized("缺少刷新令牌");
        }

        // 按会话 ID 定位，而不是按摘要查表：摘要在第二次轮换后就再也匹配不上任何行，
        // 被偷的旧令牌于是能安静地一直用下去，重放检测形同虚设。
        var target = ParseRefresh(plaintext)
            ?? throw ControlException.Unauthorized("刷新令牌无效");
        var digest = CredentialDigests.Of(plaintext);
        var now = clock.UtcNow;
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == target.SessionId, token)
            ?? throw ControlException.Unauthorized("刷新令牌无效");
        if (session.RevokedAt is not null)
        {
            // 已经撤销过的会话不再计入重放告警：登出、改密、踢人都会走到这里。
            throw ControlException.Unauthorized("会话已失效，请重新登录", "session_revoked");
        }

        if (!session.AcceptsRefresh(digest, now, out var replayed))
        {
            if (replayed)
            {
                // 令牌族里的旧值在宽限期后仍被使用：要么被复制要么被重放。整族作废并留审计，运营要能看到这条。
                await RevokeFamilyAsync(session, "refresh_replay", token);
                audit.Record("auth.refresh.replay", null, "session", session.Id, new { family = session.FamilyId });
                await db.SaveChangesAsync(token);
            }
            throw ControlException.Unauthorized("会话已失效，请重新登录", "session_revoked");
        }

        var newPlaintext = NewRefreshSecret(session.Id);
        session.Rotate(CredentialDigests.Of(newPlaintext), TimeSpan.FromSeconds(options.Identity.RefreshGraceSeconds), now);
        session.Ip = http.Connection.RemoteIpAddress?.ToString() ?? session.Ip;
        session.UserAgent = Trim(http.Request.Headers.UserAgent.ToString()) ?? session.UserAgent;

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == session.AccountId, token)
            ?? throw ControlException.Unauthorized("会话已失效，请重新登录");
        account.EnsureUsable(now);

        var ticket = Issue(account, session, newPlaintext);
        audit.Record("auth.refresh", null, "session", session.Id);
        await db.SaveChangesAsync(token);
        return ticket;
    }

    public async Task LogoutAsync(CancellationToken token = default)
    {
        var caller = new Caller(Http.User);
        if (caller.SessionId is { Length: > 0 } sessionId)
        {
            var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId && s.RevokedAt == null, token);
            if (session is not null)
            {
                session.Revoke("logout", clock.UtcNow);
                audit.Record("auth.logout", null, "session", session.Id);
                await db.SaveChangesAsync(token);
            }
        }
        ClearCookies(Http.Response);
    }

    public async Task<List<object>> ListSessionsAsync(string accountId, CancellationToken token = default)
    {
        var now = clock.UtcNow;
        var sessions = await db.Sessions.AsNoTracking()
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.LastUsedAt)
            .Take(50)
            .ToListAsync(token);
        var current = accessor.HttpContext is { } http ? new Caller(http.User).SessionId : null;
        var list = new List<object>(sessions.Count);
        foreach (var session in sessions)
        {
            list.Add(new
            {
                Id = session.Id,
                CreatedAt = session.CreatedAt,
                LastUsedAt = session.LastUsedAt,
                ExpiresAt = session.ExpiresAt,
                Active = session.IsActive(now),
                RevokedReason = session.RevokedReason,
                Ip = session.Ip,
                UserAgent = session.UserAgent,
                Current = session.Id == current,
            });
        }
        return list;
    }

    /// <summary>撤销自己的会话等价于登出：清 Cookie 让浏览器立刻失去凭据，而不是等令牌自然过期。</summary>
    public async Task RevokeSessionAsync(string accountId, string sessionId, CancellationToken token = default)
    {
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId && s.AccountId == accountId, token)
            ?? throw ControlException.NotFound("会话");
        session.Revoke("user_revoked", clock.UtcNow);
        audit.Record("auth.session.revoke", null, "session", session.Id);
        await db.SaveChangesAsync(token);
        if (new Caller(Http.User).SessionId == sessionId)
        {
            ClearCookies(Http.Response);
        }
    }

    /// <summary>开始启用 TOTP：只生成密钥，不置 TwoFactorEnabled，必须用一次性动态码确认才生效。</summary>
    public async Task<object> BeginTotpAsync(string accountId, CancellationToken token = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        if (account.TwoFactorEnabled)
        {
            throw ControlException.Conflict("totp_enabled", "该账号已启用验证器", account.Id);
        }

        var secret = Totp.NewSecret();
        account.AuthenticatorKey = secret;
        audit.Record("auth.totp.begin", null, "account", accountId);
        await db.SaveChangesAsync(token);
        return new { Secret = secret, Uri = Totp.ProvisioningUri("FastTunnel", account.Email, secret) };
    }

    public async Task ConfirmTotpAsync(string accountId, string? code, CancellationToken token = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        if (account.AuthenticatorKey is not { Length: > 0 } secret || !Totp.Verify(secret, code, new DateTimeOffset(clock.UtcNow, TimeSpan.Zero)))
        {
            throw ControlException.Validation("动态码不正确");
        }

        // 启用 2FA 不轮换安全戳：这次操作本身就来自已验证会话，把自己踢下线会让流程无法继续。
        account.TwoFactorEnabled = true;
        audit.Record("auth.totp.enable", null, "account", accountId);
        await db.SaveChangesAsync(token);
    }

    /// <summary>关闭 2FA 等于降低账号强度，因此必须再证明一次口令，并把其它会话全部撤销。</summary>
    public async Task DisableTotpAsync(string accountId, string? password, string? keepSessionId, CancellationToken token = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        if (!await users.CheckPasswordAsync(account, password ?? string.Empty))
        {
            await users.AccessFailedAsync(account);
            await db.SaveChangesAsync(token);
            throw ControlException.Forbidden(AntiEnumeration.GenericLoginFailure, "invalid_credentials");
        }

        account.TwoFactorEnabled = false;
        account.AuthenticatorKey = null;
        var now = clock.UtcNow;
        var others = await db.Sessions
            .Where(s => s.AccountId == accountId && s.RevokedAt == null && s.Id != keepSessionId)
            .ToListAsync(token);
        foreach (var session in others)
        {
            session.Revoke("totp_disabled", now);
        }
        audit.Record("auth.totp.disable", null, "account", accountId, new { revoked = others.Count });
        await db.SaveChangesAsync(token);
    }

    /// <summary>
    /// 为已通过其它方式证明身份的账号直接开会话（目前是邮箱验证链接落地后自动登录）。
    /// 一次性链接本身就是凭据证明，再要求输入一次口令只会把用户挡在激活流程中间。
    /// </summary>
    public async Task<SessionTicket> StartAsync(Account account, CancellationToken token = default)
    {
        var ticket = await OpenSessionAsync(account, token);
        audit.Record("auth.session.start", null, "account", account.Id, new { session = ticket.SessionId, via = "email_verify" });
        await db.SaveChangesAsync(token);
        return ticket;
    }

    private async Task<SessionTicket> OpenSessionAsync(Account account, CancellationToken token)
    {
        var http = Http;
        var now = clock.UtcNow;
        var sessionId = Ids.New("sess");
        var plaintext = NewRefreshSecret(sessionId);
        var session = new BrowserSession
        {
            Id = sessionId,
            AccountId = account.Id,
            FamilyId = Ids.New("fam"),
            RefreshDigest = CredentialDigests.Of(plaintext),
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = now + TimeSpan.FromDays(options.Identity.RefreshTokenDays),
            Ip = http.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Trim(http.Request.Headers.UserAgent.ToString()),
        };
        db.Sessions.Add(session);
        return Issue(account, session, plaintext);
    }

    /// <summary>刷新令牌明文：会话 ID 加一段一次性机密。</summary>
    private static string NewRefreshSecret(string sessionId) => $"{sessionId}.{Ids.Secret(32)}";

    /// <summary>解析刷新令牌；<c>ParseRefresh</c> 与 <c>NewRefreshSecret</c> 是同一份格式，改一处要改两处。</summary>
    private static (string SessionId, string Secret)? ParseRefresh(string cookie)
    {
        var dot = cookie.IndexOf('.');
        return dot <= 0 || dot == cookie.Length - 1 ? null : (cookie[..dot], cookie[(dot + 1)..]);
    }

    private SessionTicket Issue(Account account, BrowserSession session, string refreshPlaintext)
    {
        var http = Http;
        // SecurityStamp 进令牌声明，OnTokenValidated 之后由撤销守卫比对：改密或停用会让已发令牌立刻失效。
        var accessToken = tokens.IssueBrowser(account.Id, session.Id, account.SecurityStamp ?? string.Empty, out var expiresAt);
        AppendCookie(http.Response, AuthSchemes.AccessCookie, accessToken, expiresAt, path: "/");
        AppendCookie(http.Response, AuthSchemes.RefreshCookie, refreshPlaintext, session.ExpiresAt, path: "/v1/auth");
        return new SessionTicket(account.Id, session.Id, accessToken, expiresAt);
    }

    private async Task RevokeFamilyAsync(BrowserSession session, string reason, CancellationToken token)
    {
        var now = clock.UtcNow;
        foreach (var sibling in await db.Sessions.Where(s => s.FamilyId == session.FamilyId && s.RevokedAt == null).ToListAsync(token))
        {
            sibling.Revoke(reason, now);
        }
    }

    private void ClearCookies(HttpResponse response)
    {
        response.Cookies.Delete(AuthSchemes.AccessCookie, CookieOptions(null, "/"));
        response.Cookies.Delete(AuthSchemes.RefreshCookie, CookieOptions(null, "/v1/auth"));
    }

    private HttpContext Http => accessor.HttpContext
        ?? throw new InvalidOperationException("会话服务只能在请求管道内使用（需要 IHttpContextAccessor）");

    /// <summary>记录到会话行的 User-Agent 可能很长，落库前截断；Range 越界会直接抛，所以先比长度。</summary>
    private static string? Trim(string? value, int max = 200) => string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];

    /// <summary>本地开发用 http://127.0.0.1，Secure Cookie 会被浏览器丢弃，因此按环境变量放宽。</summary>
    private static bool SecureCookies => !AuthSchemes.InsecureTransportAllowed;

    private CookieOptions CookieOptions(DateTime? expires, string path) => new()
    {
        HttpOnly = true,
        Secure = SecureCookies,
        SameSite = SameSiteMode.Lax,
        Path = path,
        Expires = expires,
    };

    private void AppendCookie(HttpResponse response, string name, string value, DateTime expires, string path) =>
        response.Cookies.Append(name, value, CookieOptions(expires.ToUniversalTime(), path));
}
