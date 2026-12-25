// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Core.Configuration;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Forwarder;
using Microsoft.Extensions.FileProviders;
using System.Text;

namespace FastTunnel.Server;

public class Startup
{
    public Startup(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOpenApi();
        services.AddSingleton<FastTunnel.Core.Security.ICloudTunnelAccess, CloudTunnelAccess>();
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        // --------------------- 管理台（dashboard/ 构建产物） ----------------
        // 前端把 C 端门户挂在根路径、节点管理台挂在 /admin，所以整目录挂到 "/" 而不是 "/ui"。
        // 必须挂在 UseRouting 之前：实测挂到后面时 /ui/** 会被端点路由接走，静态文件不再命中。
        // 目录刻意不放 wwwroot —— SDK 会把 wwwroot 下的文件登记进静态资源清单，
        // 那份清单里的根路径路由同样会抢走前端深链。
        var dashboard = Path.Combine(env.ContentRootPath, "dashboard-ui");
        if (Directory.Exists(dashboard))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(dashboard),
                OnPrepareResponse = (ctx) =>
                {
                    // 带 hash 的构建产物长缓存；壳页面必须每次校验，否则升级后浏览器还拿旧 index
                    ctx.Context.Response.Headers.CacheControl =
                        ctx.Context.Request.Path.StartsWithSegments("/assets")
                            ? "public,max-age=31536000,immutable"
                            : "no-cache";
                    // 只有挂在 / 的首页允许收录；壳页 index.html 与预渲染文件 home.html 的直链都不索引
                    if (ctx.Context.Request.Path.Value is "/index.html" or "/home.html")
                    {
                        ctx.Context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                    }
                },
            });
        }

        app.UseRouting();

        // --------------------- Custom UI ----------------
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();
        // --------------------- Custom UI ----------------

        app.UseFastTunnelServer();

        app.UseEndpoints(endpoints =>
        {
            if (env.IsDevelopment())
            {
                endpoints.MapOpenApi();
            }

            endpoints.MapControllers();
            MapDashboard(endpoints, dashboard, ResolveWebDomain(Configuration, app.ApplicationServices));
            endpoints.MapFallback(async (HttpContext ctx) =>
            {
                await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("404~"));
            });
        });
    }

    /// <summary>
    /// 前端在根路径下的入口前缀：C 端门户与账号流程、以及旧版裸路径书签（节点页曾经不带前缀，
    /// 由 SPA 客户端重定向进 /admin）。节点管理台整页在 <c>/admin</c> 下另挂。
    /// </summary>
    private static readonly string[] PortalPaths =
    [
        "console", "login", "register", "verify-email", "reset-password", "delete-account",
        "domains", "tcp-addresses", "gateway", "client", "devices", "account",
        "p2p", "peers", "grants", "tickets", "tunnels", "access", "traffic", "audit", "overview",
    ];

    /// <summary>旧 <c>/ui</c> 书签里由云控制面承接的页面名，决定它们是落根路径还是落 <c>/admin</c>。</summary>
    private static readonly string[] CloudLegacyPaths = ["register", "verify-email", "reset-password", "delete-account", "domains", "tcp-addresses"];

    /// <summary>
    /// 租户域名形状取自 WebDomain：配置文件给基线，「接入配置」页写的是覆盖层。
    /// 这里取一次启动快照，而不是每个深链请求都去读覆盖层文件；改 WebDomain 后重启才影响兜底判定。
    /// </summary>
    private static string? ResolveWebDomain(IConfiguration configuration, IServiceProvider services)
    {
        var fromConfig = configuration["FastTunnel:WebDomain"]?.Trim();
        try
        {
            return services.GetService<AccessGateStore>()?.Read()?.WebDomain ?? fromConfig;
        }
        catch (InvalidDataException)
        {
            // 覆盖层损坏时配置加载器已经报过错了，兜底判定退回基线值即可，不能连带把启动搞崩
            return fromConfig;
        }
    }

    /// <summary>
    /// 补前端路由兜底：真实文件已由 UseStaticFiles 命中，剩下 <c>/domains/ten_x</c> 这类
    /// 前端深链一律交回壳页面。没构建前端时整段不注册，服务端行为与之前一致。
    /// </summary>
    private static void MapDashboard(IEndpointRouteBuilder endpoints, string dashboard, string? webDomain)
    {
        var index = Path.Combine(dashboard, "index.html");
        if (!File.Exists(index))
        {
            return;
        }
        // 官网首页的构建期预渲染版本（dashboard/scripts/prerender-home.mjs 生成）；
        // 没有这个文件时退回壳页，老构建产物与服务端行为都不受影响。
        var home = Path.Combine(dashboard, "home.html");

        RequestDelegate shell = async (ctx) =>
        {
            // 门户占了根路径，而未登记的租户子域必须明确告诉访客「隧道离线」。
            // 租户域名一律是 ${SubDomain}.${WebDomain}，命中这个形状的就不给壳；
            // 已登记的子域在连接层就被反向代理接走，到不了这里。
            if (!string.IsNullOrWhiteSpace(webDomain)
                && ctx.Request.Host.Host.EndsWith($".{webDomain}", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers["Retry-After"] = "5";
                ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                await ctx.Response.Body.WriteAsync(OfflinePage.RenderBytes(ctx.Request.Host.Host));
                return;
            }

            // 只有根路径 / 是公开可收录的官网首页；/console、/admin 等壳路由一律 noindex。
            var isHome = ctx.Request.Path.Value is "/" or "";
            var page = isHome && File.Exists(home) ? home : index;

            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";
            if (!isHome)
            {
                ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            }
            await ctx.Response.SendFileAsync(page);
        };

        endpoints.Map("/", shell);
        endpoints.Map("/admin", shell);
        endpoints.Map("/admin/{*path}", shell);
        foreach (var path in PortalPaths)
        {
            endpoints.Map($"/{path}", shell);
            // {*rest} 里的花括号要双写，否则会被插值表达式吃掉
            endpoints.Map($"/{path}/{{*rest}}", shell);
        }

        RequestDelegate moved = (ctx) =>
        {
            ctx.Response.StatusCode = StatusCodes.Status301MovedPermanently;
            ctx.Response.Headers.Location = LegacyUiTarget(ctx.Request);
            return Task.CompletedTask;
        };
        endpoints.Map("/ui", moved);
        endpoints.Map("/ui/{*path}", moved);
    }

    /// <summary>
    /// 旧 <c>/ui/**</c> 入口里属于云侧的页面名：这些直接落到根路径，其余挪进 <c>/admin</c>。
    /// 清单刻意不含 <c>login</c>——旧 <c>/ui/login</c> 是管理员登录，新根路径下的 <c>/login</c> 是云账号登录。
    /// 查询串必须带上——验证邮件的 ?token= 丢了就是一条死链接。
    /// </summary>
    private static string LegacyUiTarget(HttpRequest request)
    {
        var rest = (request.Path.Value ?? string.Empty)["/ui".Length..].Trim('/');
        var query = request.QueryString.Value ?? string.Empty;
        if (rest.Length == 0)
        {
            return "/";
        }
        // 旧壳页缓存里的构建产物只换前缀不换目录，否则升级后刷新一次就白屏
        if (rest.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
        {
            return $"/{rest}{query}";
        }

        var first = rest.Split('/', 2)[0];
        if (first.Equals("gateway", StringComparison.OrdinalIgnoreCase))
        {
            return $"/{(rest.Length > first.Length ? rest[(first.Length + 1)..] : "domains")}{query}";
        }
        return CloudLegacyPaths.Contains(first, StringComparer.OrdinalIgnoreCase)
            ? $"/{rest}{query}"
            : $"/admin/{rest}{query}";
    }
}
