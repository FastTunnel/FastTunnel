// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Identity.Domain;

/// <summary>
/// 注册账号。规范第 4 节要求密码哈希与恢复流程走 ASP.NET Core Identity，
/// 因此这里的列名和语义与 Identity 的默认 store 对齐（安全戳、锁定计数、认证器密钥）。
/// 领域层保持纯 POCO：store 实现在基础设施层，<see cref="Account"/> 不引用任何 EF 或 Identity 类型。
/// </summary>
public class Account
{
    public required string Id { get; set; }

    /// <summary>用户填写的原始邮箱，仅用于展示与发信。唯一性判定看 <see cref="NormalizedEmail"/>。</summary>
    public required string Email { get; set; }

    /// <summary>规范化（小写、去别名）后的邮箱，数据库唯一约束建在这一列。</summary>
    public required string NormalizedEmail { get; set; }

    public string? DisplayName { get; set; }

    /// <summary>Identity 的 <c>IPasswordHasher</c> 输出，含格式版本与参数，可直接升级。</summary>
    public string? PasswordHash { get; set; }

    /// <summary>改动凭据或 2FA 后轮换，使既有登录会话与令牌失效。</summary>
    public string? SecurityStamp { get; set; }

    public bool EmailConfirmed { get; set; }

    public DateTime? EmailConfirmedAt { get; set; }

    public bool TwoFactorEnabled { get; set; }

    /// <summary>TOTP 密钥，由 Identity 的 authenticator-key store 读写。</summary>
    public string? AuthenticatorKey { get; set; }

    public AccountStatus Status { get; set; } = AccountStatus.PendingVerification;

    /// <summary>未验证账号的激活期限，过期需要重新申请验证。</summary>
    public DateTime? ActivationExpiresAt { get; set; }

    public bool LockoutEnabled { get; set; } = true;

    public int AccessFailedCount { get; set; }

    public DateTime? LockoutEnd { get; set; }

    /// <summary>注销流程的受理时间；资源处置完成才转 Deleted。</summary>
    public DateTime? DeletionRequestedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastLoginAt { get; set; }

    /// <summary>应用层维护的并发令牌，两个提供方共用（SQLite 没有行版本列）。</summary>
    public long Version { get; set; }

    /// <summary>未验证、锁定、停用或已删除的账号都不能进入任何写路径。</summary>
    public bool CanSignIn(DateTime now) =>
        Status is AccountStatus.Active or AccountStatus.PendingVerification
        && (LockoutEnd is null || LockoutEnd <= now);

    /// <summary>
    /// 入口发布与入网凭据签发的共同前置。未验证、锁定、停用、已删除分别给出可执行的下一步文案。
    /// </summary>
    public void EnsureUsable(DateTime now)
    {
        switch (Status)
        {
            case AccountStatus.PendingVerification:
                throw ControlException.Forbidden("邮箱尚未验证，无法申请入口与入网凭据。请查收验证邮件");
            case AccountStatus.Suspended:
                throw ControlException.Forbidden("账号已停用，请通过帮助渠道申诉");
            case AccountStatus.Deleted:
                throw ControlException.Forbidden("账号已删除");
            case AccountStatus.Locked:
                throw ControlException.Forbidden("账号已锁定，请稍后重试");
            default:
                if (LockoutEnd is not null && LockoutEnd > now)
                {
                    throw ControlException.RateLimited($"尝试过于频繁，{LockoutEnd.Value:HH:mm} UTC 后可重试");
                }
                break;
        }
    }
}

public enum AccountStatus
{
    Active = 0,
    PendingVerification = 1,
    Locked = 2,
    Suspended = 3,
    Deleted = 4,
}

/// <summary>
/// 工作空间。云内的租户即 tailscale 语境下的 tailnet：一个私网、一组设备、一份配额。
/// 鉴权一律使用不可变 <see cref="Id"/>；<see cref="Slug"/> 与 <see cref="Name"/> 只用于展示
/// 与域名可读性，不参与权限判定，改名不会让已有资源失效。
/// </summary>
public class Tenant
{
    public required string Id { get; set; }

    /// <summary>域名命名空间用的短名（<c>api--acme.ft.example.net</c> 里的 acme）；唯一且不可变。</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    public required string OwnerAccountId { get; set; }

    public string Plan { get; set; } = "free";

    /// <summary>分配给该工作空间的虚拟网段，尚未开启私网时为空。</summary>
    public string? Cidr { get; set; }

    public TenantStatus Status { get; set; } = TenantStatus.Active;

    /// <summary>私网能力开关，公测期按邀请租户逐个开启。</summary>
    public bool P2pEnabled { get; set; }

    /// <summary>固定 TCP 地址资格开关，与 HTTPS 分别配置。</summary>
    public bool TcpEnabled { get; set; }

    /// <summary>运营侧下线原因，租户可见，用于「管理员停用」与「平台下架」的区分。</summary>
    public string? SuspensionReason { get; set; }

    public int MaxDevices { get; set; } = 5;

    public int MaxEdges { get; set; } = 2;

    /// <summary>默认档不给固定 TCP 地址，只有运营显式提高配额后才可用。</summary>
    public int MaxTcpUdpPorts { get; set; }

    public int MaxDomains { get; set; } = 1;

    public int MaxBandwidthMbps { get; set; }

