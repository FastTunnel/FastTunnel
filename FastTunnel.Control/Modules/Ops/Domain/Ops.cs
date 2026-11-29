// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Ops.Domain;

/// <summary>
/// 举报案件。公开表单提交后返回受理编号，运营按标准化 Host 定位端点、归属租户与当前节点。
/// 处置动作与状态流转分开记录：下线请求已提交不等于边缘已下线。
/// </summary>
public class Report
{
    public required string Id { get; set; }

    /// <summary>给提交人的受理编号，形如 <c>AB-7KQ2...</c>，可查询处置进度。</summary>
    public required string Reference { get; set; }

    /// <summary>被举报的公网 URL 或 <c>主机名:端口</c>。</summary>
    public required string TargetUrl { get; set; }

    /// <summary>标准化 Host，定位入口的唯一依据。</summary>
    public required string NormalizedHost { get; set; }

    public string? TenantId { get; set; }

    public string? EdgeId { get; set; }

    public string? NodeId { get; set; }

    public ReportReason Reason { get; set; } = ReportReason.Other;

    public string Detail { get; set; } = string.Empty;

    public string? Contact { get; set; }

    public ReportState State { get; set; } = ReportState.New;

    public ReportPriority Priority { get; set; } = ReportPriority.Normal;

    public string? AssigneeAccountId { get; set; }

    /// <summary>与举报相关的证据摘要。刻意不保存请求正文与私网载荷。</summary>
    public string? EvidenceSummary { get; set; }

    public string? ResolutionNote { get; set; }

    /// <summary>处置类型，决定恢复动作需要重新校验哪些归属。</summary>
    public DisposalKind? Disposal { get; set; }

    /// <summary>边缘确认下线的时刻；为空表示仍在「下线请求已提交」阶段。</summary>
    public DateTime? EdgeConfirmedAt { get; set; }

    /// <summary>租约最晚失效时间，边缘离线时页面用它给出告警保留期。</summary>
    public DateTime? LeaseHardStopAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public long Version { get; set; }

    public void Accept(string assignee, ReportPriority priority, DateTime now)
    {
        if (State is ReportState.Closed)
        {
            throw ControlException.Conflict("report_closed", "案件已关闭，需先重新打开");
        }
        AssigneeAccountId = assignee;
        Priority = priority;
        State = ReportState.Investigating;
        UpdatedAt = now;
    }

    /// <summary>受理→处置：记录影响范围与理由，等待边缘回执。</summary>
    public void MarkDisposal(DisposalKind kind, string note, DateTime now, DateTime? leaseHardStopAt)
    {
        if (State is not (ReportState.New or ReportState.Investigating))
        {
            throw ControlException.Conflict("report_state_conflict", $"当前状态 {State} 不能提交处置");
        }
        Disposal = kind;
        ResolutionNote = note;
        State = ReportState.Disposing;
        LeaseHardStopAt = leaseHardStopAt;
        UpdatedAt = now;
    }

    /// <summary>边缘回执到达后才算执行完成。</summary>
    public void ConfirmEdgeOffline(DateTime now)
    {
        EdgeConfirmedAt = now;
        UpdatedAt = now;
    }

    public void Close(string note, DateTime now)
    {
        State = ReportState.Closed;
        ResolutionNote = note;
        UpdatedAt = now;
    }

    public void Reopen(string note, DateTime now)
    {
        State = ReportState.Investigating;
        ResolutionNote = note;
        UpdatedAt = now;
    }

    /// <summary>等待时长供队列排序，避免旧案件被新提交淹没。</summary>
    public TimeSpan WaitingFor(DateTime now) => now - CreatedAt;
}

public enum ReportState
{
    New = 0,
    Investigating = 1,
    Disposing = 2,
    Closed = 3,
}

public enum ReportReason
{
    Other = 0,
    Malware = 1,
    Phishing = 2,
    Copyright = 3,
    Fraud = 4,
    Abuse = 5,
}

