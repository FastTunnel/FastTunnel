// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Handlers.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace FastTunnel.Client;

/// <summary>
/// ngrok 式的傻瓜命令：一次性 <c>login</c> 把节点地址与接入令牌存进客户端目录的
/// <c>fasttunnel.json</c>（权限 0600），之后 <c>http</c> / <c>tcp</c> / <c>udp</c> 一条命令开一条隧道，
/// 前台运行、Ctrl+C 结束，全程不用手改 <c>ftc.ini</c>。
///
/// 这是纯客户端增量：它只是把命令行参数摊成一份内存配置再启动同一套 <c>FastTunnelClient</c>，
/// 数据面的登录握手、鉴权、动态子域名登记与公网映射回显都原样复用，既有的「无参数运行 / appsettings」
/// 路径一字不变。
/// </summary>
internal static class TunnelCommand
{
    /// <summary>login 写入的凭据文件名；与 <c>p2p-enroll</c> 的 fasttunnel-peer.json 并存、互不覆盖。</summary>
    internal const string CredentialFileName = "fasttunnel.json";

    /// <summary>凭据文件的绝对路径，用于日志与提示。</summary>
    private const string DefaultLocalIp = "127.0.0.1";

    /// <summary><c>login &lt;https://节点:端口&gt; &lt;token&gt; [证书 SHA-256 指纹]</c>。</summary>
    internal static int Login(string[] args)
    {
        if (args is ["login", "--help" or "-h"] || args.Length is < 3 or > 4)
        {
            PrintLoginHelp();
            return args.Length < 3 ? 2 : 0;
        }

        if (!TryServer(args[1], out var addr, out var port, out var protocol, out var schemeError))
        {
            Console.Error.WriteLine(schemeError);
            PrintLoginHelp();
            return 2;
        }

        var token = args[2].Trim();
        if (token.Length == 0)
        {
            Console.Error.WriteLine("接入令牌不能为空。");
            return 2;
        }

        var fingerprint = args.Length == 4 ? args[3].Trim() : "";
        if (fingerprint.Length > 0 && !IsFingerprint(fingerprint))
        {
            Console.Error.WriteLine("证书指纹应为 64 位十六进制 SHA-256（分隔符可有可无）。");
            return 2;
        }

        try
        {
            WriteCredential(addr, port, protocol, token, fingerprint);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"写入 {CredentialFileName} 失败：{ex.Message}");
            return 1;
        }

