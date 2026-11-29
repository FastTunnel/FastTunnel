// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Text.Encodings.Web;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Hosting;

/// <summary>令牌与鉴权装配。控制面有四类凭据，必须分开建模，不能共用一个「登录态」概念。</summary>
public static class AuthSchemes
{
    /// <summary>浏览器会话：短期访问令牌放在 host-only Cookie 里，同时接受 Authorization 头给 CLI 与开放 API。</summary>
    public const string Bearer = "bearer";

    /// <summary>共享密钥凭据：Agent Key、开放 API Token、节点运行密钥。</summary>
    public const string Credential = "credential";

    /// <summary>控制器默认走这条策略，两种方案都能进来。</summary>
    public const string Any = "any";

    public const string AccessCookie = "ft_access";
    public const string RefreshCookie = "ft_refresh";
    public const string CsrfCookie = "ft_csrf";
    public const string CsrfHeader = "X-CSRF-Token";

    /// <summary>
    /// 是否允许在明文 HTTP 上跑整套凭据。只用于本机开发：浏览器会丢弃 http 下的 Secure Cookie，
    /// antiforgery 也会直接抛异常，所以这一开关同时放宽 Cookie 的 Secure 与 HTTPS 元数据校验。
    /// </summary>
    public static bool InsecureTransportAllowed =>
        string.Equals(Environment.GetEnvironmentVariable("FT_ALLOW_INSECURE"), "1", StringComparison.Ordinal);
}

/// <summary>自定义声明。用带前缀的声明类型，避免和标准声明或外部身份提供方的声明撞名。</summary>
public static class FtClaims
{
    public const string Type = "ft:typ";
    public const string Tenant = "ft:tid";
    public const string Session = "ft:sid";
    public const string Stamp = "ft:stamp";
    public const string Scopes = "ft:scopes";
    public const string DeviceName = "ft:device";
    public const string KeyId = "ft:key";
    public const string Via = "ft:via";

    /// <summary>凭据放授权头或受保护的协议字段，绝不进查询串，日志也统一按这一集合脱敏。</summary>
    public static readonly string[] SecretQueryKeys = ["token", "key", "code", "secret", "access_token"];

    public const string BrowserActor = "browser";
    public const string DeviceActor = "device";
    public const string AgentActor = "agent";
    public const string ApiActor = "api";
    public const string NodeActor = "node";
}

/// <summary>令牌签发。HS256 足够：控制面单实例签发、自身校验，不需要非对称密钥分发。</summary>
public interface ITokenService
{
    string IssueBrowser(string accountId, string sessionId, string securityStamp, out DateTime expiresAt);
    string IssueDeviceSession(string deviceId, string tenantId, string deviceName, out DateTime expiresAt);
    ClaimsPrincipal? Validate(string jwt);
}

public sealed class TokenService(ControlOptions options) : ITokenService
{
    private readonly SymmetricSecurityKey _key = new(Encoding.UTF8.GetBytes(options.Identity.IssuerSigningKey!));
    private readonly JwtSecurityTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly TokenValidationParameters _validation = new()
    {
        ValidateIssuer = true,
        ValidIssuer = options.Identity.Issuer,
        ValidateAudience = false,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Identity.IssuerSigningKey!)),
        // 控制面与节点分机部署，允许一分钟时钟差；再大就该报运维告警而不是静默拒绝。
        ClockSkew = TimeSpan.FromMinutes(1),
        NameClaimType = ClaimTypes.NameIdentifier,
    };

    public string IssueBrowser(string accountId, string sessionId, string securityStamp, out DateTime expiresAt) =>
        Issue(accountId, TimeSpan.FromMinutes(options.Identity.AccessTokenMinutes), out expiresAt,
            (FtClaims.Type, FtClaims.BrowserActor),
            (FtClaims.Session, sessionId),
            (FtClaims.Stamp, securityStamp));

    public string IssueDeviceSession(string deviceId, string tenantId, string deviceName, out DateTime expiresAt) =>
        Issue(deviceId, TimeSpan.FromMinutes(options.Identity.DeviceSessionMinutes), out expiresAt,
            (FtClaims.Type, FtClaims.DeviceActor),
            (FtClaims.Tenant, tenantId),
            (FtClaims.DeviceName, deviceName));

    private string Issue(string subject, TimeSpan lifetime, out DateTime expiresAt, params (string Type, string Value)[] extra)
    {
        var now = DateTime.UtcNow;
        expiresAt = now + lifetime;
        var token = new JwtSecurityToken(
            issuer: options.Identity.Issuer,
            audience: null,
            claims: [new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")), .. extra.Select(e => new Claim(e.Type, e.Value))],
            notBefore: now,
            expires: expiresAt,
            signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));
        token.Payload["sub"] = subject;
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public ClaimsPrincipal? Validate(string jwt)
    {
        try
        {
            return _handler.ValidateToken(jwt, _validation, out _);
        }
        catch (SecurityTokenException)
        {
            return null;
        }
    }
}

