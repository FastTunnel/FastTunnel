using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia.Controls;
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

    private void StartPeerPorts(string token, bool enabled)
    {
        StopPeerPorts();
        PeerPortsPanel.IsVisible = enabled;
        if (!enabled)
            return;

        PeerLocalPorts.Children.Clear();
        PeerRemotePorts.ItemsSource = null;
        PeerPublishStatus.IsVisible = false;
        PeerCopyAddress.IsVisible = false;
        PeerConnectionStatus.Text = "";
        PeerListStatus.Text = "正在查询已共享的端口…";
        try
        {
            var node = new SuiDaoServer { ServerAddr = agent.ServerAddr, ServerPort = agent.ServerPort };
            var state = new PeerPortsSession(node, token, CredentialStore.MeshCertificate());
            peerPorts = state;
            state.Tasks.Add(WatchPeerPortsAsync(state));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            PeerListStatus.Text = "无法读取设备凭据，请重新登录。";
        }
        UpdatePeerConnectButton();
    }

    private Task StopPeerPorts()
    {
        if (peerPorts is { } state)
        {
            peerPorts = null;
            PeerPortsPanel.IsVisible = false;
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

    private async void RefreshPeerPorts(object? sender, RoutedEventArgs e)
    {
        if (peerPorts is { } state)
            await RefreshPeerPortsAsync(state);
    }

    private async Task RefreshPeerPortsAsync(PeerPortsSession state)
    {
        if (state.Refreshing)
            return;
        state.Refreshing = true;
        try
        {
            var results = await state.Client.ListAsync(state.Lifetime.Token);
            if (peerPorts != state)
                return;

            var ports = results.Select(port => new PeerPortChoice(port)).ToArray();
            var selected = PeerRemotePorts.SelectedItem as PeerPortChoice;
            if (PeerRemotePorts.ItemsSource is not PeerPortChoice[] current || !current.SequenceEqual(ports))
            {
                PeerRemotePorts.ItemsSource = ports;
                PeerRemotePorts.SelectedItem = Array.Find(ports, choice => choice == selected);
            }
            PeerListStatus.Text = ports.Length == 0 ? "其他设备暂无已共享的端口。" : $"发现 {ports.Length} 个共享端口。";
        }
        catch (OperationCanceledException) when (state.Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (peerPorts == state)
            {
                PeerRemotePorts.ItemsSource = null;
                PeerListStatus.Text = "暂时无法查询共享端口，稍后重试。";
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
        if (state.Published.Contains(port))
        {
            PeerPublishStatus.Text = "这个端口已在共享列表中。";
            PeerPublishStatus.IsVisible = true;
            return;
        }

        PeerPublishStatus.IsVisible = false;
        PeerPublishPort.Text = "";
        var details = new TextBlock { Text = $"TCP {port} · 正在共享…", VerticalAlignment = VerticalAlignment.Center };
        details.Classes.Add("hint");
        var stopButton = new Button { Content = "停止共享", HorizontalAlignment = HorizontalAlignment.Right };
        stopButton.Classes.Add("action");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(stopButton, 1);
        row.Children.Add(details);
        row.Children.Add(stopButton);
        PeerLocalPorts.Children.Add(row);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(state.Lifetime.Token);
        stopButton.Click += (_, _) =>
        {
            if (stopButton.IsEnabled)
            {
                stopButton.IsEnabled = false;
                lifetime.Cancel();
            }
        };
        state.Published.Add(port);
        state.Track(RunPublicationAsync(state, port, details, row, lifetime));
    }

    private async Task RunPublicationAsync(PeerPortsSession state, int port, TextBlock details, Grid row,
        CancellationTokenSource lifetime)
    {
        try
        {
            await state.Client.PublishAsync(port, online => Dispatcher.UIThread.Post(() =>
            {
                if (peerPorts == state && PeerLocalPorts.Children.Contains(row))
                    details.Text = online ? $"TCP {port} · 已共享给同账号设备" : $"TCP {port} · 正在重新注册…";
            }), lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            state.Published.Remove(port);
            if (peerPorts == state)
                PeerLocalPorts.Children.Remove(row);
            lifetime.Dispose();
        }
    }

    private void PeerPortSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdatePeerConnectButton();

    private void UpdatePeerConnectButton()
    {
        if (PeerConnectButton is null)
            return;
        var active = peerPorts?.Connection is not null;
        PeerConnectButton.Content = active ? "断开" : "打洞连接";
        PeerConnectButton.IsEnabled = peerPorts is not null && (active || PeerRemotePorts.SelectedItem is PeerPortChoice);
    }

    private void ConnectPeerPort(object? sender, RoutedEventArgs e)
    {
        if (peerPorts is not { } state)
            return;
        if (state.Connection is { } active)
        {
            active.Cancel();
            return;
        }
        if (PeerRemotePorts.SelectedItem is not PeerPortChoice selected)
            return;

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(state.Lifetime.Token);
        state.Connection = lifetime;
        PeerConnectionStatus.Text = $"正在与 {selected} 建立 UDP 直连…";
        UpdatePeerConnectButton();
        state.Track(RunPeerConnectionAsync(state, selected.Port, lifetime));
    }

    private async Task RunPeerConnectionAsync(PeerPortsSession state, CloudPeerPort target, CancellationTokenSource lifetime)
    {
        var message = "P2P 连接已结束。";
        try
        {
            await state.Client.ConnectAsync(target, connected => Dispatcher.UIThread.Post(() =>
            {
                if (peerPorts == state && ReferenceEquals(state.Connection, lifetime) && !lifetime.IsCancellationRequested)
                {
                    state.Address = connected.LocalAddress.ToString();
                    PeerConnectionStatus.Text = $"UDP 直连已建立\n本机入口 {state.Address}\n"
                        + $"目标 {connected.Target.DeviceId} · TCP {connected.Target.Port}\n对端 UDP {connected.RemoteUdpAddress}";
                    PeerCopyAddress.IsVisible = true;
                }
            }), lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException error) when (!lifetime.IsCancellationRequested) { message = error.Message; }
        catch (Exception error) when (error is WebSocketException or SocketException or CryptographicException
            or FormatException or OperationCanceledException)
        {
            if (!lifetime.IsCancellationRequested)
                message = "UDP 打洞失败，或直连已中断。请刷新列表后重试。";
        }
        finally
        {
            state.Address = null;
            state.Connection = null;
            lifetime.Dispose();
            if (peerPorts == state)
            {
                PeerCopyAddress.IsVisible = false;
                PeerConnectionStatus.Text = message;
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
        internal readonly HashSet<int> Published = [];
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
