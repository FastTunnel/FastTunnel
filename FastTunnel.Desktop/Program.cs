using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace FastTunnel.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (UnixMeshProcess.IsSupported && args is ["--unix-mesh-worker", var socket, var owner])
        {
            Environment.ExitCode = UnixMeshProcess.RunWorker(socket, owner);
            return;
        }

        if (args is ["--after-process", var value] && int.TryParse(value, out var previousId))
        {
            try
            {
                using var previous = Process.GetProcessById(previousId);
                if (!previous.WaitForExit(30_000))
                    return;
            }
            catch (ArgumentException) { }
        }

        if (OperatingSystem.IsWindows() && !SingleInstanceGuard.TryBecomePrimary())
            return;

        AppBuilder.Configure<DesktopApplication>()
#if WINDOWS_DESKTOP_ONLY
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
#else
            .UsePlatformDetect()
#endif
            .StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class DesktopApplication : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            DesktopTray.Attach(this, window);
            // 开机自启（--startup）：不弹主窗口，只留托盘，启动逻辑照常执行。
            if (MainWindow.LaunchedHidden)
                _ = window.RunLaunchHiddenAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