/// <summary>
/// 共享密钥凭据的解析端口。实现放在应用层（要查 auth_key 与 node 两张表），
/// 认证处理器只依赖接口，避免 Hosting 反向依赖具体模块。
/// </summary>
public interface ICredentialAuthenticator
{
    Task<CredentialIdentity?> AuthenticateAsync(string secret, string? nodeIdHint, HttpContext context);
}

/// <summary>
/// JWT 的在线撤销判定。签名有效不等于会话有效：改密、停用、管理员踢人都要让已签发的令牌立刻失效，
/// 而访问令牌本身是无状态的，只能在这一层回查。实现放在身份模块的基础设施层。
/// </summary>
public interface ISessionGuard
{
    Task<bool> AcceptsAsync(ClaimsPrincipal principal, HttpContext context, CancellationToken token = default);
}

/// <summary>凭据解析结果：主体标识、租户、令牌类型与允许的 scopes。</summary>
public sealed record CredentialIdentity(string Subject, string? TenantId, string TokenType, string[] Scopes, string? KeyId);

/// <summary>
/// 处理 <c>ftk_</c> / <c>fta_</c> / <c>ftn_</c> 这三类共享密钥。它们不是 JWT：
/// 长效凭据必须能即时撤销，走摘要查表比维护吊销列表更直接。
/// </summary>
public sealed class CredentialHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> config,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(config, loggerFactory, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? secret = null;
        string? nodeIdHint = null;
        if (Request.Headers.TryGetValue("Authorization", out var header))
        {
            var text = header.ToString();
            if (text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                secret = text[7..].Trim();
            }
            else if (text.StartsWith("FastTunnel-Node ", StringComparison.OrdinalIgnoreCase))
            {
                // FastTunnel-Node <nodeId> <secret>
                var parts = text[16..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 2)
                {
                    nodeIdHint = parts[0];
                    secret = parts[1];
                }
            }
        }
        if (secret is null || secret.Length is < 8 or > 256)
        {
            return AuthenticateResult.NoResult();
        }
        if (secret.StartsWith("ey", StringComparison.Ordinal) && secret.Count(c => c == '.') == 2)
        {
            // JWT 访问令牌归 Bearer 处理器判定，这里不认领，否则同一请求会出现两条互相矛盾的失败原因。
            return AuthenticateResult.NoResult();
        }

        var resolver = Context.RequestServices.GetService<ICredentialAuthenticator>();
        if (resolver is null)
        {
            return AuthenticateResult.Fail("凭据解析服务未注册");
        }

        try
        {
            var identity = await resolver.AuthenticateAsync(secret, nodeIdHint, Context);
            if (identity is null)
            {
                return AuthenticateResult.Fail("凭据无效或已撤销");
            }

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, identity.Subject),
                new(FtClaims.Type, identity.TokenType),
            };
            if (identity.TenantId is not null)
            {
                claims.Add(new Claim(FtClaims.Tenant, identity.TenantId));
            }
            foreach (var scope in identity.Scopes)
            {
                claims.Add(new Claim(FtClaims.Scopes, scope));
            }
            if (identity.KeyId is not null)
            {
                claims.Add(new Claim(FtClaims.KeyId, identity.KeyId));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, AuthSchemes.Credential, FtClaims.Type, null));
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
        }
        catch (Exception error)
        {
            // 凭据解析失败不能把内部异常文本回给调用方，也不打印明文密钥。
            Logger.LogWarning(error, "凭据解析异常");
            return AuthenticateResult.Fail("凭据解析失败");
        }
    }
}

