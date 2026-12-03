using System.Net.Http;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private static readonly string NodePath = Path.Combine(CredentialStore.DirectoryPath, "node.json");
    private NodeCredential? node;
    private bool nodeBusy;
    private bool configNeedsL3;
    private CancellationTokenSource? nodeLifetime;
    private Task nodeTask = Task.CompletedTask;

    private void LoadNode()
    {
        try
        {
            if (File.Exists(NodePath))
            {
                node = JsonSerializer.Deserialize(File.ReadAllText(NodePath), DesktopJsonContext.Default.NodeCredential);
                if (node is not null && TryNodeAddress(node.Address, out _) && !string.IsNullOrWhiteSpace(node.Token))
                {
                    NodeAddress.Text = node.Address;
                    NodeFingerprint.Text = node.Fingerprint;
                    NodeStatus.Text = DescribeNode(node);

                }
                else
                {
                    node = null;
                    NodeStatus.Text = "已保存的节点配置无效，请重新保存。";
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            NodeStatus.Text = "读取节点凭据失败，请重新保存。";
        }
    }

    private void SaveNode(object? sender, RoutedEventArgs e)
    {
        if (session is not null || nodeBusy)
            return;
        if (!TryNodeAddress(NodeAddress.Text, out var uri) || string.IsNullOrWhiteSpace(NodeToken.Text))
        {
            NodeStatus.Text = "请输入有效的节点地址和接入令牌。";
            return;
        }
        if (!TryFingerprint(NodeFingerprint.Text, out var fingerprint))
        {
            NodeStatus.Text = "证书指纹应为 64 位 SHA-256 十六进制字符。";
            return;
        }
        PersistNode(new NodeCredential(uri.AbsoluteUri, NodeToken.Text.Trim(), fingerprint));
    }

    private void PersistNode(NodeCredential value)
    {
        try
        {
            CloudDeviceFiles.WritePrivate(NodePath, JsonSerializer.SerializeToUtf8Bytes(value, DesktopJsonContext.Default.NodeCredential));
            node = value;
            NodeAddress.Text = value.Address;
            NodeFingerprint.Text = value.Fingerprint;
            NodeToken.Text = "";
            EnrollmentCode.Text = "";
            NodeStatus.Text = DescribeNode(value);
            ConnectionMode.SelectedIndex = 1;
            UpdateControls();
            if (UnixMeshProcess.IsSupported)
                ApplyUnixMesh();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NodeStatus.Text = "无法保存节点凭据，请检查本机文件权限。";
        }
    }

    private static string DescribeNode(NodeCredential value) =>
        value.DeviceId is { } id ? $"已入网 · {id} · {value.Address}" : $"已保存节点 · {value.Address}";

    private void ForgetNode(object? sender, RoutedEventArgs e)
    {
        if (session is not null || nodeBusy)
            return;
        try
        {
            File.Delete(NodePath);
            node = null;
            preferences = preferences with { NodePeer = false, NodeL3 = false };
            updatingSwitches = true;
            NodePeerSwitch.IsChecked = NodeL3Switch.IsChecked = false;
            updatingSwitches = false;
            SavePreferences();
            NodeAddress.Text = NodeFingerprint.Text = NodeToken.Text = EnrollmentCode.Text = "";
            NodeStatus.Text = "已清除本机节点凭据。";
            UpdateControls();
            if (UnixMeshProcess.IsSupported)
                ApplyUnixMesh();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NodeStatus.Text = "无法删除节点凭据，请检查本机文件权限。";
        }
    }

    private void EnrollNode(object? sender, RoutedEventArgs e)
    {
        if (session is not null || nodeBusy)
            return;
        var code = EnrollmentCode.Text?.Trim() ?? "";
        if (code.Length > PeerEnrollment.MaxCodeLength || !code.StartsWith("fte1.") && !code.StartsWith("fte2."))
        {
            NodeStatus.Text = "请输入有效的 fte1 或 fte2 入网码。";
            return;
        }
        var address = NodeAddress.Text;
        var rawFingerprint = NodeFingerprint.Text;
        if (code.StartsWith("fte2.", StringComparison.Ordinal))
        {
            var envelope = PeerEnrollment.ParseEnvelope(code);
            if (envelope is null)
            {
                NodeStatus.Text = "入网码格式无效，请重新获取。";
                return;
            }
            address = $"https://{envelope.Value.Endpoint}";
            rawFingerprint = envelope.Value.Fingerprint;
        }
        if (!TryNodeAddress(address, out var uri) || uri.Scheme is not ("https" or "wss")
            || !TryFingerprint(rawFingerprint, out var fingerprint))
        {
            NodeStatus.Text = "入网需要有效的 HTTPS 节点地址和证书指纹（如有）。";
            return;
        }
        nodeLifetime = new CancellationTokenSource();
        nodeTask = EnrollNodeAsync(new NodeCredential(uri.AbsoluteUri, "", fingerprint), code, nodeLifetime);
    }

    private async Task EnrollNodeAsync(NodeCredential endpoint, string code, CancellationTokenSource lifetime)
    {
        nodeBusy = true;
        NodeStatus.Text = "正在向节点兑换入网码…";
        UpdateControls();
        try
        {
            var (id, _, token) = await PeerEnrollmentClient.RedeemAsync(endpoint.ToServer(), code,
                NullLogger.Instance, lifetime.Token);
            if (!closing)
                PersistNode(endpoint with { Token = token, DeviceId = id });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException error)
        {
            NodeStatus.Text = RedactToken(error.Message, code);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or FormatException)
        {
            NodeStatus.Text = "入网请求失败，请检查节点地址、证书及网络连接。";
        }
        finally
        {
            nodeLifetime = null;
            lifetime.Dispose();
            nodeBusy = false;
            UpdateControls();
        }
    }

    private async void OpenConfig(object? sender, RoutedEventArgs e)
    {
        if (preferences.ConfigEnabled || nodeBusy)
            return;

        nodeBusy = true;
        UpdateControls();
        try
        {
            var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 FastTunnel 客户端配置",
                FileTypeFilter = [new FilePickerFileType("FastTunnel 配置") { Patterns = ["*.ini", "*.json"] }],
            });
            if (closing || selected.Count == 0)
                return;
            var path = selected[0].TryGetLocalPath();
            if (path is null)
            {
                ConfigStatus.Text = "请选择保存在本机的配置文件。";
                return;
            }
            var previous = preferences;
            preferences = preferences with { ConfigPath = path };
            if (!SavePreferences())
                preferences = previous;
            UpdateConfigStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ConfigStatus.Text = "无法打开配置文件。";
        }
        finally
        {
            nodeBusy = false;
            UpdateControls();
        }
    }

    private void ConfigChanged(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || closing)
            return;
        var previous = preferences;
        preferences = preferences with { ConfigEnabled = ConfigSwitch.IsChecked == true };
        if (!SavePreferences())
        {
            preferences = previous;
            updatingSwitches = true;
            ConfigSwitch.IsChecked = previous.ConfigEnabled;
            updatingSwitches = false;
            return;
        }
        configNeedsL3 = false;
        configMeshServer = null;
        configMeshToken = null;
        unixConfigMesh = null;
        ApplyPrivateOptions();
        UpdateControls();
        UpdateConfigStatus();
        ReconcileSession();
    }

    private void UpdateConfigStatus() => ConfigStatus.Text = preferences.ConfigPath is { } path
        ? $"配置文件：{path}" : "请选择配置文件。";

    private void StartSavedConfig()
    {
        unixConfigMesh = null;
        if (preferences.ConfigPath is not { } path)
        {
            if (UnixMeshProcess.IsSupported)
                ApplyUnixMesh();
            return;
        }
        try
        {
            using var stream = File.OpenRead(path);
            var fileName = Path.GetFileName(path);
            var values = new ConfigurationBuilder();
            var credential = SelfHosted ? node : null;
            if (credential is not null)
            {
                var server = credential.ToServer();
                values.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["FastTunnel:Server:ServerAddr"] = server.ServerAddr,
                    ["FastTunnel:Server:ServerPort"] = server.ServerPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["FastTunnel:Server:Protocol"] = server.Protocol,
                    ["FastTunnel:Server:CertificateFingerprint"] = credential.Fingerprint,
                    ["FastTunnel:Token"] = credential.Token,
                    ["FastTunnel:P2P:Enrolled"] = credential.DeviceId is null ? "false" : "true",
                });
            }
            else if (!SelfHosted && profileReady && savedToken is { } token)
            {
                values.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["FastTunnel:Server:ServerAddr"] = agent.ServerAddr,
                    ["FastTunnel:Server:ServerPort"] = agent.ServerPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["FastTunnel:Token"] = token,
                    ["FastTunnel:MuxTransport"] = "websocket",
                });
            }

            switch (Path.GetExtension(fileName).ToLowerInvariant())
            {
                case ".ini": values.AddIniStream(stream); break;
                case ".json": values.AddJsonStream(stream); break;
                default: throw new FormatException();
            }
            using var settings = (ConfigurationRoot)values.Build();
            var config = settings.GetSection("FastTunnel").Get<DefaultClientConfig>();
            if (config is null)
                throw new FormatException();

            // A configuration targeting a different node requires its own token.
            var defaultServer = credential?.ToServer() ?? agent;
            if (string.IsNullOrWhiteSpace(config.Token) && !SelfHosted && savedToken is not null && !profileReady)
            {
                ConfigStatus.Text = "等待门户账号配置。";
                return;
            }
            if (string.IsNullOrWhiteSpace(config.Token)
                || config.Server is null || string.IsNullOrWhiteSpace(config.Server.ServerAddr)
                || config.Server.ServerPort is < 1 or > 65535
                || config.Server.Protocol.ToLowerInvariant() is not ("ws" or "wss"))
                throw new FormatException();

            if ((!string.Equals(config.Server.ServerAddr, defaultServer.ServerAddr, StringComparison.OrdinalIgnoreCase)
                    || config.Server.ServerPort != defaultServer.ServerPort
                    || config.Server.UseTls != defaultServer.UseTls
                    || config.Server.AllowUntrustedCertificate
                    || !string.Equals(config.Server.CertificateFingerprint ?? "", credential?.Fingerprint ?? "", StringComparison.OrdinalIgnoreCase))
                && (config.Token == credential?.Token || config.Token == savedToken))
            {
                ConfigStatus.Text = "配置中的节点地址与当前凭据不匹配，请在配置文件中填写该节点的接入令牌。";
                return;
            }

            if (config.P2P.AdditionalRelays.Length > 0 && config.Token == savedToken)
            {
                ConfigStatus.Text = "门户凭据仅用于门户节点。请为额外中继配置其自托管接入凭据。";
                return;
            }
            if (string.Equals(fileName, "fasttunnel-peer.json", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(settings["Subject"]) && settings["FastTunnel:P2P:Enrolled"] is null)
                config.P2P.Enrolled = true;

            if (!HasConfiguredChannels(config))
            {
                ConfigStatus.Text = "配置文件没有可运行的隧道或 P2P 设置。";
                return;
            }
            if (UnixMeshProcess.IsSupported && config.P2P.EnableL3)
            {
                unixConfigMesh = UnixMeshTarget.From(UnixMeshSource.Config, config.Server, config.Token, config.P2P);
                config.P2P.EnableL3 = false;
                ConfigStatus.Text = $"使用配置文件 {fileName}。";
                if (HasConfiguredChannels(config))
                    StartSession(config);
                return;
            }
            if (installedMesh && config.P2P.EnableL3)
            {
                if (!config.Server.UseTls || config.Server.AllowUntrustedCertificate)
                {
                    ConfigStatus.Text = "安装版 L3 需要已验证的 TLS 节点。";
                    return;
                }
                configMeshServer = config.Server;
                configMeshToken = config.Token;
                config.P2P.EnableL3 = false;
                ApplyInstalledMesh();
                ConfigStatus.Text = $"使用配置文件 {fileName}。L3 由 Windows 服务运行。";
                if (HasConfiguredChannels(config))
                    StartSession(config);
                return;
            }
            configNeedsL3 = config.P2P.EnableL3 && CanElevateMesh();
            if (configNeedsL3 && TryRestoreL3WithElevation(configuredL3: true))
                return;
            ApplyPrivateOptions();
            ConfigStatus.Text = configNeedsL3 ? $"使用配置文件 {fileName}。L3 等待管理员授权。" : $"使用配置文件 {fileName}";
            if (configNeedsL3)
            {
                config.P2P.EnableL3 = false;
                if (!HasConfiguredChannels(config))
                    return;
            }
            StartSession(config);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
            or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            ConfigStatus.Text = "无法读取配置，请检查路径、INI/JSON 格式、节点地址及令牌。";
        }
        finally
        {
            if (UnixMeshProcess.IsSupported)
                ApplyUnixMesh();
        }
    }

    private static bool HasConfiguredChannels(DefaultClientConfig config) =>
        config.Webs?.Any() == true || config.Forwards?.Any() == true || config.P2P.Enrolled || config.P2P.EnableL3
        || config.P2P.Socks5 != 0 || config.P2P.Services.Length != 0 || config.P2P.Visitors.Length != 0
        || config.P2P.Share.Count != 0 || config.P2P.Connect.Count != 0;

    private async void RefreshProfile(object? sender, RoutedEventArgs e)
    {
        if (savedToken is not { } token || profileRefreshing || session is not null)
            return;
        profileRefreshing = true;
        UpdateControls();
        var (profile, unauthorized) = await ReadProfileAsync(token);
        profileRefreshing = false;
        if (closing || savedToken != token)
            return;
        if (profile is not null)
        {
            var restartMesh = !profileReady || profile.Mesh != profileSupportsMesh
                || (Uri.TryCreate(profile.AgentUrl, UriKind.Absolute, out var address)
                    && (!string.Equals(agent.ServerAddr, address.IdnHost, StringComparison.OrdinalIgnoreCase)
                        || agent.ServerPort != address.Port));
            ApplyProfile(profile);
            if (restartMesh)
                ApplyPrivateOptions(restart: true);
            if (!SelfHosted && session is null)
                ReconcileSession();
            pairingMessage = null;
        }
        else
        {
            if (unauthorized)
                profileReady = false;
            pairingMessage = unauthorized ? "登录已失效，请重新登录。" : "无法刷新账号配置，请检查网络。";
        }
        UpdateControls();
    }

    private static bool TryNodeAddress(string? text, out Uri uri) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out uri!)
        && uri.Scheme is "https" or "wss" or "http" or "ws"
        && uri.Host.Length > 0 && uri.Port != 0 && uri.UserInfo.Length == 0 && uri.AbsolutePath == "/"
        && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    private static bool TryFingerprint(string? text, out string value)
    {
        value = (text ?? "").Trim().Replace(":", "").Replace("-", "");
        return value.Length == 0 || value.Length == 64 && value.All(char.IsAsciiHexDigit);
    }

    internal sealed record NodeCredential(string Address, string Token, string Fingerprint, string? DeviceId = null)
    {
        public SuiDaoServer ToServer()
        {
            var uri = new Uri(Address);
            var tls = uri.Scheme is "https" or "wss";
            return new SuiDaoServer
            {
                Protocol = tls ? "wss" : "ws",
                ServerAddr = uri.IdnHost,
                ServerPort = uri.Port > 0 ? uri.Port : tls ? 443 : 80,
                CertificateFingerprint = Fingerprint,
            };
        }
    }
}
