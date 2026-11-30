// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Modules.Telemetry.Domain;
using FastTunnel.Control.Shared;
using FastTunnel.Control.Shared.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// 账号生命周期用例：注册、邮箱验证、密码重置、改密、注销申请与确认。
///
/// 三条对外文案（注册、发信、重置）无论目标账号是否存在都返回同一形状，避免把「这个邮箱注册过」
/// 变成可枚举的信号；真正的分支只写进服务端审计。默认不要求邮箱验证：注册即激活并建工作空间；
/// 打开 Features:RequireEmailVerification 后恢复「验证后开通」流程，未验证账号不能申请入口。
/// </summary>
public sealed record RegisterResult(string Message, bool RequiresVerification);

public sealed class AccountService(
    ControlDbContext db,
    UserManager<Account> users,
    IPasswordValidator<Account> passwordValidator,
    OneTimeTokens tokens,
    IEmailSender mail,
    PlatformFlags flags,
    ControlOptions options,
    IClock clock,
    AuditWriter audit)
{
    private const int MaxSlugAttempts = 24;
    private const string SlugAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    public async Task<RegisterResult> RegisterAsync(string? email, string? password, string? displayName, string? ip, CancellationToken token = default)
    {
        var requireVerification = options.Features.RequireEmailVerification;
        if (!await flags.IsEnabledAsync("registration_open", options.Features.RegistrationOpen, token: token))
        {
            throw ControlException.Forbidden("注册当前已暂停，请稍后再试");
        }
        if (!Emails.IsValid(email ?? string.Empty))
        {
            throw ControlException.Validation("邮箱格式不正确");
        }

        var normalized = Emails.Normalize(email!);
        var account = new Account
        {
            Id = Ids.New("acct"),
            Email = email!.Trim(),
            NormalizedEmail = normalized,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            Status = AccountStatus.PendingVerification,
            CreatedAt = clock.UtcNow,
            ActivationExpiresAt = clock.UtcNow + TimeSpan.FromDays(7),
        };

        var created = await users.CreateAsync(account, password ?? string.Empty);
        if (!created.Succeeded)
        {
            // 邮箱重复按「已受理」返回：真实存在的账号不能因为注册而暴露，也不给攻击者重试信号。
            if (created.Errors.Any(e => e.Code is "DuplicateName" or "DuplicateUserName"))
            {
                // 免验证模式下，历史上卡在 PendingVerification 的账号不能永远用不了：
                // 这次重复注册顺手把它激活并补建工作空间，响应仍与正常成功一致，不泄露账号存在性。
                if (!requireVerification)
                {
                    var existing = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedEmail == normalized, token);
                    if (existing is { Status: AccountStatus.PendingVerification })
                    {
                        existing.EmailConfirmed = true;
                        existing.EmailConfirmedAt = clock.UtcNow;
                        existing.Status = AccountStatus.Active;
                        existing.ActivationExpiresAt = null;
                        var existedTenant = await db.Tenants.FirstOrDefaultAsync(t => t.OwnerAccountId == existing.Id, token);
                        if (existedTenant is null) await CreateWorkspaceAsync(existing, token);
                        audit.Record("account.register.reactivate", null, "account", existing.Id,
                            new { email = CredentialDigests.Fingerprint(normalized) });
                    }
                }

                audit.Record("account.register.duplicate", null, "account", null, new { email = normalized });
                await db.SaveChangesAsync(token);
                return new RegisterResult(
                    requireVerification ? AntiEnumeration.GenericVerifyResponse : AntiEnumeration.GenericRegisterResponse,
                    requireVerification);
            }
            throw ControlException.Validation(string.Join("；", created.Errors.Select(e => e.Description)));
        }

        // CreateAsync 之后才落这些字段：Identity 只管它擅长的哈希、戳与锁定计数。
        if (requireVerification)
        {
            account.Status = AccountStatus.PendingVerification;
            account.ActivationExpiresAt = clock.UtcNow + TimeSpan.FromDays(7);
            await users.UpdateAsync(account);

            await SendVerificationAsync(account, ip, token);
            audit.Record("account.register", null, "account", account.Id, new { email = CredentialDigests.Fingerprint(normalized) });
        }
        else
        {
            // 没有邮箱服务时直接激活：工作空间与 Owner 成员在这里一次建好，
            // 用户注册完就能登录门户并签发 CLI 凭据，不再卡在验证邮件。
            account.EmailConfirmed = true;
            account.EmailConfirmedAt = clock.UtcNow;
            account.Status = AccountStatus.Active;
            account.ActivationExpiresAt = null;
            await users.UpdateAsync(account);

            var tenant = await CreateWorkspaceAsync(account, token);
            audit.Record("account.register", tenant.Id, "account", account.Id,
                new { email = CredentialDigests.Fingerprint(normalized), emailVerification = "skipped" });
        }

        await db.SaveChangesAsync(token);
        return new RegisterResult(
            requireVerification ? AntiEnumeration.GenericVerifyResponse : AntiEnumeration.GenericRegisterResponse,
            requireVerification);
    }

    public async Task<string> ResendVerificationAsync(string? email, string? ip, CancellationToken token = default)
    {
        if (!Emails.IsValid(email ?? string.Empty))
        {
            throw ControlException.Validation("邮箱格式不正确");
        }
        if (!options.Features.RequireEmailVerification)
        {
            // 当前部署没有发信通道；免验证模式下重发入口也保持防枚举文案，不再尝试发信。
            return AntiEnumeration.GenericRegisterResponse;
        }
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedEmail == Emails.Normalize(email!), token);
        if (account is not null && !account.EmailConfirmed)
        {
            account.EnsureUsable(clock.UtcNow);
            await SendVerificationAsync(account, ip, token);
            audit.Record("account.verify.send", null, "account", account.Id);
            await db.SaveChangesAsync(token);
        }
        return AntiEnumeration.GenericVerifyResponse;
    }

    /// <summary>验证邮箱并创建工作空间。链接被重复点击时回放已有结果，不报第二次成功。</summary>
    public async Task<(Account Account, Tenant Tenant, bool FirstTime)> VerifyAsync(string plaintext, CancellationToken token = default)
    {
        var account = await tokens.ConsumeAsync(plaintext, LoginTokenPurpose.VerifyEmail, token);
        var existed = await db.Tenants.FirstOrDefaultAsync(t => t.OwnerAccountId == account.Id, token);

        if (!account.EmailConfirmed)
        {
            account.EmailConfirmed = true;
            account.EmailConfirmedAt = clock.UtcNow;
            account.Status = AccountStatus.Active;
            account.ActivationExpiresAt = null;
        }
        var tenant = existed ?? await CreateWorkspaceAsync(account, token);

        audit.Record("account.verify", tenant.Id, "account", account.Id);
        await db.SaveChangesAsync(token);
        return (account, tenant, existed is null);
    }

    public async Task<string> RequestPasswordResetAsync(string? email, string? ip, CancellationToken token = default)
    {
        if (!Emails.IsValid(email ?? string.Empty))
        {
            throw ControlException.Validation("邮箱格式不正确");
        }
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedEmail == Emails.Normalize(email!), token);
        if (account is not null && account.Status != AccountStatus.Deleted)
        {
            var plaintext = await tokens.IssueAsync(account.Id, LoginTokenPurpose.ResetPassword, ip, token);
            await mail.SendAsync(account.Email, "重置你的 FastTunnel 密码",
                $"我们收到了重置密码的请求。请在 {options.Mail.TokenLifetimeHours} 小时内打开下面的链接完成重置；"
                + "如果这不是你本人的操作，可以忽略这封邮件，你的密码不会变化。\n\n"
                + ConsoleLink("reset-password", plaintext), null, token);
            audit.Record("account.reset.request", null, "account", account.Id);
            await db.SaveChangesAsync(token);
        }
        return AntiEnumeration.GenericResetResponse;
    }

    public async Task<string> ResetPasswordAsync(string plaintext, string? newPassword, CancellationToken token = default)
    {
        var account = await tokens.ConsumeAsync(plaintext, LoginTokenPurpose.ResetPassword, token);
        await ApplyNewPasswordAsync(account, newPassword, token);

        // 重置密码意味着「怀疑凭据已泄露」，因此整族会话一起撤销，只保留这次操作本身的审计痕迹。
        await RevokeSessionsAsync(account.Id, "password_reset", token);
        audit.Record("account.reset.complete", null, "account", account.Id);
        await db.SaveChangesAsync(token);
        return "密码已更新，请使用新密码登录";
    }

    public async Task ChangePasswordAsync(string accountId, string? currentPassword, string? newPassword, string? keepSessionId, CancellationToken token = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        account.EnsureUsable(clock.UtcNow);
        if (!await users.CheckPasswordAsync(account, currentPassword ?? string.Empty))
        {
            await users.AccessFailedAsync(account);
            throw ControlException.Forbidden(AntiEnumeration.GenericLoginFailure);
        }

        await ApplyNewPasswordAsync(account, newPassword, token);
        foreach (var session in await db.Sessions.Where(s => s.AccountId == accountId && s.RevokedAt == null).ToListAsync(token))
        {
            if (session.Id == keepSessionId)
            {
                continue;
            }
            session.Revoke("password_change", clock.UtcNow);
        }
        audit.Record("account.password.change", null, "account", accountId);
        await db.SaveChangesAsync(token);
    }

    /// <summary>当前账号的只读画像，供门户「账号与安全」页显示状态；不含任何凭据。</summary>
    public async Task<object> ProfileAsync(string accountId, CancellationToken token = default)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        return new
        {
            Email = account.Email,
            DisplayName = account.DisplayName,
            Status = account.Status.ToString(),
            EmailConfirmed = account.EmailConfirmed,
            ActivationExpiresAt = account.ActivationExpiresAt,
            DeletionRequestedAt = account.DeletionRequestedAt,
        };
    }

    /// <summary>注销申请：先落受理时间，再由邮件链接确认。资源处置由 <c>account.purge</c> 作业完成。</summary>
    public async Task<string> RequestDeletionAsync(string accountId, CancellationToken token = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
            ?? throw ControlException.NotFound("账号");
        var plaintext = await tokens.IssueAsync(account.Id, LoginTokenPurpose.ConfirmDeletion, null, token);
        account.DeletionRequestedAt = clock.UtcNow;
        await mail.SendAsync(account.Email, "确认删除 FastTunnel 账号",
                $"点击下方链接将永久删除该账号及其工作空间、设备与入口，且不可撤销。\n\n"
                + ConsoleLink("delete-account", plaintext), null, token);
        audit.Record("account.delete.request", null, "account", accountId);
        await db.SaveChangesAsync(token);
        return "删除确认邮件已发送";
    }

    public async Task<string> ConfirmDeletionAsync(string plaintext, CancellationToken token = default)
    {
        var account = await tokens.ConsumeAsync(plaintext, LoginTokenPurpose.ConfirmDeletion, token);
        account.Status = AccountStatus.Deleted;
        account.DeletionRequestedAt ??= clock.UtcNow;

        foreach (var tenant in await db.Tenants.Where(t => t.OwnerAccountId == account.Id).ToListAsync(token))
        {
            tenant.Status = TenantStatus.Deleted;
            tenant.SuspensionReason = "账号注销";
            // 删除账号是一次全租户级的策略变更，节点必须靠这个修订号收敛路由。
            tenant.BumpPolicy();
        }
        await RevokeSessionsAsync(account.Id, "account_deleted", token);

        // 处置动作交给作业队列：入口下线、租约释放、密钥撤销都要留痕并可重试。
        await OperationQueue.EnqueueAsync(db, clock, "account.purge", null, "account", account.Id, $"account.purge:{account.Id}",
            new { account.Id }, token);
        audit.Record("account.delete.confirm", null, "account", account.Id);
        await db.SaveChangesAsync(token);
        return "账号已删除";
    }

    /// <summary>验证通过后确保工作空间存在。重复调用返回同一租户，满足「重复提交返回已有结果」。</summary>
    public async Task<Tenant> EnsureWorkspaceAsync(Account account, CancellationToken token = default)
    {
        var existing = await db.Tenants.FirstOrDefaultAsync(t => t.OwnerAccountId == account.Id, token);
        return existing ?? await CreateWorkspaceAsync(account, token);
    }

    private async Task<Tenant> CreateWorkspaceAsync(Account account, CancellationToken token)
    {
        var tenant = new Tenant
        {
            Id = Ids.New("ten"),
            Name = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Email : account.DisplayName!,
            OwnerAccountId = account.Id,
            Slug = await AllocateSlugAsync(account.NormalizedEmail, token),
            CreatedAt = clock.UtcNow,
        };
        await TenantDefaults.ApplyAsync(tenant, flags, options, token);

        db.Tenants.Add(tenant);
        db.TenantMembers.Add(new TenantMember
        {
            Id = Ids.New("mbr"),
            TenantId = tenant.Id,
            AccountId = account.Id,
            Role = MemberRole.Owner,
            CreatedAt = clock.UtcNow,
        });
        return tenant;
    }

    /// <summary>
    /// slug 进入公网域名，因此冲突时必须换名而不是加后缀数字（<c>acme1</c> 会被当成可猜的命名空间）。
    /// 这里用随机短后缀，找不到空位即报错，让运营介入而不是无限重试。
    /// </summary>
    private async Task<string> AllocateSlugAsync(string normalizedEmail, CancellationToken token)
    {
        var baseSlug = Emails.SlugFromEmail(normalizedEmail);
        var candidates = new List<string>();
        if (baseSlug.Length >= 3)
        {
            candidates.Add(baseSlug);
        }
        for (var i = 0; i < MaxSlugAttempts; i++)
        {
            candidates.Add($"{(baseSlug.Length >= 3 ? baseSlug : "ws")}-{RandomSuffix(4)}");
        }

        foreach (var candidate in candidates)
        {
            var taken = await db.Tenants.AnyAsync(t => t.Slug == candidate, token);
            if (!taken)
            {
                return candidate;
            }
        }
        throw ControlException.Conflict("slug_exhausted", "无法为该邮箱分配可用的工作空间短名，请联系运营", baseSlug);
    }

    private async Task SendVerificationAsync(Account account, string? ip, CancellationToken token)
    {
        var plaintext = await tokens.IssueAsync(account.Id, LoginTokenPurpose.VerifyEmail, ip, token);
        await mail.SendAsync(account.Email, "验证你的 FastTunnel 邮箱",
            $"感谢注册 FastTunnel。点击下方链接完成邮箱验证后，才能创建公网入口与接入设备。\n\n"
            + ConsoleLink("verify-email", plaintext)
            + $"\n\n该链接 {options.Mail.TokenLifetimeHours} 小时内有效，且只能使用一次。", null, token);
    }

    private async Task ApplyNewPasswordAsync(Account account, string? newPassword, CancellationToken token)
    {
        if (string.IsNullOrEmpty(newPassword))
        {
            throw ControlException.Validation("新密码不能为空");
        }
        var validation = await passwordValidator.ValidateAsync(users, account, newPassword);
        if (!validation.Succeeded)
        {
            throw ControlException.Validation(string.Join("；", validation.Errors.Select(e => e.Description)));
        }

        account.PasswordHash = users.PasswordHasher.HashPassword(account, newPassword);
        // 安全戳轮换会让所有已签发的访问令牌在下次校验时失效，这是「改密码即登出」的实现点。
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        account.AccessFailedCount = 0;
        account.LockoutEnd = null;
        if (account.Status == AccountStatus.Locked)
        {
            account.Status = AccountStatus.Active;
        }
    }

    private async Task RevokeSessionsAsync(string accountId, string reason, CancellationToken token)
    {
        var now = clock.UtcNow;
        foreach (var session in await db.Sessions.Where(s => s.AccountId == accountId && s.RevokedAt == null).ToListAsync(token))
        {
            session.Revoke(reason, now);
        }
    }

    /// <summary>slug 后缀只用小写字母与数字：连字符和下划线会让域名标签的校验规则分叉。</summary>
    private static string RandomSuffix(int length)
    {
        var buffer = new char[length];
        for (var i = 0; i < length; i++)
        {
            buffer[i] = SlugAlphabet[RandomNumberGenerator.GetInt32(SlugAlphabet.Length)];
        }
        return new string(buffer);
    }

    /// <summary>
    /// 邮件链接落点是门户 SPA 的根路径深链（<c>/verify-email</c> 等），与节点管理台的 <c>/admin</c>
    /// 前缀分属两套入口：浏览器只访问 ConsoleDomain，由入口把 /v1 转给本服务、其余转给数据面。
    /// 路径名要和 dashboard/src/App.tsx 的门户路由保持一致，改一边必须同步另一边。
    /// </summary>
    private string ConsoleLink(string path, string plaintext) =>
        AntiEnumeration.Link($"https://{options.Gateway.ConsoleDomain}", path, plaintext);
}
