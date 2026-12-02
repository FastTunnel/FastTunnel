// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using FastTunnel.Core.Config;
using FastTunnel.Core.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 发行包默认值（占位密钥、演示账号）原样上线必须拒绝启动，正常配置必须放行。
/// </summary>
public class ApiDefaultsGuardTests
{
    private static DefaultServerConfig Bind(string key, (string Name, string Password)[] accounts = null)
    {
        var pairs = new System.Collections.Generic.Dictionary<string, string>
        {
            ["FastTunnel:Api:JWT:IssuerSigningKey"] = key,
        };
        for (var i = 0; i < (accounts?.Length ?? 0); i++)
        {
            pairs[$"FastTunnel:Api:Accounts:{i}:Name"] = accounts[i].Name;
            pairs[$"FastTunnel:Api:Accounts:{i}:Password"] = accounts[i].Password;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(pairs).Build()
            .GetSection("FastTunnel").Get<DefaultServerConfig>();
    }

    [Fact]
    public void PlaceholderKey_FailsFast()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ApiDefaultsGuard.Validate(Bind("CHANGE_ME_to_a_random_secret_at_least_32_bytes")));
        Assert.Contains("占位值", ex.Message);
    }

    [Fact]
    public void PlaceholderKey_DoesNotBlockDevelopment()
    {
        // 仓库自带的 config/appsettings.json 就是占位值，开发环境必须还能 dotnet run
        ApiDefaultsGuard.Validate(Bind("CHANGE_ME_to_a_random_secret_at_least_32_bytes"), isDevelopment: true);
    }

    [Fact]
    public void LegacyHardcodedKey_FailsFast()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ApiDefaultsGuard.Validate(Bind(ApiDefaultsGuard.LegacyHardcodedKey)));
        Assert.Contains("伪造令牌", ex.Message);
    }

    [Fact]
    public void ShortKey_FailsFast()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ApiDefaultsGuard.Validate(Bind("too_short_key")));
        Assert.Contains("不足 32 字节", ex.Message);
    }

    [Fact]
    public void DemoAdminAccount_FailsFast()
    {
        var config = Bind(new string('k', 32), new[] { ("ops", "s3cret-pass-w0rd"), ("Admin", "admin123") });
        var ex = Assert.Throws<InvalidOperationException>(() => ApiDefaultsGuard.Validate(config));
        Assert.Contains("admin123", ex.Message);
    }

    [Fact]
    public void ProperKeyAndChangedAccounts_Starts()
    {
        var config = Bind(new string('k', 32), new[] { ("ops", "s3cret-pass-w0rd") });
        ApiDefaultsGuard.Validate(config);
    }

    [Fact]
    public void NoApiSection_Starts()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
            {
                ["FastTunnel:Port"] = "29734",
            }).Build().GetSection("FastTunnel").Get<DefaultServerConfig>();
        Assert.Null(config.Api);
        ApiDefaultsGuard.Validate(config);
    }

    [Fact]
    public void ShippedAppsettings_UsesPlaceholderNotLegacyKey()
    {
        // 模板本身允许占位（就是要让没改配置的部署启动失败），但绝不能回退到公开过的旧真实密钥
        var json = System.IO.File.ReadAllText(FindRepoFile("FastTunnel.Server/config/appsettings.json"));
        Assert.DoesNotContain(ApiDefaultsGuard.LegacyHardcodedKey, json);
        Assert.Contains(ApiDefaultsGuard.PlaceholderKeyPrefix, json);
    }

    private static string FindRepoFile(string relative)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "FastTunnel.sln")))
        {
            dir = dir.Parent;
        }
        return System.IO.Path.Combine(dir.FullName, relative);
    }
}
