// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Modules.Identity.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Infrastructure;

/// <summary>
/// 让 ASP.NET Core Identity 直接跑在控制面自己的 <see cref="Account"/> 实体上。
///
/// 规范第 4 节要求「注册使用 ASP.NET Core Identity 的密码哈希及恢复流程」，但领域层不能依赖 Identity 的类型，
/// 所以这里实现 store 接口而不是继承 <c>IdentityUser</c>：表结构由控制面掌控（邮箱规范列、账号状态、
/// 删除流程），Identity 负责哈希、锁定计数、安全戳与令牌这几个它确实做得对的部分。
///
/// 用户名即邮箱：控制面不需要独立用户名字典，减少一个可被枚举的标识符。
/// </summary>
public sealed class AccountStore(ControlDbContext db) :
    IUserStore<Account>,
    IQueryableUserStore<Account>,
    IUserEmailStore<Account>,
    IUserPasswordStore<Account>,
    IUserSecurityStampStore<Account>,
    IUserTwoFactorStore<Account>,
    IUserAuthenticatorKeyStore<Account>,
    IUserLockoutStore<Account>
{
    private static readonly IdentityErrorDescriber Describer = new();

    // DbContext 由 DI 容器按请求释放，store 不持有自己的连接，因此这里是空实现。
    public void Dispose()
    {
    }

    public IQueryable<Account> Users => db.Accounts.AsQueryable();

    public Task<IdentityResult> CreateAsync(Account user, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(user.Id))
        {
            user.Id = Shared.Ids.New("acct");
        }
        user.CreatedAt = DateTime.UtcNow;
        user.SecurityStamp ??= Guid.NewGuid().ToString("N");
        user.NormalizedEmail = user.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        db.Accounts.Add(user);
        return Save(token);
    }

    public Task<IdentityResult> UpdateAsync(Account user, CancellationToken token = default) => Save(token);

    public async Task<IdentityResult> DeleteAsync(Account user, CancellationToken token = default)
    {
        db.Accounts.Remove(user);
        return await Save(token);
    }

    public Task<Account?> FindByIdAsync(string userId, CancellationToken token = default) =>
        db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == userId, token);

    public Task<Account?> FindByNameAsync(string normalizedUserName, CancellationToken token = default) =>
        db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.NormalizedEmail == normalizedUserName, token);

    public Task<string> GetUserIdAsync(Account user, CancellationToken token = default) => Task.FromResult(user.Id);

    public Task<string?> GetUserNameAsync(Account user, CancellationToken token = default) => Task.FromResult<string?>(user.Email);

    public Task SetUserNameAsync(Account user, string? userName, CancellationToken token = default)
    {
        user.Email = userName ?? string.Empty;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedUserNameAsync(Account user, CancellationToken token = default) => Task.FromResult<string?>(user.NormalizedEmail);

    public Task SetNormalizedUserNameAsync(Account user, string? normalizedName, CancellationToken token = default)
    {
        user.NormalizedEmail = normalizedName ?? user.Email.Trim().ToLowerInvariant();
        return Task.CompletedTask;
    }

    public Task SetEmailAsync(Account user, string? email, CancellationToken token = default)
    {
        user.Email = email ?? string.Empty;
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(Account user, CancellationToken token = default) => Task.FromResult<string?>(user.Email);

    public Task<bool> GetEmailConfirmedAsync(Account user, CancellationToken token = default) => Task.FromResult(user.EmailConfirmed);

    public Task SetEmailConfirmedAsync(Account user, bool confirmed, CancellationToken token = default)
    {
        user.EmailConfirmed = confirmed;
        if (confirmed)
        {
            user.EmailConfirmedAt = DateTime.UtcNow;
            if (user.Status == AccountStatus.PendingVerification)
            {
                user.Status = AccountStatus.Active;
            }
        }
        return Task.CompletedTask;
    }

    public Task<Account?> FindByEmailAsync(string normalizedEmail, CancellationToken token = default) =>
        db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.NormalizedEmail == normalizedEmail, token);

    public Task<string?> GetNormalizedEmailAsync(Account user, CancellationToken token = default) => Task.FromResult<string?>(user.NormalizedEmail);

    public Task SetNormalizedEmailAsync(Account user, string? normalizedEmail, CancellationToken token = default)
    {
        user.NormalizedEmail = normalizedEmail ?? user.Email.Trim().ToLowerInvariant();
        return Task.CompletedTask;
    }

    public Task SetPasswordHashAsync(Account user, string? passwordHash, CancellationToken token = default)
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(Account user, CancellationToken token = default) => Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(Account user, CancellationToken token = default) => Task.FromResult(user.PasswordHash is not null);

    public Task SetSecurityStampAsync(Account user, string stamp, CancellationToken token = default)
    {
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(Account user, CancellationToken token = default) => Task.FromResult(user.SecurityStamp);

    public Task SetTwoFactorEnabledAsync(Account user, bool enabled, CancellationToken token = default)
    {
        user.TwoFactorEnabled = enabled;
        return Task.CompletedTask;
    }

    public Task<bool> GetTwoFactorEnabledAsync(Account user, CancellationToken token = default) => Task.FromResult(user.TwoFactorEnabled);

    public Task SetAuthenticatorKeyAsync(Account user, string key, CancellationToken token = default)
    {
        user.AuthenticatorKey = key;
        return Task.CompletedTask;
    }

    public Task<string?> GetAuthenticatorKeyAsync(Account user, CancellationToken token = default) => Task.FromResult(user.AuthenticatorKey);

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(Account user, CancellationToken token = default) =>
        Task.FromResult<DateTimeOffset?>(user.LockoutEnd is null ? null : new DateTimeOffset(DateTime.SpecifyKind(user.LockoutEnd.Value, DateTimeKind.Utc)));

    public Task SetLockoutEndDateAsync(Account user, DateTimeOffset? lockoutEnd, CancellationToken token = default)
    {
        if (lockoutEnd is null || lockoutEnd <= DateTimeOffset.UnixEpoch)
        {
            user.LockoutEnd = null;
            if (user.Status == AccountStatus.Locked)
            {
                user.Status = AccountStatus.Active;
            }
        }
        else
        {
            user.LockoutEnd = lockoutEnd.Value.UtcDateTime;
            user.Status = AccountStatus.Locked;
        }
        return Task.CompletedTask;
    }

    public Task<int> IncrementAccessFailedCountAsync(Account user, CancellationToken token = default)
    {
        user.AccessFailedCount = checked(user.AccessFailedCount + 1);
        return Task.FromResult(user.AccessFailedCount);
    }

    public Task ResetAccessFailedCountAsync(Account user, CancellationToken token = default)
    {
        user.AccessFailedCount = 0;
        return Task.CompletedTask;
    }

    public Task<int> GetAccessFailedCountAsync(Account user, CancellationToken token = default) => Task.FromResult(user.AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(Account user, CancellationToken token = default) => Task.FromResult(user.LockoutEnabled);

    public Task SetLockoutEnabledAsync(Account user, bool enabled, CancellationToken token = default)
    {
        user.LockoutEnabled = enabled;
        return Task.CompletedTask;
    }

    private async Task<IdentityResult> Save(CancellationToken token)
    {
        try
        {
            await db.SaveChangesAsync(token);
            return IdentityResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            // 并发令牌由应用维护，这里统一映射成 Identity 的并发失败，而不是让控制器看到 EF 异常。
            return IdentityResult.Failed(Describer.ConcurrencyFailure());
        }
    }
}
