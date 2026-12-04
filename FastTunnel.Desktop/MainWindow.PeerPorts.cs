using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Logging.Abstractions;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private PeerPortsSession? peerPorts;
    private Task peerPortsStopped = Task.CompletedTask;
    private int peerPortsGeneration;
    private string? peerDeviceFilter;

    private async void StartPeerPorts(string token)
    {
        var generation = ++peerPortsGeneration;
        await peerPortsStopped;
        if (closing || generation != peerPortsGeneration || !preferences.CloudPeer || savedToken != token || peerPorts is not null)
            return;

        PeerLocalPorts.Children.Clear();
        PeerRemotePorts.ItemsSource = null;
        PeerPublishStatus.IsVisible = false;
        PeerCopyAddress.IsVisible = false;
        PeerConnectionStatus.Text = "";
        PeerDeviceStatus.Text = "正在发现同账号设备…";
        PeerDeviceChips.Children.Clear();
        peerDeviceFilter = null;
        PeerListStatus.Text = "";
        try
        {
            var node = new SuiDaoServer { ServerAddr = agent.ServerAddr, ServerPort = agent.ServerPort };
            var state = new PeerPortsSession(node, token, CredentialStore.SigningCertificate());
            peerPorts = state;
            SharePeerButton.IsEnabled = true;
            foreach (var share in preferences.SharedPorts ?? [])
                AddPeerShareRow(state, share);
            state.Tasks.Add(WatchPeerPortsAsync(state));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            PeerDeviceStatus.Text = "无法读取设备凭据，请重新登录。";
        }
        UpdatePeerConnectButton();
    }

    private Task StopPeerPorts()
    {
        peerPortsGeneration++;
        if (peerPorts is { } state)
        {
            peerPorts = null;
            PeerLocalPorts.Children.Clear();
            PeerRemotePorts.ItemsSource = null;
            PeerRemotePorts.IsVisible = false;
            PeerCopyAddress.IsVisible = false;
            PeerConnectionStatus.Text = "";
            PeerDeviceChips.Children.Clear();
            peerDeviceFilter = null;
            UpdatePeerConnectButton();
            peerPortsStopped = Task.WhenAll(peerPortsStopped, state.StopAsync());
        }
        return peerPortsStopped;
    }

    private async Task WatchPeerPortsAsync(PeerPortsSession state)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
        try
        {
            do { await RefreshPeerPortsAsync(state); }
            while (await timer.WaitForNextTickAsync(state.Lifetime.Token));
        }
        catch (OperationCanceledException) when (state.Lifetime.IsCancellationRequested) { }
    }

    private async Task RefreshPeerPortsAsync(PeerPortsSession state)
    {
        if (state.Refreshing)
            return;
        state.Refreshing = true;
        try
        {
            var discovery = state.Client.DiscoverDevicesAsync(state.Lifetime.Token);
            var shared = state.Client.ListAsync(state.Lifetime.Token);
            await Task.WhenAll(discovery, shared);
            var devices = await discovery;
            var results = await shared;
            if (peerPorts != state)
                return;

            var online = devices.Concat(results.Select(port => port.DeviceId)).Distinct().Order(StringComparer.Ordinal).ToArray();
            PeerDeviceStatus.Text = online.Length == 0
                ? "暂未发现其他设备。在另一台电脑登录同一账号并开启 P2P。"
                : $"在线设备（{online.Length}）";
            PeerDeviceChips.Children.Clear();
            foreach (var deviceId in online)
            {
                var chip = new Button
                {
                    Content = deviceId,
                    Tag = deviceId,
                    Classes = { "deviceChip" },
                    Margin = new Thickness(4, 2),
                };
                chip.Click += OpenPeerDeviceConnect;
                AutomationProperties.SetName(chip, $"连接 {deviceId} 的共享端口");
                PeerDeviceChips.Children.Add(chip);
            }

            var visible = results.Where(port => peerDeviceFilter is null || port.DeviceId == peerDeviceFilter)
                .Select(port => new PeerPortChoice(port)).ToArray();
            var selected = preferences.PeerTarget is { } target ? new PeerPortChoice(target) : PeerRemotePorts.SelectedItem as PeerPortChoice;
            if (PeerRemotePorts.ItemsSource is not PeerPortChoice[] current || !current.SequenceEqual(visible))
            {
                PeerRemotePorts.ItemsSource = visible;
                PeerRemotePorts.SelectedItem = Array.Find(visible, choice => choice == selected);
            }
            if (PeerRemotePorts.SelectedItem is null && visible.Length > 0)
                PeerRemotePorts.SelectedIndex = 0;
            if (preferences.PeerTarget is { } configured && state.Connection is null)
            {
                if (results.Contains(configured))
                    StartPeerConnection(state, configured);
                else
                    PeerConnectionStatus.Text = $"等待 {configured.DeviceId} · TCP {configured.Port} 上线。";
            }
            PeerRemotePorts.IsVisible = visible.Length > 0;
            PeerListStatus.Text = visible.Length == 0
                ? peerDeviceFilter is not null ? "这个设备暂未共享端口。" : "暂无共享端口。"
                : "";
        }
        catch (OperationCanceledException) when (state.Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (peerPorts == state)
            {
                PeerRemotePorts.ItemsSource = null;
                PeerRemotePorts.IsVisible = false;
                PeerDeviceStatus.Text = (error as HttpRequestException)?.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "节点未接受当前登录，请重新登录。",
                    HttpStatusCode.NotFound => "当前节点没有启用 P2P 发现。",
                    _ => "暂时无法连接 P2P 节点，正在重试。",
                };
            }
        }
        finally
        {
            state.Refreshing = false;
            if (peerPorts == state)
                UpdatePeerConnectButton();
        }
    }

    private void PublishPeerPort(object? sender, RoutedEventArgs e)
    {
        if (peerPorts is not { } state)
            return;
        if (!int.TryParse(PeerPublishPort.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            PeerPublishStatus.Text = "请输入 1–65535 的本机 TCP 端口。";
            PeerPublishStatus.IsVisible = true;
            return;
        }
        if ((preferences.SharedPorts ?? []).Any(share => share.Port == port))
        {
            PeerPublishStatus.Text = "这个端口已在共享列表中。";
            PeerPublishStatus.IsVisible = true;
            return;
        }

        var previous = preferences;
        var share = new DesktopPreferences.PeerShare(port, true);
        preferences = preferences with { SharedPorts = [.. (preferences.SharedPorts ?? []), share] };
        if (!SavePreferences())
        {
            preferences = previous;
            return;
        }
        PeerPublishStatus.IsVisible = false;
        PeerPublishPort.Text = "";
        AddPeerShareRow(state, share);
    }

    private void AddPeerShareRow(PeerPortsSession state, DesktopPreferences.PeerShare share)
    {
        var port = share.Port;
        var details = new TextBlock { Text = $"TCP {port} · 已关闭", VerticalAlignment = VerticalAlignment.Center };
        details.Classes.Add("hint");
        var toggle = new ToggleSwitch { IsChecked = share.Enabled, OnContent = "开", OffContent = "关" };
        toggle.SetValue(Avalonia.Automation.AutomationProperties.NameProperty, $"共享 TCP {port}");
        var delete = new Button { Content = "删除", IsEnabled = !share.Enabled };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        AddField(row, details, 0);
        AddField(row, toggle, 1);
        AddField(row, delete, 2);
        delete.Classes.Add("action");
        var card = new Border { Child = row };
        card.Classes.Add("inset");
        PeerLocalPorts.Children.Add(card);

        CancellationTokenSource? active = null;
        var reverting = false;
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (reverting || peerPorts != state)
                return;
            var previous = preferences;
            var enabled = toggle.IsChecked == true;
            preferences = preferences with
            {
                SharedPorts = [.. (preferences.SharedPorts ?? []).Select(item => item.Port == port ? item with { Enabled = enabled } : item)],
            };
            if (!SavePreferences())
            {
                preferences = previous;
                reverting = true;
                toggle.IsChecked = !enabled;
                reverting = false;
                return;
            }

            delete.IsEnabled = !enabled && active is null;
            if (enabled)
                BeginPublication();
            else if (active is not null)
            {
                toggle.IsEnabled = false;
                active.Cancel();
            }
            else
                details.Text = $"TCP {port} · 已关闭";
        };
        delete.Click += (_, _) =>
        {
            var previous = preferences;
            preferences = preferences with { SharedPorts = [.. (preferences.SharedPorts ?? []).Where(item => item.Port != port)] };
            if (!SavePreferences())
            {
                preferences = previous;
                return;
            }
            PeerLocalPorts.Children.Remove(card);
        };
        if (share.Enabled)
            BeginPublication();

        void BeginPublication()
        {
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(state.Lifetime.Token);
            active = lifetime;
            details.Text = $"TCP {port} · 正在共享…";
            state.Track(RunPublicationAsync(lifetime));
        }

        async Task RunPublicationAsync(CancellationTokenSource lifetime)
        {
            try
            {
                // Keep the provider's network continuations off Avalonia's dispatcher.
                await Task.Run(() => state.Client.PublishAsync(port, online => Dispatcher.UIThread.Post(() =>
                {
                    if (peerPorts == state && active == lifetime && !lifetime.IsCancellationRequested)
                        details.Text = online ? $"TCP {port} · 已共享给同账号设备" : $"TCP {port} · 正在重新注册…";
                }), lifetime.Token), lifetime.Token);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or HttpRequestException or CryptographicException or WebSocketException)
            {
                details.Text = $"TCP {port} · 共享失败，请关闭后重试。";
            }
            finally
            {
                active = null;
                lifetime.Dispose();
                if (peerPorts == state && toggle.IsChecked != true)
                {
                    details.Text = $"TCP {port} · 已关闭";
                    toggle.IsEnabled = delete.IsEnabled = true;
                }
            }
        }
    }

    private void PeerPortSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdatePeerConnectButton();

    private void OpenPeerDeviceConnect(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string deviceId })
            return;
        peerDeviceFilter = deviceId;
        ShowPeerSection("connect", PeerConnectAction);
        if (PeerRemotePorts.ItemsSource is PeerPortChoice[] ports && ports.Length > 0)
            PeerRemotePorts.SelectedIndex = 0;
        PeerConnectButton.Focus();
    }

    private void UpdatePeerConnectButton()
    {
        if (PeerConnectButton is null)
            return;
        var wanted = preferences.PeerTarget is not null;
        updatingSwitches = true;
        PeerConnectButton.IsChecked = wanted;
        updatingSwitches = false;
        PeerConnectButton.IsEnabled = wanted || peerPorts is not null && PeerRemotePorts.SelectedItem is PeerPortChoice;
        PeerRemotePorts.IsEnabled = !wanted;
        if (PeerListenPort is not null)
            PeerListenPort.IsEnabled = !wanted;
    }

    private void ConnectPeerPort(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || closing)
            return;

        var previous = preferences;
        var choice = PeerConnectButton.IsChecked == true ? PeerRemotePorts.SelectedItem as PeerPortChoice : null;
        var localPort = preferences.PeerListenPort;
        if (choice is not null)
        {
            if (string.IsNullOrWhiteSpace(PeerListenPort.Text))
                localPort = 0;
            else if (!TryGetPort(PeerListenPort, out localPort))
            {
                PeerConnectionStatus.Text = "本机监听端口应为 1–65535，留空可自动分配。";
                UpdatePeerConnectButton();
                return;
            }
        }
        preferences = preferences with { PeerTarget = choice?.Port, PeerListenPort = localPort };
        if (!SavePreferences())
        {
            preferences = previous;
            UpdatePeerConnectButton();
            return;
        }
        if (peerPorts is { } state)
        {
            if (choice is not null && state.Connection is null)
                StartPeerConnection(state, choice.Port);
            else
                state.Connection?.Cancel();
        }
        UpdatePeerConnectButton();
    }

    private void StartPeerConnection(PeerPortsSession state, CloudPeerPort target)
    {
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(state.Lifetime.Token);
        state.Connection = lifetime;
        PeerConnectionStatus.Text = $"正在与 {target.DeviceId} · TCP {target.Port} 建立 UDP 直连…";
        state.Track(RunPeerConnectionAsync(state, target, preferences.PeerListenPort, lifetime));
    }

    private async Task RunPeerConnectionAsync(PeerPortsSession state, CloudPeerPort target, int localPort, CancellationTokenSource lifetime)
    {
        var message = "P2P 连接已结束。";
        string? lastDisconnect = null;
        var connectedPreviously = false;
        try
        {
            // Only the status updates belong on the UI thread.
            await Task.Run(() => state.Client.ConnectAsync(target, localPort, connected => Dispatcher.UIThread.Post(() =>
            {
                if (peerPorts == state && ReferenceEquals(state.Connection, lifetime) && !lifetime.IsCancellationRequested)
                {
                    connectedPreviously = true;
                    state.Address = connected.LocalAddress.ToString();
                    PeerConnectionStatus.Text = $"连接已建立\n本机入口 {state.Address}\n"
                        + $"目标 {connected.Target.DeviceId} · TCP {connected.Target.Port}";
                    if (lastDisconnect is not null)
                        PeerConnectionStatus.Text += $"\n上次中断：{lastDisconnect}";
                    PeerCopyAddress.IsVisible = true;
                }
            }), (address, reason) => Dispatcher.UIThread.Post(() =>
            {
                if (peerPorts == state && ReferenceEquals(state.Connection, lifetime) && !lifetime.IsCancellationRequested)
                {
                    if (connectedPreviously)
                    {
                        lastDisconnect = reason;
                        connectedPreviously = false;
                    }
                    state.Address = address.ToString();
                    PeerConnectionStatus.Text = $"{reason}\n正在重连 {target.DeviceId} · TCP {target.Port}\n本机入口 {state.Address}";
                    if (lastDisconnect is not null && lastDisconnect != reason)
                        PeerConnectionStatus.Text += $"\n首次中断提示：{lastDisconnect}";
                    PeerCopyAddress.IsVisible = true;
                }
            }), lifetime.Token), lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException error)
        {
            if (!lifetime.IsCancellationRequested)
                message = error.Message;
        }
        catch (SocketException error) when (localPort != 0 && error.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            message = $"本机端口 {localPort} 已被占用。关闭连接开关后可更换端口。";
        }
        catch (Exception error) when (error is WebSocketException or SocketException or CryptographicException
            or FormatException or OperationCanceledException)
        {
            if (!lifetime.IsCancellationRequested)
                message = "暂时未能直连此设备。";
        }
        finally
        {
            state.Address = null;
            state.Connection = null;
            lifetime.Dispose();
            if (peerPorts == state)
            {
                PeerCopyAddress.IsVisible = false;
                PeerConnectionStatus.Text = preferences.PeerTarget is null ? message : $"{message} 将自动重试。";
                UpdatePeerConnectButton();
            }
        }
    }

    private async void CopyPeerAddress(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || peerPorts?.Address is not { } address)
            return;
        try { await Clipboard.SetTextAsync(address); }
        catch (Exception) { }
    }

    private sealed record PeerPortChoice(CloudPeerPort Port)
    {
        public override string ToString() => $"{Port.DeviceId} · TCP {Port.Port}";
    }

    private sealed class PeerPortsSession(SuiDaoServer node, string token, X509Certificate2 certificate)
    {
        internal readonly CloudPeerPorts Client = new(node, token, certificate, NullLogger.Instance);
        internal readonly CancellationTokenSource Lifetime = new();
        internal readonly List<Task> Tasks = [];
        internal CancellationTokenSource? Connection;
        internal string? Address;
        internal bool Refreshing;

        internal void Track(Task task)
        {
            Tasks.RemoveAll(item => item.IsCompletedSuccessfully);
            Tasks.Add(task);
        }

        internal async Task StopAsync()
        {
            Lifetime.Cancel();
            await Task.WhenAll(Tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Client.Dispose();
            certificate.Dispose();
            Lifetime.Dispose();
        }
    }
}
