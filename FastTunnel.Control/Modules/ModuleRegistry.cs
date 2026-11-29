// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Identity.Application;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Modules.Network.Application;
using FastTunnel.Control.Modules.Nodes.Application;
using FastTunnel.Control.Modules.Ops.Application;
using FastTunnel.Control.Modules.Telemetry.Application;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Control.Modules;

/// <summary>
/// 模块化单体的装配入口。控制面是「一个 ASP.NET Core 宿主内的 DDD 模块化单体」：
/// 模块之间只通过应用服务的接口协作，聚合不跨模块持有引用，后续要拆进程时按这条缝切。
/// 每个模块自己的注册方法写在该模块目录里，这里只做汇总调用。
/// </summary>
public static class ModuleRegistry
{
    public static IServiceCollection AddControlModules(this IServiceCollection services)
    {
        // 跨模块共用的基础设施：审计、幂等、租户判定、凭据解析、发信。
        services.AddScoped<AuditWriter>();
        services.AddScoped<IdempotencyService>();
        services.AddScoped<TenantAccess>();
        services.AddScoped<PlatformFlags>();
        services.AddScoped<ICredentialAuthenticator, CredentialAuthenticator>();
        services.AddScoped<IEmailSender, EmailSenderFactory>();

        services.AddIdentityModule();
        services.AddGatewayModule();
        services.AddNetworkModule();
        services.AddNodesModule();
        services.AddTelemetryModule();
        services.AddOpsModule();

        return services;
    }
}
