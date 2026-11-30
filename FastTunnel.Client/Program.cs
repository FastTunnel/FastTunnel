// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Globalization;
using FastTunnel.Core.Configuration;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.P2P;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace FastTunnel.Client;

class Program
{
    internal const string ConfigFileName = "ftc.ini";
    private const string DefaultStun = "stun:stun.cloudflare.com:3478";

    public static int Main(string[] args)
    {
        // 元命令不依赖宿主或服务日志，先在 logger 之前处理。
        if (args.Length > 0)
        {
            if (args[0] == "p2p-pair")
                return RunManualPair(args);
            if (args[0] == "p2p")
                return CloudPeerCommand.RunAsync(args).GetAwaiter().GetResult();
            if (args[0] == "mesh")
            {
                if (args.Length == 1)
                    return CloudPeerCommand.RunMeshAsync().GetAwaiter().GetResult();
                Cli.PrintCommandHelp("mesh");
                return args is ["mesh", "--help" or "-h"] ? 0 : 2;
            }
            if (args is ["login", "--help" or "-h"])
            {
                TunnelCommand.PrintLoginHelp();
                return 0;
            }
            if (args is ["login"])
                return CloudPeerCommand.RunLoginAsync(null).GetAwaiter().GetResult();
            if (args is ["login", "--portal", ..])
            {
                if (args.Length == 3)
                    return CloudPeerCommand.RunLoginAsync(args[2]).GetAwaiter().GetResult();
                TunnelCommand.PrintLoginHelp();
                return 2;
            }
            if (args is ["logout", ..])
            {
                if (args.Length == 1)
                    return CloudPeerCommand.RunLogoutAsync().GetAwaiter().GetResult();
                Cli.PrintCommandHelp("logout");
                return args is ["logout", "--help" or "-h"] ? 0 : 2;
            }
            if (args[0] is "help" or "--help" or "-h")
            {
                if (args.Length > 1 && args[0] == "help")
                {
                    if (args[1] == "p2p-pair") { PrintPairHelp(); return 0; }
                    if (Cli.PrintCommandHelp(args[1])) return 0;
                    Console.Error.WriteLine($"未知命令：{args[1]}");
                    return 2;
                }
                Cli.PrintGeneralHelp();
                return 0;
            }
            if (args[0] is "version" or "--version" or "-v")
                return Cli.Version();
            if (args[0] == "completion")
                return Cli.Completion(args);
            if (args[0] == "config")
            {
                if (args is ["config", "--help" or "-h"]) { Cli.PrintCommandHelp("config"); return 0; }
                if (args.Length > 1)
                {
                    Console.Error.WriteLine($"config 不接受参数：{args[1]}");
                    return 2;
                }
                return TunnelCommand.Config();
            }
            if (args[0] == "start")
            {
                if (args is ["start", "--help" or "-h"]) { Cli.PrintCommandHelp("start"); return 0; }
                if (args.Length > 1)
                {
                    Console.Error.WriteLine($"当前版本没有命名端点，start 不接受参数：{args[1]}");
                    return 2;
                }
            }

            // 未知命令要当场报错，不能悄悄落到常驻模式让人以为隧道已经发布。
            // 以 - 开头的仍是宿主配置参数（如 --FastTunnel:Token=...），保留原路径。
            if (!args[0].StartsWith('-')
                && args[0] is not ("login" or "http" or "tcp" or "udp" or "p2p-enroll" or "start"))
            {
                Console.Error.WriteLine($"未知命令：{args[0]}");
                Cli.PrintGeneralHelp();
                return 2;
            }
        }

        // The initial "bootstrap" logger is able to log errors during start-up. It's completely replaced by the
        // logger configured in `UseSerilog()` below, once configuration and dependency-injection have both been
        // set up successfully.
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console()
            .CreateBootstrapLogger();

        Log.Information("Starting up!");
        if (args.Length == 0 && Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Log.Information("要把本机服务开到公网，用 http/tcp/udp 一条命令给上端口（等同 ngrok http 8080）；不带参数运行则按 ftc.ini 常驻。");
        }

        try
        {
            if (args is ["p2p-enroll", ..])
                return PeerEnrollCommand.RunAsync(args).GetAwaiter().GetResult();

            if (args is ["login", ..])
                return TunnelCommand.Login(args);
            if (args is ["http", ..])
                return TunnelCommand.Http(args);
            if (args is ["tcp", ..])
                return TunnelCommand.PortForward(args, udp: false);
            if (args is ["udp", ..])
                return TunnelCommand.PortForward(args, udp: true);

            // start 是命令，不是宿主配置参数：不能把 "start" 传进 CreateDefaultBuilder。
            return RunResident(args.Length > 0 && args[0] == "start" ? [] : args,
                explicitStart: args.Length > 0 && args[0] == "start");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "An unhandled exception occured during bootstrapping");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static int RunResident(string[] args, bool explicitStart = false)
    {
        var resident = CreateHostBuilder(args).Build();
        // 空配置的常驻进程只会挂着一条不转发的控制连接，门户里永远是「在线但没隧道」。
        // 人坐在终端前时直接告诉他缺什么，别让人以为已经发布了。
        var configuration = resident.Services.GetRequiredService<IConfiguration>();
        if (!HasTunnel(configuration)
            && Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Log.Error("没有要转发的服务：配置里既没有 Webs 也没有 Forwards。用 http <本地端口> 或 tcp <公网端口:本地端口> 开一条隧道。");
            resident.Dispose();
            return 2;
        }

        // 示例配置裸跑：新用户双击 exe 或直接回车时，包内 appsettings.json 还指着 127.0.0.1:1270，
        // 继续跑只会刷「连接被拒」和永远空着的公网地址。当场把三条出路讲清楚再退出。
        if (!explicitStart && args.Length == 0 && IsDemoConfig(configuration)
            && Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Log.Error("当前还是包内示例配置（服务端 127.0.0.1:1270），本机没有在跑服务端，隧道建立不起来。按你的需求二选一：");
            Log.Error("  用 FastTunnel 云服务：先运行 login 在浏览器登录账号，再运行 http <本地端口> 或 tcp <公网端口:本地端口> 发布本机服务；");
            Log.Error("  自建服务端：把 appsettings.json 里 Server:ServerAddr 与 Token 改成服务端的真实值，再运行 start。");
            resident.Dispose();
            return 2;
        }

        var dashboard = StatusDashboard.Attach(resident.Services);
        try
        {
            resident.Run();
        }
        finally
        {
            dashboard?.Stop();
        }

        Log.Information("Stopped cleanly");
        return 0;
    }

    private static int RunManualPair(string[] args)
    {
        if (args is ["p2p-pair", "--help" or "-h"])
        {
            PrintPairHelp();
            return 0;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += Cancel;
        try
        {
            bool visitor;
            int port;
            string? stun;
            if (args.Length == 1)
            {
                (visitor, port, stun) = ReadPairSettingsAsync(stop.Token).GetAwaiter().GetResult();
            }
            else if (args.Length is 3 or 4 && args[1] is ("share" or "connect") && TryPort(args[2], out port))
            {
                visitor = args[1] == "connect";
                stun = args.Length == 4 ? args[3] : null;
            }
            else
            {
                Console.Error.WriteLine("无法识别配对命令，请检查角色和端口。");
                PrintPairHelp();
                return 2;
            }

            PeerManualPair.RunAsync(visitor, port, stun, Console.In, Console.Out, stop.Token).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception) when (stop.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"P2P 手动配对结束: {ex.Message}");
            return 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }

        void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        }
    }

