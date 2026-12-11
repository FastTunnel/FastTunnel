using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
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
using FastTunnel.Core.Models;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Logging.Abstractions;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow : Window
{
    // 门户地址默认是官方 SaaS，自托管与本机验证用 FT_CONTROL_ORIGIN 指到别的门户。
    private static readonly string ApiOrigin = Environment.GetEnvironmentVariable("FT_CONTROL_ORIGIN") is { Length: > 0 } origin
        ? origin.TrimEnd('/')
        : "https://fasttunnel.cn";
    private static readonly HttpClient Api = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };
    private readonly SuiDaoServer agent = new() { ServerAddr = "agent.fasttunnel.cn", ServerPort = 443 };
    private readonly List<TunnelRow> rows = [];
    private readonly Dictionary<(string Protocol, string Address), string> published = [];
    private string? savedToken;
    private string? savedAccount;
    private TunnelSession? session;
    private bool stopping;
    private bool restartSession;
    private bool sessionUsesAccount;
    private bool signingOut;
    private bool initializingPreferences = true;
    private DesktopPreferences preferences = DesktopPreferences.Read();
    private bool closeOnStop;
    private bool closing;
    private bool waitingForMeshExit;
    private string? failure;
    private string? signInUrl;
    private string? pairingMessage;
    private CancellationTokenSource? pairingLoop;
    private CancellationTokenSource? meshLifetime;
    private CancellationTokenSource? heartbeatLoop;
    private Task meshTask = Task.CompletedTask;
    private HostOption[] hosts = [];
    private string? rootDomain;
    private string? reservedLabel;
    private bool rebuildingRows;
    private bool profileReady;
    private bool profileRefreshing;
    private bool profileSupportsMesh;
    private int activeConnections;
    private int totalConnections;
    private string? mappingIssue;
    private TimeSpan? sessionLatency;

    public MainWindow()
    {
        InitializeComponent();
        DesktopVersionText.Text = $"客户端版本 {CurrentDesktopVersion}";
        CheckUpdateButton.IsEnabled = SupportsDesktopUpdates;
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
        LoadNode();
        ConnectionMode.SelectedIndex = preferences.SelfHosted ? 1 : 0;
        CloudPeerSwitch.IsChecked = preferences.CloudPeer;
        PeerListenPort.Text = FormatPort(preferences.PeerListenPort);
        CloudL3Switch.IsChecked = preferences.CloudL3;
        NodePeerSwitch.IsChecked = preferences.NodePeer;
        NodeL3Switch.IsChecked = preferences.NodeL3;
        ConfigSwitch.IsChecked = preferences.ConfigEnabled;
        UpdateConfigStatus();
        InitializeInstalledMesh();
        InitializeStartup();
        initializingPreferences = false;
        RebuildRows();
        Opened += OnWindowOpened;
        UpdateControls();
    }

    /// <summary>开机自启（--startup）时静默启动：不在桌面弹出主窗口，只在托盘待命。</summary>
    internal static bool LaunchedHidden =>
        Environment.GetCommandLineArgs().Contains("--startup", StringComparer.Ordinal);

    /// <summary>
    /// 生命周期会在框架初始化结束后无条件 Show 主窗口，所以静默启动只能把这次显示做成
    /// 看不见的一帧：不抢焦点、不进任务栏、整窗透明，等显示完成后收进托盘。
    /// </summary>
    internal void PrepareHiddenLaunch()
    {
        ShowActivated = false;
        ShowInTaskbar = false;
        Opacity = 0;
    }

    /// <summary>窗口一出来就问门户要这个工作空间预留的域名，把可选落点填进下拉框。</summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        Opened -= OnWindowOpened;
        MatchNativeTitleBarColors();
        if (LaunchedHidden)
            // ShowCore 先触发 Opened 再置 _shown，此刻调 Hide() 是空操作，得等本轮显示结束。
            Dispatcher.UIThread.Post(() =>
            {
                Opacity = 1;
                ShowInTaskbar = true;
                Hide();
            }, DispatcherPriority.Loaded);
        await RunLaunchLogicAsync();
    }

    private async Task RunLaunchLogicAsync()
    {
        if (TryRestoreL3WithElevation())
            return;
        _ = CheckForUpdatesAsync(quiet: true);
        ReconcileSession();
        ApplyPrivateOptions();
        if (savedToken is not { Length: > 0 } token)
        {
            if (ShouldOpenSignInOnLaunch())
                await SignInAsync();
            return;
        }

        StartHeartbeat();
        while (!closing && savedToken == token)
        {
            var (profile, unauthorized) = await ReadProfileAsync(token);
            if (closing || savedToken != token)
                return;
            if (profile is not null)
            {
                ApplyProfile(profile);
                ApplyPrivateOptions(restart: true);
                if (!SelfHosted && session is null)
                    ReconcileSession();
                return;
            }
            if (unauthorized)
            {
                pairingMessage = "登录已失效，请重新登录。";
                UpdateControls();
                if (ShouldOpenSignInOnLaunch())
                    await SignInAsync();
                return;
            }
            MeshStatusGroup.IsVisible = true;
            SetMeshStatus(CloudMeshView, "暂时无法连接门户，正在重试。");
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }

    private bool ShouldOpenSignInOnLaunch()
    {
        if (closing || SelfHosted || preferences.ConfigEnabled || preferences.SuspendAutomaticSignIn)
            return false;
        return !Environment.GetCommandLineArgs().Any(argument => argument is "--startup" or "--after-process");
    }

    private sealed record TunnelProfile(string? Workspace, string? Root, string[] Hosts, string? Reserved,
        string? AgentUrl = null, bool Mesh = false);

    private sealed record HostOption(string Label, string? Root)
    {
        public override string ToString() => string.IsNullOrEmpty(Label)
            ? "工作空间开发域名"
            : Root is { Length: > 0 } root && !Label.Contains('.') ? $"{Label}.{root}" : Label;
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
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/tunnel-access/config", new TokenRequest(token),
                DesktopWebJsonContext.Default.TokenRequest, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return (null, response.StatusCode == HttpStatusCode.Unauthorized);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                ? (ReadProfile(payload.RootElement), false) : (null, false);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException or OperationCanceledException)
        {
            return (null, false);
        }
    }

    /// <summary>
    /// 登录期间定期向门户回报在线心跳（只带接入令牌，门户按令牌→入网凭据→设备定位）。
    /// 已登录即开始，退出登录或关窗停止；单次失败静默重试，不打断界面。
    /// </summary>
    private void StartHeartbeat()
    {
        if (closing || heartbeatLoop is not null)
            return;
        var loop = new CancellationTokenSource();
        heartbeatLoop = loop;
        _ = HeartbeatLoopAsync(loop.Token);
    }

    private void StopHeartbeat()
    {
        heartbeatLoop?.Cancel();
        heartbeatLoop?.Dispose();
        heartbeatLoop = null;
    }

    private async Task HeartbeatLoopAsync(CancellationToken cancellation)
    {
        try
        {
            // 心跳周期与控制面 Devices:HeartbeatSeconds 对齐（在线阈值 = 3 倍周期）。
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
            do
            {
                var token = savedToken;
                if (string.IsNullOrEmpty(token))
                    return;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
                    await Api.PostAsJsonAsync($"{ApiOrigin}/v1/devices/heartbeat", new HeartbeatRequest(token),
                        DesktopWebJsonContext.Default.HeartbeatRequest, linked.Token);
                }
                catch (Exception error) when (error is HttpRequestException or JsonException
                    or NotSupportedException or TaskCanceledException or OperationCanceledException)
                {
                    // 门户瞬时不可达：下个周期再打，不退出循环也不打扰用户。
                    if (cancellation.IsCancellationRequested)
                        return;
                }
            }
            while (await timer.WaitForNextTickAsync(cancellation));
        }
        catch (OperationCanceledException)
        {
            // 退出登录或关窗，正常停止。
        }
    }

    /// <summary>配对兑换与打开时的配置读取共用这一条：身份与可选域名都写进界面。</summary>
    private void ApplyProfile(TunnelProfile profile)
    {
        agent.ServerAddr = "agent.fasttunnel.cn";
        agent.ServerPort = 443;
        if (Uri.TryCreate(profile.AgentUrl, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps
            && address.UserInfo.Length == 0 && address.PathAndQuery == "/" && address.Fragment.Length == 0)
        {
            agent.ServerAddr = address.IdnHost;
            agent.ServerPort = address.Port;
        }
        CaptureRows();
        profileReady = savedToken is not null;
        profileSupportsMesh = profile.Mesh;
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

    private static bool TryGetPort(TextBox box, out int port) =>
        int.TryParse(box.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    private bool SelfHosted => ConnectionMode?.SelectedIndex == 1;

    private void ConnectionModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || TunnelList is null)
            return;
        CaptureRows();
        var previous = preferences;
        preferences = preferences with { SelfHosted = SelfHosted };
        if (!SavePreferences())
        {
            preferences = previous;
            updatingSwitches = true;
            ConnectionMode.SelectedIndex = previous.SelfHosted ? 1 : 0;
            updatingSwitches = false;
            return;
        }
        RebuildRows();
        UpdateControls();
        if (UnixMeshProcess.IsSupported)
            ApplyUnixMesh();
        ReconcileSession();
    }

    private void CaptureRows()
    {
        if (rebuildingRows)
            return;
        foreach (var row in rows.Where(row => row.PortBox is not null))
        {
            var protocol = (row.ProtocolBox!.SelectedItem as string) ?? "HTTP";
            var label = row.Host!.IsVisible ? (row.Host.SelectedItem as HostOption)?.Label : row.Domain!.Text?.Trim();
            row.Draft = new TunnelDraft(protocol == "HTTP" ? label : row.Draft.Label,
                TryGetPort(row.PortBox!, out var port) ? port : 0, protocol, row.LocalIp!.Text?.Trim() ?? "",
                TryGetPort(row.RemotePort!, out var remote) ? remote : 0, row.Draft.Enabled);
        }
    }

    private bool SaveRows()
    {
        try
        {
            TunnelStore.Save(rows.Select(row => row.Draft).ToArray());
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PortHint.Text = "无法保存隧道清单，请检查本机文件权限。";
            return false;
        }
    }

    private void RebuildRows()
    {
        rebuildingRows = true;
        try
        {
            TunnelList.Children.Clear();
            TunnelEmpty.IsVisible = rows.Count == 0;
            foreach (var row in rows)
            {
                var draft = row.Draft;
                var options = new List<HostOption> { new("", rootDomain) };
                options.AddRange(hosts.Where(host => host.Label.Length > 0));
                if (!string.IsNullOrWhiteSpace(draft.Label)
                    && !options.Any(host => string.Equals(host.Label, draft.Label, StringComparison.OrdinalIgnoreCase)))
                    options.Add(new HostOption(draft.Label, rootDomain));
                row.Host = new ComboBox { ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch };
                row.Host.SetValue(AutomationProperties.NameProperty, "公网域名");
                row.Host.SelectedItem = options.FirstOrDefault(host => string.Equals(host.Label, draft.Label, StringComparison.OrdinalIgnoreCase))
                    ?? options[0];
                row.ProtocolBox = new ComboBox { ItemsSource = new[] { "HTTP", "TCP", "UDP" }, SelectedItem = draft.Protocol };
                row.ProtocolBox.SetValue(AutomationProperties.NameProperty, "隧道协议");
                row.PortBox = new TextBox { Text = FormatPort(draft.Port), PlaceholderText = "本机端口", MaxLength = 5 };
                row.LocalIp = new TextBox { Text = draft.LocalIp, PlaceholderText = "127.0.0.1" };
                row.RemotePort = new TextBox { Text = FormatPort(draft.RemotePort), PlaceholderText = "公网端口", MaxLength = 5 };
                row.Domain = new TextBox { Text = draft.Label, PlaceholderText = "公网域名或子域名" };
                row.RemotePort.SetValue(AutomationProperties.NameProperty, "公网端口");
                row.PortBox.SetValue(AutomationProperties.NameProperty, "本机端口");
                row.LocalIp.SetValue(AutomationProperties.NameProperty, "本机地址");
                row.Domain.SetValue(AutomationProperties.NameProperty, "公网域名或子域名");

                row.Switch = new ToggleSwitch { IsChecked = draft.Enabled, OnContent = "开", OffContent = "关" };
                row.Switch.SetValue(AutomationProperties.NameProperty, $"启用隧道 {rows.IndexOf(row) + 1}");
                row.Switch.IsCheckedChanged += (_, _) => ChangeTunnel(row);
                var remove = new Button { Content = "删除", IsEnabled = !draft.Enabled };
                remove.Click += (_, _) =>
                {
                    CaptureRows();
                    rows.Remove(row);
                    RebuildRows();
                    UpdateControls();
                    SaveRows();
                };
                remove.Classes.Add("action");
                row.Switch.VerticalAlignment = remove.VerticalAlignment = VerticalAlignment.Bottom;
                row.DestinationLabel = new TextBlock();
                var destination = new Panel { Children = { row.Host, row.Domain, row.RemotePort } };
                var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("108,*,Auto,Auto"), ColumnSpacing = 9 };
                AddField(fields, Field("协议", row.ProtocolBox), 0);
                AddField(fields, Field(row.DestinationLabel, destination), 1);
                AddField(fields, row.Switch, 2);
                AddField(fields, remove, 3);

                var local = new Grid { ColumnDefinitions = new ColumnDefinitions("*,105"), ColumnSpacing = 9 };
                AddField(local, Field("本机地址", row.LocalIp), 0);
                AddField(local, Field("本机端口", row.PortBox), 1);
                var card = new Border { Child = new StackPanel { Spacing = 8, Children = { fields, local } } };
                card.Classes.Add("inset");
                TunnelList.Children.Add(card);

                row.ProtocolBox.SelectionChanged += (_, _) =>
                {
                    CaptureRows();
                    SetDestinationVisibility(row);
                    UpdateControls();
                    SaveRows();
                };
                row.Host.SelectionChanged += (_, _) => OnDraftEdited();
                foreach (var box in new[] { row.PortBox, row.LocalIp, row.RemotePort, row.Domain })
                    box.TextChanged += (_, _) => OnDraftEdited();
                SetDestinationVisibility(row);
                foreach (var field in new Control[] { row.ProtocolBox, row.LocalIp, row.PortBox, row.RemotePort, row.Domain, row.Host })
                    field.IsEnabled = !draft.Enabled;
            }
        }
        finally
        {
            rebuildingRows = false;
        }
    }

    private static string FormatPort(int port) => port > 0 ? port.ToString(CultureInfo.InvariantCulture) : "";

    private static void AddField(Grid grid, Control field, int column)
    {
        Grid.SetColumn(field, column);
        grid.Children.Add(field);
    }

    private void SetDestinationVisibility(TunnelRow row)
    {
        var http = Equals(row.ProtocolBox!.SelectedItem, "HTTP");
        row.Host!.IsVisible = http && !SelfHosted;
        row.Domain!.IsVisible = http && SelfHosted;
        row.RemotePort!.IsVisible = !http;
        row.DestinationLabel!.Text = http ? "公网域名" : "公网端口";
    }

    private void OnDraftEdited()
    {
        if (rebuildingRows)
            return;
        CaptureRows();
        UpdateControls();
        SaveRows();
    }

    private void AddTunnel(object? sender, RoutedEventArgs e)
    {
        CaptureRows();
        var row = new TunnelRow(new TunnelDraft(null, 0));
        rows.Add(row);
        RebuildRows();
        UpdateControls();
        SaveRows();
        row.PortBox?.BringIntoView();
        row.PortBox?.Focus();
    }

    private string? ValidateDrafts(IReadOnlyList<TunnelDraft> drafts)
    {
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ports = new HashSet<int>();
        foreach (var draft in drafts)
        {
            if (draft.Port is < 1 or > 65535)
                return "每条隧道都需要填写 1–65535 的本机端口。";
            if (draft.LocalIp.Length > 0 && Uri.CheckHostName(draft.LocalIp) == UriHostNameType.Unknown)
                return "本机地址应为 IP 或主机名。";
            if (draft.Protocol == "HTTP")
            {
                var domain = string.IsNullOrWhiteSpace(draft.Label)
                    ? SelfHosted ? "自动分配" : reservedLabel ?? "" : draft.Label;
                if (SelfHosted && !string.IsNullOrWhiteSpace(draft.Label)
                    && Uri.CheckHostName(draft.Label) != UriHostNameType.Dns)
                    return "HTTP 公网域名格式无效。";
                if (!(SelfHosted && string.IsNullOrWhiteSpace(draft.Label)) && !domains.Add(domain))
                    return "HTTP 隧道需要使用不同的公网域名。";
            }
            else
            {
                if (draft.Protocol == "UDP" && !SelfHosted)
                    return "门户账号支持 HTTP 和固定 TCP 端口。UDP 请使用自托管节点。";
                if (draft.RemotePort is < 1 or > 65535 || !ports.Add(draft.RemotePort))
                    return "TCP 和 UDP 隧道需要填写不同的公网端口，范围为 1–65535。";
            }
        }
        return null;
    }

    private void UpdateControls()
    {
        var running = session is not null;
        var pairing = pairingLoop is not null;
        var signedIn = profileReady && savedToken is not null;
        AvatarSignInButton.IsVisible = !signedIn;
        AvatarSignOutButton.IsVisible = signedIn;
        AvatarSignOutButton.IsEnabled = !closing && !signingOut;
        AvatarSecurityButton.IsVisible = signedIn;
        MeshPermissionButton.IsEnabled = !closing && !pairing;
        NodeMeshPermissionButton.IsEnabled = ConfigMeshPermissionButton.IsEnabled = !closing && !nodeBusy;
        AccountHint.Text = signedIn ? savedAccount ?? "已登录" : "未登录";
        AccountMenuCaption.Text = signedIn ? "FastTunnel 工作空间" : "登录后可发现同账号设备";
        var hasAvatarInitial = signedIn && !string.IsNullOrWhiteSpace(savedAccount);
        AccountAvatarInitial.Text = hasAvatarInitial
            ? StringInfo.GetNextTextElement(savedAccount!).ToUpperInvariant()
            : null;
        AccountAvatarInitial.IsVisible = hasAvatarInitial;
        AccountAvatarIcon.IsVisible = !hasAvatarInitial;
        AccountAvatarButton.Classes.Set("signedIn", signedIn);
        AutomationProperties.SetName(AccountAvatarButton, $"账号 · {AccountHint.Text}");
        PairingStatus.Text = pairingMessage;
        PairingStatus.IsVisible = pairingMessage is not null;
        AddTunnelButton.IsEnabled = !preferences.ConfigEnabled;
        TunnelList.IsEnabled = !preferences.ConfigEnabled;
        ConnectionMode.IsEnabled = !running && !nodeBusy && !rows.Any(row => row.Draft.Enabled)
            && !preferences.NodePeer && !preferences.NodeL3 && !preferences.ConfigEnabled;
        SaveNodeButton.IsEnabled = ForgetNodeButton.IsEnabled = EnrollButton.IsEnabled = !running && !nodeBusy;
        OpenConfigButton.IsEnabled = !nodeBusy && !preferences.ConfigEnabled;
        NodePeerSwitch.IsEnabled = SelfHosted && (node?.DeviceId is not null || preferences.NodePeer) && !preferences.ConfigEnabled;
        NodeL3Switch.IsEnabled = SelfHosted && (node?.DeviceId is not null || preferences.NodeL3) && !preferences.ConfigEnabled;
        ConfigSwitch.IsEnabled = preferences.ConfigEnabled || (preferences.ConfigPath is not null && !nodeBusy
            && !rows.Any(row => row.Draft.Enabled) && !preferences.NodePeer && !preferences.NodeL3);
        AccountSettings.IsVisible = signedIn;
        RefreshProfileButton.IsEnabled = !running && !pairing && !profileRefreshing;
        PortHint.Text = SelfHosted
            ? "开启前填写本机端口。公网端口由自托管节点授权。"
            : "HTTP 留空使用工作空间的开发域名，TCP 请填写门户预留的固定端口。";
    }

    private enum BrowserHandoff { Started, Blocked, Failed }

    /// <summary>
    /// 把登录链接交给系统浏览器。非正常完整性上下文分两条路走：提升身份时让外壳代开，
    /// 受限标签时不许谎报「已打开」——那正是用户看到「浏览器没出来，窗口反倒被关掉」的两种情形。
    /// </summary>
    private static BrowserHandoff HandoffToBrowser(string url)
    {
        var rid = ProcessIntegrity.Rid();
        // 受限标签下这条交接既打不开登录页，还可能把已开着的浏览器拖去重启，所以根本不去尝试。
        if (rid < ProcessIntegrity.MediumRid)
            return BrowserHandoff.Blocked;
        try
        {
            if (rid > ProcessIntegrity.MediumRid)
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { url }, UseShellExecute = false });
                return BrowserHandoff.Started;
            }
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return BrowserHandoff.Started;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return BrowserHandoff.Failed;
        }
    }

    private async void SignIn(object? sender, RoutedEventArgs e) => await SignInAsync();

    private async Task SignInAsync()
    {
        if (closing || signingOut)
            return;

        if (pairingLoop is not null)
        {
            // 复用仍在轮询的配对链接。门户尚未返回链接时，无需再申请一组配对码。
            if (!pairingLoop.IsCancellationRequested && signInUrl is { } url)
                OpenSignInBrowser(url);
            return;
        }
        if (sessionUsesAccount)
        {
            pairingMessage = "请先停止使用当前账号的公网隧道，再登录。";
            UpdateControls();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        pairingLoop = cancellation;
        signInUrl = null;
        pairingMessage = null;
        UpdateControls();

        try
        {
            using var certificate = CredentialStore.SigningCertificate();
            using var key = certificate.GetECDsaPrivateKey()
                ?? throw new CryptographicException("缺少设备签名密钥。");
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/start",
                new PairingStartRequest(certificate.GetCertHashString(HashAlgorithmName.SHA256)),
                DesktopWebJsonContext.Default.PairingStartRequest, cancellation.Token);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation.Token));
            var pairing = ReadString(payload.RootElement, "pairing");
            var verifyUrl = ReadString(payload.RootElement, "verifyUrl");
            if (string.IsNullOrEmpty(pairing) || !payload.RootElement.TryGetProperty("expiresIn", out var expiration)
                || !expiration.TryGetInt32(out var expiresIn) || expiresIn is < 1 or > 3600
                || !Uri.TryCreate(verifyUrl, UriKind.Absolute, out var verification)
                || verification.Scheme is not ("https" or "http") || verification.UserInfo.Length != 0)
                throw new FormatException("门户未返回有效的登录链接。");

            var proof = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(pairing), HashAlgorithmName.SHA256));
            OpenSignInBrowser(verification.AbsoluteUri);
            await PollPairingAsync(pairing, certificate.RawData, proof, cancellation.Token, TimeSpan.FromSeconds(expiresIn));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!preferences.SuspendAutomaticSignIn)
                pairingMessage = null;
        }
        catch (Exception error) when (error is CryptographicException or UnauthorizedAccessException or IOException)
        {
            pairingMessage = "无法读取或创建本机设备凭据。请检查 FastTunnel 用户数据目录权限后重试。";
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            pairingMessage = "当前门户未提供桌面登录，请检查门户地址或版本。";
        }
        catch (HttpRequestException error) when ((int?)error.StatusCode == 429)
        {
            pairingMessage = "登录请求过于频繁，请稍后重试。";
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or NotSupportedException)
        {
            pairingMessage = "门户返回了无效的登录信息，请稍后重试。";
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            pairingMessage = "暂时无法完成门户登录请求，请检查网络后重试。";
        }
        finally
        {
            pairingLoop = null;
            signInUrl = null;
            if (!closing)
                UpdateControls();
        }
    }

    private async Task PollPairingAsync(string pairing, byte[] certificate, string proof, CancellationToken cancellation,
        TimeSpan lifetime)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(lifetime);
        var token = deadline.Token;
        var request = new PairingPollRequest(pairing, Convert.ToBase64String(certificate), proof,
            DesktopDeviceFacts.Hostname(), DesktopDeviceFacts.Os(), DesktopDeviceFacts.Arch(), DesktopDeviceFacts.ClientVersion());

        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                try
                {
                    using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/poll", request,
                        DesktopWebJsonContext.Default.PairingPollRequest, token);
                    if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict
                        || (int)response.StatusCode is 429 or >= 500)
                        continue;
                    if (response.StatusCode == HttpStatusCode.Gone)
                        break;
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        pairingMessage = "门户拒绝了设备验证，请重新发起登录。";
                        return;
                    }
                    response.EnsureSuccessStatusCode();
                    using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                    var secret = ReadString(payload.RootElement, "token");
                    if (secret is null || CredentialStore.ExtractToken(secret) != secret)
                        throw new FormatException("门户未返回有效的接入令牌。");
                    token.ThrowIfCancellationRequested();
                    FinishPairing(secret, ReadProfile(payload.RootElement));
                    return;
                }
                catch (HttpRequestException error) when (error.StatusCode is null && !token.IsCancellationRequested) { }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !cancellation.IsCancellationRequested) { }

        pairingMessage = "登录链接已过期，请重新登录。";
    }

    private void FinishPairing(string token, TunnelProfile profile)
    {
        var previous = savedToken;
        savedToken = token;
        if (previous is not null && previous != token)
        {
            preferences = preferences with { SharedPorts = null, PeerTarget = null };
        }
        if (preferences.SuspendAutomaticSignIn || previous is not null && previous != token)
        {
            preferences = preferences with { SuspendAutomaticSignIn = false };
            SavePreferences();
        }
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
        ApplyProfile(profile);
        ApplyPrivateOptions(restart: true);
        StartHeartbeat();
        if (!SelfHosted && session is null)
            ReconcileSession();
        if (previous is not null && previous != token)
            _ = RevokeDeviceAsync(previous);
    }

    private void ApplyPrivateOptions(bool restart = false)
    {
        var token = profileReady && profileSupportsMesh ? savedToken : null;
        if (restart || !preferences.CloudPeer)
            _ = StopPeerPorts();
        if (preferences.CloudPeer && token is not null && peerPorts is null)
            StartPeerPorts(token);

        if (!UnixMeshProcess.IsSupported && (restart || !preferences.CloudL3 || token is null))
        {
            meshLifetime?.Cancel();
            meshLifetime = null;
        }
        var nodeL3 = SelfHosted && preferences.NodeL3 || configNeedsL3;
        if (!preferences.CloudPeer)
        {
            PeerDeviceStatus.Text = "自动发现已关闭。";
            PeerListStatus.Text = "开启自动发现后显示。";
        }
        else if (token is null)
        {
            PeerDeviceStatus.Text = savedToken is null ? "登录同一账号后会自动发现在线设备。"
                : profileReady ? "当前凭据缺少设备权限，请重新登录。" : "正在等待账号配置。";
            PeerListStatus.Text = "登录后显示共享端口。";
        }
        SharePeerButton.IsEnabled = peerPorts is not null;
        if (UnixMeshProcess.IsSupported)
        {
            ApplyUnixMesh();
            return;
        }
        if (installedMesh)
        {
            ApplyInstalledMesh();
            return;
        }
        MeshStatusGroup.IsVisible = preferences.CloudL3 || nodeL3;
        MeshPermissionButton.IsVisible = (nodeL3 || preferences.CloudL3 && token is not null) && CanElevateMesh();
        if (MeshPermissionButton.IsVisible && nodeL3 && !preferences.CloudL3)
            SetMeshStatus(CloudMeshView, "自托管 L3 需要管理员权限。");
        if (!preferences.CloudL3)
            return;
        if (token is null)
        {
            SetMeshStatus(CloudMeshView, "L3 等待已开通私网的账号登录。");
            return;
        }
        if (meshLifetime is not null)
            return;
        if (CanElevateMesh())
        {
            SetMeshStatus(CloudMeshView, "L3 需要管理员权限。");
            MeshPermissionButton.IsVisible = true;
            return;
        }
        var lifetime = new CancellationTokenSource();
        meshLifetime = lifetime;
        SetMeshStatus(CloudMeshView, "正在加入个人私网…");
        var config = new DefaultClientConfig
        {
            Server = new SuiDaoServer { ServerAddr = agent.ServerAddr, ServerPort = agent.ServerPort },
            Token = token,
            P2P = new PeerOptions { EnableL3 = true, L3Dns = true, L3Interface = CloudMeshClient.InterfaceName },
        };
        meshTask = RunMeshAsync(meshTask, config, lifetime);
    }

    private async Task RunMeshAsync(Task previous, DefaultClientConfig config, CancellationTokenSource lifetime)
    {
        void Report(string message, MeshPeer[]? peers = null, bool needsPermission = false) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(meshLifetime, lifetime))
            {
                SetMeshStatus(CloudMeshView, message, peers);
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
                await CloudMeshClient.RunAsync(new TunnelSession.ClientOptions(config), certificate, (roster, error, links) =>
                {
                    if (error is not null)
                    {
                        Report(error, [], needsPermission: roster is not null);
                        return;
                    }
                    Report("本机 L3 已就绪。", MeshPeersOf(roster!, links));
                }, NullLoggerFactory.Instance, lifetime.Token);
            }, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Report("个人私网暂时无法启动。", []);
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
        if (closing || signingOut || !profileReady || savedToken is not { } token)
            return;

        AccountAvatarButton.Flyout?.Hide();
        try
        {
            CredentialStore.ForgetToken();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            pairingMessage = "无法删除本机登录凭据，请检查 FastTunnel 用户数据目录权限。";
            UpdateControls();
            return;
        }

        signingOut = true;
        savedToken = null;
        pairingLoop?.Cancel();
        StopHeartbeat();
        signInUrl = null;
        var disableConfig = preferences.ConfigEnabled && (sessionUsesAccount || configMeshToken == token || unixConfigMesh?.Token == token);
        if (disableConfig)
        {
            configNeedsL3 = false;
            configMeshServer = null;
            configMeshToken = null;
            unixConfigMesh = null;
        }
        if (sessionUsesAccount)
        {
            restartSession = false;
            StopSession();
        }

        preferences = preferences with
        {
            CloudPeer = false,
            CloudL3 = false,
            SharedPorts = null,
            PeerTarget = null,
            ConfigEnabled = preferences.ConfigEnabled && !disableConfig,
            UnattendedMesh = preferences.UnattendedMesh && (SelfHosted && preferences.NodeL3 || configMeshServer is not null),
            SuspendAutomaticSignIn = true,
        };
        updatingSwitches = true;
        CloudPeerSwitch.IsChecked = CloudL3Switch.IsChecked = false;
        ConfigSwitch.IsChecked = preferences.ConfigEnabled;
        UnattendedMeshSwitch.IsChecked = preferences.UnattendedMesh;
        updatingSwitches = false;
        if (disableConfig)
            UpdateConfigStatus();
        SavePreferences();
        ApplyProfile(new TunnelProfile(null, null, [], null));
        ApplyPrivateOptions();
        pairingMessage = null;
        UpdateControls();

        var revoked = await RevokeDeviceAsync(token);
        signingOut = false;
        if (!closing && savedToken is null)
        {
            if (!revoked)
                pairingMessage = "已退出本机。门户暂时无法确认撤销设备凭据。";
            UpdateControls();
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
        if (UnixMeshProcess.IsSupported)
            GrantUnixMeshPermission(sender, e);
        else
            RelaunchForMesh();
    }

    private bool RelaunchForMesh()
    {
        if (!CanElevateMesh())
            return false;
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            if (Path.GetFileName(info.FileName).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "FastTunnel.Desktop.dll"));
            info.ArgumentList.Add("--after-process");
            info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            Process.Start(info);
            Close();
            return true;
        }
        catch (Win32Exception)
        {
            SetMeshStatus(CloudMeshView, "未取得管理员权限。允许创建虚拟网卡后即可加入个人私网。");
            return false;
        }
    }

    private static async Task<bool> RevokeDeviceAsync(string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await Api.PostAsJsonAsync($"{ApiOrigin}/v1/pairing/logout", new TokenRequest(token),
                DesktopWebJsonContext.Default.TokenRequest, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    private void OpenSignInBrowser(string url)
    {
        var handoff = HandoffToBrowser(url);
        signInUrl = url;
        pairingMessage = handoff switch
        {
            BrowserHandoff.Started => null,
            BrowserHandoff.Blocked => "Windows 阻止了浏览器启动。请使用安装版客户端登录。",
            _ => "浏览器未能打开，请再次点击「登录」。",
        };
        UpdateControls();
    }

    private void ReconcileSession()
    {
        if (closing)
            return;
        if (session is not null)
        {
            restartSession = true;
            StopSession();
            return;
        }
        if (preferences.ConfigEnabled)
        {
            StartSavedConfig();
            return;
        }
        var drafts = rows.Select(row => row.Draft).Where(draft => draft.Enabled).ToArray();
        if (ValidateDrafts(drafts) is { } error)
        {
            SetStatus("启动失败", error);
            return;
        }
        var server = SelfHosted ? node?.ToServer() : agent;
        var token = SelfHosted ? node?.Token : savedToken;
        var inProcessL3 = SelfHosted && preferences.NodeL3 && !installedMesh && !UnixMeshProcess.IsSupported && !CanElevateMesh();
        if (drafts.Length == 0 && (!SelfHosted || !preferences.NodePeer && !inProcessL3))
        {
            SetStatus("未启动", "开启隧道后将在这里显示公网地址。");
            return;
        }
        if (server is null || token is null || (!SelfHosted && !profileReady))
        {
            SetStatus("等待接入", SelfHosted ? "请先保存自托管节点凭据。" : "请登录门户并等待账号配置加载。");
            return;
        }

        var selfHosted = SelfHosted;
        StartSession(new DefaultClientConfig
        {
            Server = server,
            Token = token,
            MuxTransport = selfHosted ? "tcp" : "websocket",
            UseServerTunnelRoster = false,
            P2P = new PeerOptions
            {
                Enrolled = selfHosted && preferences.NodePeer && node?.DeviceId is not null,
                EnableL3 = inProcessL3,
            },
            Webs = drafts.Where(draft => draft.Protocol == "HTTP").Select(draft =>
            {
                var label = draft.Label?.Trim().ToLowerInvariant() ?? "";

                var separator = label.IndexOf('.');
                return new WebConfig
                {
                    LocalIp = LocalAddress(draft),
                    LocalPort = draft.Port,
                    SubDomain = separator < 0 ? label : selfHosted ? label[..separator] : "",
                    WWW = separator < 0 ? [] : [label],
                };
            }).ToArray(),
            Forwards = drafts.Where(draft => draft.Protocol != "HTTP").Select(draft => new ForwardConfig
            {
                LocalIp = LocalAddress(draft),
                LocalPort = draft.Port,
                RemotePort = draft.RemotePort,
                Protocol = draft.Protocol == "UDP" ? ProtocolEnum.UDP : ProtocolEnum.TCP,
            }).ToArray(),
        });
    }

    private static string LocalAddress(TunnelDraft draft) =>
        string.IsNullOrWhiteSpace(draft.LocalIp) ? "127.0.0.1" : draft.LocalIp;

    private void StartSession(DefaultClientConfig config)
    {
        if (closing || session is not null)
            return;
        failure = null;
        published.Clear();
        AddressList.Children.Clear();
        SessionLog.Text = "";
        activeConnections = totalConnections = 0;
        mappingIssue = null;
        sessionLatency = null;
        ShowConnectionCounts();
        TunnelSession current;
        try
        {
            current = new TunnelSession(config);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            SetStatus("启动失败", "无法初始化客户端，请检查节点或配置文件。");
            return;
        }

        session = current;
        sessionUsesAccount = savedToken is not null && string.Equals(config.Token, savedToken, StringComparison.Ordinal);
        current.Published += (protocol, address, target) => OnSession(current, () =>
        {
            if (protocol != "HTTP" && address.StartsWith(':'))
                address = $"{config.Server.ServerAddr}{address}";
            published[(protocol, address)] = target;
            RebuildAddresses();
            UpdatePublicationStatus();
        });
        current.Message += message => OnSession(current, () => AppendSessionLog(message, config.Token));
        current.Connected += () => OnSession(current, () => SetStatus("节点已连接", "等待节点返回映射结果。"));
        current.Disconnected += () => OnSession(current, () =>
        {
            published.Clear();
            mappingIssue = null;
            sessionLatency = null;
            RebuildAddresses();
            SetStatus("正在重连", "与节点的连接已断开。");
        });
        current.ConnectionFailed += () => OnSession(current, () => SetStatus("正在重试", "暂时无法连接节点，请查看连接日志。"));
        current.LatencyMeasured += latency => OnSession(current, () =>
        {
            sessionLatency = latency;
            UpdatePublicationStatus();
        });
        current.ConnectionChanged += change => OnSession(current, () =>
        {
            activeConnections = Math.Max(0, activeConnections + change);
            if (change > 0)
                totalConnections++;
            ShowConnectionCounts();
        });
        current.MappingRejected += reason => OnSession(current, () =>
        {
            mappingIssue = RedactToken(reason, config.Token);
            UpdatePublicationStatus();
        });
        current.Rejected += reason => OnSession(current, () =>
        {
            var message = RedactToken(reason, config.Token);
            if ((config.Webs?.Count() ?? 0) + (config.Forwards?.Count() ?? 0) > 1
                && message.Contains(FastTunnel.Core.Protocol.TunnelErrors.DomainNotRegistered, StringComparison.Ordinal))
            {
                mappingIssue = "有域名未获授权，请查看连接日志。";
                UpdatePublicationStatus();
                return;
            }
            failure = message;
            StopSession();
        });
        SetStatus("正在连接", config.P2P.Enrolled && config.Webs?.Any() != true && config.Forwards?.Any() != true
            ? "正在等待节点下发设备授权，详情见连接日志。" : "正在启动客户端。");
        UpdateControls();
        _ = RunSessionAsync(current);
    }

    private void UpdatePublicationStatus()
    {
        var detail = published.Count == 0 ? "尚无已发布地址。" : $"已发布 {published.Count} 个地址。";
        if (sessionLatency is { } latency)
            detail += $" 节点延迟 {latency.TotalMilliseconds:F0} ms。";
        if (mappingIssue is { } issue)
            detail += $"\n{issue}";
        SetStatus(published.Count > 0 ? "已发布" : mappingIssue is null ? "节点已连接" : "登记失败", detail);
    }

    private void ShowConnectionCounts() =>
        ConnectionCounts.Text = $"活动 TCP 连接 {activeConnections} · 累计 {totalConnections}";

    private static string RedactToken(string message, string? token) =>
        string.IsNullOrEmpty(token) ? message : message.Replace(token, "••••", StringComparison.Ordinal);

    private void AppendSessionLog(string message, string? token)
    {
        var output = (SessionLog.Text ?? "") + RedactToken(message, token) + Environment.NewLine;
        SessionLog.Text = output.Length > 16_000 ? output[^16_000..] : output;
        SessionLog.CaretIndex = SessionLog.Text.Length;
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
                {
                    session = null;
                    sessionUsesAccount = false;
                }
                stopping = false;
                published.Clear();
                AddressList.Children.Clear();
                ConnectionCounts.Text = "";
                SetStatus(failure is null ? "已停止" : "启动失败", failure ?? "公网转发已停止。");
                UpdateControls();
                current.Dispose();
                if (closeOnStop)
                    Close();
                else if (restartSession)
                {
                    restartSession = false;
                    ReconcileSession();
                }
            });
        }
    }

    private void OnSession(TunnelSession current, Action update) => Dispatcher.UIThread.Post(() =>
    {
        if (ReferenceEquals(session, current) && !stopping)
            update();
    });

    private void RebuildAddresses()
    {
        AddressList.Children.Clear();
        foreach (var ((protocol, address), target) in published.OrderBy(p => p.Key))
        {
            var link = new SelectableTextBlock
            {
                Text = address,
                FontSize = 13,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var note = new TextBlock
            {
                Text = $"{protocol} → {target}",
                FontSize = 12,
                Foreground = Avalonia.Media.Brushes.SlateGray,
                Margin = new Thickness(0, 1, 0, 0),
            };
            var copy = new Button
            {
                Content = "复制",
                Tag = address,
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
            var card = new Border { Child = grid };
            card.Classes.Add("inset");
            AddressList.Children.Add(card);
        }
    }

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
        updateWork?.Cancel();
        StopHeartbeat();
        pairingLoop?.Cancel();
        meshLifetime?.Cancel();
        installedMeshLifetime?.Cancel();
        manualLifetime?.Cancel();
        nodeLifetime?.Cancel();
        var portsStopped = StopPeerPorts();
        if (session is not null)
        {
            e.Cancel = true;
            closeOnStop = true;
            StopSession();
            return;
        }
        if (!installedMeshTask.IsCompleted || !meshTask.IsCompleted || !portsStopped.IsCompleted || !manualTask.IsCompleted || !nodeTask.IsCompleted)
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
        await Task.WhenAll(installedMeshTask, meshTask, portsStopped, manualTask, nodeTask);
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
                StatusDetail.Text = "无法自动复制，请选中地址手动复制。";
        }
    }

    private void SetStatus(string status, string detail)
    {
        StatusText.Text = status;
        StatusDetail.Text = detail;
    }

    private sealed class TunnelRow(TunnelDraft draft)
    {
        public TunnelDraft Draft { get; set; } = draft;
        public ComboBox? Host { get; set; }
        public ComboBox? ProtocolBox { get; set; }
        public TextBox? PortBox { get; set; }
        public TextBox? LocalIp { get; set; }
        public TextBox? RemotePort { get; set; }
        public TextBox? Domain { get; set; }
        public ToggleSwitch? Switch { get; set; }
        public TextBlock? DestinationLabel { get; set; }
    }
}
