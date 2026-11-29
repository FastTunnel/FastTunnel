// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Threading.Tasks;
using FastTunnel.Contracts;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Modules.Nodes.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Infrastructure;

/// <summary>
/// 共享密钥凭据的解析。三类长效凭据各有归属：
/// Agent Key 与 API Token 归属一个工作空间（并可选限定到某个成员的自有设备范围），
/// 节点运行密钥归属一个节点，公网注册用户拿不到它。
/// </summary>
public sealed class CredentialAuthenticator(
    ControlDbContext db,
    IClock clock,
    AuditWriter audit) : ICredentialAuthenticator
{
    public async Task<CredentialIdentity?> AuthenticateAsync(string secret, string? nodeIdHint, HttpContext context)
    {
        var kind = KeyFormats.KindOf(secret);
        switch (kind)
        {
            case AuthKeyKind.Node:
                return await AuthenticateNodeAsync(secret, nodeIdHint, context);
            case AuthKeyKind.Agent:
            case AuthKeyKind.Api:
                return await AuthenticateKeyAsync(secret, kind.Value, context);
            default:
                // 入网码与设备凭据不是运行凭据：入网码只能兑换一次设备，设备会话走签名挑战换 JWT。
                return null;
        }
    }

    private async Task<CredentialIdentity?> AuthenticateNodeAsync(string secret, string? nodeIdHint, HttpContext context)
    {
        var digest = CredentialDigests.Of(secret);
        // 轮换期间新旧密钥并存，任何一把能用都算通过；命中 pending 时顺手完成轮换。
        var node = await db.Nodes.FirstOrDefaultAsync(n =>
            (n.SecretDigest == digest || n.PendingSecretDigest == digest)
            && (nodeIdHint == null || n.Id == nodeIdHint)); // 表达式树里用 == null，翻译成 SQL 才是 IS NULL
        if (node is null)
        {
            return null;
        }
        if (node.Status == NodeLifecycle.Retired)
        {
            throw ControlException.Forbidden("节点已下线");
        }

        node.CompleteSecretRotation(digest, clock.UtcNow);
        node.LastHeartbeatAt ??= clock.UtcNow;

        // 节点侧只记录短指纹，绝不要把明文或完整摘要写进审计明细。
        audit.Record("node.authenticate", tenantId: null, "node", node.Id, new { fingerprint = node.SecretFingerprint });
        await db.SaveChangesAsync(context.RequestAborted);

        return new CredentialIdentity(node.Id, null, FtClaims.NodeActor, ["node"], null);
    }

    private async Task<CredentialIdentity?> AuthenticateKeyAsync(string secret, AuthKeyKind expectedKind, HttpContext context)
    {
        var digest = CredentialDigests.Of(secret);
        var key = await db.AuthKeys.FirstOrDefaultAsync(k => k.SecretDigest == digest);
        if (key is null || !key.IsUsable(clock.UtcNow) || key.Scopes.Contains(Api.TunnelAccessController.Scope))
        {
            return null;
        }
        if (key.TenantId is null)
        {
            return null;
        }
        // 前缀与登记用途必须一致，防止拿一把 Agent Key 冒充 API Token 绕过 scopes。
        if (key.Kind != expectedKind)
        {
            return null;
        }

        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == key.TenantId);
        if (tenant is null)
        {
            return null;
        }
        tenant.EnsureActive();

        key.LastUsedAt = clock.UtcNow;
        await db.SaveChangesAsync(context.RequestAborted);

        // Agent Key 与 API Token 的归属账号不同：前者代表无人值守的设备接入，后者代表脚本调用开放 API。
        var subject = key.OwnerAccountId ?? tenant.OwnerAccountId;
        var type = key.Kind == AuthKeyKind.Api ? FtClaims.ApiActor : FtClaims.AgentActor;
        return new CredentialIdentity(subject, key.TenantId, type, [.. key.Scopes], key.Id);
    }
}
