using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Logging.Abstractions;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow : Window
{
    // 门户地址默认是官方 SaaS，自托管与本机验证用 FT_CONTROL_ORIGIN 指到别的门户。
    private static readonly string ApiOrigin = Environment.GetEnvironmentVariable("FT_CONTROL_ORIGIN") is { Length: > 0 } origin
        ? origin.TrimEnd('/')
        : "https://ft.datawalk.cn";
    private static readonly HttpClient Api = new();
    private readonly SuiDaoServer agent = new() { ServerAddr = "agent.ft.datawalk.cn", ServerPort = 443 };
    private readonly List<TunnelRow> rows = [];
    private readonly Dictionary<int, Uri> published = [];
    private readonly List<string> skips = [];
    private string? savedToken;
    private string? savedAccount;
    private TunnelSession? session;
    private bool stopping;
    private bool closeOnStop;
    private bool closing;
    private bool waitingForMeshExit;
    private string? failure;
    private string? pairingLink;
    private string? pairingMessage;
    private CancellationTokenSource? pairingLoop;
    private CancellationTokenSource? meshLifetime;
    private Task meshTask = Task.CompletedTask;
    private HostOption[] hosts = [];
    private string? rootDomain;
    private string? reservedLabel;
    private int settled;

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

        foreach (var draft in TunnelStore.Read())
            rows.Add(new TunnelRow(draft));
        if (rows.Count == 0)
            rows.Add(new TunnelRow(new TunnelDraft(null, 3000)));
        RebuildRows();
        Opened += OnWindowOpened;
        UpdateControls();
    }

    /// <summary>
    /// 窗口一出来就问门户要这个工作空间预留的域名，把可选落点填进下拉框。
    /// 域名归服务端管，本机端口归这台电脑定（等同于命令行的 <c>http &lt;本地端口&gt;</c>），
    /// 所以这里只报落点，不替用户决定要转发哪个端口。
    /// </summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (savedToken is not { Length: > 0 } token)
            return;

        while (!closing && savedToken == token)
        {
            var (profile, unauthorized) = await ReadProfileAsync(token);
            if (closing || savedToken != token)
                return;
            if (profile is not null)
            {
                ApplyProfile(profile);
                StartMesh(token, profile);
                return;
            }
            MeshStatus.IsVisible = true;
            MeshStatus.Text = unauthorized ? "登录已失效，请重新登录。" : "暂时无法连接门户，正在重试加入个人私网。";
            if (unauthorized)
                return;
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }

    private sealed record TunnelProfile(string? Workspace, string? Root, string[] Hosts, string? Reserved,
        string? AgentUrl = null, bool Mesh = false);

    /// <summary>公网下拉项：<see cref="Display"/> 给人看，<see cref="Label"/> 才是发给节点的子域名标签。</summary>
    private sealed record HostOption(string Label, string? Root)
    {
        public override string ToString() => string.IsNullOrEmpty(Label)
            ? "（未预留域名）"
            : Root is { Length: > 0 } root ? $"{Label}.{root}" : Label;
    }

    /// <summary>
    /// 门户字段由服务端版本决定，缺字段与 null 都按「没配好」处理：
    /// JsonElement 对 null 调取值会直接抛，不判 ValueKind 会让客户端一打开就崩。
    /// </summary>
    private static TunnelProfile ReadProfile(JsonElement root)
    {
        var workspace = ReadString(root, "workspace");
        var platformRoot = ReadString(root, "root");
        var reserved = ReadString(root, "reserved");
        var labels = root.TryGetProperty("hosts", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(h => h.ValueKind == JsonValueKind.String).Select(h => h.GetString()!).ToArray()
            : [];
        // 旧门户只回 domain（完整域名），这里当一条预留域名用，别让老版门户把客户端判成没登录。
        if (labels.Length == 0 && ReadString(root, "domain") is { } legacy)
        {
            labels = [legacy];
            reserved ??= legacy;
        }
        return new TunnelProfile(workspace, platformRoot, labels, reserved, ReadString(root, "agentUrl"),
            root.TryGetProperty("mesh", out var mesh) && mesh.ValueKind == JsonValueKind.True);
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<(TunnelProfile? Profile, bool Unauthorized)> ReadProfileAsync(string token)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/tunnel-access/config", new { token }, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return (null, response.StatusCode == HttpStatusCode.Unauthorized);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return (ReadProfile(payload.RootElement), false);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException or OperationCanceledException)
        {
            return (null, false);
        }
    }

    /// <summary>配对兑换与打开时的配置读取共用这一条：身份与可选域名都写进界面。</summary>
    private void ApplyProfile(TunnelProfile profile)
    {
        if (Uri.TryCreate(profile.AgentUrl, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps
            && address.UserInfo.Length == 0 && address.PathAndQuery == "/" && address.Fragment.Length == 0)
        {
            agent.ServerAddr = address.IdnHost;
            agent.ServerPort = address.Port;
        }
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
        var reserved = profile.Reserved?.Trim();
        reservedLabel = string.IsNullOrEmpty(reserved) ? null : reserved;
        rootDomain = profile.Root?.Trim();
        hosts = [.. profile.Hosts.Select(label => new HostOption(label, rootDomain))];
        if (hosts.Length == 0)
            hosts = [new HostOption(string.Empty, rootDomain)];
        RebuildRows();
        UpdateControls();
    }

    private void InputChanged(object? sender, TextChangedEventArgs e)
    {
        // XAML can raise TextChanged before all named controls are assigned.
        if (StartButton is not null)
        {
            SaveRows();
            UpdateControls();
        }
    }

    private void HostChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (StartButton is null)
            return;
        SaveRows();
        UpdateControls();
    }

    private bool TryGetPort(TextBox box, out int port) =>
        int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    /// <summary>当前界面上的隧道清单（含还没填完整的行），用于落盘。</summary>
    private List<TunnelDraft> CurrentDrafts() =>
        [.. rows.Select(row => new TunnelDraft(row.Host.SelectedItem is HostOption option && option.Label.Length > 0 ? option.Label : reservedLabel,
            TryGetPort(row.PortBox, out var port) ? port : 0))];

    /// <summary>能真正发布的行：端口填全、且不和其它行撞同一个本机端口。</summary>
    private List<TunnelDraft> ReadyDrafts()
    {
        var seen = new HashSet<int>();
        return [.. rows.Select(row => (row, port: TryGetPort(row.PortBox, out var p) ? p : 0))
            .Where(x => x.port > 0 && seen.Add(x.port)).Select(x => new TunnelDraft(
                x.row.Host.SelectedItem is HostOption option && option.Label.Length > 0 ? option.Label : reservedLabel, x.port))];
    }

    private void SaveRows()
    {
        try
        {
            TunnelStore.Save(CurrentDrafts());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 清单存不下去不影响这次发布，下次打开要重填而已。
        }
    }

    private void RebuildRows()
    {
        TunnelList.Children.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var host = new ComboBox
            {
                ItemsSource = hosts,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            host.SelectionChanged += HostChanged;
            var port = new TextBox
            {
                Text = row.Port > 0 ? row.Port.ToString(CultureInfo.InvariantCulture) : string.Empty,
                MaxLength = 5,
                Watermark = "3000",
            };
            port.SetValue(AutomationProperties.NameProperty, $"本机端口 {i + 1}");
            port.TextChanged += InputChanged;
            var remove = new Button { Content = "✕", IsVisible = rows.Count > 1, HorizontalAlignment = HorizontalAlignment.Center };
            remove.Classes.Add("row");
            ToolTip.SetTip(remove, "删除这条隧道");
            var index = i;
            remove.Click += (_, _) => RemoveTunnel(index);

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,104,34"), ColumnSpacing = 8 };
            grid.Children.Add(host);
            Grid.SetColumn(port, 1);
            grid.Children.Add(port);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);

            row.Host = host;
            row.PortBox = port;
            TunnelList.Children.Add(grid);
        }
        SelectRows();
    }

    private void SelectRows()
    {
        foreach (var row in rows)
        {
            if (row.Host is null)
                continue;
            var label = row.Label?.Trim();
            row.Host.SelectedItem = hosts.FirstOrDefault(h => string.Equals(h.Label, label, StringComparison.OrdinalIgnoreCase))
                ?? (string.IsNullOrEmpty(label) ? null : new HostOption(label, rootDomain))
                ?? hosts.FirstOrDefault(h => string.Equals(h.Label, reservedLabel, StringComparison.OrdinalIgnoreCase))
                ?? hosts.FirstOrDefault();
        }
    }

    private void AddTunnel(object? sender, RoutedEventArgs e)
    {
        if (session is not null)
            return;
        var used = new HashSet<string>(rows.Select(r => r.Label ?? string.Empty), StringComparer.OrdinalIgnoreCase);
        var free = hosts.FirstOrDefault(h => h.Label.Length > 0 && !used.Contains(h.Label));
        rows.Add(new TunnelRow(new TunnelDraft(free?.Label is { Length: > 0 } label ? label : reservedLabel, 0)));
        RebuildRows();
        SaveRows();
        UpdateControls();
    }

    private void RemoveTunnel(int index)
    {
        if (session is not null || rows.Count <= 1 || index < 0 || index >= rows.Count)
            return;
        rows.RemoveAt(index);
        RebuildRows();
        SaveRows();
        UpdateControls();
    }

    private void UpdateControls()
    {
        var running = session is not null;
        var pairing = pairingLoop is not null;
        SignInButton.Content = savedToken is null ? "登录" : "重新登录";
        SignInButton.IsEnabled = !pairing && !running;
        SignOutButton.IsVisible = savedToken is not null;
        SignOutButton.IsEnabled = !pairing && !running;
        MeshPermissionButton.IsEnabled = !pairing && !running;
        AccountHint.Text = savedToken is null
            ? "用浏览器登录门户，接入令牌会自动保存到这台电脑。"
            : string.IsNullOrWhiteSpace(savedAccount)
                ? "已登录，接入令牌保存在这台电脑上。"
                : $"已登录为「{savedAccount}」，接入令牌保存在这台电脑上。";
        PairingWait.IsVisible = pairingMessage is not null;
        PairingStatus.Text = pairingMessage;
        CopyLinkButton.IsVisible = pairing && pairingLink is not null;
        AddTunnelButton.IsEnabled = !running;
        foreach (var row in rows)
        {
            if (row.Host is { } host)
                host.IsEnabled = !running;
            if (row.PortBox is { } port)
                port.IsEnabled = !running;
        }
        PortHint.Text = hosts.Any(h => h.Label.Length > 0)
            ? $"端口是这台电脑上网站正在监听的端口，等同命令行的 http <本地端口>；域名由门户预留，要更多落点就去门户「域名」里加。"
            : "门户还没给这个工作空间预留域名，发布前先把它加到门户「域名」里；本机端口填网站正在监听的即可。";
        StartButton.IsVisible = !running;
        StartButton.IsEnabled = !pairing && savedToken is not null && ReadyDrafts().Count > 0;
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
            using var certificate = CredentialStore.MeshCertificate();
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/start",
                new { fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256) });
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
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException
            or IOException or UnauthorizedAccessException or CryptographicException)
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
            using var certificate = CredentialStore.MeshCertificate();
            using var key = certificate.GetECDsaPrivateKey()!;
            var request = new
            {
                pairing, certificate = Convert.ToBase64String(certificate.RawData),
                proof = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(pairing), HashAlgorithmName.SHA256)),
            };
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellation.Token);
                using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/poll", request, cancellation.Token);
                if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict)
                    continue;
                if (!response.IsSuccessStatusCode)
                    break;
                using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation.Token));
                token = payload.RootElement.GetProperty("token").GetString();
                // 旧门户不回这些字段，登录仍然成功，只是少一行身份提示、域名要自己填。
                profile = ReadProfile(payload.RootElement);
                outcome = "approved";
                break;
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException
            or IOException or UnauthorizedAccessException or CryptographicException)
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
            var previous = savedToken;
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
            profile ??= new TunnelProfile(null, null, [], null);
            ApplyProfile(profile);
            StartMesh(token, profile);
            if (previous is not null && previous != token)
                _ = RevokeDeviceAsync(previous);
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

    private void StartMesh(string token, TunnelProfile profile)
    {
        StartPeerPorts(token, profile.Mesh);
        meshLifetime?.Cancel();
        var previous = meshTask;
        meshLifetime = profile.Mesh ? new CancellationTokenSource() : null;
        MeshPermissionButton.IsVisible = false;
        MeshStatus.IsVisible = true;
        MeshStatus.Text = profile.Mesh ? "正在加入个人私网…" : "此登录凭据未开通个人私网，可重新登录升级凭据。";
        if (meshLifetime is { } lifetime)
        {
            var config = new DefaultClientConfig
            {
                Server = new SuiDaoServer { ServerAddr = agent.ServerAddr, ServerPort = agent.ServerPort },
                Token = token,
                P2P = new PeerOptions { EnableL3 = true, L3Dns = true, L3Interface = CloudMeshClient.InterfaceName },
            };
            meshTask = RunMeshAsync(previous, config, lifetime);
        }
    }

    private async Task RunMeshAsync(Task previous, DefaultClientConfig config, CancellationTokenSource lifetime)
    {
        void Report(string message, bool needsPermission = false) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(meshLifetime, lifetime))
            {
                MeshStatus.Text = message;
                MeshPermissionButton.IsVisible = needsPermission && CanElevateMesh();
            }
        });

        try
        {
            await previous;
            lifetime.Token.ThrowIfCancellationRequested();
            await Task.Run(async () =>
            {
                using var certificate = CredentialStore.MeshCertificate();
                await CloudMeshClient.RunAsync(new TunnelSession.ClientOptions(config), certificate, (roster, error) =>
                {
                    if (error is not null)
                    {
                        Report(error, needsPermission: roster is not null);
                        return;
                    }
                    var own = Array.Find(roster!.Peers, entry => entry.Id == roster.Self)!;
                    var peers = roster.Peers.Where(entry => entry.Id != roster.Self)
                        .Select(entry => $"{entry.Name}.ft  {entry.Ip}").ToArray();
                    Report($"本机 {own.Name}.ft  {own.Ip}\n" + (peers.Length == 0 ? "暂无其他在线设备" : string.Join('\n', peers)));
                }, NullLoggerFactory.Instance, lifetime.Token);
            }, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Report("个人私网暂时无法启动。");
        }
        finally
        {
            // Cancellation and disposal are both serialized by the UI dispatcher.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(meshLifetime, lifetime))
                    meshLifetime = null;
                lifetime.Dispose();
            });
        }
    }

    private async void SignOut(object? sender, RoutedEventArgs e)
    {
        if (savedToken is not { } token || session is not null)
            return;
        try
        {
            CredentialStore.ForgetToken();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MeshStatus.IsVisible = true;
            MeshStatus.Text = "无法清除本机登录凭据，请重试。";
            return;
        }
        savedToken = null;
        StopPeerPorts();
        meshLifetime?.Cancel();
        meshLifetime = null;
        MeshStatus.IsVisible = false;
        MeshPermissionButton.IsVisible = false;
        ApplyProfile(new TunnelProfile(null, null, [], null));
        UpdateControls();
        if (!await RevokeDeviceAsync(token) && savedToken is null)
        {
            MeshStatus.IsVisible = true;
            MeshStatus.Text = "已退出本机。暂时无法连接门户撤销设备令牌。";
        }
    }

    private static bool CanElevateMesh()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is null
            || !File.Exists(Path.Combine(AppContext.BaseDirectory, "wintun.dll")))
            return false;
        using var identity = WindowsIdentity.GetCurrent();
        return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void GrantMeshPermission(object? sender, RoutedEventArgs e)
    {
        if (session is not null || !CanElevateMesh())
            return;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (Win32Exception)
        {
            MeshStatus.Text = "未取得管理员权限。允许创建虚拟网卡后即可加入个人私网。";
        }
    }

    private static async Task<bool> RevokeDeviceAsync(string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/logout", new { token }, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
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

    /// <summary>一条控制连接发布全部隧道：节点按端口回执，界面按端口认领地址。</summary>
    private void Start(string token)
    {
        var drafts = ReadyDrafts();
        if (session is not null || drafts.Count == 0)
            return;

        failure = null;
        published.Clear();
        skips.Clear();
        settled = 0;
        AddressList.Children.Clear();
        var current = new TunnelSession(token, drafts, agent);
        session = current;
        current.Published += (draft, address) => OnSession(current, () => ShowPublishedAddress(draft, address, current));
        current.Skipped += reason => OnSession(current, () => NoteSkipped(reason, current));
        current.Disconnected += () => OnSession(current, () => SetStatus("正在重连", "与节点的连接已断开，正在重新连接。"));
        current.ConnectionFailed += () => OnSession(current, () => SetStatus("正在重试", "暂时无法连接节点，请检查网络。"));
        current.Rejected += reason => OnSession(current, () =>
        {
            failure = reason.Contains("Token", StringComparison.OrdinalIgnoreCase)
                ? "节点拒绝了令牌，请重新登录后再试。"
                : reason;
            StopSession();
        });
        SetStatus("正在连接", $"正在向节点申请 {drafts.Count} 条公网地址。");
        UpdateControls();
        _ = WatchLocalSitesAsync(current, [.. drafts.Select(d => d.Port)]);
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
                published.Clear();
                AddressList.Children.Clear();
                SetStatus(failure is null ? "已停止" : "启动失败", failure ?? "公网转发已停止。");
                UpdateControls();
                current.Dispose();
                if (closeOnStop)
                    Close();
            });
        }
    }

    /// <summary>
    /// 每五秒看一眼这些本机端口有没有服务在监听，只改那一行提示。转发的登记不依赖它，
    /// 所以网站起起来的瞬间公网地址就能用，不需要用户在客户端里再点一次。
    /// </summary>
    private async Task WatchLocalSitesAsync(TunnelSession current, int[] ports)
    {
        while (ReferenceEquals(session, current))
        {
            var idle = new List<int>();
            foreach (var port in ports)
            {
                if (!await IsSiteListeningAsync(port))
                    idle.Add(port);
            }
            if (!ReferenceEquals(session, current))
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(session, current))
                    return;
                LocalSiteNote.IsVisible = idle.Count > 0;
                LocalSiteNote.Text = idle.Count == 0
                    ? string.Empty
                    : $"本机 127.0.0.1:{string.Join("、127.0.0.1:", idle)} 还没有服务在监听，对应公网地址会打不开；把服务起起来就立刻恢复。";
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

    private void ShowPublishedAddress(TunnelDraft draft, Uri address, TunnelSession current)
    {
        settled++;
        published[draft.Port] = address;
        RebuildAddresses();
        RefreshRunningStatus(current);
    }

    private void NoteSkipped(string reason, TunnelSession current)
    {
        settled++;
        skips.Add(reason);
        // 一条都没登记上还继续等，界面会永远停在「正在连接」；全部回执都到齐了才判定。
        if (settled >= current.Expected && published.Count == 0)
        {
            failure = $"节点没有接受任何一条转发：{string.Join("；", skips)}";
            StopSession();
            return;
        }
        RefreshRunningStatus(current);
    }

    private void RefreshRunningStatus(TunnelSession current)
    {
        if (published.Count == 0)
        {
            SetStatus("正在连接", $"正在向节点申请 {current.Expected} 条公网地址。");
            return;
        }
        var waiting = settled < current.Expected ? "，其余还在申请。" : skips.Count > 0 ? $"，其中 {skips.Count} 条没被接受。" : "。";
        SetStatus("已启动", $"已发布 {published.Count} 条地址，复制下面的地址即可分享{waiting}公网访问要求该域名的 HTTPS 证书已就绪。");
    }

    private void RebuildAddresses()
    {
        AddressList.Children.Clear();
        foreach (var (port, address) in published.OrderBy(p => p.Key))
        {
            var link = new SelectableTextBlock
            {
                Text = address.AbsoluteUri,
                FontSize = 13,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var note = new TextBlock
            {
                Text = $"→ 本机 127.0.0.1:{port}",
                FontSize = 12,
                Foreground = Avalonia.Media.Brushes.SlateGray,
                Margin = new Thickness(0, 1, 0, 0),
            };
            var copy = new Button
            {
                Content = "复制",
                Tag = address.AbsoluteUri,
                VerticalAlignment = VerticalAlignment.Center,
            };
            copy.Classes.Add("action");
            copy.Click += CopyUrl;

            var body = new StackPanel { Spacing = 2 };
            body.Children.Add(link);
            body.Children.Add(note);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 7 };
            grid.Children.Add(body);
            Grid.SetColumn(copy, 1);
            grid.Children.Add(copy);
            AddressList.Children.Add(grid);
        }
    }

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
        if (e.Cancel)
            return;

        closing = true;
        pairingLoop?.Cancel();
        meshLifetime?.Cancel();
        var portsStopped = StopPeerPorts();
        if (session is not null)
        {
            e.Cancel = true;
            closeOnStop = true;
            StopSession();
            return;
        }
        if (!meshTask.IsCompleted || !portsStopped.IsCompleted)
        {
            e.Cancel = true;
            if (!waitingForMeshExit)
            {
                waitingForMeshExit = true;
                _ = CloseAfterMeshAsync(portsStopped);
            }
        }
    }

    private async Task CloseAfterMeshAsync(Task portsStopped)
    {
        await Task.WhenAll(meshTask, portsStopped);
        Close();
    }

    private async void CopyUrl(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || (sender as Button)?.Tag is not string address)
            return;
        var button = sender as Button;
        try
        {
            await Clipboard.SetTextAsync(address);
            if (button is not null && Equals(button.Tag, address))
                button.Content = "已复制";
        }
        catch (Exception)
        {
            if (button is not null && Equals(button.Tag, address))
                SetStatus(StatusText.Text, "无法自动复制，请选中地址手动复制。");
        }
    }

    private void SetStatus(string status, string detail)
    {
        StatusText.Text = status;
        StatusDetail.Text = detail;
    }

    /// <summary>一行隧道：下拉框选门户预留的域名，文本框填本机端口。</summary>
    private sealed class TunnelRow
    {
        public TunnelRow(TunnelDraft draft)
        {
            Label = draft.Label;
            Port = draft.Port;
        }

        public string? Label { get; }
        public int Port { get; }
        public ComboBox? Host { get; set; }
        public TextBox? PortBox { get; set; }
    }
}
