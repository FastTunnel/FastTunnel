// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Text;
using FastTunnel.Api.Controllers;
using FastTunnel.Api.Filters;
using FastTunnel.Api.Models;
using FastTunnel.Core.Config;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Protocol;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.IdentityModel.Tokens;

namespace FastTunnel.Server;

/// <summary>
/// 把原先由 IHostingStartup 按程序集名字符串动态加载的服务注册改为显式调用。
/// NativeAOT 不支持 HostingStartupAssemblies 这种运行时反射加载机制——动态加载的服务
/// （AddControllers / AddFastTunnelServer / JWT）在 AOT 下不会执行，导致 UseRouting 找不到
/// 服务、隧道核心 HostedService 也不会启动。这里显式注册让所有依赖在编译期静态可见。
///
/// 与保留的 IHostingStartup 并存是幂等的：AddControllers / AddAuthorization 重复调用无副作用，
/// Kestrel 监听配置也是叠加但相同。
/// </summary>
public static class AotServiceRegistration
{
    public static IWebHostBuilder UseFastTunnelAotServices(this IWebHostBuilder builder)
    {
        // --- 原 FastTunnelHostingStartup.Configure ---
        builder.ConfigureServices((ctx, services) =>
        {
            var section = ctx.Configuration.GetSection("FastTunnel");
            services.AddFastTunnelServer(section);
            ConfigureApiServices(ctx.Configuration, services,
                string.Equals(ctx.HostingEnvironment.EnvironmentName, "Development", StringComparison.OrdinalIgnoreCase));
        });

        builder.ConfigureKestrel((ctx, options) =>
        {
            var basePort = ctx.Configuration.GetValue<int?>("FastTunnel:BinPort") ?? 1270;
            options.ListenAnyIP(basePort, listen => listen.UseConnectionFastTunnel());
        });

        return builder;
    }

    /// <summary>原 FastTunnelApiHostingStartup.Configure 中的服务注册部分。</summary>
    private static void ConfigureApiServices(Microsoft.Extensions.Configuration.IConfiguration configuration, IServiceCollection services, bool isDevelopment)
    {
        // AddControllers 默认按 deps.json 里的依赖清单发现控制器所在程序集；NativeAOT 单文件
        // 发布既没有 deps.json 也没有 FastTunnel.Api.dll，控制器会被当成「不存在」，
        // 结果是 /api/* 全部落到 Startup 的 404~ 兜底，管理台在 AOT 包里完全不可用。
        // 这里显式把 API 程序集挂成 application part，让控制器静态可见。
        // Filters.AddService 走 DI 取实例，异常过滤器才能拿到它的 ILogger 构造函数参数。
        // 不挂这层的话，控制器里任何异常都变成框架默认的 500 空响应体，
        // 管理台按 ApiResponse 信封解析会直接报「请求失败」而看不到真正原因。
        services.AddControllers(options => options.Filters.AddService<CustomExceptionFilterAttribute>())
            .AddApplicationPart(typeof(AccountController).Assembly)
            .AddFastTunnelApiJson();
        services.AddAuthorization();
        services.AddHttpContextAccessor();

        var serverOptions = configuration.GetSection("FastTunnel").Get<DefaultServerConfig>();
        FastTunnel.Core.Security.ApiDefaultsGuard.Validate(serverOptions, isDevelopment);
        if (serverOptions?.Api?.JWT != null)
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromSeconds(serverOptions.Api.JWT.ClockSkew),
                        ValidateIssuerSigningKey = true,
                        ValidAudience = serverOptions.Api.JWT.ValidAudience,
                        ValidIssuer = serverOptions.Api.JWT.ValidIssuer,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(serverOptions.Api.JWT.IssuerSigningKey)),
                    };

                    options.Events = new JwtBearerEvents
                    {
                        OnChallenge = challenge =>
                        {
                            challenge.HandleResponse();
                            challenge.Response.ContentType = "application/json;charset=utf-8";
                            challenge.Response.StatusCode = StatusCodes.Status200OK;
                            var body = new JwtChallengeResponse
                            {
                                errorCode = 1,
                                errorMessage = challenge.Error ?? "Token is Required",
                            };
                            return challenge.Response.WriteAsync(AotJson.SerializeJwtChallenge(body));
                        },
                    };
                });
        }

        services.AddSingleton<CustomExceptionFilterAttribute>();
    }
}
