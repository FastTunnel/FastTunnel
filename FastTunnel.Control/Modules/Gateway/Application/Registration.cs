// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Infrastructure;
using FastTunnel.Control.Shared.Application;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 网关模块的应用服务注册。用例服务全部 Scoped：它们共享同一个 DbContext 与事务。
///
/// 作业处理器必须是 Singleton——<see cref="OperationRunner"/> 是宿主级后台服务，从根容器一次性解析
/// <c>IEnumerable&lt;IOperationHandler&gt;</c>；DbContext 由调度器逐次传入，处理器自己不持有 Scoped 依赖。
/// </summary>
public static class GatewayModuleRegistration
{
    public static IServiceCollection AddGatewayModule(this IServiceCollection services)
    {
        services.AddScoped<DomainService>();
        services.AddScoped<TcpAddressService>();
        services.AddScoped<EdgeService>();
        services.AddScoped<OperationService>();

        services.AddSingleton<IDnsVerifier, SystemDnsVerifier>();
        // 顺序即优先级：同一种域名类型只取第一个 Applies 命中的签发器。
        services.AddSingleton<ICertificateIssuer, WildcardCertificateIssuer>();
        services.AddSingleton<ICertificateIssuer, AcmeCertificateIssuer>();

        services.AddSingleton<IOperationHandler, DnsCheckHandler>();
        services.AddSingleton<IOperationHandler, CertIssueHandler>();
        services.AddSingleton<IOperationHandler, CertRenewHandler>();
        return services;
    }
}
