// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Shared.Application;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// 新工作空间的平台初值：配额取 <c>default_quota</c> 快照，功能开关取配置初值。
///
/// 注册自动建的首个空间与用户后来自建的空间必须走同一条路径，否则自建空间一出生就是
/// 「1 个域名、0 个固定端口」——实体默认值是保守下限，只用于兜底，不代表平台愿意给的量。
/// </summary>
internal static class TenantDefaults
{
    public static async Task ApplyAsync(Tenant tenant, PlatformFlags flags, ControlOptions options, CancellationToken token = default)
    {
        tenant.P2pEnabled = options.Features.P2pEnabled || options.Features.P2pTenantAllowList.Contains(tenant.OwnerAccountId);
        tenant.TcpEnabled = options.Features.TcpEnabled;
        if (await flags.ReadAsync("default_quota", token: token) is { Length: > 0 } json
            && JsonSerializer.Deserialize<QuotaOptions>(json, JsonTypeOptions.Shared) is { } preset)
        {
            tenant.MaxDevices = preset.MaxDevices;
            tenant.MaxEdges = preset.MaxEdges;
            tenant.MaxDomains = preset.MaxDomains;
            tenant.MaxTcpUdpPorts = preset.MaxTcpUdpPorts;
            tenant.MaxMonthlyBytes = preset.MaxMonthlyBytes;
            tenant.MaxRelayMonthlyBytes = preset.MaxRelayMonthlyBytes;
            tenant.MaxConcurrentSessions = preset.MaxConcurrentSessions;
        }
    }
}
