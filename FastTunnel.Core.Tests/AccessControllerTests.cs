// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FastTunnel.Api.Controllers;
using FastTunnel.Api.Models;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;
using FastTunnel.Core.Security;
using FastTunnel.Core.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 接入闸门接口：回显有效值、增量写入、校验失败不落盘、回退删除。
/// 这里刻意用真实的配置根 + 容器里的 OptionsMonitor，为的是把「保存后免重启即生效」这条链路
/// 一起测掉——覆盖层文件本身的行为在 AccessGateStoreTests 里已单独覆盖。
/// </summary>
public class AccessControllerTests : IDisposable
{
    private readonly string dir;
    private readonly string overridePath;
    private readonly IConfigurationRoot root;
    private readonly AuditLog audit;

    public AccessControllerTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "ftaccess-" + Guid.NewGuid().ToString("N"));
        var configDir = Path.Combine(dir, "config");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "appsettings.json"), """
            { "FastTunnel": { "BinPort": 1270, "WebDomain": "base.cc", "EnableForward": true } }
            """);
        overridePath = Path.Combine(configDir, "appsettings.override.json");

        var builder = new ConfigurationBuilder();
        builder.SetBasePath(dir);
        builder.AddFastTunnelConfigFiles("config");
        root = builder.Build();
        audit = new AuditLog(NullLogger<AuditLog>.Instance, new DefaultServerConfig.AuditOptions { FilePath = "" });
    }

    public void Dispose()
    {
        ServiceProvider?.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { /* 临时目录留着也无害 */ }
    }

    private ServiceProvider? ServiceProvider { get; set; }

    /// <summary>容器里取真的 OptionsMonitor，配置监听跟着 reloadOnChange 走。</summary>
    private AccessController Controller(IOptionsMonitor<DefaultServerConfig>? monitor = null)
    {
        if (monitor == null)
        {
            var services = new ServiceCollection();
            services.AddOptions();
            services.Configure<DefaultServerConfig>(root.GetSection("FastTunnel"));
            ServiceProvider = services.BuildServiceProvider();
            monitor = ServiceProvider.GetRequiredService<IOptionsMonitor<DefaultServerConfig>>();
        }

        var httpContext = new DefaultHttpContext();
        return new AccessController(
            new AccessGateStore(new TestHostEnvironment(dir), NullLogger<AccessGateStore>.Instance),
            audit,
            monitor,
            new FakeHttpContextAccessor(httpContext))
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
    }

    private static AccessStateResponse Data(ApiResponse response)
        => Assert.IsType<AccessStateResponse>(response.data);

    [Fact]
    public void State回显有效值与风险项()
    {
        var response = Controller().State();

        Assert.Equal(ErrorCodeEnum.NONE, response.errorCode);
        var state = Data(response);
        Assert.Equal(1270, state.BinPort);
        Assert.False(state.HasOverride);
        Assert.Equal("base.cc", state.Effective.WebDomain);
        Assert.True(state.Effective.EnableForward);
        // 端口不限制且没关转发，属于应当提醒的敞开状态
        Assert.Contains(state.Warnings, w => w.Contains("AllowPorts"));
    }

    [Fact]
    public async Task Update写盘后热加载生效并标记来源()
    {
        var state = Data(await Controller().Update(new AccessGatePatch
        {
            WebDomain = "FT.Sample.CC",
            EnableForward = false,
            AllowPorts = new List<AllowPortOptions> { new() { Start = 8000, End = 8100 } },
        }));

        Assert.True(state.Reloaded, "配置监听没能在时限内回读覆盖层");
        Assert.True(state.HasOverride);
        Assert.Equal(new[] { "AllowPorts", "EnableForward", "WebDomain" }, state.Overridden.OrderBy(x => x).ToArray());
        Assert.Equal("ft.sample.cc", state.Effective.WebDomain);
        Assert.False(state.Effective.EnableForward);
        // 转发已关闭，端口敞开的提醒不该再出现
        Assert.DoesNotContain(state.Warnings, w => w.Contains("AllowPorts"));
        Assert.Contains(audit.Query(action: "access.update"), x => x.Detail.Contains("ft.sample.cc"));
    }

    [Fact]
    public async Task Update只改一项时其他项保持手写配置()
    {
        var state = Data(await Controller().Update(new AccessGatePatch { MaxPortsPerClient = 4 }));

        Assert.Equal(4, state.Effective.MaxPortsPerClient);
        Assert.Equal("base.cc", state.Effective.WebDomain);
        Assert.True(state.Effective.EnableForward);
        Assert.Equal(new[] { "MaxPortsPerClient" }, state.Overridden);
    }

    [Fact]
    public async Task Update不带任何字段时拒绝()
    {
        var response = await Controller().Update(new AccessGatePatch());

        Assert.Equal(ErrorCodeEnum.Exception, response.errorCode);
        Assert.Contains("没有要修改", response.errorMessage);
        Assert.False(File.Exists(overridePath));
    }

    [Fact]
    public async Task Update非法值一次退回全部问题且不写文件()
    {
        var response = await Controller().Update(new AccessGatePatch
        {
            WebDomain = "app.test",
            WebAllowAccessIps = new[] { "10.0.0.0/99" },
        });

        Assert.Equal(ErrorCodeEnum.Exception, response.errorCode);
        Assert.Contains("WebDomain", response.errorMessage);
        Assert.Contains("WebAllowAccessIps", response.errorMessage);
        Assert.False(File.Exists(overridePath));
    }

    [Fact]
    public async Task 等不到热加载时如实回报而不是假装成功()
    {
        var state = Data(await Controller(new NeverReloads()).Update(new AccessGatePatch { WebDomain = "slow.cc" }));

        Assert.True(state.HasOverride);
        Assert.False(state.Reloaded);
        Assert.Contains(state.Warnings, w => w.Contains("配置监听"));
    }

    [Fact]
    public async Task Clear删掉覆盖层回到手写配置()
    {
        var controller = Controller();
        await controller.Update(new AccessGatePatch { WebDomain = "temp.cc" });
        Assert.True(Data(controller.State()).HasOverride);

        var state = Data(await controller.Clear());
        Assert.False(state.HasOverride);
        Assert.Empty(state.Overridden);
        Assert.Equal("base.cc", state.Effective.WebDomain);
        Assert.Contains(audit.Query(action: "access.clear"), x => x.Detail.Contains("回退"));
    }

    [Fact]
    public async Task Clear在没有覆盖层时给出提示而非报文件错误()
    {
        var response = await Controller().Clear();

        Assert.Equal(ErrorCodeEnum.Exception, response.errorCode);
        Assert.Contains("没有覆盖层", response.errorMessage);
    }

    /// <summary>不订阅任何变更的监视器，用来验证「落盘成功但监听没跟上」这条分支。</summary>
    private sealed class NeverReloads : IOptionsMonitor<DefaultServerConfig>
    {
        public DefaultServerConfig CurrentValue { get; } = new() { BinPort = 1270, WebDomain = "base.cc" };

        public DefaultServerConfig Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<DefaultServerConfig, string?> listener) => null;
    }
}
