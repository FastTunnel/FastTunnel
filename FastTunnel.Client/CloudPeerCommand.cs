using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FastTunnel.Client;

internal static class CloudPeerCommand
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "FastTunnel.Client", "cloud-p2p");
    private static readonly string CredentialPath = Path.Combine(DirectoryPath, "login.json");

    internal static void PrintHelp()
    {
        Console.WriteLine("同账号 P2P 端口共享与 UDP 打洞。支持桌面端和 CLI 互连。");
        Console.WriteLine("先运行 ftc login，通过浏览器登录同一账号。");
        Console.WriteLine("  ftc p2p share <本机 TCP 端口>");
        Console.WriteLine("  ftc p2p list");
        Console.WriteLine("  ftc p2p connect <设备ID:TCP端口>");
        Console.WriteLine("share 和 connect 在前台运行，按 Ctrl+C 停止。");
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["p2p", "--help" or "-h"] or ["p2p"])
        {
            PrintHelp();
            return 0;
        }
        if (args is not (["p2p", "list"] or ["p2p", "share", _] or ["p2p", "connect", _]))
        {
            PrintHelp();
            return 2;
        }
        if (args[1] == "share" && !TryPort(args[2], out _))
            return UsageError("本机 TCP 端口应为 1–65535。");
        if (args[1] == "connect" && ParseTarget(args[2]) is null)
            return UsageError("目标格式为 设备ID:TCP端口，可用 p2p list 查看。");

        return await RunCommandAsync("P2P 操作", async token =>
        {
            var saved = ReadCredential() ?? throw new IOException("请先运行 login，用浏览器登录同一账号。");

            using var certificate = CloudDeviceFiles.OpenSigningCertificate(DirectoryPath);
            var node = new SuiDaoServer { ServerAddr = saved.Agent.IdnHost, ServerPort = saved.Agent.Port };
            using var client = new CloudPeerPorts(node, saved.Secret, certificate, NullLogger.Instance);
            var ports = await ListAsync(client, token);
            switch (args[1])
            {
                case "list":
                    if (ports.Length == 0)
                        Console.WriteLine("其他同账号设备暂无共享端口。");
                    foreach (var port in ports)
                        Console.WriteLine($"{port.DeviceId}:{port.Port}");
                    break;
                case "share":
                    var local = int.Parse(args[2], CultureInfo.InvariantCulture);
                    Console.WriteLine($"正在共享本机 TCP {local}…");
                    await RunOnlineAsync(client, ct => ShareAsync(client, local, ct), token);
                    break;
                case "connect":
                    var target = ParseTarget(args[2])!;
                    Console.WriteLine($"正在与 {target.DeviceId}:{target.Port} 建立 UDP 直连…");
                    await RunOnlineAsync(client, ct => client.ConnectAsync(target, connected =>
                    {
                        Console.WriteLine("UDP 直连已建立。");
                        Console.WriteLine($"本机入口 {connected.LocalAddress}");
                        Console.WriteLine($"目标 {connected.Target.DeviceId}:{connected.Target.Port}");
                        Console.WriteLine($"对端 UDP {connected.RemoteUdpAddress}");
                    }, ct), token);
                    Console.WriteLine("P2P 连接已结束。");
                    break;
            }
        });
    }

    internal static Task<int> RunLoginAsync(string? portal) => RunCommandAsync("登录", token =>
        LoginAsync(RequireOrigin(portal ?? Environment.GetEnvironmentVariable("FT_CONTROL_ORIGIN") ?? "https://fasttunnel.cn"), token));

    internal static Task<int> RunLogoutAsync() => RunCommandAsync("退出登录", async token =>
    {
        Credential? saved = null;
        try
        {
            saved = ReadCredential();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            // 凭据损坏也要能退出：下面照常删除本机文件，不拿它当撤销目标。
            Console.Error.WriteLine("本机登录凭据已损坏，将直接清除。");
        }

        if (saved is null && !File.Exists(CredentialPath))
        {
            Console.WriteLine("当前没有账号登录。");
            return;
        }

        // 服务端撤销只是尽力而为：门户不可达、老版本没有这个接口，都不该把用户卡在登录态。
        var revoked = true;
        if (saved is not null)
        {
            try
            {
                await RevokeAsync(saved, token);
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                revoked = false;
            }
        }

        try
        {
            File.Delete(CredentialPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"无法删除本机登录凭据：{error.Message}", error);
        }

        if (!revoked)
            Console.Error.WriteLine("已退出本机；门户暂时无法确认撤销设备凭据，可从门户设备列表撤销。");
        Console.WriteLine("已退出账号登录。");
    });

    internal static Task<int> RunMeshAsync() => RunCommandAsync("L3 组网", async token =>
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new IOException("L3 虚拟网卡目前支持 Windows、Linux 和 macOS。");
        // Windows 上缺权限是 mesh 最常见的失败原因：开跑前先挡下来，别让人等了半天才看到一句笼统提示。
        if (OperatingSystem.IsWindows() && !IsElevated())
            throw new IOException("创建虚拟网卡需要管理员权限：请在管理员 PowerShell 里运行 .\\ftc mesh。");
        var saved = ReadCredential() ?? throw new IOException("请先运行 login，在各台设备上登录同一账号。");
        using var certificate = CloudDeviceFiles.OpenCertificate(DirectoryPath);
        var config = new DefaultClientConfig
        {
            Token = saved.Secret,
            Server = new SuiDaoServer { ServerAddr = saved.Agent.IdnHost, ServerPort = saved.Agent.Port },
            P2P = new PeerOptions { EnableL3 = true, L3Interface = CloudMeshClient.InterfaceName },
        };
        Console.WriteLine("正在加入个人私网，按 Ctrl+C 退出。");
        string? last = null;
        using var beatCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var beatTask = BeatLoopAsync(saved.Portal, saved.Secret, saved.DeviceId, beatCts.Token);
        // 组网内核的具体失败原因走 Warning 日志（缺 Wintun、netsh 失败等），必须打到终端而不是空日志。
        await CloudMeshClient.RunAsync(new MeshOptions(config), certificate, (roster, error, links) =>
        {
            var status = error ?? FormatRoster(roster!, links);
            if (status != last)
                Console.WriteLine(status);
            last = status;
        }, new ConsoleWarningLoggerFactory(), token);
        beatCts.Cancel();
        await beatTask.ConfigureAwait(false);
    });

    /// <summary>组网等长时间前台运行期间的在线心跳循环，随前台命令结束一并停止。</summary>
    private static async Task BeatLoopAsync(Uri portal, string access, string? deviceId, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        try
        {
            // 先立刻打一次，再按周期续，避免进页面时刚好卡在两个周期的空档显示离线。
            await BeatAsync(portal, access, deviceId, cancellation);
            while (await timer.WaitForNextTickAsync(cancellation))
                await BeatAsync(portal, access, deviceId, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 前台命令结束，正常退出。
        }
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>只把 Warning 以上写到终端、同一原因只报一次：组网每 10 秒重试，重复刷屏没有信息量。</summary>
    private sealed class ConsoleWarningLoggerFactory : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => new ConsoleWarningLogger();
        public void Dispose() { }
    }

    private sealed class ConsoleWarningLogger : ILogger
    {
        private string? last;

        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Warning or LogLevel.Error or LogLevel.Critical;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var text = formatter(state, exception);
            if (text.Length == 0 || text == last) return;
            last = text;
            Console.WriteLine(text);
        }
    }

    /// <summary>
    /// 目录里有成员不等于本机能把包交到它手上：通道没建起来的照实说未连通，建起来的说明走直连还是
    /// 经服务器中继，文案取自 <see cref="MeshLinkModes"/>，与桌面端同一份口径。
    /// </summary>
    private static string FormatRoster(PeerNetworkRoster roster, MeshLink[] links)
    {
        var state = new Dictionary<string, MeshLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in links)
            state[link.PeerId] = link;
        return string.Join(Environment.NewLine, roster.Peers.Select(peer =>
        {
            if (peer.Id == roster.Self)
                return $"本机 {peer.Name}.ft  {peer.Ip}";
            var link = state.GetValueOrDefault(peer.Id);
            var status = link?.Ready == true ? link.Mode.Text() : "未连通：本机到它的通道还没建起来";
            return $"成员 {peer.Name}.ft  {peer.Ip}  {status}";
        }));
    }

    private sealed class MeshOptions(DefaultClientConfig config) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => config;
        public DefaultClientConfig Get(string? name) => config;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }

    internal static Dictionary<string, string?>? ReadTunnelSettings()
    {
        try
        {
            if (ReadCredential() is not { } saved)
                return null;
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["FastTunnel:Token"] = saved.Secret,
                ["FastTunnel:Server:ServerAddr"] = saved.Agent.IdnHost,
                ["FastTunnel:Server:ServerPort"] = saved.Agent.Port.ToString(CultureInfo.InvariantCulture),
                ["FastTunnel:Server:Protocol"] = "wss",
                ["FastTunnel:MuxTransport"] = "websocket",
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("无法读取账号登录凭据，请重新运行 login。");
            return null;
        }
    }

    private static async Task<int> RunCommandAsync(string action, Func<CancellationToken, Task> run)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            await run(cancellation.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return 0; }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"{action}超时，请重试。");
            return 1;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or WebSocketException
            or SocketException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException)
        {
            Console.Error.WriteLine($"{action}失败。{error.Message}");
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task LoginAsync(Uri portal, CancellationToken token)
    {
        using var http = NewHttp();
        using var certificate = CloudDeviceFiles.OpenSigningCertificate(DirectoryPath);
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        using var start = await PostAsync(http, portal, "/v1/pairing/start",
            new JsonObject { ["fingerprint"] = fingerprint }, token);
        using var challenge = await ReadJsonAsync(start, token);
        var pairing = Field(challenge.RootElement, "pairing");
        var verification = Field(challenge.RootElement, "verifyUrl");
        if (pairing is null || !Uri.TryCreate(verification, UriKind.Absolute, out var link)
            || link.Scheme != Uri.UriSchemeHttps || link.UserInfo.Length != 0)
            throw new IOException("门户没有返回有效的登录链接。");

        if (TryOpenBrowser(link.AbsoluteUri))
            Console.WriteLine("已在浏览器打开登录页面，请确认登录；完成后这里会自动继续。");
        else
        {
            Console.WriteLine("未能自动打开浏览器，请在浏览器打开下面的地址并确认登录。");
            Console.WriteLine(link.AbsoluteUri);
        }
        Console.WriteLine("正在等待浏览器确认…");
        using var key = certificate.GetECDsaPrivateKey() ?? throw new IOException("无法读取设备签名密钥。");
        var redeem = new JsonObject
        {
            ["pairing"] = pairing,
            ["certificate"] = Convert.ToBase64String(certificate.RawData),
            ["proof"] = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(pairing), HashAlgorithmName.SHA256)),
            ["hostname"] = DeviceFacts.Hostname(),
            ["os"] = DeviceFacts.Os(),
            ["arch"] = DeviceFacts.Arch(),
            ["clientVersion"] = DeviceFacts.ClientVersion(),
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var seconds = challenge.RootElement.TryGetProperty("expiresIn", out var expiry) && expiry.TryGetInt32(out var value)
            ? Math.Clamp(value, 10, 600) : 300;
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), deadline.Token);
            using var response = await PostAsync(http, portal, "/v1/pairing/poll", redeem, deadline.Token);
            if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict)
                continue;
            if (response.StatusCode == HttpStatusCode.Gone)
                throw new IOException("登录链接已失效，请重新运行 login。");
            using var result = await ReadJsonAsync(response, deadline.Token);
            var root = result.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("mesh", out var mesh) || mesh.ValueKind != JsonValueKind.True
                || Field(root, "token") is not { Length: > 0 } secret)
                throw new IOException("当前门户未签发 P2P 设备凭据。");
            var agent = RequireOrigin(Field(root, "agentUrl"));
            var deviceId = Field(root, "deviceId");
            Credential? previous;
            try { previous = ReadCredential(); }
            catch (Exception error) when (error is IOException or JsonException) { previous = null; }
            var stored = new JsonObject { ["portal"] = portal.AbsoluteUri, ["agent"] = agent.AbsoluteUri, ["token"] = secret, ["deviceId"] = deviceId };
            CloudDeviceFiles.WritePrivate(CredentialPath, Encoding.UTF8.GetBytes(stored.ToJsonString()));
            // 登录即回报一次在线，让门户的「客户端管理」页立刻显示这台设备上线，不等下一个心跳周期。
            try { await BeatAsync(portal, secret, deviceId, CancellationToken.None); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { /* 心跳失败不影响登录成功 */ }
            Console.WriteLine("已登录。这台电脑现在可以使用以下能力：");
            Console.WriteLine("  隧道（把本机服务开到公网）");
            Console.WriteLine("    ftc http 8080        发布本机 8080 的网站");
            Console.WriteLine("    ftc tcp 2222:22      公网端口转发到本机端口");
            Console.WriteLine("    ftc udp 5353:53      UDP 端口转发");
            Console.WriteLine("  设备互连（同账号设备之间）");
            Console.WriteLine("    ftc p2p share 3389   共享本机 TCP 端口");
            Console.WriteLine("    ftc p2p list         查看同账号设备共享的端口");
            Console.WriteLine("    ftc p2p connect <设备ID:端口>  UDP 直连对端端口");
            Console.WriteLine("    ftc mesh             加入同账号 L3 私网（需管理员权限）");
            Console.WriteLine("运行 ftc help 查看全部命令。");
            if (previous is not null && previous.Secret != secret)
            {
                try { await RevokeAsync(previous, token); }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
                { Console.Error.WriteLine("新凭据已保存，门户暂时无法撤销旧凭据。"); }
            }
            return;
        }
    }

    /// <summary>
    /// 桌面端登录会直接拉起浏览器，CLI 也照做，省掉从终端复制地址这一步。
    /// 无图形界面/远程会话里必然失败，这时调用方回退打印地址，不把失败当登录失败。
    /// </summary>
    private static bool TryOpenBrowser(string url)
    {
        if (Environment.GetEnvironmentVariable("FT_NO_BROWSER") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("SSH_CONNECTION") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("SSH_TTY") is { Length: > 0 })
            return false;

        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return process is not null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException
            or FileNotFoundException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static async Task ShareAsync(CloudPeerPorts client, int port, CancellationToken token)
    {
        bool? last = null;
        await client.PublishAsync(port, online =>
        {
            if (last == online)
                return;
            last = online;
            Console.WriteLine(online ? $"本机 TCP {port} 已共享，同账号设备可发现。" : "共享暂时中断，正在重试。");
        }, token);
    }

    private static async Task RunOnlineAsync(CloudPeerPorts client, Func<CancellationToken, Task> run, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var operation = run(lifetime.Token);
        var keepAlive = RefreshAsync();
        try { await await Task.WhenAny(operation, keepAlive); }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(operation, keepAlive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task RefreshAsync()
        {
            var cred = ReadCredential();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                try { await ListAsync(client, lifetime.Token); }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) { }
                if (cred is not null)
                {
                    try { await BeatAsync(cred.Portal, cred.Secret, cred.DeviceId, lifetime.Token); }
                    catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { }
                }
            }
        }
    }

    private static async Task<CloudPeerPort[]> ListAsync(CloudPeerPorts client, CancellationToken token)
    {
        try { return await client.ListAsync(token); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        { throw new IOException("账号登录已失效，请重新运行 login。", error); }
    }

    private static async Task RevokeAsync(Credential saved, CancellationToken token)
    {
        using var http = NewHttp(5);
        using var response = await PostAsync(http, saved.Portal, "/v1/pairing/logout",
            new JsonObject { ["token"] = saved.Secret }, token);
        response.EnsureSuccessStatusCode();
    }

    private static Credential? ReadCredential()
    {
        if (!File.Exists(CredentialPath))
            return null;
        using var json = JsonDocument.Parse(File.ReadAllBytes(CredentialPath));
        var entry = json.RootElement;
        return new Credential(RequireOrigin(Field(entry, "portal")), RequireOrigin(Field(entry, "agent")),
            Field(entry, "token") ?? throw new IOException("本机 P2P 登录凭据无效，请重新登录。"), Field(entry, "deviceId"));
    }

    /// <summary>
    /// 向门户回报一次在线心跳。只带接入令牌即可（门户按令牌→入网凭据→设备定位），
    /// 门户不可达或令牌失效时静默吞掉，不打断正在跑的隧道/组网。
    /// </summary>
    private static async Task BeatAsync(Uri portal, string access, string? deviceId, CancellationToken cancellation)
    {
        using var http = NewHttp(5);
        using var response = await PostAsync(http, portal, "/v1/devices/heartbeat",
            new JsonObject { ["token"] = access, ["deviceId"] = deviceId }, cancellation);
        // 404 = 设备/令牌已失效：下个周期再试即可，门户据此判离线，这里不抛异常打断前台。
        if (response.IsSuccessStatusCode)
            return;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, Uri origin, string path, JsonObject body, CancellationToken token) =>
        http.PostAsync(new Uri(origin, path), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);

    private static HttpClient NewHttp(int seconds = 10) => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(seconds) };

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
    }

    private static Uri RequireOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0
            ? uri : throw new IOException("门户和节点地址必须是有效的 HTTPS 源地址。");

    private static string? Field(JsonElement entry, string property) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryPort(string value, out int port) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and <= 65535;

    private static CloudPeerPort? ParseTarget(string target)
    {
        var separator = target.IndexOf(':');
        return separator is > 0 and <= 64 && TryPort(target[(separator + 1)..], out var port)
            && target[..separator].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? new CloudPeerPort(target[..separator], port) : null;
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    private sealed record Credential(Uri Portal, Uri Agent, string Secret, string? DeviceId = null);
}
