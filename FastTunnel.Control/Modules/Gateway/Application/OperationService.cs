// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Gateway.Application;

/// <summary>
/// 后台操作查询：DNS 校验、证书签发与续期都是异步作业，接口只回「已受理」，
/// 页面靠这里轮询进度。作业记录带 <c>tenant_id</c>，跨租户读取一律 404 而不是 403，
/// 免得把「别人有这条作业」这件事泄露出去。
/// </summary>
public sealed class OperationService(ControlDbContext db, TenantAccess access)
{
    public async Task<List<object>> ListAsync(Caller caller, string? tenantId, string? state, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var query = db.Operations.AsNoTracking().Where(o => o.TenantId == tenant.Id);
        if (RequestScope.Parse<OperationState>(state) is { } s)
        {
            query = query.Where(o => o.State == s);
        }
        var rows = await query.OrderByDescending(o => o.CreatedAt).Take(100).ToListAsync(token);
        return rows.Select(View).ToList();
    }

    public async Task<object> GetAsync(Caller caller, string? tenantId, string id, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var operation = await db.Operations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.TenantId == tenant.Id, token)
            ?? throw ControlException.NotFound("后台操作");
        return View(operation);
    }

    private static object View(BackgroundOperation operation) => new
    {
        Id = operation.Id,
        Kind = operation.Kind,
        TargetType = operation.TargetType,
        TargetId = operation.TargetId,
        State = operation.State,
        Attempts = operation.Attempts,
        MaxAttempts = operation.MaxAttempts,
        NextAttemptAt = operation.NextAttemptAt,
        StartedAt = operation.StartedAt,
        FinishedAt = operation.FinishedAt,
        LastError = operation.LastError,
        CreatedAt = operation.CreatedAt,
        UpdatedAt = operation.UpdatedAt,
    };
}