    private static void PrintPairHelp()
    {
        Console.WriteLine("FastTunnel P2P 手动配对，无需 FastTunnel 服务端。");
        Console.WriteLine("p2p-pair                                    打开交互向导");
        Console.WriteLine("p2p-pair share <服务端口> [stun:主机:端口]     提供端生成邀请");
        Console.WriteLine("p2p-pair connect <监听端口> [stun:主机:端口]  访客粘贴邀请并生成应答");
        Console.WriteLine("远程桌面示例：提供端端口 3389，访客监听 13389。");
    }

    private static async Task<(bool Visitor, int Port, string? Stun)> ReadPairSettingsAsync(CancellationToken token)
    {
        Console.WriteLine("FastTunnel 手动配对");
        Console.WriteLine("两端都运行 p2p-pair，各选一种角色。配对信息通过聊天互相复制。");
        Console.WriteLine("1  提供端，共享这台电脑上的服务");
        Console.WriteLine("2  访客端，访问另一台电脑上的服务");
        string role;
        while (true)
        {
            role = await ReadAsync("请选择 1 或 2：", token);
            if (role is "1" or "2")
                break;
            Console.WriteLine("请输入 1 或 2。");
        }

        var visitor = role == "2";
        var defaultPort = visitor ? 13389 : 3389;
        var description = visitor ? "本机监听端口" : "此电脑上的服务端口";
        int port;
        while (true)
        {
            var value = await ReadAsync($"{description} [{defaultPort}]，回车用括号内的远程桌面示例端口：", token);
            if (value.Length == 0)
            {
                port = defaultPort;
                break;
            }
            if (TryPort(value, out port))
                break;
            Console.WriteLine("端口应在 1–65535 之间。");
        }

        while (true)
        {
            var value = await ReadAsync($"STUN 地址 [{DefaultStun}]，回车使用公共节点，纯局域网输入 - 跳过：", token);
            if (value.Length == 0)
                return (visitor, port, DefaultStun);
            if (value == "-")
                return (visitor, port, null);
            var address = value.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) ? value : "stun:" + value;
            if (PeerManualPair.IsStunAddress(address))
                return (visitor, port, address);
            Console.WriteLine("地址格式无效，例如 stun:stun.cloudflare.com:3478。");
        }
    }

    private static async Task<string> ReadAsync(string prompt, CancellationToken token)
    {
        Console.WriteLine(prompt);
        var line = await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(token);
        return line?.Trim() ?? throw new IOException("输入已关闭，请在终端运行 p2p-pair。");
    }

    private static bool TryPort(string value, out int port)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    /// <summary>配置里是否真的声明了要转发的服务：空数组和只有注释占位的条目都不算。</summary>
    private static bool HasTunnel(IConfiguration configuration) =>
        configuration.GetSection("FastTunnel:Webs").GetChildren().Any(w => w["LocalPort"] is { Length: > 0 })
        || configuration.GetSection("FastTunnel:Forwards").GetChildren().Any(f => f["LocalPort"] is { Length: > 0 });

    /// <summary>
    /// 包内 appsettings.json 的演示默认值：服务端指向本机回环、令牌还是占位符。
    /// 两者同时成立说明配置没有被任何人改过，裸跑必然连接被拒——登录凭据被 appsettings 压在
    /// 最低优先级，login 过也一样连 127.0.0.1，所以这里要拦下来给指引。
    /// </summary>
    private static bool IsDemoConfig(IConfiguration configuration) =>
        configuration["FastTunnel:Server:ServerAddr"] == "127.0.0.1"
        && configuration["FastTunnel:Token"] is "TOKEN_FOR_CLIENT_AUTHENTICATION";

    public static IHostBuilder CreateHostBuilder(string[] args) =>
        Host.CreateDefaultBuilder(args)
            .UseWindowsService()
            .ConfigureAppConfiguration((hostContext, config) =>
            {
                // 保留旧版配置的读取顺序，客户端专用 INI 最后覆盖同名键。
                var environment = hostContext.HostingEnvironment.EnvironmentName;
                var loaded = config.AddFastTunnelConfigFiles(
                    configDirectory: ".", environmentName: environment, includeJson: false);
                config.AddIniFile(ConfigFileName, optional: true, reloadOnChange: true);
                config.AddIniFile($"ftc.{environment}.ini", optional: true, reloadOnChange: true);
                if (loaded.Count > 0)
                {
                    Log.Information("已加载扩展格式配置文件：{Files}", string.Join(", ", loaded));
                }

                // 入网凭据是本机状态，插在配置源最前面（优先级最低）：
                // 手工配置若设置了 FastTunnel:Token，仍然以它为准。
                var enrolled = PeerEnrollCommand.ReadCredential(out var credentialFile);
                if (enrolled != null)
                {
                    var added = config.Sources.Count;
                    config.AddInMemoryCollection(enrolled);
                    var source = config.Sources[added];
                    config.Sources.RemoveAt(added);
                    config.Sources.Insert(0, source);
                    Log.Information("已载入入网凭据：{File}", credentialFile);
                }

                // 登录凭据放在底层，客户端配置文件仍可覆盖节点和令牌。
                var stored = TunnelCommand.TryReadForStartup();
                if (stored != null)
                {
                    var added = config.Sources.Count;
                    config.AddInMemoryCollection(stored);
                    var source = config.Sources[added];
                    config.Sources.RemoveAt(added);
                    config.Sources.Insert(0, source);
                    Log.Information("已载入登录凭据");
                }
            })
            .UseSerilog((context, configuration) =>
                ConfigureSerilog(configuration, context.Configuration))
            .ConfigureServices((hostContext, services) =>
            {
                // -------------------FastTunnel START------------------
                services.AddFastTunnelClient(hostContext.Configuration.GetSection("FastTunnel"));
                // -------------------FastTunnel EDN--------------------
            });

    /// <summary>
    /// AOT 安全的 Serilog 配置：不依赖 ReadFrom.Configuration 的反射式 sink 发现。
    /// 直接从 IConfiguration 读取级别与 sink 参数，代码静态调用，NativeAOT 下无反射裁剪风险。
    /// 与 Server/Program.cs 中的同名方法保持一致。
    /// </summary>
    private static LoggerConfiguration ConfigureSerilog(
        LoggerConfiguration logger, Microsoft.Extensions.Configuration.IConfiguration config)
    {
        var section = config.GetSection("Serilog");

        var defaultLevel = ParseLevel(section["MinimumLevel:Default"], Serilog.Events.LogEventLevel.Information);
        logger.MinimumLevel.Is(defaultLevel!.Value);
        foreach (var item in section.GetSection("MinimumLevel:Override").GetChildren())
        {
            var level = ParseLevel(item.Value, null);
            if (level.HasValue)
            {
                logger.MinimumLevel.Override(item.Key, level.Value);
            }
        }

        logger.Enrich.FromLogContext();
        // 有 TTY 时日志进状态面板，避免和光标定位互相打架；管道/CI 保持原有控制台日志。
        if (StatusDashboard.Enabled)
        {
            logger.WriteTo.Sink(new DashboardSink());
        }
        else
        {
            logger.WriteTo.Console();
        }

        foreach (var sink in section.GetSection("WriteTo").GetChildren())
        {
            if (!string.Equals(sink["Name"], "File", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = sink["Args:path"] ?? "Logs/log-.log";
            var rolling = ParseRolling(sink["Args:rollingInterval"]);
            logger.WriteTo.File(path, rollingInterval: rolling);
        }

        return logger;
    }

    private static Serilog.Events.LogEventLevel? ParseLevel(string? value, Serilog.Events.LogEventLevel? fallback) =>
        Enum.TryParse<Serilog.Events.LogEventLevel>(value, ignoreCase: true, out var level) ? level : fallback;

    private static Serilog.RollingInterval ParseRolling(string? value) =>
        Enum.TryParse<Serilog.RollingInterval>(value, ignoreCase: true, out var interval)
            ? interval
            : Serilog.RollingInterval.Day;
}
