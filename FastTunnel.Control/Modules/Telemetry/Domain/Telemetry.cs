// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using FastTunnel.Contracts;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Telemetry.Domain;

/// <summary>按小时聚合的用量。计费、配额判定与用量页都读它，维度含区域/节点/会话归属。</summary>
public class UsageHourly
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    /// <summary>可空列参与唯一约束时两个提供方的 NULL 语义不同，因此用空串表示「无归属」。</summary>
    public string NodeId { get; set; } = string.Empty;

    public string DeviceId { get; set; } = string.Empty;

    public EdgeProtocol Protocol { get; set; }

    /// <summary>用量类别：公网请求、公网流量、私网中继流量分开计量，中继有独立预算。</summary>
    public UsageKind Kind { get; set; } = UsageKind.PublicEgress;

    public DateTime BucketStart { get; set; }

    public long BytesIn { get; set; }

    public long BytesOut { get; set; }

    public long Requests { get; set; }

    public int PeakConnections { get; set; }

    public DateTime UpdatedAt { get; set; }

    public void Add(UsageItem item, DateTime now)
    {
        BytesIn += item.BytesIn;
        BytesOut += item.BytesOut;
        Requests += item.Requests;
        PeakConnections = Math.Max(PeakConnections, item.PeakConnections);
        UpdatedAt = now;
    }
}

public enum UsageKind
{
    PublicEgress = 0,
    PublicRequests = 1,
    RelayEgress = 2,
    DirectP2p = 3,
}

/// <summary>
/// 用量批次受理记录。节点会重试上报，因此每个批次带持久去重标识：
/// 同一 <see cref="BatchId"/> 重复提交直接返回已受理，不会双计。
/// </summary>
public class UsageBatch
{
    public required string Id { get; set; }

    public required string BatchId { get; set; }

    public required string NodeId { get; set; }

    public int ItemCount { get; set; }

    public long TotalBytes { get; set; }

    public DateTime AcceptedAt { get; set; }

    public DateTime? FirstSeenAt { get; set; }
}

/// <summary>
/// 浏览器会话。刷新令牌轮换与重用检测的载体：检测到旧令牌被重放即整族撤销，
/// 「管理登录会话」与「会话撤销」都作用在这张表上。
/// </summary>
public class BrowserSession
{
    public required string Id { get; set; }

    public required string AccountId { get; set; }

    /// <summary>同一登录链的族 ID，重放检测按族撤销。</summary>
    public required string FamilyId { get; set; }

    /// <summary>当前有效刷新令牌的完整摘要。</summary>
    public required string RefreshDigest { get; set; }

    /// <summary>轮换宽限期内仍可用的上一次令牌摘要，只保留一步。</summary>
    public string? PreviousRefreshDigest { get; set; }

    public DateTime? PreviousExpiresAt { get; set; }

