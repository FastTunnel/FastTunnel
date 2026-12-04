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
            current.Add(CreateMeshPeerRow(peer));
    }

    private Control CreateMeshPeerRow(MeshPeer peer)
    {
        var address = new SelectableTextBlock
        {
            Text = $"{peer.Hostname}  {peer.Ip}",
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

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Tag = peer };
        if (CreateMeshBadge(peer) is { } badge)
            row.Children.Add(badge);
        Grid.SetColumn(address, 1);
        row.Children.Add(address);
        Grid.SetColumn(copy, 2);
        row.Children.Add(copy);
        return row;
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
            ? mode.Text()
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
            : mode is null ? $"到 {peer.Hostname} 的通道已就绪" : $"到 {peer.Hostname} 的通道已就绪，{mode.Text()}");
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
