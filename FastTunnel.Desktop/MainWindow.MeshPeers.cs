using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using FastTunnel.Core.P2P;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    /// <summary>一处 L3 状态：状态行加在线成员列表。</summary>
    private sealed record MeshStatusView(StackPanel Group, TextBlock Status, StackPanel Peers);

    private MeshStatusView CloudMeshView => new(MeshStatusGroup, MeshStatus, MeshPeerList);
    private MeshStatusView NodeMeshView => new(NodeMeshStatusGroup, NodeMeshStatus, NodeMeshPeerList);
    private MeshStatusView ConfigMeshView => new(ConfigMeshStatusGroup, ConfigMeshStatus, ConfigMeshPeerList);

    /// <summary>状态与成员表无关（等待登录、缺权限、服务不可用），列表随之作废。</summary>
    private void SetMeshStatus(MeshStatusView view, string text) => SetMeshStatus(view, text, []);

    /// <summary><c>peers</c> 为 null 表示这条消息只带状态文本，保留现有列表。</summary>
    private void SetMeshStatus(MeshStatusView view, string text, MeshPeer[]? peers)
    {
        view.Status.Text = text;
        if (peers is not null)
            SyncMeshPeers(view, peers);
    }

    /// <summary>按设备编号增量对齐列表：设备上下线只增删对应行，同一编号始终只占一行。</summary>
    private void SyncMeshPeers(MeshStatusView view, MeshPeer[] peers)
    {
        var rows = peers
            .GroupBy(peer => peer.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderByDescending(peer => peer.Local)
            .ThenBy(peer => peer.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var current = view.Peers.Children;
        if (current.Count == rows.Length && current.Zip(rows).All(pair => Equals(pair.First.Tag, pair.Second)))
            return;

        current.Clear();
        foreach (var peer in rows)
            current.Add(CreateMeshPeerRow(peer, view.Peers == MeshPeerList));
    }

    private Control CreateMeshPeerRow(MeshPeer peer, bool canLabel)
    {
        var address = new SelectableTextBlock
        {
            Text = MeshPeerAddress(peer, canLabel),
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#5F6C83")),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = new Button
        {
            Classes = { "action", "compact" },
            Content = "复制 IP",
            Tag = peer.Ip,
        };
        copy.Click += CopyMeshPeerAddress;
        AutomationProperties.SetName(copy, $"复制 {peer.Hostname} 的虚拟 IP");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (canLabel)
            actions.Children.Add(CreateMeshLabelButton(peer, address));
        actions.Children.Add(copy);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Tag = peer };
        if (CreateMeshBadge(peer) is { } badge)
            row.Children.Add(badge);
        Grid.SetColumn(address, 1);
        row.Children.Add(address);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }

    private string MeshPeerAddress(MeshPeer peer, bool showLabel)
    {
        var address = $"{peer.Hostname}  {peer.Ip}";
        if (!showLabel)
            return address;

        var label = preferences.MeshDeviceLabels?.GetValueOrDefault(peer.Id);
        if (string.IsNullOrWhiteSpace(label) && peer.Local)
            label = Environment.MachineName;
        return string.IsNullOrWhiteSpace(label) ? address : $"{label}\n{address}";
    }

    private Button CreateMeshLabelButton(MeshPeer peer, SelectableTextBlock address)
    {
        var editor = new TextBox { PlaceholderText = "例如 公司电脑", MaxLength = 48, MinWidth = 180 };
        var error = new TextBlock { Text = "无法保存设备备注。", IsVisible = false };
        var save = new Button { Content = "保存" };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 8, Children = { editor, error, save } } };
        flyout.Opened += (_, _) =>
        {
            editor.Text = preferences.MeshDeviceLabels?.GetValueOrDefault(peer.Id) ?? "";
            error.IsVisible = false;
        };
        save.Click += (_, _) =>
        {
            var previous = preferences;
            var labels = new Dictionary<string, string>(previous.MeshDeviceLabels ?? [], StringComparer.OrdinalIgnoreCase);
            var label = editor.Text?.Trim();
            if (string.IsNullOrEmpty(label))
                labels.Remove(peer.Id);
            else
                labels[peer.Id] = label;
            preferences = previous with { MeshDeviceLabels = labels };
            if (!SavePreferences())
            {
                preferences = previous;
                error.IsVisible = true;
                return;
            }
            address.Text = MeshPeerAddress(peer, showLabel: true);
            flyout.Hide();
        };

        var button = new Button { Classes = { "action", "compact" }, Content = "备注", Flyout = flyout };
        AutomationProperties.SetName(button, $"编辑 {peer.Hostname} 的本机备注");
        return button;
    }

    /// <summary>
    /// 本机之外的成员按本端通道实况标注：目录里有这台设备，不等于现在能把包交到它手上，
    /// 也不等于流量真的直达对方。对端进程没上报可达性时留空；只说就绪而没说链路类型时，也不冒充直连。
    /// </summary>
    private static Border? CreateMeshBadge(MeshPeer peer)
    {
        if (peer.Local)
        {
            var badge = new Border
            {
                Classes = { "meshLocal" },
                Child = new TextBlock { Text = "本机" },
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(badge, "这台设备");
            return badge;
        }

        if (peer.Ready is not { } ready)
            return null;

        var mode = MeshLinkModes.Parse(peer.Mode);
        var text = ready
            ? peer.Dropped is > 0 ? $"{mode.Text()} · 队列丢包 {peer.Dropped}" : mode.Text()
            : peer.Dropped is > 0 ? $"未连通 · 已丢弃 {peer.Dropped}" : "未连通";
        var style = ready ? mode switch
        {
            MeshLinkMode.Direct => "p2p",
            MeshLinkMode.Relay => "relay",
            _ => "ready",
        } : "down";
        var link = new Border
        {
            Classes = { "meshLink", style },
            Child = new TextBlock { Text = text },
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(link, !ready
            ? $"到 {peer.Hostname} 的通道未就绪，已丢弃 {peer.Dropped ?? 0} 个包"
            : $"到 {peer.Hostname} 的通道已就绪，{text}");
        return link;
    }

    private async void CopyMeshPeerAddress(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string ip } button || Clipboard is null)
            return;
        try
        {
            await Clipboard.SetTextAsync(ip);
            button.Content = "已复制";
        }
        catch (Exception)
        {
            button.Content = "复制失败";
        }
        _ = RestoreMeshCopyLabel(button);
    }

    private static async Task RestoreMeshCopyLabel(Button button)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (button.IsLoaded && button.Content as string == "已复制")
            button.Content = "复制 IP";
    }
}
