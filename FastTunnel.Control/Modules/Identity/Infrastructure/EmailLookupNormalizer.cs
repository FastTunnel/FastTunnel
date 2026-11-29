// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Control.Modules.Identity.Application;
using Microsoft.AspNetCore.Identity;

namespace FastTunnel.Control.Modules.Identity.Infrastructure;

/// <summary>
/// Identity 的规范化必须与 <see cref="Emails.Normalize"/> 同一口径。
///
/// 默认实现是 <c>UpperInvariant</c>，而库里 <c>normalized_email</c> 的唯一约束、注册查重和登录查号
/// 都走我们的规则（小写并去掉 +别名）。两套规则并存会出现「注册时判重通过、登录时查不到账号」，
/// 因此把 Identity 的 normalizer 换成同一个函数，而不是在查询处再各自补一次大小写转换。
/// </summary>
public sealed class EmailLookupNormalizer : ILookupNormalizer
{
    public string NormalizeName(string? name) => Emails.Normalize(name ?? string.Empty);

    public string NormalizeEmail(string? email) => Emails.Normalize(email ?? string.Empty);
}
