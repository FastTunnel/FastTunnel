// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;
using FastTunnel.Core.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastTunnel.Core.Tests.Configuration;

/// <summary>
/// 管理台接入闸门覆盖层：写盘格式、增量合并、归一化与校验，
/// 以及配置系统那边「运行中新增/删除覆盖层即热生效」这条链路（管理台不重启就靠它）。
/// </summary>
public class AccessGateStoreTests : IDisposable
{
    private readonly string dir;
    private readonly string configDir;

    public AccessGateStoreTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "ftgate-" + Guid.NewGuid().ToString("N"));
        configDir = Path.Combine(dir, "config");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "appsettings.json"), """
            { "FastTunnel": { "BinPort": 1270, "WebDomain": "base.cc" } }
            """);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { /* 临时目录留着也无害 */ }
    }

    private AccessGateStore Store() => new(
        new TestHostEnvironment(dir), NullLogger<AccessGateStore>.Instance);

    private string OverridePath => Path.Combine(configDir, "appsettings.override.json");

    private static AccessGatePatch Patch(string? webDomain = null) => new() { WebDomain = webDomain };

    [Fact]
    public void 未落盘时无覆盖层且读取为空()
    {
        var store = Store();
        Assert.False(store.HasOverride);
        Assert.Null(store.Read());
        Assert.Empty(store.OverriddenKeys);
        Assert.False(store.Clear());
    }

    [Fact]
    public void 写盘只落改动的键并保持配置段名()
    {
        Store().Apply(Patch("ft.sample.cc"), 1270, new AccessGateCheck());

        var text = File.ReadAllText(OverridePath);
        Assert.Contains("\"FastTunnel\"", text);
        Assert.Contains("\"WebDomain\": \"ft.sample.cc\"", text);
        // null 表示「不改」，写成文件里就会把没设过的项当成显式空值
        Assert.DoesNotContain("EnableForward", text);
        Assert.DoesNotContain("AllowPorts", text);
        Assert.Equal(new[] { "WebDomain" }, Store().OverriddenKeys);
    }

    [Fact]
    public void 增量合并保留此前写过的其他项()
    {
        var store = Store();
        store.Apply(new AccessGatePatch { EnableForward = false }, 1270, new AccessGateCheck());
        store.Apply(Patch("ft.sample.cc"), 1270, new AccessGateCheck());

        var merged = store.Read()!;
        Assert.Equal("ft.sample.cc", merged.WebDomain);
        Assert.False(merged.EnableForward);
        Assert.Equal(new[] { "EnableForward", "WebDomain" }, merged.PopulatedKeys().ToArray());
    }

    [Fact]
    public void 空数组是显式清空而非不改()
    {
        var store = Store();
        store.Apply(new AccessGatePatch { WebAllowAccessIps = new[] { "10.0.0.0/8" } }, 1270, new AccessGateCheck());
        store.Apply(new AccessGatePatch { WebAllowAccessIps = Array.Empty<string>() }, 1270, new AccessGateCheck());

        var text = File.ReadAllText(OverridePath);
        var reloaded = store.Read()!;
        Assert.NotNull(reloaded.WebAllowAccessIps);
        Assert.Empty(reloaded.WebAllowAccessIps!);
        Assert.Contains("\"WebAllowAccessIps\": []", text);
    }

    [Fact]
    public void 域名按登录校验口径归一化()
    {
        var check = new AccessGateCheck();
        var merged = Store().Apply(Patch("  FT.Sample.CC. "), 1270, check);

        Assert.Equal("ft.sample.cc", merged.WebDomain);
        Assert.True(check.Ok);
        Assert.Contains(check.Warnings, w => w.Contains("归一化"));
    }

    [Theory]
    [InlineData("localhost")]                 // 保留后缀，登录时一定被 HostNameValidator 拒
    [InlineData("singlelabel")]               // 没有点，配了也匹配不到任何 Host
    [InlineData("ft.local")]
    public void 非法域名拒绝写入且不改文件(string webDomain)
    {
        var store = Store();
        var ex = Assert.Throws<ArgumentException>(() => store.Apply(Patch(webDomain), 1270, new AccessGateCheck()));
        Assert.Contains("WebDomain", ex.Message);
        Assert.False(File.Exists(OverridePath));
    }

    [Fact]
    public void 端口规则校验覆盖单值范围与空条目()
    {
        var store = Store();

        Assert.Throws<ArgumentException>(() => store.Apply(new AccessGatePatch
        {
            AllowPorts = new List<AllowPortOptions> { new() },
        }, 1270, new AccessGateCheck()));

        Assert.Throws<ArgumentException>(() => store.Apply(new AccessGatePatch
        {
            AllowPorts = new List<AllowPortOptions> { new() { Single = 70000 } },
        }, 1270, new AccessGateCheck()));

        Assert.Throws<ArgumentException>(() => store.Apply(new AccessGatePatch
        {
            AllowPorts = new List<AllowPortOptions> { new() { Start = 9000, End = 8000 } },
        }, 1270, new AccessGateCheck()));

        var check = new AccessGateCheck();
        store.Apply(new AccessGatePatch
        {
            AllowPorts = new List<AllowPortOptions> { new() { Start = 1000, End = 2000 } },
        }, 1270, check);
        Assert.True(check.Ok);
    }

    [Fact]
    public void 放行段含控制端口只警告不阻断()
    {
        var check = new AccessGateCheck();
        Store().Apply(new AccessGatePatch
        {
            AllowPorts = new List<AllowPortOptions> { new() { Start = 1000, End = 2000 } },
        }, 1270, check);

        Assert.True(check.Ok);
        Assert.Contains(check.Warnings, w => w.Contains("控制端口"));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/")]
    [InlineData("10.0.0.0/8/x")]
    public void 非法IP或CIDR拒绝(string entry)
    {
        var store = Store();
        Assert.Throws<ArgumentException>(() => store.Apply(
            new AccessGatePatch { WebAllowAccessIps = new[] { entry } }, 1270, new AccessGateCheck()));
        Assert.False(File.Exists(OverridePath));
    }

    [Fact]
    public void 名单里的空白条目被丢弃()
    {
        // 从编辑器里粘贴常带空行，直接丢掉比整笔拒绝友好；显式给空数组仍是「清空」
        var store = Store();
        store.Apply(new AccessGatePatch { TrustedProxyIps = new[] { " 10.0.0.0/8 ", "" } }, 1270, new AccessGateCheck());

        Assert.Equal(new[] { "10.0.0.0/8" }, store.Read()!.TrustedProxyIps);
    }

    [Fact]
    public void 可信代理放全网段提示可伪造转发头()
    {
        var check = new AccessGateCheck();
        Store().Apply(new AccessGatePatch { TrustedProxyIps = new[] { "0.0.0.0/0" } }, 1270, check);

        Assert.True(check.Ok);
        Assert.Contains(check.Warnings, w => w.Contains("X-Forwarded-For"));
    }

    [Fact]
    public void 覆盖层损坏时报错而不是静默清空()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OverridePath)!);
        File.WriteAllText(OverridePath, "{ this is not json");

        var store = Store();
        Assert.Throws<InvalidDataException>(() => store.Read());
        var ex = Assert.Throws<InvalidDataException>(() =>
            store.Apply(Patch("ft.sample.cc"), 1270, new AccessGateCheck()));
        Assert.Contains("appsettings.override.json", ex.Message);
        Assert.Equal("{ this is not json", File.ReadAllText(OverridePath));
    }

    [Fact]
    public void 删除覆盖层后回到手写配置()
    {
        var store = Store();
        store.Apply(Patch("ft.sample.cc"), 1270, new AccessGateCheck());
        Assert.True(store.Clear());
        Assert.False(store.HasOverride);
        Assert.False(File.Exists(OverridePath));
    }

    [Fact]
    public void 覆盖层压过基础配置与环境变体()
    {
        File.WriteAllText(Path.Combine(configDir, "appsettings.Development.json"), """
            { "FastTunnel": { "WebDomain": "env.cc" } }
            """);
        Store().Apply(Patch("override.cc"), 1270, new AccessGateCheck());

        var config = BuildConfig();
        Assert.Equal("override.cc", config["FastTunnel:WebDomain"]);
    }

    /// <summary>
    /// 进程活着的时候才写出覆盖层：启动时文件不存在，provider 也必须已经挂上，
    /// 否则管理台第一次保存要重启才生效——这条是整套「免重启」设计的前提。
    /// </summary>
    [Fact]
    public void 运行中新增覆盖层热生效()
    {
        var root = BuildConfig();
        Assert.Equal("base.cc", root["FastTunnel:WebDomain"]);

        Store().Apply(Patch("late.cc"), 1270, new AccessGateCheck());

        Assert.True(WaitFor(() => root["FastTunnel:WebDomain"] == "late.cc"),
            "配置监听没有看到运行中新建的覆盖层");
    }

    [Fact]
    public void 运行中删除覆盖层回落且不报错()
    {
        Store().Apply(Patch("gone.cc"), 1270, new AccessGateCheck());
        var root = BuildConfig();
        Assert.Equal("gone.cc", root["FastTunnel:WebDomain"]);

        Store().Clear();

        Assert.True(WaitFor(() => root["FastTunnel:WebDomain"] == "base.cc"),
            "删除覆盖层后未回落到手写配置（Optional=false 会让 reload 抛异常）");
    }

    private IConfigurationRoot BuildConfig()
    {
        var builder = new ConfigurationBuilder();
        builder.SetBasePath(dir);
        builder.AddFastTunnelConfigFiles("config");
        return builder.Build();
    }

    private static bool WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }
}
