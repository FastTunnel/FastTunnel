// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Modules.Ops.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Shared.Application;

/// <summary>
/// 平台开关读取。运营在后台改一个键就能暂停注册或收紧能力，控制面必须在秒级生效，
/// 但也不必每个请求都查库，所以给一个很短的进程内缓存；写侧通过 <see cref="Invalidate"/> 立即失效。
/// </summary>
public sealed class PlatformFlags(ControlDbContext db, IClock clock)
{
    private static readonly TimeSpan CacheWindow = TimeSpan.FromSeconds(10);
    private static readonly ConcurrentDictionary<string, (string Value, DateTime CachedAt)> Cache = new();

    /// <summary>布尔开关。缺失即按 <paramref name="fallback"/>，不猜默认值。</summary>
    public async Task<bool> IsEnabledAsync(string key, bool fallback = false, string? tenantId = null, CancellationToken token = default)
    {
        var raw = await ReadAsync(key, tenantId, token);
        return raw is null ? fallback : bool.TryParse(raw, out var parsed) && parsed;
    }

    /// <summary>
    /// 读平台配置。同一键可能同时存在全平台行与灰度行：灰度行只对列出的租户生效，
    /// 且必须优先于全平台行，否则「先按租户灰度」就成了摆设。
    /// </summary>
    public async Task<string?> ReadAsync(string key, string? tenantId = null, CancellationToken token = default)
    {
        var cacheKey = tenantId is null ? key : $"{key}\n{tenantId}";
        if (Cache.TryGetValue(cacheKey, out var hit) && hit.CachedAt > clock.UtcNow)
        {
            return hit.Value;
        }

        var rows = await db.PlatformSettings.AsNoTracking().Where(s => s.Key == key).ToListAsync(token);
        var scoped = RowsFor(rows, tenantId, requireScope: true);
        var value = (scoped ?? RowsFor(rows, tenantId, requireScope: false))?.Value;
        if (value is not null)
        {
            Cache[cacheKey] = (value, clock.UtcNow + CacheWindow);
        }
        return value;
    }

    private static PlatformSetting? RowsFor(System.Collections.Generic.List<PlatformSetting> rows, string? tenantId, bool requireScope)
    {
        var matched = rows.Where(s => (s.ScopeTenantIds.Length > 0) == requireScope && s.AppliesTo(tenantId));
        return requireScope ? matched.OrderByDescending(s => s.UpdatedAt).FirstOrDefault() : matched.OrderByDescending(s => s.Revision).FirstOrDefault();
    }

    public static void Invalidate(string? key = null)
    {
        if (key is null)
        {
            Cache.Clear();
        }
        else
        {
            Cache.TryRemove(key, out _);
        }
    }
}
