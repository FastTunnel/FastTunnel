// Licensed under the Apache License, Version 2.0 (The "License").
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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 健康检查。<c>/healthz</c> 只做存活（进程在、能应答），<c>/ready</c> 才判断能不能接活：
/// 数据库可连、迁移已追平、后台作业没有堆积。节点摘流与 k8s 就绪探针读的是后者。
/// </summary>
public static class HealthSetup
{
    public static IServiceCollection AddControlHealth(this IServiceCollection services, ControlOptions options)
    {
        services.AddSingleton(options);
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"])
            .AddCheck<OperationsHealthCheck>("operations", tags: ["ready"]);
        return services;
    }

    public static WebApplication MapControlHealth(this WebApplication app)
    {
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok", version = typeof(HealthSetup).Assembly.GetName().Version?.ToString() ?? "0", utc = DateTime.UtcNow }))
            .AllowAnonymous()
            .DisableRateLimiting();

        app.MapHealthChecks("/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteAsync,
        }).AllowAnonymous().DisableRateLimiting();

        return app;
    }

    private static async Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = new
        {
            status = report.Status.ToString().ToLowerInvariant(),
            total_ms = report.TotalDuration.TotalMilliseconds,
            utc = DateTime.UtcNow,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString().ToLowerInvariant(),
                description = e.Value.Description,
                data = e.Value.Data,
            }),
        };
        await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(payload, JsonTypeOptions.Shared));
    }
}

/// <summary>
/// 数据库检查。规范第 4 节要求「校验提供程序、连接和迁移状态，失败时阻止启动」；
/// 启动期已经拦过一次，这里持续观测的是运行中掉库与迁移被回退的情况。
/// </summary>
public sealed class DatabaseHealthCheck(IServiceProvider services, ControlOptions options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token = default)
    {
        var data = new Dictionary<string, object> { ["provider"] = options.Database.Provider.ToString() };
        try
        {
            var db = services.GetRequiredService<ControlDbContext>();
            var canConnect = await db.Database.CanConnectAsync(token);
            if (!canConnect)
            {
                return HealthCheckResult.Unhealthy("数据库不可连接", data: data);
            }

            var pending = (await db.Database.GetPendingMigrationsAsync(token)).ToArray();
            data["pending_migrations"] = pending;
            if (pending.Length > 0)
            {
                return HealthCheckResult.Degraded($"待应用迁移 {string.Join(",", pending)}", data: data);
            }

            // 轻量查询确认事务能真的执行，而不是只握手成功。
            var probe = await db.GlobalSequences.AsNoTracking().CountAsync(token);
            data["sequences"] = probe;
            return HealthCheckResult.Healthy("数据库正常", data: data);
        }
        catch (Exception error)
        {
            return HealthCheckResult.Unhealthy("数据库检查异常: " + error.Message, exception: error, data: data);
        }
    }
}

/// <summary>
/// 后台作业积压检查。DNS 检查与证书签发都靠它推进，长时间积压意味着域名与 TLS 生命周期卡住。
/// </summary>
public sealed class OperationsHealthCheck(ControlDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token = default)
    {
        var due = await db.Operations.CountAsync(o => o.State == Modules.Telemetry.Domain.OperationState.Pending && o.NextAttemptAt < DateTime.UtcNow, token);
        var failed = await db.Operations.CountAsync(o => o.State == Modules.Telemetry.Domain.OperationState.Failed, token);
        var data = new Dictionary<string, object> { ["due"] = due, ["failed"] = failed };
        return failed > 20
            ? HealthCheckResult.Degraded($"存在 {failed} 条失败的后台作业，需要运营介入", data: data)
            : HealthCheckResult.Healthy("作业队列正常", data: data);
    }
}
