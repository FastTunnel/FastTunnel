// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Shared.Application;

/// <summary>
/// 后台作业入队。规范第 4 节要求「资源写入、幂等结果与待发布事件在同一事务提交，后台任务在提交后执行外部调用」，
/// 因此这里只 Add 到调用方当前的 <see cref="ControlDbContext"/>，由调用方统一 SaveChanges，
/// 真正的外部动作（DNS、ACME、节点下发）交给 <c>OperationRunner</c>。
/// </summary>
public static class OperationQueue
{
    /// <summary>仍会占用事件 ID 的状态：只有这些状态下重复入队才算「同一事件」。</summary>
    private static readonly OperationState[] OutstandingStates = [OperationState.Pending, OperationState.Running];

    /// <summary>
    /// 按 <c>event_id</c> 去重入队：同一逻辑事件在「还没跑完」期间重复提交只会有一条待执行记录。
    /// 返回 <c>null</c> 表示该事件此前已入队，调用方据此把「重复提交」映射成已有结果的回放。
    ///
    /// 已终结（成功／失败／被取代）的同名事件不算占用：域名回收后要重新验 DNS、证书续期要按新的
    /// 到期时间再排队，若把终态也算重复，资源就永远等不到第二个作业。
    /// </summary>
    public static async Task<BackgroundOperation?> EnqueueAsync(
        ControlDbContext db,
        IClock clock,
        string kind,
        string? tenantId,
        string targetType,
        string targetId,
        string eventId,
        object? payload = null,
        CancellationToken token = default)
    {
        if (await db.Operations.AnyAsync(o => o.EventId == eventId && OutstandingStates.Contains(o.State), token))
        {
            return null;
        }

        var now = clock.UtcNow;
        var operation = new BackgroundOperation
        {
            Id = Ids.New("op"),
            Kind = kind,
            TenantId = tenantId,
            TargetType = targetType,
            TargetId = targetId,
            EventId = eventId,
            State = OperationState.Pending,
            Payload = payload is null ? null : JsonSerializer.Serialize(payload, JsonTypeOptions.Shared),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Operations.Add(operation);
        return operation;
    }
}
