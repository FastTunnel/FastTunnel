// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Core.Extensions;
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
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        // --------------------- 管理台（dashboard/ 构建产物） ----------------
        // 必须挂在 UseRouting 之前：实测挂到后面时 /ui/** 会被端点路由接走，静态文件不再命中。
        // 目录刻意不放 wwwroot —— SDK 会把 wwwroot 下的文件登记进静态资源清单，
        // 那份清单里的 /ui/** 路由同样会抢走前端深链。
        var dashboard = Path.Combine(env.ContentRootPath, "dashboard-ui");
        if (Directory.Exists(dashboard))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(dashboard),
                RequestPath = "/ui",
                OnPrepareResponse = (ctx) =>
                {
                    // 带 hash 的构建产物长缓存；壳页面必须每次校验，否则升级后浏览器还拿旧 index
                    ctx.Context.Response.Headers.CacheControl =
                        ctx.Context.Request.Path.StartsWithSegments("/ui/assets")
                            ? "public,max-age=31536000,immutable"
                            : "no-cache";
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
            MapDashboard(endpoints, dashboard);
            endpoints.MapFallback(async (HttpContext ctx) =>
            {
                await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("404~"));
            });
        });
    }

    /// <summary>
    /// 补管理台的前端路由兜底：真实文件已由 UseStaticFiles 命中，剩下 <c>/ui/peers</c> 这类
    /// 前端深链一律交回壳页面。没构建前端时整段不注册，服务端行为与之前一致。
    /// </summary>
    private static void MapDashboard(IEndpointRouteBuilder endpoints, string dashboard)
    {
        var index = Path.Combine(dashboard, "index.html");
        if (!File.Exists(index))
        {
            return;
        }

        RequestDelegate shell = async (ctx) =>
        {
            // 路由会把 /ui 和 /ui/ 都送到这里；缺尾斜杠时相对资源路径会算错目录，先补一次跳转
            if (ctx.Request.Path.Equals("/ui", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Redirect("/ui/");
                return;
            }

            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";
            await ctx.Response.SendFileAsync(index);
        };

        endpoints.Map("/ui", shell);
        endpoints.Map("/ui/{*path}", shell);
    }
}