public static class AuthSetup
{
    public static IServiceCollection AddFastTunnelAuth(this IServiceCollection services, ControlOptions options)
    {
        services.AddSingleton<ITokenService, TokenService>();

        services.AddAuthentication(AuthSchemes.Bearer)
            .AddJwtBearer(AuthSchemes.Bearer, bearer =>
            {
                bearer.RequireHttpsMetadata = !AuthSchemes.InsecureTransportAllowed;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = options.Identity.Issuer,
                    ValidateAudience = false,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Identity.IssuerSigningKey!)),
                    ClockSkew = TimeSpan.FromMinutes(1),
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                };
                bearer.Events = new JwtBearerEvents
                {
                    // 浏览器走 host-only Cookie，CLI 与开放 API 走 Authorization 头，两种传输共用一套校验。
                    OnMessageReceived = ctx =>
                    {
                        var header = ctx.Request.Headers.Authorization.ToString();
                        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                        {
                            ctx.Token = header[7..].Trim();
                            return Task.CompletedTask;
                        }
                        if (ctx.Request.Cookies.TryGetValue(AuthSchemes.AccessCookie, out var cookie) && !string.IsNullOrEmpty(cookie))
                        {
                            ctx.Token = cookie;
                            ctx.HttpContext.Items["ft.via"] = FtClaims.BrowserActor;
                        }
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = async ctx =>
                    {
                        // 令牌本身不带「从哪种传输进来」的信息，这只能在校验完成处补记，
                        // 后续 CSRF 与运营入口判定都依赖它区分浏览器与脚本。
                        if (ctx.HttpContext.Items["ft.via"] as string is { Length: > 0 } via)
                        {
                            ctx.Principal?.AddIdentity(new ClaimsIdentity([new Claim(FtClaims.Via, via)], AuthSchemes.Bearer));
                        }

                        // JWT 自校验只能判断签名与有效期，判断不了「这个会话在 10 分钟前被撤销了」。
                        // 撤销与改密的语义都在这里落地，而不是散落在每个控制器里。
                        if (ctx.Principal is { Identity.IsAuthenticated: true } principal
                            && ctx.HttpContext.RequestServices.GetService<ISessionGuard>() is { } guard
                            && !await guard.AcceptsAsync(principal, ctx.HttpContext, ctx.HttpContext.RequestAborted))
                        {
                            ctx.Fail(new SecurityTokenValidationException("会话已撤销"));
                        }
                    },
                };
            })
            .AddScheme<AuthenticationSchemeOptions, CredentialHandler>(AuthSchemes.Credential, _ => { });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthSchemes.Any, p => p
                .AddAuthenticationSchemes(AuthSchemes.Bearer, AuthSchemes.Credential)
                .RequireAuthenticatedUser())
            // 运营接口只接受浏览器会话，并且账号必须在运营名册里：
            // 共享密钥凭据不给平台权限，避免一把 API Token 失陷就等于平台失陷。
            .AddPolicy("platform", p => p
                .AddAuthenticationSchemes(AuthSchemes.Bearer)
                .RequireAuthenticatedUser()
                .RequireAssertion(ctx => ctx.User.FindFirst(FtClaims.Type)?.Value == FtClaims.BrowserActor))
            // 设备与会话类写接口允许 Agent Key 与 API Token，浏览器会话也允许。
            .AddPolicy("tenant", p => p
                .AddAuthenticationSchemes(AuthSchemes.Bearer, AuthSchemes.Credential)
                .RequireAuthenticatedUser())
            // 节点面接口只接受节点凭据。
            .AddPolicy("node", p => p
                .AddAuthenticationSchemes(AuthSchemes.Credential)
                .RequireAuthenticatedUser()
                .RequireAssertion(ctx => ctx.User.FindFirst(FtClaims.Type)?.Value == FtClaims.NodeActor));

        services.AddAntiforgery(token =>
        {
            token.HeaderName = AuthSchemes.CsrfHeader;
            token.Cookie.Name = AuthSchemes.CsrfCookie;
            token.Cookie.HttpOnly = false; // 前端要能读出来回填到请求头
            token.Cookie.SameSite = SameSiteMode.Lax;
            // 明文 HTTP 下 antiforgery 会直接拒绝签发令牌，开发开关同时放宽这一项。
            token.Cookie.SecurePolicy = AuthSchemes.InsecureTransportAllowed ? CookieSecurePolicy.None : CookieSecurePolicy.Always;
        });

        return services;
    }

    /// <summary>
    /// CSRF 闸门：只有走 Cookie 传输的浏览器会话需要带 antiforgery 头。
    /// Authorization 头的请求不受浏览器同源策略约束，天然没有 CSRF 风险，不必强制。
    /// </summary>
    public static IApplicationBuilder UseCsrfGuard(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var unsafeMethod = HttpMethods.IsPost(context.Request.Method)
            || HttpMethods.IsPut(context.Request.Method)
            || HttpMethods.IsPatch(context.Request.Method)
            || HttpMethods.IsDelete(context.Request.Method);
        // 判定「凭据是从 Cookie 进来的」只看 OnMessageReceived 记下的标记与令牌类型声明：
        // JwtBearer 写进 Identity 的 AuthenticationType 是它自己的常量，拿方案名去比会静默失配。
        var caller = new Caller(context.User);
        var viaCookie = caller.IsBrowser
            && context.Items["ft.via"] as string == FtClaims.BrowserActor
            && !context.Request.Headers.ContainsKey("Authorization");

        if (unsafeMethod && viaCookie)
        {
            var antiforgery = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException error)
            {
                // 缺头与错头共用一条 code：前端据此重新取一次令牌，而不是把内部异常文本回显给用户。
                // 真实原因只有服务端能看到（令牌没带上、Cookie 丢了、密钥环换了），不记下来就只能靠猜排查。
                context.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                    .CreateLogger("CsrfGuard")
                    .LogWarning(error, "CSRF 校验失败 {Method} {Path}", context.Request.Method, context.Request.Path);
                throw new ControlException("csrf_failed", "缺少或错误的 X-CSRF-Token，请刷新页面后重试", 403);
            }
        }

        await next();
    });
}

/// <summary>当前请求的主体信息。控制器与应用服务共用这一份解析，避免各处重复写声明读取。</summary>
public readonly struct Caller(ClaimsPrincipal user)
{
    public string? ActorType => user.FindFirst(FtClaims.Type)?.Value;
    public string? Subject => user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    public string? TenantId => user.FindFirst(FtClaims.Tenant)?.Value;
    public string? SessionId => user.FindFirst(FtClaims.Session)?.Value;
    public string? Stamp => user.FindFirst(FtClaims.Stamp)?.Value;
    public string? KeyId => user.FindFirst(FtClaims.KeyId)?.Value;
    public bool IsBrowser => ActorType == FtClaims.BrowserActor;
    public bool IsNode => ActorType == FtClaims.NodeActor;
    public bool IsDevice => ActorType == FtClaims.DeviceActor;
    public bool IsAgentOrApi => ActorType is FtClaims.AgentActor or FtClaims.ApiActor;
    public string[] Scopes => user.FindAll(FtClaims.Scopes).Select(c => c.Value).ToArray();

    public string RequireSubject() => Subject ?? throw ControlException.Forbidden("缺少主体标识");

    public string RequireTenant() => TenantId ?? throw ControlException.Forbidden("该凭据未绑定工作空间");
}