    /// <summary>CSRF 校验用摘要（双提交 Cookie 模式的服务端记录）。</summary>
    public string? CsrfDigest { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime LastUsedAt { get; set; }

    public required DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public string? RevokedReason { get; set; }

    public string? Ip { get; set; }

    public string? UserAgent { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;

    /// <summary>轮换：旧令牌进入一次性宽限，重用检测据此区分「并发刷新」与「令牌被窃」。</summary>
    public void Rotate(string newDigest, TimeSpan grace, DateTime now)
    {
        PreviousRefreshDigest = RefreshDigest;
        PreviousExpiresAt = now + grace;
        RefreshDigest = newDigest;
        LastUsedAt = now;
    }

    public bool AcceptsRefresh(string digest, DateTime now, out bool replayed)
    {
        if (!IsActive(now))
        {
            replayed = true;
            return false;
        }
        if (digest == RefreshDigest)
        {
            replayed = false;
            return true;
        }
        if (PreviousRefreshDigest == digest && PreviousExpiresAt is not null && PreviousExpiresAt > now)
        {
            replayed = false;
            return true;
        }

        // 既不是当前令牌也不是宽限令牌：视为重放，整族撤销。
        replayed = true;
        return false;
    }

    public void Revoke(string reason, DateTime now)
    {
        RevokedAt = now;
        RevokedReason = reason;
    }
}

/// <summary>
/// 审计事件。覆盖授权、撤销、封禁、入口及密钥操作；处置动作记录操作者与原因。
/// 租户只见自己的条目，平台运营见全量。
/// </summary>
public class AuditEntry
{
    public required string Id { get; set; }

    public string? TenantId { get; set; }

    public ActorType ActorType { get; set; }

    public string? ActorId { get; set; }

    /// <summary>运营工单号，平台处置动作必填。</summary>
    public string? TicketId { get; set; }

    public required string Action { get; set; }

    public string? TargetType { get; set; }

    public string? TargetId { get; set; }

    /// <summary>JSON 文本，字段随动作变化，不做表结构展开。凭据与私网载荷一律不落这里。</summary>
    public string? Detail { get; set; }

    public string? Ip { get; set; }

    /// <summary>请求追踪 ID，与统一错误响应里的 trace id 同源，便于从工单回溯。</summary>
    public string? RequestId { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>ActorType 复用契约层定义，避免控制面与节点两侧各写一套。</summary>
public enum ActorType
{
    Account = 0,
    Device = 1,
    Node = 2,
    System = 3,
}

/// <summary>
/// 后台作业。资源写入、幂等结果与待发布事件在同一事务提交，作业在提交后执行外部
/// DNS／TLS 与节点调用，并按 <see cref="EventId"/> 去重，避免重复签发或重复撤销。
/// </summary>
public class BackgroundOperation
{
    public required string Id { get; set; }

    public string? TenantId { get; set; }

    /// <summary>dns_check / issue_cert / renew_cert / revoke_route / release_port / delete_account 等。</summary>
    public required string Kind { get; set; }

    public string? TargetType { get; set; }

    public string? TargetId { get; set; }

    /// <summary>事件去重标识：同一逻辑事件多次入队只执行一次。</summary>
    public required string EventId { get; set; }

    public OperationState State { get; set; } = OperationState.Pending;

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; } = 8;

    public DateTime? NextAttemptAt { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>结果摘要，运营与租户详情页回显进度时使用；不含凭据。</summary>
    public string? Result { get; set; }

    public string? Payload { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public bool IsDue(DateTime now) => State == OperationState.Pending && (NextAttemptAt is null || NextAttemptAt <= now);

    public void Start(DateTime now)
    {
        State = OperationState.Running;
        StartedAt ??= now;
        Attempts = checked(Attempts + 1);
        UpdatedAt = now;
    }

    public void Succeed(string? result, DateTime now)
    {
        State = OperationState.Succeeded;
        Result = result;
        FinishedAt = now;
        UpdatedAt = now;
    }

    /// <summary>失败按指数退避重试；超过上限转 NeedsAction，交运营处理。</summary>
    public void Fail(string error, TimeSpan backoff, DateTime now)
    {
        LastError = error;
        UpdatedAt = now;
        if (Attempts >= MaxAttempts)
        {
            State = OperationState.Failed;
            FinishedAt = now;
            // 终态要清掉退避时刻：那是上一轮失败时算出来的，留着页面会显示一个早已过去的「下次执行」。
            NextAttemptAt = null;
        }
        else
        {
            State = OperationState.Pending;
            NextAttemptAt = now + backoff;
        }
    }
}

public enum OperationState
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Superseded = 4,
}

/// <summary>
/// 幂等键。创建类接口接受 Idempotency-Key，重复提交返回首次结果；
/// 同一键但请求内容不一致返回 409，这是规范第 7 节的判定口径。
/// </summary>
public class IdempotencyRecord
{
    public required string Id { get; set; }

    /// <summary>作用域 = 租户或账号 + 接口名，避免跨用户碰撞。</summary>
    public required string Scope { get; set; }

    public required string Key { get; set; }

    /// <summary>请求体摘要，用于判定「同键不同内容」。</summary>
    public required string RequestDigest { get; set; }

    public int HttpStatus { get; set; }

    public string? ResponseBody { get; set; }

    public required DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public bool IsCompleted => HttpStatus != 0;

    public bool Matches(string requestDigest) => RequestDigest == requestDigest;
}
