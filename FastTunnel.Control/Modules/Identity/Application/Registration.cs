// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>identity-m 模块的应用服务注册。用例服务全部 Scoped：它们共享同一个 DbContext 与事务。</summary>
public static class IdentityModuleRegistration
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddScoped<OneTimeTokens>();
        services.AddScoped<AccountService>();
        services.AddScoped<SessionService>();
        services.AddScoped<WorkspaceService>();
        // 令牌的在线撤销判定挂在认证管线上，Hosting 只见接口，实现留在本模块。
        services.AddScoped<ISessionGuard, SessionGuard>();
        return services;
    }
}
