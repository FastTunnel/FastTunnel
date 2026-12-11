// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using FastTunnel.Contracts;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Network.Domain;

/// <summary>
/// 入网设备。ngrok 的 agent 与 tailscale 的 machine 在这张表里是同一个东西。
///
/// 控制面是公钥目录与策略签发方，<b>设备私钥永不上传</b>：这里只存 curve25519（WireGuard 数据面）
/// 与 Ed25519（会话签名）两把公钥。私网承诺的保密范围是客户端之间的数据传输，中继无法读取载荷，
/// 前提就是控制面与节点都拿不到私钥。
/// </summary>
public class Device
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    /// <summary>租户内唯一的设备名，同时是私网 DNS 的第一段。撤销后名称可回收。</summary>
    public required string Name { get; set; }

    public string? Hostname { get; set; }

    public string? Os { get; set; }

    public string? Arch { get; set; }

    public string? ClientVersion { get; set; }

    /// <summary>WireGuard 对端公钥（curve25519，32 字节 base64）。全局唯一，名册按它寻址。</summary>
    public required string WireGuardPublicKey { get; set; }

    /// <summary>会话签名公钥（Ed25519，32 字节 base64），用于证明持有同一认证私钥。</summary>
    public required string SessionPublicKey { get; set; }

    /// <summary>兑换该设备所用入网码，配合公钥构成入网幂等键：响应丢失后重试能恢复同一条记录。</summary>
    public string? EnrollKeyId { get; set; }

    /// <summary>租户网段内的稳定虚拟地址，回收前不复用。</summary>
    public string? VirtualIp { get; set; }

    /// <summary>当前挂接节点；为空表示由控制面按就近策略决定。</summary>
    public string? NodeId { get; set; }

    public DeviceState State { get; set; } = DeviceState.Active;

    /// <summary>临时设备随会话结束而下线，端点默认行为如此。</summary>
    public bool Ephemeral { get; set; }

    public DateTime? ExpiresAt { get; set; }

    /// <summary>ACL 里可引用的标签（<c>tag:*</c>）。设备从授权关系获取标签。</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>客户端回报的最近一次策略版本，用于展示「策略已应用」进度。</summary>
    public long AppliedPolicyVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastSeenAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>撤销原因，设备详情页展示受影响范围时使用。</summary>
    public string? RevokedReason { get; set; }

    public long Version { get; set; }

    public bool IsUsable(DateTime now) =>
        State == DeviceState.Active
        && RevokedAt is null
        && (ExpiresAt is null || ExpiresAt > now);

    /// <summary>
    /// 撤销：吊销凭据、移除公钥与 DNS 条目。虚拟地址由应用层安排等待窗口后才回收，
    /// 这里只标记归属结束。
    /// </summary>
    public void Revoke(string reason, DateTime now)
    {
        State = DeviceState.Revoked;
        RevokedAt = now;
        RevokedReason = reason;
        NodeId = null;
    }

    public void MarkSeen(string nodeId, long policyVersion, DateTime now)
    {
        NodeId = nodeId;
        LastSeenAt = now;
        if (policyVersion > AppliedPolicyVersion)
        {
            AppliedPolicyVersion = policyVersion;
        }
    }

    /// <summary>
    /// 客户端心跳：只推进最近在线时间，不改挂接节点（心跳通道拿不到节点归属，也不该臆造）。
    /// 撤销或过期的设备不再计时，在线判定统一交给 <see cref="IsOnline"/>。
    /// </summary>
    public void MarkHeartbeat(DateTime now)
    {
        if (State == DeviceState.Active)
        {
            LastSeenAt = now;
        }
    }

    /// <summary>
    /// 在线判定口径：<c>now - LastSeenAt &lt; onlineWindow</c>。窗口由控制面按「3 × 心跳周期」算好传入，
    /// 给一次丢包 + 一次重连的容错。已撤销/过期设备恒为离线。
    /// </summary>
    public bool IsOnline(DateTime now, TimeSpan onlineWindow) =>
        State == DeviceState.Active && LastSeenAt is { } seen && now - seen < onlineWindow;

    /// <summary>过期回收：临时设备或带有效期凭据到期后进入 Expired。</summary>
    public void Expire(DateTime now)
    {
        if (State == DeviceState.Active)
        {
            State = DeviceState.Expired;
        }
    }

    public void Rename(string name, DateTime now)
    {
        if (!Selectors.IsValidDeviceName(name))
        {
            throw ControlException.Validation("设备名只能使用小写字母、数字与连字符，且以字母开头");
        }
        Name = name;
    }
}

/// <summary>
/// 一次性入网码、长效 Agent Key、节点引导凭据、开放 API 令牌。
/// 这些都是共享密钥，因此库里只存完整摘要与辨认用的前缀片段，明文只在创建成功时出现一次。
/// </summary>
public class AuthKey
{
    public required string Id { get; set; }

