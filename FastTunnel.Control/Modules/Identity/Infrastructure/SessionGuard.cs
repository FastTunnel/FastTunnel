// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Contracts;
using FastTunnel.Control.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Infrastructure;

/// <summary>
/// JWT 的在线撤销判定。
///
/// 浏览器令牌靠 <c>ft:stamp</c> 与安全戳比对实现「改密即登出」，靠会话行实现「管理员踢人立即生效」；
/// 设备令牌靠设备与租户状态。两者都是主键查询，在控制面当前规模下每请求一次可以接受，
/// 真要提速也是在这一处加缓存而不是把撤销语义挪到令牌里（那会让撤销重新变成不可即时）。
/// </summary>
public sealed class SessionGuard(ControlDbContext db, IClock clock) : ISessionGuard
{
    public async Task<bool> AcceptsAsync(ClaimsPrincipal principal, HttpContext context, CancellationToken token = default)
    {
        var caller = new Caller(principal);
        return caller.ActorType switch
        {
            FtClaims.BrowserActor => await BrowserAcceptsAsync(caller, token),
            FtClaims.DeviceActor => await DeviceAcceptsAsync(caller, token),
            // 共享密钥凭据（Agent Key / API Token / 节点密钥）由 CredentialHandler 每请求查摘要表，撤销天然即时。
            _ => true,
        };
    }

    private async Task<bool> BrowserAcceptsAsync(Caller caller, CancellationToken token)
    {
        if (caller.Subject is not { Length: > 0 } accountId || caller.SessionId is not { Length: > 0 } sessionId)
        {
            return false;
        }

        var now = clock.UtcNow;
        var row = await db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Join(db.Accounts.AsNoTracking(), s => s.AccountId, a => a.Id, (s, a) => new
            {
                s.AccountId,
                s.RevokedAt,
                s.ExpiresAt,
                a.SecurityStamp,
                a.Status,
                a.LockoutEnd,
            })
            .FirstOrDefaultAsync(token);
        if (row is null || row.AccountId != accountId || row.RevokedAt is not null || row.ExpiresAt <= now)
        {
            return false;
        }

        // 停用与删除的账号立刻失去会话；锁定只挡住口令登录，不打断已登录会话（避免误伤把管理员锁在门外）。
        if (row.Status is AccountStatus.Suspended or AccountStatus.Deleted)
        {
            return false;
        }

        // 安全戳轮换后旧令牌不再匹配，这是无需吊销列表就能让令牌作废的机制。
        return string.Equals(row.SecurityStamp, caller.Stamp, StringComparison.Ordinal);
    }

    private async Task<bool> DeviceAcceptsAsync(Caller caller, CancellationToken token)
    {
        if (caller.Subject is not { Length: > 0 } deviceId || caller.TenantId is not { Length: > 0 } tenantId)
        {
            return false;
        }
        var now = clock.UtcNow;
        return await db.Devices.AsNoTracking().AnyAsync(d => d.Id == deviceId && d.TenantId == tenantId
            && d.State == DeviceState.Active && d.RevokedAt == null && (d.ExpiresAt == null || d.ExpiresAt > now), token)
            && await db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId && t.Status == TenantStatus.Active, token);
    }
}
