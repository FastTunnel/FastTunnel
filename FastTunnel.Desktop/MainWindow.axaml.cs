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
    private const string ApiOrigin = "https://ft.datawalk.cn";
    private static readonly HttpClient Api = new();
    private readonly SuiDaoServer agent = new() { ServerAddr = "agent.ft.datawalk.cn", ServerPort = 443 };
    private string? savedToken;
    private string? savedAccount;
    private TunnelSession? session;
    private bool checking;
    private bool stopping;
    private bool closeOnStop;
    private string? failure;
    private string? pairingLink;
    private string? pairingMessage;
    private CancellationTokenSource? pairingLoop;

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
        UpdateControls();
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
        PortBox.IsEnabled = !checking && !running;
        StartButton.IsVisible = !running;
        StartButton.IsEnabled = !checking && !pairing && savedToken is not null && TryGetPort(out _);
        StartButton.Content = checking ? "检查中…" : "启动";
        StopButton.IsVisible = running;
        StopButton.IsEnabled = !stopping;
        StopButton.Content = stopping ? "停止中…" : "停止";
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
        var token = (string?)null;
        var workspace = (string?)null;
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
                // 旧门户不回这个字段，登录仍然成功，只是少一行身份提示。
                workspace = payload.RootElement.TryGetProperty("workspace", out var name) ? name.GetString() : null;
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
            FinishPairing(outcome, token, workspace);
        }
        cancellation.Dispose();
    }

    private void FinishPairing(string outcome, string? token, string? workspace)
    {
        if (outcome == "approved" && token is not null)
        {
            savedToken = token;
            savedAccount = workspace?.Trim();
            pairingMessage = null;
            try
            {
                CredentialStore.Save(token);
                CredentialStore.SaveAccount(savedAccount);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                pairingMessage = "登录成功，但无法保存到这台电脑，下次还要重新登录。";
            }
        }
        else if (outcome == "cancelled")
        {
            pairingMessage = null;
        }
        else
        {
            pairingMessage = outcome switch
            {
                "network" => "无法连接门户，请检查网络后重新点登录。",
                _ => "配对已超时，请重新点登录。",
            };
        }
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

    private async void StartPublishing(object? sender, RoutedEventArgs e)
    {
        var token = savedToken;
        if (session is not null || checking || token is null || !TryGetPort(out var port))
            return;

        checking = true;
        UpdateControls();
        SetStatus("检查本地服务", $"正在检查 127.0.0.1:{port}。");
        try
        {
            using var probe = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await probe.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException)
        {
            SetStatus("无法访问本地端口", $"请先启动网站，确认本机能打开 http://localhost:{port} 后再试。");
            return;
        }
        finally
        {
            checking = false;
            UpdateControls();
        }

        failure = null;
        using var current = new TunnelSession(token, port, agent);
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
            session = null;
            stopping = false;
            SetStatus(failure is null ? "已停止" : "启动失败", failure ?? "公网转发已停止。");
            UpdateControls();
            if (closeOnStop)
                Close();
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
