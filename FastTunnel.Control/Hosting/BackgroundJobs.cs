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
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Contracts;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 后台作业的处理器端口。资源写入、幂等结果与待发布事件在同一事务提交，
/// 外部 DNS／TLS 与节点调用在提交后由这里执行，并按事件 ID 去重。
/// </summary>
public interface IOperationHandler
{
    /// <summary>对应 <see cref="BackgroundOperation.Kind"/>。</summary>
    string Kind { get; }

    /// <summary>返回 null 表示成功；返回文案表示失败并按退避重试。</summary>
    Task<string?> HandleAsync(ControlDbContext db, BackgroundOperation operation, CancellationToken token);
}

/// <summary>作业队列调度器：领取到期作业、执行、按退避回写状态。</summary>
public sealed class OperationRunner(
    IServiceScopeFactory scopes,
    IEnumerable<IOperationHandler> handlers,
    IClock clock,
    ILogger<OperationRunner> logger) : BackgroundService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(15);

    /// <summary>单个作业的外部调用上限：DNS 与 ACME 都可能挂住，挂住不等于在做功。</summary>
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(90);

    /// <summary>超过这个时长还停在 Running 的作业按进程中断回收，否则一次崩溃就把资源永久卡在中间态。</summary>
    private static readonly TimeSpan StaleRunning = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, IOperationHandler> _handlers = handlers.ToDictionary(h => h.Kind, StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var handled = false;
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
                var now = clock.UtcNow;
                // 崩溃或超时留下的 Running 不会被 IsDue 再次捞起，先回收成 Pending，
                // 让「至少执行一次」不至于退化成「只有一次机会」。
                var abandoned = await db.Operations
                    .Where(o => o.State == OperationState.Running && o.StartedAt != null && o.StartedAt < now - StaleRunning)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.State, OperationState.Pending)
                        .SetProperty(o => o.UpdatedAt, now), stoppingToken);
                if (abandoned > 0)
                {
                    logger.LogWarning("回收 {Count} 条中断的后台作业", abandoned);
                }

                var due = await db.Operations
                    .Where(o => o.State == OperationState.Pending && (o.NextAttemptAt == null || o.NextAttemptAt <= now))
                    .OrderBy(o => o.NextAttemptAt ?? o.CreatedAt)
                    .ThenBy(o => o.CreatedAt)
                    .Take(20)
                    .Select(o => new { o.Id, o.Kind })
                    .ToListAsync(stoppingToken);

                foreach (var item in due)
                {
                    // 用条件更新抢占，两个实例同时扫到同一条时只有一个能把它切到 Running。
                    var claimed = await db.Operations
                        .Where(o => o.Id == item.Id && o.State == OperationState.Pending)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(o => o.State, OperationState.Running)
                            .SetProperty(o => o.StartedAt, now)
                            .SetProperty(o => o.Attempts, o => o.Attempts + 1)
                            .SetProperty(o => o.UpdatedAt, now), stoppingToken);
                    if (claimed == 0)
                    {
                        continue;
                    }

                    handled = true;
                    await RunOneAsync(scope.ServiceProvider, db, item.Id, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "后台作业轮次失败");
            }

            await Task.Delay(handled ? TimeSpan.FromMilliseconds(200) : IdleDelay, stoppingToken);
        }
    }

    private async Task RunOneAsync(IServiceProvider services, ControlDbContext db, string operationId, CancellationToken token)
    {
        var operation = await db.Operations.FirstAsync(o => o.Id == operationId, token);
        var now = clock.UtcNow;
        if (!_handlers.TryGetValue(operation.Kind, out var handler))
        {
            // 没有处理器通常是配置问题（功能开关关闭的模块未注册），直接标失败而不是无限重试。
            operation.Fail($"未注册 {operation.Kind} 处理器", MaxBackoff, now);
            await db.SaveChangesAsync(token);
            return;
        }

        try
        {
            // 超时用独立的 linked token：宿主停机时不写回收结果，作业超时才写。
            using var limiter = CancellationTokenSource.CreateLinkedTokenSource(token);
            limiter.CancelAfter(OperationTimeout);
            var error = await handler.HandleAsync(db, operation, limiter.Token);
            if (error is null)
            {
                operation.Succeed(null, clock.UtcNow);
            }
            else
            {
                operation.Fail(error, Backoff(operation), clock.UtcNow);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            logger.LogWarning("作业 {Kind} 在 {Timeout} 内未返回 target={Target}", operation.Kind, OperationTimeout, operation.TargetId);
            // 被取消的那次执行可能改了一半实体，先丢掉跟踪再只回写失败状态。
            db.ChangeTracker.Clear();
            var timedOut = await db.Operations.FirstAsync(o => o.Id == operationId, token);
            timedOut.Fail($"执行超过 {OperationTimeout.TotalSeconds:0} 秒未返回，已中断并重试", Backoff(timedOut), clock.UtcNow);
            await db.SaveChangesAsync(token);
            return;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "作业 {Kind} 执行失败 target={Target}", operation.Kind, operation.TargetId);
            operation.Fail(error.Message, Backoff(operation), clock.UtcNow);
        }

        await db.SaveChangesAsync(token);
    }

    private static TimeSpan Backoff(BackgroundOperation operation) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Max(operation.Attempts, 1)) * 15, MaxBackoff.TotalSeconds));
}

