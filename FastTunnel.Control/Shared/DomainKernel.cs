// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Security.Cryptography;

namespace FastTunnel.Control.Shared;

/// <summary>
/// 领域层的时间源。抽成接口是为了让隔离测试能把时钟拨到租约过期之后，
/// 而不是让测试睡满 120 秒。所有实现必须返回 UTC。
/// </summary>
public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    public DateTime UtcNow => DateTime.UtcNow;
}

/// <summary>
/// 资源标识。前缀可读（<c>dev_</c>、<c>edge_</c>），后 26 位按创建时间单调递增，
/// 因此可以直接当作分页游标，不需要额外的 created_at 排序键。
/// </summary>
public static class Ids
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford base32，去掉易混的 I L O U

    public static string New(string prefix)
    {
        Span<byte> raw = stackalloc byte[16];
        RandomNumberGenerator.Fill(raw);

        // 前 6 字节放毫秒时间戳（大端），其余保持随机，同一毫秒内的碰撞概率可忽略。
        var millis = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        raw[0] = (byte)(millis >> 40);
        raw[1] = (byte)(millis >> 32);
        raw[2] = (byte)(millis >> 24);
        raw[3] = (byte)(millis >> 16);
        raw[4] = (byte)(millis >> 8);
        raw[5] = (byte)millis;

        Span<char> text = stackalloc char[26];
        var bitBuffer = 0;
        var bitCount = 0;
        var index = 0;
        foreach (var b in raw)
        {
            bitBuffer = (bitBuffer << 8) | b;
            bitCount += 8;
            while (bitCount >= 5)
            {
                bitCount -= 5;
                text[index++] = Alphabet[(bitBuffer >> bitCount) & 0x1F];
                bitBuffer &= (1 << bitCount) - 1;
            }
        }
        if (index < 26)
        {
            text[index++] = Alphabet[bitBuffer << (5 - bitCount)];
        }

        return prefix + "_" + new string(text);
    }

    /// <summary>凭据明文：只出现在一次性响应里，控制面仅存摘要。</summary>
    public static string Secret(int bytes = 32)
    {
        var buffer = new byte[bytes];
        RandomNumberGenerator.Fill(buffer);
        return Convert.ToBase64String(buffer).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

/// <summary>
/// 控制面对外统一的业务错误。<see cref="Code"/> 是机器可读的稳定字符串，
/// 前端和节点都按它分支，文案改动不影响判定。
/// </summary>
public sealed class ControlException(string code, string message, int status, string? target = null) : Exception(message)
{
    public string Code { get; } = code;

    public int Status { get; } = status;

    /// <summary>触发冲突的资源标识，便于用户定位。</summary>
    public string? Target { get; } = target;

    /// <summary>越权读取他租户资源一律按不存在处理，不给「存在但不可读」的信号。</summary>
    public static ControlException NotFound(string what) => new("not_found", $"{what}不存在", 404);

    public static ControlException Conflict(string code, string message, string? target = null) => new(code, message, 409, target);

    public static ControlException Quota(string message, string? target = null) => new("quota_exceeded", message, 429, target);

    public static ControlException RateLimited(string message) => new("rate_limited", message, 429);

    /// <summary>业务层的拒绝（角色不足、流程前置未满足）走 403；口令错误等凭据问题走 401。</summary>
    public static ControlException Forbidden(string message, string code = "forbidden") => new(code, message, 403);

    public static ControlException Unauthorized(string message, string code = "unauthenticated") => new(code, message, 401);

    public static ControlException Validation(string message, string? target = null) => new("invalid_request", message, 400, target);
}
