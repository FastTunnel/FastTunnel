using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FastTunnel.Core.Config;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow : Window
{
    // 门户地址默认是官方 SaaS，自托管与本机验证用 FT_CONTROL_ORIGIN 指到别的门户。
    private static readonly string ApiOrigin = Environment.GetEnvironmentVariable("FT_CONTROL_ORIGIN") is { Length: > 0 } origin
        ? origin.TrimEnd('/')
        : "https://ft.datawalk.cn";
    private static readonly HttpClient Api = new();
    private readonly SuiDaoServer agent = new() { ServerAddr = "agent.ft.datawalk.cn", ServerPort = 443 };
    private string? savedToken;
    private string? savedAccount;
    private TunnelSession? session;
    private bool stopping;
    private bool closeOnStop;
    private string? failure;
    private string? pairingLink;
    private string? pairingMessage;
    private CancellationTokenSource? pairingLoop;
    private bool configuredByServer;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            savedToken = CredentialStore.Read();
            savedAccount = CredentialStore.ReadAccount();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            pairingMessage = "读取已保存的令牌失败，请重新登录。";
        }
        // 身份标签只影响提示文案，读不到就退回不报身份，不能让一次 IO 失败把已保存的令牌判成没登录。
        try
        {
            savedAccount = CredentialStore.ReadAccount();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        Opened += OnWindowOpened;
        UpdateControls();
    }

    /// <summary>
    /// 窗口一出来就向门户要这个工作空间的发布配置，拿到端口直接开始转发：
    /// 用户在这里要做的只有「登录」，端口是门户里的服务端配置，不是要在电脑上判断的事。
    /// </summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (savedToken is not { Length: > 0 } token || session is not null)
            return;

        var profile = await ReadProfileAsync(token);
        if (profile is null)
        {
            // 门户没答上来（离线、版本旧、令牌被撤销）时不自动开隧道，但界面要交代为什么停在手工模式。
            SetStatus("未启动", "没能读到门户的端口配置。可以手填端口点「启动」，或在门户「快速上手」里保存端口。");
            UpdateControls();
            return;
        }
        ApplyProfile(profile, token);
    }

    private sealed record TunnelProfile(string? Workspace, int? Port);

    /// <summary>
    /// 门户字段由服务端版本决定，缺字段与 null 都按「没配置」处理：
    /// JsonElement 对 null 调 TryGetInt32 会直接抛，不判 ValueKind 会让客户端一打开就崩。
    /// </summary>
    private static TunnelProfile ReadProfile(JsonElement root)
    {
        var workspace = root.TryGetProperty("workspace", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;
        int? port = root.TryGetProperty("port", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number is >= 1 and <= 65535
            ? number
            : null;
        return new TunnelProfile(workspace, port);
    }

    private static async Task<TunnelProfile?> ReadProfileAsync(string token)
    {
        try
        {
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/tunnel-access/config", new { token });
            if (!response.IsSuccessStatusCode)
                return null;
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return ReadProfile(payload.RootElement);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>配对兑换与服务端配置共用这一条：身份与端口都写进界面，端口存在就直接开跑。</summary>
    private void ApplyProfile(TunnelProfile profile, string token)
    {
        var name = profile.Workspace?.Trim();
        if (!string.Equals(name, savedAccount, StringComparison.Ordinal))
        {
            // 换工作空间重新配对时旧身份必须一起走，留着它比不显示更容易把人带错门户。
            savedAccount = string.IsNullOrEmpty(name) ? null : name;
            try
            {
                CredentialStore.SaveAccount(savedAccount);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        configuredByServer = profile.Port is not null;
        if (configuredByServer)
            PortBox.Text = profile.Port!.Value.ToString(CultureInfo.InvariantCulture);
        UpdateControls();
        if (configuredByServer)
            Start(token);
    }

    private void InputChanged(object? sender, TextChangedEventArgs e)
    {
        // XAML can raise TextChanged before all named controls are assigned.
        if (SignInButton is not null)
            UpdateControls();
    }

    private bool TryGetPort(out int port) =>
        int.TryParse(PortBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    private void UpdateControls()
    {
        var running = session is not null;
        var pairing = pairingLoop is not null;
        SignInButton.Content = savedToken is null ? "登录" : "重新登录";
        SignInButton.IsEnabled = !pairing;
        AccountHint.Text = savedToken is null
            ? "用浏览器登录门户，接入令牌会自动保存到这台电脑。"
            : string.IsNullOrWhiteSpace(savedAccount)
                ? "已登录，接入令牌保存在这台电脑上。"
                : $"已登录为「{savedAccount}」，接入令牌保存在这台电脑上。";
        PairingWait.IsVisible = pairingMessage is not null;
        PairingStatus.Text = pairingMessage;
        CopyLinkButton.IsVisible = pairing && pairingLink is not null;
        PortBox.IsEnabled = !running;
        PortHint.Text = configuredByServer
            ? "端口取自门户里的服务端配置，改这里只影响这台电脑上的一次发布。"
            : "在门户「快速上手」里保存本地端口后，客户端一打开就会自动发布。";
        StartButton.IsVisible = !running;
        StartButton.IsEnabled = !pairing && savedToken is not null && TryGetPort(out _);
        StopButton.IsVisible = running;
        StopButton.IsEnabled = !stopping;
        StopButton.Content = stopping ? "停止中…" : "停止";
        if (!running)
            LocalSiteNote.IsVisible = false;
    }

    private static bool TryOpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private async void SignIn(object? sender, RoutedEventArgs e)
    {
        if (pairingLoop is not null || session is not null)
            return;

        pairingLink = null;
        pairingMessage = "正在向门户申请一次性配对码…";
        UpdateControls();

        string pairing;
        string verifyUrl;
        int expiresIn;
        try
        {
            using var response = await Api.PostAsync($"{ApiOrigin}/v1/pairing/start", new StringContent("{}", Encoding.UTF8, "application/json"));
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            pairing = payload.RootElement.GetProperty("pairing").GetString() ?? string.Empty;
            verifyUrl = payload.RootElement.GetProperty("verifyUrl").GetString() ?? string.Empty;
            expiresIn = payload.RootElement.GetProperty("expiresIn").GetInt32();
            if (pairing.Length == 0 || verifyUrl.Length == 0)
                throw new HttpRequestException("门户没有返回配对信息");
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound)
        {
            // 门户答了但没这个接口，说明线上版本还没带上桌面登录，和断网是两件事。
            pairingMessage = "当前门户还不支持桌面登录，请把门户更新到最新版本后再试。";
            UpdateControls();
            return;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException)
        {
            pairingMessage = "无法连接门户，请稍后重新点登录。";
            UpdateControls();
            return;
        }

        pairingLink = verifyUrl;
        pairingMessage = TryOpenBrowser(verifyUrl)
            ? "已在浏览器里打开门户，点「确认登录」后这里会自动完成。"
            : "浏览器没能自动打开。点「复制登录链接」，粘贴到浏览器地址栏里再确认。";
        var cancellation = new CancellationTokenSource();
        pairingLoop = cancellation;
        UpdateControls();
        await PollPairingAsync(pairing, cancellation, TimeSpan.FromSeconds(expiresIn));
    }

    /// <summary>
    /// 每两秒问一次门户是否已在浏览器里确认。网络抖动继续等，配对过期或门户不再认这条配对码就停手，
    /// 因为那时只有用户在客户端重新点登录才能拿到新的配对码。
    /// </summary>
    private async Task PollPairingAsync(string pairing, CancellationTokenSource cancellation, TimeSpan lifetime)
    {
        var deadline = DateTime.UtcNow + lifetime;
        var profile = (TunnelProfile?)null;
        var token = (string?)null;
        var outcome = "expired";
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellation.Token);
                using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/poll", new { pairing }, cancellation.Token);
                if (response.StatusCode == HttpStatusCode.Accepted)
                    continue;
                if (!response.IsSuccessStatusCode)
                    break;
                using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation.Token));
                token = payload.RootElement.GetProperty("token").GetString();
                // 旧门户不回这两个字段，登录仍然成功，只是少一行身份提示、端口要自己填。
                profile = ReadProfile(payload.RootElement);
                outcome = "approved";
                break;
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException)
        {
            outcome = "network";
        }

        if (ReferenceEquals(pairingLoop, cancellation))
        {
            pairingLoop = null;
            pairingLink = null;
            FinishPairing(outcome, token, profile);
        }
        cancellation.Dispose();
    }

    private void FinishPairing(string outcome, string? token, TunnelProfile? profile)
    {
        if (outcome == "approved" && token is not null)
        {
            savedToken = token;
            pairingMessage = null;
            try
            {
                CredentialStore.Save(token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                pairingMessage = "登录成功，但无法保存到这台电脑，下次还要重新登录。";
            }
            UpdateControls();
            ApplyProfile(profile ?? new TunnelProfile(null, null), token);
            return;
        }
        if (outcome == "cancelled")
        {
            pairingMessage = null;
            UpdateControls();
            return;
        }
        pairingMessage = outcome switch
        {
            "network" => "无法连接门户，请检查网络后重新点登录。",
            _ => "配对已超时，请重新点登录。",
        };
        UpdateControls();
    }

    private async void CopySignInLink(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || pairingLink is not { Length: > 0 } link)
            return;
        try
        {
            await Clipboard.SetTextAsync(link);
            pairingMessage = "登录链接已复制，粘贴到浏览器地址栏后点「确认登录」。";
        }
        catch
        {
            pairingMessage = "无法自动复制，请在门户里手动复制登录链接。";
        }
        UpdateControls();
    }

    private void StartPublishing(object? sender, RoutedEventArgs e)
    {
        if (savedToken is { Length: > 0 } token)
            Start(token);
    }

    /// <summary>启动不再要求先探一次本地端口：门户配好端口就开跑，本地网站稍后起也能立刻被访问。</summary>
    private void Start(string token)
    {
        if (session is not null || !TryGetPort(out var port))
            return;

        failure = null;
        var current = new TunnelSession(token, port, agent);
        session = current;
        current.Published += address => OnSession(current, () => ShowPublishedAddress(address));
        current.Disconnected += () => OnSession(current, () => SetStatus("正在重连", "与节点的连接已断开，正在重新连接。"));
        current.ConnectionFailed += () => OnSession(current, () => SetStatus("正在重试", "暂时无法连接节点，请检查网络。"));
        current.Rejected += reason => OnSession(current, () =>
        {
            failure = reason.Contains("Token", StringComparison.OrdinalIgnoreCase)
                ? "节点拒绝了令牌，请重新登录后再试。"
                : reason;
            StopSession();
        });
        SetStatus("正在连接", "正在向节点申请公网地址。");
        UpdateControls();
        _ = WatchLocalSiteAsync(current, port);
        _ = RunSessionAsync(current);
    }

    private async Task RunSessionAsync(TunnelSession current)
    {
        try
        {
            await current.RunAsync();
        }
        catch (Exception)
        {
            failure = "客户端连接意外结束，请重试。";
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(session, current))
                    session = null;
                stopping = false;
                SetStatus(failure is null ? "已停止" : "启动失败", failure ?? "公网转发已停止。");
                UpdateControls();
                current.Dispose();
                if (closeOnStop)
                    Close();
            });
        }
    }

    /// <summary>
    /// 每五秒看一眼本地端口有没有网站在监听，只改那一行提示。转发的登记不依赖它，
    /// 所以网站起起来的瞬间公网地址就能用，不需要用户在客户端里再点一次。
    /// </summary>
    private async Task WatchLocalSiteAsync(TunnelSession current, int port)
    {
        while (ReferenceEquals(session, current))
        {
            var listening = await IsSiteListeningAsync(port);
            if (!ReferenceEquals(session, current))
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(session, current))
                    return;
                LocalSiteNote.IsVisible = !listening;
                LocalSiteNote.Text = $"本机 127.0.0.1:{port} 还没有网站在监听，公网地址会打不开；把网站起起来就立刻恢复。";
            });
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<bool> IsSiteListeningAsync(int port)
    {
        try
        {
            using var probe = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await probe.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return true;
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private void OnSession(TunnelSession current, Action update) => Dispatcher.UIThread.Post(() =>
    {
        if (ReferenceEquals(session, current) && !stopping)
            update();
    });

    private void ShowPublishedAddress(Uri address)
        => SetStatus("已启动", "复制下面的地址即可分享。公网访问要求该域名的 HTTPS 证书已就绪。", address.AbsoluteUri);

    private void StopPublishing(object? sender, RoutedEventArgs e) => StopSession();

    private void StopSession()
    {
        if (session is null || stopping)
            return;
        stopping = true;
        SetStatus("正在停止", "正在断开客户端。");
        UpdateControls();
        session.Stop();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        pairingLoop?.Cancel();
        if (!e.Cancel && session is not null)
        {
            e.Cancel = true;
            closeOnStop = true;
            StopSession();
        }
    }

    private async void CopyUrl(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || UrlBox.Text is not { Length: > 0 } address)
            return;
        try
        {
            await Clipboard.SetTextAsync(address);
            if (UrlBox.Text == address)
                StatusDetail.Text = "已复制公网地址。";
        }
        catch (Exception)
        {
            if (UrlBox.Text == address)
                StatusDetail.Text = "无法自动复制，请选中地址手动复制。";
        }
    }

    private void SetStatus(string status, string detail, string? url = null)
    {
        StatusText.Text = status;
        StatusDetail.Text = detail;
        UrlBox.Text = url;
        PublicAddress.IsVisible = url is not null;
    }
}
