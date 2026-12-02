using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly Version CurrentDesktopVersion =
        new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));
    [SupportedOSPlatformGuard("windows")]
    private static bool SupportsDesktopUpdates =>
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private readonly DesktopUpdates desktopUpdates = new(UpdateHttp, Path.Combine(CredentialStore.DirectoryPath, "updates"));
    private DesktopUpdates.Package? updatePackage;
    private Uri? updateReleasePage;
    private CancellationTokenSource? updateWork;
    private string? downloadedUpdatePath;
    private bool updateDownloadStarted;

    private async void CheckForUpdates(object? sender, RoutedEventArgs e) => await CheckForUpdatesAsync(quiet: false);

    private async Task CheckForUpdatesAsync(bool quiet)
    {
        if (closing || !SupportsDesktopUpdates || updateWork is not null)
            return;

        using var work = new CancellationTokenSource();
        updateWork = work;
        CheckUpdateButton.IsEnabled = false;
        DownloadUpdateButton.IsVisible = UpdateProgressPanel.IsVisible = OpenUpdateFolderButton.IsVisible = false;
        UpdateNav.IsVisible = false;
        updatePackage = null;
        updateReleasePage = null;
        downloadedUpdatePath = null;
        updateDownloadStarted = false;
        if (!quiet)
            SetUpdateStatus("正在检查更新…");
        try
        {
            var release = await desktopUpdates.CheckAsync(MeshServiceClient.IsInstalledDesktop(), work.Token);
            if (closing)
                return;

            if (release is null && !quiet)
                SetUpdateStatus("暂未找到正式发布版本。");
            else if (release is not null && release.Version > CurrentDesktopVersion)
            {
                if (release.Package is { } package)
                {
                    updatePackage = package;
                    updateReleasePage = release.Page;
                    UpdateCenterVersion.Text = $"FastTunnel {release.Version} 已发布 · 当前版本 {CurrentDesktopVersion}";
                    ShowReleaseNotes(release.Notes);
                    SetUpdateNavLabel("更新", "软件更新");
                    UpdateNav.IsVisible = true;
                    SetUpdateStatus($"发现版本 {package.Version}");
                    ShowUpdateDownloadAction(package);
                }
                else if (!quiet)
                    SetUpdateStatus($"发现版本 {release.Version}，暂无可校验的 Windows x64 更新包。");
            }
            else if (!quiet)
                SetUpdateStatus("当前已是最新版本。");
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or IOException or UnauthorizedAccessException)
        {
            if (!quiet && !closing)
                SetUpdateStatus("无法检查更新，请检查网络后重试。");
        }
        finally
        {
            updateWork = null;
            CheckUpdateButton.IsEnabled = !closing;
        }
    }

    private async void UpdateCenterOpened(object? sender, EventArgs e)
    {
        if (!closing && !updateDownloadStarted && updatePackage is { } package && updateWork is null)
            await DownloadUpdateAsync(package);
    }

    private void CloseUpdateCenter(object? sender, RoutedEventArgs e) => UpdateNav.Flyout?.Hide();

    private void OpenUpdateRelease(object? sender, RoutedEventArgs e)
    {
        if (updateReleasePage is { } page && !TryOpenBrowserPage(page.AbsoluteUri))
            SetUpdateStatus("无法打开发布页面，请检查默认浏览器。");
    }

    private async void DownloadUpdate(object? sender, RoutedEventArgs e)
    {
        if (closing || updatePackage is not { } package)
            return;
        if (updateWork is { } pending)
        {
            DownloadUpdateButton.IsEnabled = false;
            pending.Cancel();
            return;
        }
        if (downloadedUpdatePath is { } path)
        {
            if (IsInstaller(package))
                await InstallUpdateAsync(package, path);
            else
                OpenUpdateFolder(sender, e);
            return;
        }

        await DownloadUpdateAsync(package);
    }

    private async Task DownloadUpdateAsync(DesktopUpdates.Package package)
    {
        updateDownloadStarted = true;
        using var work = new CancellationTokenSource();
        updateWork = work;
        CheckUpdateButton.IsEnabled = false;
        DownloadUpdateButton.Content = "暂停下载";
        SetUpdateStatus($"正在下载 {package.Version}…");
        var progress = new Progress<long>(bytes =>
        {
            if (!closing && updateWork == work)
                ShowUpdateProgress(bytes, package.Size);
        });
        try
        {
            downloadedUpdatePath = await desktopUpdates.DownloadAsync(package, progress, work.Token);
            if (closing)
                return;
            ShowUpdateProgress(package.Size, package.Size);
            OpenUpdateFolderButton.IsVisible = true;
            if (IsInstaller(package))
            {
                DownloadUpdateButton.Content = "安装";
                SetUpdateNavLabel("安装", "安装更新");
                SetUpdateStatus("下载已完成。点击「安装」启动 Windows 安装向导。");
            }
            else
            {
                DownloadUpdateButton.Content = "打开下载位置";
                OpenUpdateFolderButton.IsVisible = false;
                SetUpdateNavLabel("打开", "打开更新包");
                SetUpdateStatus("便携版已下载并校验，打开下载位置后可解压使用。");
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (!closing)
                SetUpdateStatus("下载已暂停。");
        }
        catch (InvalidDataException error)
        {
            SetUpdateStatus(error.Message);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            SetUpdateStatus("下载中断，请检查网络或磁盘后重试。");
        }
        finally
        {
            updateWork = null;
            CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = !closing;
            if (!closing && downloadedUpdatePath is null)
                ShowUpdateDownloadAction(package);
        }
    }

    private async Task InstallUpdateAsync(DesktopUpdates.Package package, string path)
    {
        using var work = new CancellationTokenSource();
        updateWork = work;
        CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = false;
        SetUpdateStatus("正在验证安装包…");
        try
        {
            if (!File.Exists(path) || !await DesktopUpdates.IsValidAsync(path, package, work.Token))
            {
                downloadedUpdatePath = null;
                OpenUpdateFolderButton.IsVisible = false;
                SetUpdateNavLabel("更新", "软件更新");
                ShowUpdateDownloadAction(package);
                SetUpdateStatus("安装包已移动或校验失败，请重新下载。");
                return;
            }

            work.Token.ThrowIfCancellationRequested();
            using var installer = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                ArgumentList = { "/i", path, "/norestart" },
            });
            if (installer is null)
                SetUpdateStatus("无法启动 Windows 安装向导。");
            else
            {
                UpdateNav.Flyout?.Hide();
                Close();
            }
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SetUpdateStatus("无法启动 Windows 安装向导。");
        }
        finally
        {
            updateWork = null;
            CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = !closing;
        }
    }

    private static bool IsInstaller(DesktopUpdates.Package package) => Path.GetExtension(package.Name) == ".msi";

    private void SetUpdateNavLabel(string label, string accessibleName)
    {
        UpdateNavLabel.Text = label;
        AutomationProperties.SetName(UpdateNav, accessibleName);
    }

    private void ShowReleaseNotes(string? notes)
    {
        UpdateCenterNotes.Children.Clear();
        var content = string.IsNullOrWhiteSpace(notes) ? "本次发布未填写更新说明。" : notes.Trim();
        foreach (var raw in content[..Math.Min(content.Length, 16000)].Split('\n').Take(160))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            var heading = line.StartsWith('#');
            var text = heading ? line.TrimStart('#').TrimStart() :
                line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)
                    ? "• " + line[2..] : line;
            UpdateCenterNotes.Children.Add(new SelectableTextBlock
            {
                Text = text.Replace("**", ""),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
            });
        }
    }

    private void ShowUpdateDownloadAction(DesktopUpdates.Package package)
    {
        long bytes;
        try { bytes = desktopUpdates.DownloadedBytes(package); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { bytes = 0; }
        DownloadUpdateButton.Content = bytes > 0 ? "继续下载" : "下载更新";
        DownloadUpdateButton.IsVisible = true;
        ShowUpdateProgress(bytes, package.Size);
    }

    private void ShowUpdateProgress(long bytes, long total)
    {
        UpdateProgressPanel.IsVisible = true;
        UpdateProgressBar.Value = 100.0 * bytes / total;
        UpdateProgressText.Text = $"{bytes / 1048576.0:F1} / {total / 1048576.0:F1} MB";
    }

    private void SetUpdateStatus(string message)
    {
        UpdateStatus.Text = message;
        UpdateStatus.IsVisible = true;
    }

    private void OpenUpdateFolder(object? sender, RoutedEventArgs e)
    {
        if (downloadedUpdatePath is not { } path || !File.Exists(path))
        {
            SetUpdateStatus("更新文件已移动或删除，请重新检查更新。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.GetDirectoryName(path)! } });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SetUpdateStatus("无法打开下载位置。");
        }
    }
}