    /// <summary>
    /// 桌面客户端启动时自动转发的本机端口。空表示还没在门户里配置过，客户端此时只能手工填端口。
    /// 配置放在服务端，是为了让「打开客户端」这一步不需要用户在电脑上判断该转发哪个端口。
    /// </summary>
    public int? ClientLocalPort { get; set; }

    public long MaxMonthlyBytes { get; set; } = 100L * 1024 * 1024 * 1024;

    public int MaxConcurrentSessions { get; set; } = 512;

    /// <summary>私网中继的独立预算，避免大流量用户把中继打满。</summary>
    public long MaxRelayMonthlyBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    /// <summary>
    /// 策略修订号。ACL、设备、密钥、入口任一变化都递增，节点与客户端按单调版本应用，
    /// 旧版本快照不能覆盖新策略。
    /// </summary>
    public long PolicyVersion { get; set; } = 1;

    public DateTime CreatedAt { get; set; }

    public long Version { get; set; }

    public Account? Owner { get; set; }

    public void EnsureActive()
    {
        if (Status != TenantStatus.Active)
        {
            throw ControlException.Forbidden("工作空间已暂停" + (SuspensionReason is null ? "" : $"：{SuspensionReason}"));
        }
    }

    /// <summary>任何写路径都要递增修订，让数据面能判定快照新旧。</summary>
    public void BumpPolicy() => PolicyVersion = checked(PolicyVersion + 1);
}

public enum TenantStatus
{
    Active = 0,
    Suspended = 1,
    Deleted = 2,
}

/// <summary>
/// 成员关系。首版最小三角色，权限判定见规范第 3 节的权限表。
/// 判定在服务端按 (操作者, 租户, 资源归属, 动作) 完成，前端只据此隐藏入口。
/// </summary>
public class TenantMember
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    public required string AccountId { get; set; }

    public MemberRole Role { get; set; } = MemberRole.Member;

    /// <summary>自助接入开关：成员能否添加并管理自己的设备，以及能否签发 Agent Key。</summary>
    public bool AllowSelfEnroll { get; set; } = true;

    /// <summary>成员能否创建公网端点（默认允许，运营可按租户收紧）。</summary>
    public bool AllowEndpointPublish { get; set; } = true;

    public DateTime CreatedAt { get; set; }

    public DateTime? InvitedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public bool IsActive => RevokedAt is null;

    /// <summary>
    /// 是否可执行治理动作（签发入网码、改 ACL、邀请成员）。所有者与管理员等价，成员按细分开关。
    /// </summary>
    public bool CanManagePolicy(MemberAction action) => action switch
    {
        MemberAction.TransferOwnership or MemberAction.DeleteWorkspace => Role == MemberRole.Owner,
        MemberAction.AppointAdmin or MemberAction.UpdateSettings => Role is MemberRole.Owner or MemberRole.Admin,
        MemberAction.IssueEnrollCode or MemberAction.EditAcl or MemberAction.InviteMember => Role is MemberRole.Owner or MemberRole.Admin,
        MemberAction.PublishEndpoint => Role is MemberRole.Owner or MemberRole.Admin || AllowEndpointPublish,
        MemberAction.EnrollDevice => Role is MemberRole.Owner or MemberRole.Admin || AllowSelfEnroll,
        MemberAction.CreateAgentKey => Role is MemberRole.Owner or MemberRole.Admin || AllowSelfEnroll,
        MemberAction.ViewUsage => Role is MemberRole.Owner or MemberRole.Admin || AllowEndpointPublish,
        _ => false,
    };
}

/// <summary>工作空间内的角色。所有者唯一且不可降级（只能转让），管理员承担日常治理。</summary>
public enum MemberRole
{
    Owner = 0,
    Admin = 1,
    Member = 2,
}

/// <summary>与权限表一一对应的动作枚举，避免在控制器里散落字符串比较。</summary>
public enum MemberAction
{
    ViewResources = 0,
    PublishEndpoint = 1,
    EnrollDevice = 2,
    IssueEnrollCode = 3,
    EditAcl = 4,
    CreateAgentKey = 5,
    ViewUsage = 6,
    InviteMember = 7,
    AppointAdmin = 8,
    TransferOwnership = 9,
    DeleteWorkspace = 10,

    /// <summary>改工作空间名称等元信息：管理员可做，普通成员不行。</summary>
    UpdateSettings = 11,
}

/// <summary>
/// 一次性登录令牌：邮箱验证、密码重置、账号删除确认。
/// 明文只出现在邮件或 CLI 里，库里只有摘要与有效期；兑换即置 <see cref="ConsumedAt"/>，
/// 因此重复提交（含邮件转发后二次点击）必然失败，这是规范第 4 节「令牌一次性使用」的落点。
/// </summary>
public class LoginToken
{
    public required string Id { get; set; }

    public required string AccountId { get; set; }

    public required LoginTokenPurpose Purpose { get; set; }

    /// <summary>令牌完整 SHA-256 摘要（hex），唯一。</summary>
    public required string TokenDigest { get; set; }

    public required DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ConsumedAt { get; set; }

    public string? Ip { get; set; }
}

public enum LoginTokenPurpose
{
    VerifyEmail = 0,
    ResetPassword = 1,
    ConfirmDeletion = 2,
}