    /// <summary>节点引导凭据不属于任何租户，可空。</summary>
    public string? TenantId { get; set; }

    public AuthKeyKind Kind { get; set; }

    public string Label { get; set; } = string.Empty;

    /// <summary>明文完整 SHA-256（hex）。鉴权按摘要比对，短指纹只用于审计关联。</summary>
    public required string SecretDigest { get; set; }

    /// <summary>含钥匙前缀的辨认片段（最多 16 字符），不含完整明文。</summary>
    public required string SecretHint { get; set; }

    public List<string> Scopes { get; set; } = [];

    /// <summary>限定作用范围：只允许该成员自己的设备，或只允许某个端点前缀。</summary>
    public string? OwnerAccountId { get; set; }

    /// <summary>签发人。入网码被滥用时要能追到具体成员，运营处置也需要这条链路。</summary>
    public string? CreatedByAccountId { get; set; }

    public bool SingleUse { get; set; } = true;

    public DateTime? UsedAt { get; set; }

    public string? UsedDeviceId { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public string? RevokedReason { get; set; }

    /// <summary>创建时告知撤销会影响哪些登录或会话，这里记录影响面摘要。</summary>
    public string? AffectedSummary { get; set; }

    public long Version { get; set; }

    public bool IsUsable(DateTime now) =>
        RevokedAt is null
        && (ExpiresAt is null || ExpiresAt > now)
        && (!SingleUse || UsedAt is null);

    /// <summary>兑换：同一事务内消费凭据并创建设备，二次兑换直接失败。</summary>
    public void Consume(string deviceId, DateTime now)
    {
        if (UsedAt is not null && SingleUse)
        {
            throw ControlException.Conflict("key_already_used", "该入网码已被使用");
        }
        if (RevokedAt is not null)
        {
            throw ControlException.Conflict("key_revoked", "该凭据已撤销");
        }
        if (ExpiresAt is not null && ExpiresAt <= now)
        {
            throw ControlException.Conflict("key_expired", "该凭据已过期");
        }

        UsedAt ??= now;
        UsedDeviceId = deviceId;
        LastUsedAt = now;
        if (SingleUse)
        {
            RevokedAt = now;
            RevokedReason = "已兑换";
        }
    }

    public void Revoke(string reason, DateTime now)
    {
        RevokedAt = now;
        RevokedReason = reason;
    }

    public bool HasScope(string scope) => Scopes.Contains(scope) || Scopes.Contains("*");
}

/// <summary>
/// 设备会话挑战。CLI 交互登录走浏览器批准，设备在本机生成认证密钥并绑定挑战：
/// 挑战一次性、短有效期、与设备和浏览器会话三方绑定，签名校验通过才发放会话凭据。
/// </summary>
public class DeviceChallenge
{
    public required string Id { get; set; }

    /// <summary>挑战令牌摘要，明文只出现在 CLI 或浏览器 URL 里。</summary>
    public required string TokenDigest { get; set; }

    public string? TenantId { get; set; }

    /// <summary>兑换后填充；未兑换时为空。</summary>
    public string? DeviceId { get; set; }

    /// <summary>绑定发起挑战的设备签名公钥，防止挑战被别的设备兑换。</summary>
    public string? SessionPublicKey { get; set; }

    /// <summary>浏览器批准流程的操作者会话，批准后填充。</summary>
    public string? ApprovedByAccountId { get; set; }

    public ChallengeState State { get; set; } = ChallengeState.Pending;

    /// <summary>一次性消费标记，与 State 分开记录便于审计重放尝试。</summary>
    public DateTime? ConsumedAt { get; set; }

    public required DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public string? ClientIp { get; set; }

    public bool IsPending(DateTime now) => State == ChallengeState.Pending && ConsumedAt is null && ExpiresAt > now;

    public void Approve(string accountId, DateTime now)
    {
        if (State != ChallengeState.Pending)
        {
            throw ControlException.Conflict("challenge_consumed", "该批准请求已处理");
        }
        if (ExpiresAt <= now)
        {
            throw ControlException.Conflict("challenge_expired", "批准超时，请在客户端重新发起登录");
        }
        ApprovedByAccountId = accountId;
        State = ChallengeState.Approved;
    }

    /// <summary>客户端凭签名换取会话，无论成败都消费掉挑战。</summary>
    public Device? Redeem(string deviceId, DateTime now)
    {
        if (State != ChallengeState.Approved)
        {
            throw ControlException.Conflict("challenge_not_approved", "等待浏览器批准，或该挑战已被使用");
        }
        State = ChallengeState.Consumed;
        ConsumedAt = now;
        DeviceId = deviceId;
        return null;
    }
}

public enum ChallengeState
{
    Pending = 0,
    Approved = 1,
    Consumed = 2,
    Cancelled = 3,
}