        Console.WriteLine($"已保存到 {Path.GetFullPath(CredentialFileName)}（权限 0600），之后运行：");
        Console.WriteLine("  ftc http 8080        把本机 8080 的 HTTP 服务开到公网");
        Console.WriteLine("  ftc tcp 2222:22      把公网 2222 转到本机 SSH");
        return 0;
    }

    /// <summary><c>http &lt;本地端口&gt; [--domain 标签] [--addr 内网IP]</c>：开一条 Web 隧道。</summary>
    internal static int Http(string[] args)
    {
        if (args.Length < 2 || args[1] is "--help" or "-h")
        {
            PrintHttpHelp();
            return args.Length < 2 ? 2 : 0;
        }

        if (!TryPort(args[1], out var localPort))
        {
            Console.Error.WriteLine("本地端口应为 1–65535 的数字。");
            return 2;
        }

        if (!TryParseFlags(args.AsSpan(2), out var domain, out var addr, out var remote, out var udp))
        {
            PrintHttpHelp();
            return 2;
        }

        var dict = LoadCredentialOrNull(out var error);
        if (dict == null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var cloud = dict.TryGetValue("FastTunnel:Token", out var token)
            && token?.StartsWith(FastTunnel.Core.Security.ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal) == true;
        domain = string.IsNullOrWhiteSpace(domain) ? (cloud ? string.Empty : AutoLabel()) : domain.Trim().ToLowerInvariant();
        var separator = domain.IndexOf('.');
        dict["FastTunnel:Webs:0:SubDomain"] = separator < 0 ? domain : cloud ? string.Empty : domain[..separator];
        if (separator >= 0)
        {
            dict["FastTunnel:Webs:0:WWW:0"] = domain;
        }
        dict["FastTunnel:Webs:0:LocalIp"] = addr ?? DefaultLocalIp;
        dict["FastTunnel:Webs:0:LocalPort"] = localPort.ToString(CultureInfo.InvariantCulture);

        Console.WriteLine($"正在发布{(domain.Length == 0 ? "到工作空间的开发域名" : " " + domain)}……（Ctrl+C 结束）");
        return RunTunnel(dict);
    }

    /// <summary><c>tcp &lt;公网端口:本地端口&gt; [--addr 内网IP]</c>；<c>udp</c> 同形，走 UDP。</summary>
    internal static int PortForward(string[] args, bool udp)
    {
        if (args.Length < 2 || args[1] is "--help" or "-h")
        {
            PrintPortHelp(udp);
            return args.Length < 2 ? 2 : 0;
        }

        var parts = args[1].Split(':', 2);
        if (parts.Length != 2 || !TryPort(parts[0], out var remotePort) || !TryPort(parts[1], out var localPort))
        {
            Console.Error.WriteLine($"端口映射应写成 公网端口:本地端口，例如 {(udp ? "udp" : "tcp")} 2222:22。");
            return 2;
        }

        if (!TryParseFlags(args.AsSpan(2), out _, out var addr, out _, out _))
        {
            PrintPortHelp(udp);
            return 2;
        }

        var dict = LoadCredentialOrNull(out var error);
        if (dict == null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        dict["FastTunnel:Forwards:0:RemotePort"] = remotePort.ToString(CultureInfo.InvariantCulture);
        dict["FastTunnel:Forwards:0:LocalIp"] = addr ?? DefaultLocalIp;
        dict["FastTunnel:Forwards:0:LocalPort"] = localPort.ToString(CultureInfo.InvariantCulture);
        dict["FastTunnel:Forwards:0:Protocol"] = udp ? "UDP" : "TCP";

        Console.WriteLine($"正在申请 {remotePort} => {addr ?? DefaultLocalIp}:{localPort} 的 {(udp ? "UDP" : "TCP")} 隧道……（Ctrl+C 结束）");
        return RunTunnel(dict);
    }

    /// <summary>
    /// 用一份内存配置启动一次性的客户端宿主：只带节点地址 / 令牌与这一条隧道，不读磁盘 appsettings，
    /// 因此命令行就是唯一事实来源。公网映射由服务端在握手后回显到日志（与 appsettings 路径同源）。
    /// </summary>
    private static int RunTunnel(Dictionary<string, string?> dict)
    {
        try
        {
            using var host = new HostBuilder()
                .UseSerilog((_, configuration) =>
                {
                    configuration.MinimumLevel.Information().Enrich.FromLogContext();
                    if (StatusDashboard.Enabled)
                    {
                        configuration.WriteTo.Sink(new DashboardSink());
                    }
                    else
                    {
                        configuration.WriteTo.Console();
                    }
                })
                .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(dict))
                .ConfigureServices((context, services) =>
                    services.AddFastTunnelClient(context.Configuration.GetSection("FastTunnel")))
                .Build();

            // 服务端判定域名未注册等致命错误时，ngrok 式失败退出：不再挂着一条没有映射的连接。
            // 只在 CLI 进程订阅这个事件；桌面端复用 Core 的同一套日志，但有自己的 Rejected 流程。
            var fatal = false;
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            host.Services.GetRequiredService<LogHandler>().FatalErrorReceived += _ =>
            {
                fatal = true;
                lifetime.StopApplication();
            };

            // 默认 ConsoleLifetime：Ctrl+C / SIGINT 触发优雅停止，隧道随进程退出被服务端摘除。
            var dashboard = StatusDashboard.Attach(host.Services);
            try
            {
                host.Run();
            }
            finally
            {
                dashboard?.Stop();
            }

            if (fatal)
            {
                Console.Error.WriteLine("隧道启动失败，请按上面的错误提示修正后重试。");
                return 1;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "隧道启动失败");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// 读取已存凭据摊成配置键。优先使用现有节点令牌和入网凭据，其次使用浏览器登录凭据。
    /// </summary>
    internal static Dictionary<string, string?>? LoadCredentialOrNull(out string error)
    {
        error = string.Empty;
        var fromLogin = ReadFlattened(CredentialFileName);
        if (fromLogin != null && HasServerAndToken(fromLogin))
        {
            return fromLogin;
        }

        var fromPeer = ReadFlattened(PeerEnrollCommand.CredentialFileName);
        if (fromPeer != null && HasServerAndToken(fromPeer))
        {
            return fromPeer;
        }

        var account = CloudPeerCommand.ReadTunnelSettings();
        if (account is null)
            error = "还没有接入凭据。运行 ftc login 在浏览器登录。自托管节点可用 login <节点> <令牌>。";
        return account;
    }

    /// <summary>常驻运行也会加载登录凭据，appsettings 可以覆盖它。</summary>
    internal static IReadOnlyDictionary<string, string?>? TryReadForStartup()
    {
        var values = ReadFlattened(CredentialFileName);
        return values != null && HasServerAndToken(values) ? values : CloudPeerCommand.ReadTunnelSettings();
    }

    private static bool HasServerAndToken(Dictionary<string, string?> values)
        => values.ContainsKey("FastTunnel:Token")
           && values.TryGetValue("FastTunnel:Server:ServerAddr", out var addr)
           && !string.IsNullOrWhiteSpace(addr);

    /// <summary>把某个配置文件里的 FastTunnel 段摊平成 <c>FastTunnel:*</c> 键；文件缺失或结构不对返回 null。</summary>
    private static Dictionary<string, string?>? ReadFlattened(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (!document.RootElement.TryGetProperty("FastTunnel", out var section)
                || section.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            Flatten("FastTunnel", section, values);
            return values;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{file} 读取失败（{ex.Message}），已忽略。");
            return null;
        }
    }

    private static void Flatten(string prefix, JsonElement element, Dictionary<string, string?> values)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix + ":" + property.Name;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Flatten(key, property.Value, values);
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        var indexed = $"{key}:{index}";
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            Flatten(indexed, item, values);
                        }
                        else if (item.ValueKind is JsonValueKind.String or JsonValueKind.Number
                                 or JsonValueKind.True or JsonValueKind.False)
                        {
                            values[indexed] = item.GetRawText().Trim('"');
                        }

                        index++;
                    }

                    break;
                case JsonValueKind.String:
                    values[key] = property.Value.GetString();
                    break;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    values[key] = property.Value.GetBoolean() ? "true" : "false";
                    break;
                case JsonValueKind.Number:
                    values[key] = property.Value.GetRawText();
                    break;
            }
        }
    }

    private static void WriteCredential(string addr, int port, string protocol, string token, string fingerprint)
    {
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.Create };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var file = new FileStream(CredentialFileName, options);
        using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteString("LoggedInAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        json.WriteStartObject("FastTunnel");
        json.WriteString("Token", token);
        if (token.StartsWith(FastTunnel.Core.Security.ICloudTunnelAccess.TokenPrefix, StringComparison.Ordinal))
        {
            json.WriteString("MuxTransport", "websocket");
        }
        json.WriteStartObject("Server");
        json.WriteString("Protocol", protocol);
        json.WriteString("ServerAddr", addr);
        json.WriteNumber("ServerPort", port);
        if (fingerprint.Length > 0)
        {
            json.WriteString("CertificateFingerprint", fingerprint);
        }

        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteEndObject();
    }

    /// <summary>只接受 wss/https 节点地址：接入令牌是秘密，不能走明文通道。</summary>
    private static bool TryServer(string value, out string addr, out int port, out string protocol, out string error)
    {
        addr = "";
        port = 443;
        protocol = "wss";
        error = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("wss" or "https")
            || uri.Host.Length == 0 || uri.UserInfo.Length != 0
            || uri.AbsolutePath is not ("/" or "") || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            error = "节点地址须是 wss:// 或 https:// 开头的完整地址，例如 https://ft.datawalk.cn:1270。";
            return false;
        }

        addr = uri.DnsSafeHost;
        port = uri.Port > 0 ? uri.Port : 443;
        return true;
    }

    private static bool IsFingerprint(string value)
    {
        var cleaned = value.Replace(":", "").Replace("-", "");
        return cleaned.Length == 64 && cleaned.All(char.IsAsciiHexDigit);
    }

    private static bool TryParseFlags(
        Span<string> rest, out string? domain, out string? addr, out int remote, out bool udp)
    {
        domain = null;
        addr = null;
        remote = 0;
        udp = false;
        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--domain" or "-d" when i + 1 < rest.Length:
                    domain = rest[++i];
                    break;
                case "--addr" or "-a" when i + 1 < rest.Length:
                    addr = rest[++i];
                    break;
                case "--remote" or "-r" when i + 1 < rest.Length && TryPort(rest[++i], out remote):
                    break;
                case "--udp":
                    udp = true;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private static string AutoLabel()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return "ft-" + Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static bool TryPort(string value, out int port)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    internal static void PrintGeneralHelp() => Cli.PrintGeneralHelp();

    internal static void PrintLoginHelp()
    {
        Console.WriteLine("登录 FastTunnel 账号，或保存节点的接入凭据。");
        Console.WriteLine("  login [--portal <HTTPS 门户地址>]");
        Console.WriteLine("  login <https://节点:端口> <接入令牌> [证书 SHA-256 指纹]");
        Console.WriteLine("浏览器登录可用于 p2p 和公网隧道：会自动打开确认页面，无图形界面时打印地址。");
        Console.WriteLine("设置 FT_NO_BROWSER=1 可只打印地址。运行 logout 退出账号。");
        Console.WriteLine($"节点令牌方式将凭据保存到 {CredentialFileName}。");
    }

    internal static void PrintHttpHelp()
    {
        Console.WriteLine("开一条 Web 隧道：把本机 HTTP 服务映射到公网子域名。");
        Console.WriteLine("  http <本地端口> [--domain 子域标签或自带域名] [--addr 内网IP，默认 127.0.0.1]");
        Console.WriteLine("不给 --domain 时使用云工作空间的开发域名，自托管节点使用随机标签。连接成功后打印公网地址。");
    }

    internal static void PrintPortHelp(bool udp)
    {
        var name = udp ? "udp" : "tcp";
        Console.WriteLine($"开一条 {(udp ? "UDP" : "TCP")} 隧道：把公网端口转到本机端口。");
        Console.WriteLine($"  {name} <公网端口:本地端口> [--addr 内网IP，默认 127.0.0.1]");
        Console.WriteLine("公网端口需落在服务端放行的端口范围内。");
    }

    /// <summary>config 命令：只显示本机凭据状态，绝不回显令牌或入网码。</summary>
    internal static int Config()
    {
        var signedIn = CloudPeerCommand.ReadTunnelSettings() is not null;
        Console.WriteLine(signedIn ? "账号登录：已配置" : "账号登录：未配置");
        var found = PrintCredential(CredentialFileName, "login")
            | PrintCredential(PeerEnrollCommand.CredentialFileName, "p2p-enroll");
        Console.WriteLine($"默认配置文件：{Path.GetFullPath(Program.ConfigFileName)}");
        if (File.Exists("appsettings.ini"))
            Console.WriteLine($"已找到旧版配置文件：{Path.GetFullPath("appsettings.ini")}");
        if (File.Exists("appsettings.json"))
            Console.WriteLine($"已找到旧版配置文件：{Path.GetFullPath("appsettings.json")}");
        Console.WriteLine(found || signedIn
            ? "账号登录可用 logout 退出。节点令牌和手动入网凭据可从各自的本地文件移除。"
            : "先运行 login 登录账号，也可用 login <节点> <令牌> 或 p2p-enroll。");
        return 0;
    }

    private static bool PrintCredential(string file, string label)
    {
        var values = ReadFlattened(file);
        if (values == null || !HasServerAndToken(values))
        {
            Console.WriteLine($"{label}：未配置（{Path.GetFullPath(file)}）");
            return false;
        }

        var addr = values.GetValueOrDefault("FastTunnel:Server:ServerAddr");
        var port = values.GetValueOrDefault("FastTunnel:Server:ServerPort");
        var protocol = values.GetValueOrDefault("FastTunnel:Server:Protocol");
        Console.WriteLine($"{label}：已配置（{Path.GetFullPath(file)}）  {protocol}://{addr}:{port}");
        return true;
    }
}
