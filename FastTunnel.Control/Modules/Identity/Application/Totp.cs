// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Security.Cryptography;

namespace FastTunnel.Control.Modules.Identity.Application;

/// <summary>
/// RFC 6238 TOTP。密钥以 Base32 存 <c>account.authenticator_key</c>，与主流验证器 App 同口径（SHA1/30s/6 位）。
/// 这里自己实现而不是用 Identity 的 token provider：控制面只需要「校验一个 6 位码」，
/// 走 Identity 的内部 ProviderMap 反而要把整条 DataProtection 链路拖进领域流程。
/// </summary>
public static class Totp
{
    private const int StepSeconds = 30;
    private const int Digits = 6;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>允许的时钟漂移窗口：前后各一个步长，覆盖手机与服务器之间约 30 秒的偏差。</summary>
    private const int WindowSteps = 1;

    public static string NewSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

    public static string Base32Encode(ReadOnlySpan<byte> bytes)
    {
        Span<char> buffer = stackalloc char[(bytes.Length * 8 + 4) / 5];
        var written = 0;
        var accumulator = 0;
        var bits = 0;
        foreach (var b in bytes)
        {
            accumulator = (accumulator << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                buffer[written++] = Base32Alphabet[(accumulator >> bits) & 31];
            }
        }
        if (bits > 0)
        {
            buffer[written++] = Base32Alphabet[(accumulator << (5 - bits)) & 31];
        }
        return new string(buffer[..written]);
    }

    public static byte[] Base32Decode(string secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return [];
        }

        var span = secret.Trim('=', ' ').ToUpperInvariant().AsSpan();
        var result = new byte[span.Length * 5 / 8 + 1];
        var written = 0;
        var accumulator = 0;
        var bits = 0;
        foreach (var c in span)
        {
            var index = Base32Alphabet.IndexOf(c);
            if (index < 0)
            {
                // 空格与连字符是展示格式，其余字符说明密钥被截断或改写，直接判为无效而不是静默丢弃。
                if (c is ' ' or '-')
                {
                    continue;
                }
                throw new FormatException("TOTP 密钥不是合法的 Base32 字符串");
            }
            accumulator = (accumulator << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                result[written++] = (byte)((accumulator >> bits) & 0xFF);
            }
        }
        return result.AsSpan(0, written).ToArray();
    }

    public static string Compute(string secret, DateTimeOffset at)
    {
        var counter = at.ToUnixTimeSeconds() / StepSeconds;
        Span<byte> counterBytes = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }

        using var hmac = new HMACSHA1(Base32Decode(secret));
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);
        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>定长比较，逐个候选窗口都算完再判定，避免通过响应时间推断命中了第几个窗口。</summary>
    public static bool Verify(string secret, string? code, DateTimeOffset at)
    {
        if (code is null || code.Length != Digits || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        var matched = false;
        for (var step = -WindowSteps; step <= WindowSteps; step++)
        {
            var candidate = Compute(secret, at.AddSeconds(step * StepSeconds));
            if (CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(candidate),
                    System.Text.Encoding.ASCII.GetBytes(code)))
            {
                matched = true;
            }
        }
        return matched;
    }

    /// <summary>验证器 App 扫码用的 <c>otpauth://</c> 资源串。密钥只在启用流程里出现一次。</summary>
    public static string ProvisioningUri(string issuer, string accountEmail, string secret)
    {
        var label = Uri.EscapeDataString($"{issuer}:{accountEmail}");
        return $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }
}
