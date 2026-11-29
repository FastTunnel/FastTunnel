// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using FastTunnel.Contracts;
using FastTunnel.Control.Shared;

namespace FastTunnel.Control.Modules.Network.Domain;

/// <summary>
/// 私网访问规则。首版默认拒绝：没有显式允许即不可达，双向通信需要相应授权，
/// 已允许连接的返回流量由状态跟踪处理。
/// </summary>
public class AclRule
{
    public required string Id { get; set; }

    /// <summary>首版以工作空间作为网络作用域，一张网络一份规则集。</summary>
    public required string TenantId { get; set; }

    public AclAction Action { get; set; } = AclAction.Accept;

    /// <summary>数字越小越先判定；同层 Deny 胜出。</summary>
    public int Priority { get; set; } = 100;

    public bool Enabled { get; set; } = true;

    /// <summary>源选择器，见 <see cref="Selectors"/>。</summary>
    public List<string> Src { get; set; } = [];

    /// <summary>目标选择器。</summary>
    public List<string> Dst { get; set; } = [];

    /// <summary>形如 <c>22</c>、<c>8000-8100</c>、<c>tcp/443</c>。</summary>
    public List<string> Ports { get; set; } = [];

    public string Description { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>规则撤销后到客户端执行完成之间的进度，页面显示「提交 → 分发 → 生效」。</summary>
    public DateTime? RevokedAt { get; set; }

    public long Version { get; set; }

    public void Validate()
    {
        if (Src.Count == 0 || Dst.Count == 0 || Ports.Count == 0)
        {
            throw ControlException.Validation("规则必须同时指定来源、目标与端口");
        }
        foreach (var selector in Src)
        {
            Selectors.Validate(selector);
        }
        foreach (var selector in Dst)
        {
            Selectors.Validate(selector);
        }
        foreach (var port in Ports)
        {
            if (!Selectors.IsValidPortSpec(port))
            {
                throw ControlException.Validation($"端口写法无效：{port}");
            }
        }
        if (Priority is < 0 or > 10000)
        {
            throw ControlException.Validation("优先级需在 0-10000 之间");
        }
    }

    /// <summary>变更即递增修订，触发节点与客户端更新。</summary>
    public void Edit(int priority, string[] src, string[] dst, string[] ports, string description, DateTime now)
    {
        Priority = priority;
        Src = [.. src];
        Dst = [.. dst];
        Ports = [.. ports];
        Description = description;
        Validate();
        UpdatedAt = now;
    }
}

/// <summary>
/// 选择器语法。与节点侧 <c>AclMatcher</c> 保持同一口径，控制面在写入时就校验，
/// 避免错误规则下发到数据面后静默放行或静默拒绝。
/// </summary>
public static class Selectors
{
    private static readonly Regex DeviceName = new("^[a-z][a-z0-9-]{0,62}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TagName = new("^[a-z][a-z0-9_-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Email = new("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PortSpec = new(
        @"^(?:(?:tcp|udp|ip|icmp)/)?(?:\*|\d{1,5}(?:-\d{1,5})?(?:,\s*\d{1,5}(?:-\d{1,5})?)*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool IsValidDeviceName(string name) => name is not null && DeviceName.IsMatch(name);

    /// <summary>控制面写入前的选择器校验；节点侧解析器负责运行时匹配。</summary>
    public static void Validate(string selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
        {
            throw ControlException.Validation("选择器不能为空");
        }

        var value = selector.Trim();
        switch (value)
        {
            case "*":
                return;
            case var s when s.StartsWith("tag:", StringComparison.Ordinal):
                Require(TagName.IsMatch(s[4..]), $"标签写法无效：{s}");
                return;
            case var s when s.StartsWith("user:", StringComparison.Ordinal):
                Require(Email.IsMatch(s[5..]), $"邮箱写法无效：{s}");
                return;
            case var s when s.StartsWith("group:", StringComparison.Ordinal):
                Require(TagName.IsMatch(s[6..]), $"群组写法无效：{s}");
                return;
            case var s when s.StartsWith("autogroup:", StringComparison.Ordinal):
                return;
            default:
                // 设备名、设备名:端口、设备 ID、虚拟 IP 或 CIDR
                var head = value.Contains(':') ? value[..value.IndexOf(':')] : value;
                if (head.Contains('/') || System.Net.IPAddress.TryParse(head, out _))
                {
                    return;
                }
                Require(IsValidDeviceName(head) || head.StartsWith("dev_", StringComparison.Ordinal), $"设备选择器写法无效：{value}");
                return;
        }
    }

    public static bool IsValidPortSpec(string spec) => !string.IsNullOrWhiteSpace(spec) && PortSpec.IsMatch(spec.Trim());

    private static void Require(bool ok, string? message)
    {
        if (!ok && message is not null)
        {
            throw ControlException.Validation(message);
        }
    }
}

/// <summary>
/// 撤销留痕。节点与客户端拉快照时需要「哪些设备已被撤销」才能主动断开既有连接，
/// 仅靠设备表里的状态无法回答「自上次快照以来新撤销了谁」，因此单独记录等待窗口。
/// </summary>
public class Revocation
{
    public required string Id { get; set; }

    public required string TenantId { get; set; }

    public required string DeviceId { get; set; }

    /// <summary>被撤销设备的公钥，节点据此清理仍缓存的对等连接。</summary>
    public string? WireGuardPublicKey { get; set; }

    public required RevocationKind Kind { get; set; }

    public required DateTime RevokedAt { get; set; }

    /// <summary>策略到期后不再随快照下发，等待窗口结束后清理本条。</summary>
    public required DateTime PurgeAt { get; set; }

    public string? Reason { get; set; }

    public bool NeedsPurge(DateTime now) => PurgeAt <= now;
}

public enum RevocationKind
{
    Device = 0,
    AclRule = 1,
    AuthKey = 2,
    Tenant = 3,
}
