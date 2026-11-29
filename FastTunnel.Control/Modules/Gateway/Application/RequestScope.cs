// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 网关接口的租户解析。<c>/v1/domains</c> 这一组路径里没有租户段，而浏览器会话的令牌也不绑租户，
/// 因此归属要显式选定：请求参数 &gt; 凭据自带归属 &gt; 账户下唯一的工作空间。
/// 多个工作空间时不做「默认取第一个」的猜测——资源写到哪个空间是用户意图，猜错就是数据串门。
/// </summary>
public static class RequestScope
{
    public static async Task<string> ResolveTenantAsync(TenantAccess access, Caller caller, string? tenantId, CancellationToken token = default)
    {
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            return tenantId.Trim();
        }
        if (caller.TenantId is { Length: > 0 } bound)
        {
            return bound;
        }

        var workspaces = await access.ListAccessibleAsync(caller, token);
        return workspaces.Count switch
        {
            0 => throw ControlException.NotFound("工作空间"),
            1 => workspaces[0].Id,
            _ => throw ControlException.Validation("该账户有多个工作空间，请在 tenantId 上指定要操作的工作空间"),
        };
    }

    /// <summary>查询串里的枚举参数：写法与前端一致（camelCase），不认的值直接报文案。</summary>
    public static TEnum? Parse<TEnum>(string? value) where TEnum : struct
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        return Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed
            : throw ControlException.Validation($"{typeof(TEnum).Name} 不认识的值「{value}」");
    }
}
