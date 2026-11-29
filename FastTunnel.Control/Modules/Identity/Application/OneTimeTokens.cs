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
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Shared;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// 一次性令牌：邮箱验证、密码重置、账号删除确认共用一套签发与消费逻辑。
///
/// 库里只存完整摘要，明文只出现在邮件链接里；消费即写 <see cref="LoginToken.ConsumedAt"/>，
/// 因此同一条链接二次点击必然失败——这是规范第 4 节「令牌一次性使用」的落点。
/// 未消费的旧令牌在重新签发时作废，保证邮件里永远只有最后一封有效。
/// </summary>
public sealed class OneTimeTokens(ControlDbContext db, IClock clock, ControlOptions options)
{
    public async Task<string> IssueAsync(string accountId, LoginTokenPurpose purpose, string? ip, CancellationToken token = default)
    {
        var now = clock.UtcNow;
        var stale = await db.LoginTokens
            .Where(t => t.AccountId == accountId && t.Purpose == purpose && t.ConsumedAt == null)
            .ToListAsync(token);
        foreach (var old in stale)
        {
            // 直接删除而不是标记：摘要列上有唯一索引，保留旧行没有审计价值，审计走 audit_entry。
            db.LoginTokens.Remove(old);
        }

        var plaintext = Ids.Secret(32);
        db.LoginTokens.Add(new LoginToken
        {
            Id = Ids.New("ltk"),
            AccountId = accountId,
            Purpose = purpose,
            TokenDigest = CredentialDigests.Of(plaintext),
            ExpiresAt = now + TimeSpan.FromHours(options.Mail.TokenLifetimeHours),
            CreatedAt = now,
            Ip = ip,
        });
        await db.SaveChangesAsync(token);
        return plaintext;
    }

    /// <summary>
    /// 消费令牌并返回对应账号。无效、过期、已用统一给同一条文案与状态，
    /// 不让调用方通过错误码区分「链接不存在」和「链接已用过」。
    /// </summary>
    public async Task<Account> ConsumeAsync(string plaintext, LoginTokenPurpose purpose, CancellationToken token = default)
    {
        var digest = CredentialDigests.Of(plaintext ?? string.Empty);
        var entry = await db.LoginTokens.FirstOrDefaultAsync(t => t.TokenDigest == digest && t.Purpose == purpose, token);
        var now = clock.UtcNow;
        if (entry is null || entry.ConsumedAt is not null || entry.ExpiresAt <= now)
        {
            throw ControlException.Validation("链接无效或已过期，请重新申请");
        }

        entry.ConsumedAt = now;
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == entry.AccountId, token)
            ?? throw ControlException.Validation("链接无效或已过期，请重新申请");
        return account;
    }
}

/// <summary>邮箱规范化与 slug 生成。放在这里是为了让「同一个邮箱只有一个账号」这条约束只有一个实现。</summary>
public static class Emails
{
    /// <summary>小写、去首尾空白、去掉本地部分的 <c>+别名</c>。域名部分保留原样，投递仍按原邮箱进行。</summary>
    public static string Normalize(string email)
    {
        var trimmed = (email ?? string.Empty).Trim();
        var at = trimmed.IndexOf('@');
        if (at <= 0)
        {
            return trimmed.ToLowerInvariant();
        }
        var local = trimmed[..at].Split('+')[0];
        return $"{local}@{trimmed[(at + 1)..]}".ToLowerInvariant();
    }

    public static bool IsValid(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320)
        {
            return false;
        }
        var at = email.IndexOf('@');
        if (at is <= 0 or > 64 || at != email.LastIndexOf('@'))
        {
            return false;
        }
        var domain = email[(at + 1)..];
        return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains(' ');
    }

    /// <summary>工作空间短名：只允许小写字母数字与连字符，参与域名拼接，因此必须严格限制字符集。</summary>
    public static string SlugFromEmail(string email)
    {
        var at = email.IndexOf('@');
        var raw = (at > 0 ? email[..at] : email);
        var buffer = new char[Math.Min(raw.Length, 24)];
        var written = 0;
        foreach (var c in raw)
        {
            var mapped = char.IsLetterOrDigit(c) && c < 128 ? char.ToLowerInvariant(c) : '-';
            if (written > 0 && buffer[written - 1] == '-' && mapped == '-')
            {
                continue;
            }
            if (written == buffer.Length)
            {
                break;
            }
            buffer[written++] = mapped;
        }
        var slug = new string(buffer, 0, written).Trim('-');
        return slug.Length >= 3 ? slug : string.Empty;
    }
}