/// <summary>
/// 租约与端点的收敛作业：租约到期即把端点转 offline／expired，节点没确认的分配不会长期悬空。
/// </summary>
public sealed class LeaseReaper(IServiceScopeFactory scopes, IClock clock, ControlOptions options, ILogger<LeaseReaper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(options.Nodes.LeaseRenewSeconds / 3, 10));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
                var now = clock.UtcNow;

                var expired = await db.Leases
                    .Where(l => Lease.HeldStates.Contains(l.State) && l.ExpiresAt <= now)
                    .ToListAsync(stoppingToken);
                foreach (var lease in expired)
                {
                    lease.MarkExpired(now);
                    if (lease.EdgeId is not null)
                    {
                        var edge = await db.Edges.FirstOrDefaultAsync(e => e.Id == lease.EdgeId, stoppingToken);
                        if (edge is not null)
                        {
                            edge.ReportExpired("租约到期，节点未在有效期内续约", now);
                            // 端点不再承接流量，地址资源上的「在线」也要一起撤掉，否则用量页与
                            // 域名列表继续显示可用，用户以为还能访问。
                            await EdgeUsageSync.ApplyAsync(db, edge, now, stoppingToken);
                        }
                    }
                    // 租约到期只结束运行期占用；地址资源的释放是用户的独立操作，
                    // 端口按隔离期回池发生在 BeginRelease 之后，不在这里回收。
                }

                // 隔离期结束的地址资源正式释放。
                var releasing = await db.DomainReservations
                    .Where(d => d.State == DomainResourceState.Releasing && d.IsolationUntil != null && d.IsolationUntil <= now)
                    .ToListAsync(stoppingToken);
                foreach (var domain in releasing)
                {
                    domain.CompleteRelease(now);
                }
                var releasingTcp = await db.TcpAddresses
                    .Where(a => a.State == TcpAddressState.Releasing && a.IsolationUntil != null && a.IsolationUntil <= now)
                    .ToListAsync(stoppingToken);
                foreach (var address in releasingTcp)
                {
                    address.CompleteRelease(now);
                }

                if (expired.Count + releasing.Count + releasingTcp.Count > 0)
                {
                    await db.SaveChangesAsync(stoppingToken);
                    logger.LogInformation("租约收敛：{Leases} 条到期，{Domains} 个域名释放完成", expired.Count, releasing.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "租约收敛轮次失败");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}

/// <summary>撤销记录清理：超过保留窗口的条目不再随快照下发，节点侧策略也已到期。</summary>
public sealed class RevocationPurger(IServiceScopeFactory scopes, IClock clock, ILogger<RevocationPurger> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
                var now = clock.UtcNow;
                var stale = await db.Revocations.Where(r => r.PurgeAt <= now).ToListAsync(stoppingToken);
                if (stale.Count > 0)
                {
                    db.Revocations.RemoveRange(stale);
                    await db.SaveChangesAsync(stoppingToken);
                    logger.LogInformation("清理 {Count} 条过期撤销记录", stale.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "撤销记录清理失败");
            }

            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}

public static class BackgroundJobRegistration
{
    public static IServiceCollection AddControlBackgroundJobs(this IServiceCollection services)
    {
        services.AddHostedService<OperationRunner>();
        services.AddHostedService<LeaseReaper>();
        services.AddHostedService<RevocationPurger>();
        services.AddHostedService<FastTunnel.Control.Modules.Gateway.Infrastructure.DataPlaneObserver>();
        return services;
    }
}