public enum ReportPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3,
}

public enum DisposalKind
{
    None = 0,
    DisableEdge = 1,
    SuspendTenant = 2,
    DrainNode = 3,
}

/// <summary>
/// 平台运营成员。运营权限与租户角色完全隔离：这里的角色只影响 <c>/v1/ops</c> 接口，
/// 不会给任何租户资源赋权。会话要求多因素认证。
/// </summary>
public class PlatformMember
{
    public required string Id { get; set; }

    public required string AccountId { get; set; }

    public PlatformRole Role { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>运营动作的能力判定。低权限角色不能执行下线，这是验收脚本要覆盖的点。</summary>
    public bool Can(PlatformAction action) => action switch
    {
        PlatformAction.ViewTenant or PlatformAction.ViewReport or PlatformAction.SearchEdge => Role is PlatformRole.Support or PlatformRole.TrustSafety or PlatformRole.Ops or PlatformRole.PlatformAdmin,
        PlatformAction.AssignReport or PlatformAction.AddReportNote => Role is PlatformRole.Support or PlatformRole.TrustSafety or PlatformRole.PlatformAdmin,
        PlatformAction.DisableEdge or PlatformAction.SuspendTenant or PlatformAction.CloseReport => Role is PlatformRole.TrustSafety or PlatformRole.PlatformAdmin,
        PlatformAction.DrainNode or PlatformAction.RestoreNode => Role is PlatformRole.Ops or PlatformRole.PlatformAdmin,
        PlatformAction.EditPlatformConfig or PlatformAction.ManagePlatformMembers => Role == PlatformRole.PlatformAdmin,
        _ => false,
    };
}

public enum PlatformRole
{
    /// <summary>客服：按工单查询资源及状态。</summary>
    Support = 0,
    /// <summary>信任与安全：处置举报、下线入口、暂停租户。</summary>
    TrustSafety = 1,
    /// <summary>运维：管理节点与发布状态。</summary>
    Ops = 2,
    /// <summary>平台管理员：管理运营角色与平台级配置。</summary>
    PlatformAdmin = 3,
}

public enum PlatformAction
{
    ViewTenant = 0,
    ViewReport = 1,
    SearchEdge = 2,
    AssignReport = 3,
    AddReportNote = 4,
    DisableEdge = 5,
    SuspendTenant = 6,
    CloseReport = 7,
    DrainNode = 8,
    RestoreNode = 9,
    EditPlatformConfig = 10,
    ManagePlatformMembers = 11,
}

/// <summary>
/// 平台开关与默认配额。影响全平台的变更保留版本、操作理由与回滚入口，
/// 并且先按租户灰度，因此每条配置带生效范围而不是全局硬编码。
/// </summary>
public class PlatformSetting
{
    public required string Id { get; set; }

    /// <summary>registration_open / https_enabled / p2p_enabled / tcp_enabled / default_quota ...</summary>
    public required string Key { get; set; }

    public required string Value { get; set; }

    /// <summary>灰度范围：留空表示全平台，否则是逗号分隔的租户 ID。</summary>
    public string ScopeTenantIds { get; set; } = string.Empty;

    /// <summary>配置版本号，回滚即把当前值切回上一版本。</summary>
    public int Revision { get; set; } = 1;

    public string? ChangeReason { get; set; }

    public string? ChangedByAccountId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public bool AppliesTo(string? tenantId) =>
        string.IsNullOrEmpty(ScopeTenantIds)
        || (tenantId is not null && ScopeTenantIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(tenantId));

    public void Change(string value, int revision, string reason, string actor, DateTime now)
    {
        if (revision < Revision)
        {
            throw ControlException.Conflict("setting_version_conflict", $"配置版本过旧（当前 {Revision}）");
        }
        Value = value;
        Revision = revision;
        ChangeReason = reason;
        ChangedByAccountId = actor;
        UpdatedAt = now;
    }
}
