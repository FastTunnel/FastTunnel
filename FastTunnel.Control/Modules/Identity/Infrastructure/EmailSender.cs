// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Shared;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace FastTunnel.Control.Modules.Identity.Infrastructure;

/// <summary>
/// 验证与恢复邮件。规范第 8 节要求上线前交付验证邮件，但开发机没有 SMTP 也要能跑完整流程，
/// 所以提供两种发信器：配置了 SMTP 走真实投递，否则落盘成 .eml 文件供本地取链接。
/// </summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken token = default);
}

public sealed class EmailSenderFactory(ControlOptions options, ILogger<SmtpEmailSender> smtpLogger, ILogger<FileEmailSender> fileLogger) : IEmailSender
{
    private readonly IEmailSender _inner = options.Mail.Smtp is { Host.Length: > 0 }
        ? new SmtpEmailSender(options, smtpLogger)
        : new FileEmailSender(options, fileLogger);

    public Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken token = default) =>
        _inner.SendAsync(to, subject, textBody, htmlBody, token);
}

public sealed class SmtpEmailSender(ControlOptions options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken token = default)
    {
        var smtp = options.Mail.Smtp!;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(options.Mail.DisplayName ?? "FastTunnel", options.Mail.From));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;

        var builder = new BodyBuilder();
        if (htmlBody is not null)
        {
            builder.HtmlBody = htmlBody;
        }
        builder.TextBody = textBody;
        message.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        var socketOptions = smtp.UseSsl ? SecureSocketOptions.SslOnConnect
            : smtp.UseStartTls ? SecureSocketOptions.StartTls
            : SecureSocketOptions.None;
        await client.ConnectAsync(smtp.Host, smtp.Port, socketOptions, token);
        if (!string.IsNullOrEmpty(smtp.User))
        {
            await client.AuthenticateAsync(smtp.User, smtp.Password ?? string.Empty, token);
        }
        await client.SendAsync(message, token);
        await client.DisconnectAsync(true, token);

        // 只记录收件人摘要与主题，绝不把验证链接写进日志。
        logger.LogInformation("已发送验证邮件 to={Fingerprint} subject={Subject}", CredentialDigests.Fingerprint(to), subject);
    }
}

public sealed class FileEmailSender(ControlOptions options, ILogger<FileEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken token = default)
    {
        var directory = options.Mail.Directory ?? Path.Combine(StartupGuards.StorageDirectory(options), "mail");
        Directory.CreateDirectory(directory);
        var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{to.Replace('@', '_').Replace('.', '-')}.eml";
        var builder = new StringBuilder();
        builder.AppendLine($"To: {to}");
        builder.AppendLine($"From: {options.Mail.From ?? "no-reply@localhost"}");
        builder.AppendLine($"Subject: {subject}");
        builder.AppendLine($"Date: {DateTime.UtcNow:R}");
        builder.AppendLine();
        builder.AppendLine(textBody);
        if (htmlBody is not null)
        {
            builder.AppendLine();
            builder.AppendLine(htmlBody);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, name), builder.ToString(), Encoding.UTF8, token);
        logger.LogInformation("邮件已落盘 {File}（未配置 SMTP，开发环境用文件读取验证链接）", name);
    }
}

/// <summary>
/// 统一防账号枚举：注册、发信、验证、重置无论目标账号是否存在都返回同一形状的结果，
/// 只在服务端日志里区分。这里提供共用的文案常量，避免各处措辞不一致反而泄露存在性。
/// </summary>
public static class AntiEnumeration
{
    public const string GenericVerifyResponse = "如果该邮箱可用，我们已发送验证邮件";
    /// <summary>免验证注册：对重复邮箱也用同一句，不泄露账号是否存在。</summary>
    public const string GenericRegisterResponse = "注册已受理，请尝试登录";
    public const string GenericResetResponse = "如果该邮箱对应一个账号，重置链接已发送";
    public const string GenericLoginFailure = "邮箱或密码不正确";

    public static string Link(string host, string path, string token, CultureInfo? culture = null)
    {
        _ = culture;
        return $"{host.TrimEnd('/')}/{path}?token={Uri.EscapeDataString(token)}";
    }
}
