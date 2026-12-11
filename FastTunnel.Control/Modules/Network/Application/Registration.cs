// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Control.Modules.Network.Application;

/// <summary>设备与私网模块的应用服务注册。用例服务全部 Scoped：它们共享同一个 DbContext 与事务。</summary>
public static class NetworkModuleRegistration
{
    public static IServiceCollection AddNetworkModule(this IServiceCollection services) =>
        services.AddScoped<DeviceService>();
}
