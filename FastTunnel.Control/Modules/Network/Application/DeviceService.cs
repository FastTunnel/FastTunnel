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
using FastTunnel.Contracts;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Network.Application;

/// <summary>
/// 入网客户端台账（C 端「客户端管理」用例）。
///
/// 数据来源是设备指纹：桌面与 CLI 的账号登录都会走 <c>/v1/pairing</c>，浏览器批准时把这台机器的
/// 设备证书指纹（SHA-256）记进挑战的 <see cref="DeviceChallenge.SessionPublicKey"/>，兑换成功即落一行
/// <see cref="Device"/>。设备号按「租户 + 指纹」确定性派生，因此同一台机器重复登录是更新同一行
/// （<see cref="Device.LastSeenAt"/> 前移），换机器才新增——这正是「历史登录过的都记录」的落点。
///
/// 在线判定走心跳：客户端运行期定期打 <c>/v1/devices/heartbeat</c> 刷新 <see cref="Device.LastSeenAt"/>，
/// 门户按「最近心跳距今 &lt; 3 × 心跳周期」算在线。未升级、不发心跳的旧客户端会显示离线，升级后自动恢复，
/// 不阻塞上线。
/// </summary>
public sealed class DeviceService(
    ControlDbContext db,
    TenantAccess access,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    /// <summary>一次配对登录可携带的客户端自报信息，全部可空：旧版本客户端不发送时台账仍能列出该设备。</summary>
    public sealed record DeviceMetadata(string? Hostname, string? Os, string? Arch, string? ClientVersion);

    private TimeSpan OnlineWindow => TimeSpan.FromSeconds(Math.Max(options.Devices.HeartbeatSeconds, 1) * 3L);

    /// <summary>
    /// 配对兑换成功后登记/刷新设备。与兑换同事务由调用方保证，这里只做本行的读取与写入，不自己 SaveChanges——
    /// 非 mesh 兑换走控制器既有事务，这里 Add/Update 进同一个变更跟踪器即可一起提交。
    /// </summary>
    public async Task<Device> RecordLoginAsync(string tenantId, string fingerprint, string? enrollKeyId,
        DeviceMetadata? metadata, DateTime now, CancellationToken token = default)
    {
        var id = DeviceId(tenantId, fingerprint);
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, token);
        if (device is null)
        {
            device = new Device
            {
                Id = id,
                TenantId = tenantId,
                // Name 是私网 DNS 的第一段与租户内唯一键，按指纹派生保证同机器稳定、跨机器不撞。
                Name = "dev-" + fingerprint[..Math.Min(fingerprint.Length, 12)].ToLowerInvariant(),
                WireGuardPublicKey = WireGuardAlias(tenantId, fingerprint),
                SessionPublicKey = fingerprint,
                EnrollKeyId = enrollKeyId,
                State = DeviceState.Active,
                CreatedAt = now,
                LastSeenAt = now,
            };
            ApplyMetadata(device, metadata);
            db.Devices.Add(device);
            audit.Record("device.enroll", tenantId, "device", device.Id, new { name = device.Name, hostname = device.Hostname });
            return device;
        }

        // 同一台机器重新登录（含此前被撤销后再次配对批准）：重新激活并刷新自报信息，最近在线归到当下。
        if (device.State != DeviceState.Active)
        {
            device.State = DeviceState.Active;
            device.RevokedAt = null;
            device.RevokedReason = null;
        }
        if (!string.IsNullOrEmpty(enrollKeyId))
        {
            device.EnrollKeyId = enrollKeyId;
        }
        ApplyMetadata(device, metadata);
        device.LastSeenAt = now;
        audit.Record("device.relogin", tenantId, "device", device.Id, new { name = device.Name, hostname = device.Hostname });
        return device;
    }

    /// <summary>
    /// 台账列表。撤销与过期行作为历史一并返回（页面要能解释为什么这台在列却离线），按最近活动倒序。
    /// </summary>
    public async Task<List<object>> ListAsync(Caller caller, string? tenantId, CancellationToken token = default)
    {
        var (tenant, _) = await access.ViewAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token));
        var now = clock.UtcNow;
        var rows = await db.Devices.AsNoTracking()
            .Where(d => d.TenantId == tenant.Id)
            .OrderByDescending(d => d.LastSeenAt ?? DateTime.MinValue)
            .Take(200)
            .ToListAsync(token);
        return rows.Select(d => View(d, now)).ToList();
    }

    /// <summary>撤销一台客户端：标记设备撤销，并吊销它专属的入网凭据（配对登录是设备级 mesh key，1:1 绑定），
    /// 让节点在下次复检时拒收该令牌，从而真正断开这台设备。返回撤销后的行。</summary>
    public async Task<object> RevokeAsync(Caller caller, string? tenantId, string id, string? reason, CancellationToken token = default)
    {
        var (tenant, _) = await access.RequireAsync(caller, await RequestScope.ResolveTenantAsync(access, caller, tenantId, token), MemberAction.EnrollDevice);
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id.Trim() && d.TenantId == tenant.Id, token)
            ?? throw ControlException.NotFound("设备");
        if (device.State != DeviceState.Revoked)
        {
            var now = clock.UtcNow;
            device.Revoke(string.IsNullOrWhiteSpace(reason) ? "用户在门户撤销该客户端" : reason!.Trim(), now);
            // 设备与它的 mesh 入网凭据是同一台机器；撤销设备要连带吊销凭据，否则令牌仍能在节点侧建立连接。
            if (device.EnrollKeyId is { Length: > 0 } keyId)
            {
                var key = await db.AuthKeys.FirstOrDefaultAsync(k => k.Id == keyId && k.RevokedAt == null, token);
                if (key is not null)
                {
                    key.Revoke("关联设备已撤销", now);
                }
            }
            tenant.BumpPolicy();
            audit.Record("device.revoke", tenant.Id, "device", device.Id, new { name = device.Name, reason = device.RevokedReason });
            await DbConflicts.SaveAsync(db, token, () => ControlException.Conflict("device_changed", "该设备记录已被其它操作修改，请刷新后重试", device.Name));
        }
        return View(device, clock.UtcNow);
    }

    /// <summary>
    /// 客户端心跳。用接入令牌摘要定位租户与设备（顺带挡掉已撤销的凭据），刷新最近在线。
    /// 配对登录的 mesh 凭据与设备是 1:1（<see cref="Device.EnrollKeyId"/> 记着这把 key），因此只带令牌也能定位设备；
    /// <paramref name="deviceId"/> 供已知设备号的客户端显式指定。令牌无效、设备不属于该租户或已撤销都回 false，
    /// 客户端据此重新登录，门户据此显示离线。
    /// </summary>
    public async Task<bool> HeartbeatAsync(string? secret, string? deviceId, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }
        var key = await db.AuthKeys.AsNoTracking().FirstOrDefaultAsync(
            k => k.SecretDigest == CredentialDigests.Of(secret) && k.Kind == AuthKeyKind.Agent, token);
        if (key?.TenantId is not { Length: > 0 } tenantId || !key.IsUsable(clock.UtcNow))
        {
            return false;
        }
        var want = deviceId?.Trim();
        var device = string.IsNullOrEmpty(want)
            ? await db.Devices.FirstOrDefaultAsync(d => d.EnrollKeyId == key.Id && d.TenantId == tenantId, token)
            : await db.Devices.FirstOrDefaultAsync(d => d.Id == want && d.TenantId == tenantId, token);
        if (device is null || device.State == DeviceState.Revoked)
        {
            return false;
        }
        device.MarkHeartbeat(clock.UtcNow);
        await db.SaveChangesAsync(token);
        return true;
    }

    /// <summary>把客户端自报信息写入设备行，只在给出非空值时覆盖，避免旧客户端每次登录抹掉已有信息。</summary>
    private static void ApplyMetadata(Device device, DeviceMetadata? metadata)
    {
        if (metadata is null)
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(metadata.Hostname))
        {
            device.Hostname = Truncate(metadata.Hostname.Trim(), 253);
        }
        if (!string.IsNullOrWhiteSpace(metadata.Os))
        {
            device.Os = Truncate(metadata.Os.Trim(), 64);
        }
        if (!string.IsNullOrWhiteSpace(metadata.Arch))
        {
            device.Arch = Truncate(metadata.Arch.Trim(), 32);
        }
        if (!string.IsNullOrWhiteSpace(metadata.ClientVersion))
        {
            device.ClientVersion = Truncate(metadata.ClientVersion.Trim(), 64);
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static string DeviceId(string tenantId, string fingerprint) =>
        "dev_" + CredentialDigests.Of($"device:{tenantId}:{fingerprint}")[..32];

    /// <summary>
    /// WireGuard 公钥列是全局唯一约束，但配对登录阶段控制面只拿到设备证书指纹，尚未交换真正的曲线公钥。
    /// 这里存按「租户 + 指纹」派生的定长别名：既能满足唯一约束（含租户段，跨租户同机器不撞），
    /// 又不谎称是真实 curve25519 公钥。C 端台账只做展示与在线，名册寻址另有其路。
    /// </summary>
    private static string WireGuardAlias(string tenantId, string fingerprint) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"wg:{tenantId}:{fingerprint}")));

    private object View(Device device, DateTime now) => new
    {
        Id = device.Id,
        Name = device.Name,
        Hostname = device.Hostname,
        Os = device.Os,
        Arch = device.Arch,
        ClientVersion = device.ClientVersion,
        VirtualIp = device.VirtualIp,
        State = device.State,
        Online = device.IsOnline(now, OnlineWindow),
        Ephemeral = device.Ephemeral,
        CreatedAt = device.CreatedAt,
        LastSeenAt = device.LastSeenAt,
        RevokedAt = device.RevokedAt,
        RevokedReason = device.RevokedReason,
        ExpiresAt = device.ExpiresAt,
        Version = device.Version,
    };
}
