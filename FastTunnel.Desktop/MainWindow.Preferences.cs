using System.Security;
using Avalonia.Interactivity;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private bool updatingSwitches;
    private bool unprivilegedStartupPrompted;

    private void InitializeStartup()
    {
        StartupSwitch.IsEnabled = OperatingSystem.IsWindows();
        if (!OperatingSystem.IsWindows())
        {
            StartupStatus.Text = "开机自启适用于 Windows。";
            return;
        }
        try
        {
            StartupSwitch.IsChecked = WindowsStartup.IsEnabled();
            if (StartupSwitch.IsChecked == true && installedMesh && MeshServiceClient.IsInstalledDesktop())
                WindowsStartup.SetEnabled(true);
            ShowStartupStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupStatus.Text = "无法读取当前用户的自启设置。";
        }
    }

    private void StartupChanged(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || !OperatingSystem.IsWindows())
            return;

        var enabled = StartupSwitch.IsChecked == true;
        try
        {
            WindowsStartup.SetEnabled(enabled);
            ShowStartupStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            updatingSwitches = true;
            StartupSwitch.IsChecked = !enabled;
            updatingSwitches = false;
            StartupStatus.Text = "无法修改当前用户的自启设置。";
        }
    }

    private void ShowStartupStatus() => StartupStatus.Text = StartupSwitch.IsChecked == true
        ? "登录 Windows 后启动并恢复已开启的通道。"
        : "登录 Windows 时不自动启动。通道设置会保留。";

    private bool SavePreferences()
    {
        try
        {
            preferences.Save();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupStatus.Text = "无法保存通道设置，请检查本机文件权限。";
            return false;
        }
    }

    private void ChangeTunnel(TunnelRow row)
    {
        if (rebuildingRows || updatingSwitches || closing)
            return;
        CaptureRows();
        var previous = row.Draft;
        var enabled = row.Switch!.IsChecked == true;
        row.Draft = previous with { Enabled = enabled };
        if (SelfHosted && enabled && previous.Protocol == "HTTP" && string.IsNullOrWhiteSpace(previous.Label))
            row.Draft = row.Draft with { Label = $"ft-{Guid.NewGuid():N}"[..15] };
        var error = ValidateDrafts(rows.Select(item => item.Draft).Where(draft => draft.Enabled).ToArray());
        if ((enabled && error is not null) || !SaveRows())
        {
            row.Draft = previous;
            updatingSwitches = true;
            row.Switch.IsChecked = previous.Enabled;
            updatingSwitches = false;
            if (error is not null)
                PortHint.Text = error;
            return;
        }
        RebuildRows();
        UpdateControls();
        ReconcileSession();
    }

    private void PrivateOptionsChanged(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || closing)
            return;
        var previous = preferences;
        preferences = preferences with
        {
            CloudPeer = CloudPeerSwitch.IsChecked == true,
            CloudL3 = CloudL3Switch.IsChecked == true,
            NodePeer = NodePeerSwitch.IsChecked == true,
            NodeL3 = NodeL3Switch.IsChecked == true,
        };
        if (installedMesh && preferences.CloudL3 && preferences.NodeL3)
        {
            preferences = ReferenceEquals(sender, NodeL3Switch)
                ? preferences with { CloudL3 = false } : preferences with { NodeL3 = false };
            updatingSwitches = true;
            CloudL3Switch.IsChecked = preferences.CloudL3;
            NodeL3Switch.IsChecked = preferences.NodeL3;
            updatingSwitches = false;
        }
        if (!SavePreferences())
        {
            preferences = previous;
            updatingSwitches = true;
            CloudPeerSwitch.IsChecked = previous.CloudPeer;
            CloudL3Switch.IsChecked = previous.CloudL3;
            NodePeerSwitch.IsChecked = previous.NodePeer;
            NodeL3Switch.IsChecked = previous.NodeL3;
            updatingSwitches = false;
            return;
        }

        UpdateControls();
        ApplyPrivateOptions();
        if (preferences.NodePeer != previous.NodePeer || preferences.NodeL3 != previous.NodeL3)
            ReconcileSession();
    }

    private bool TryRestoreL3WithElevation(bool configuredL3 = false)
    {
        if (installedMesh || unprivilegedStartupPrompted || !Environment.GetCommandLineArgs().Contains("--startup", StringComparer.Ordinal)
            || (!configuredL3 && !(preferences.CloudL3 && savedToken is not null) && !(SelfHosted && preferences.NodeL3 && node is not null)) || !CanElevateMesh())
            return false;
        unprivilegedStartupPrompted = true;
        return RelaunchForMesh();
    }
}
