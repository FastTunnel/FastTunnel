using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
#if !WINDOWS_DESKTOP_ONLY
using Tmds.DBus.Protocol;
#endif

namespace FastTunnel.Desktop;

internal static partial class DesktopTray
{
    private const uint WmSysCommand = 0x0112;
    private const long SysCommandMask = 0xFFF0;
    private const long ScMinimize = 0xF020;
    private const int SmRemoteSession = 0x1000;

    internal static void Attach(Application app, Window window)
    {
        var exiting = false;
        var checkingTray = false;
        var menu = new NativeMenu();
        var show = new NativeMenuItem("打开 FastTunnel");
        var exit = new NativeMenuItem("退出 FastTunnel");
        show.Click += (_, _) => Dispatcher.UIThread.Post(RestoreWindow);
        exit.Click += (_, _) => Dispatcher.UIThread.Post(window.Close);
        menu.Items.Add(show);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        var tray = new TrayIcon { Icon = window.Icon, ToolTipText = "FastTunnel", Menu = menu };
        tray.Clicked += (_, _) => Dispatcher.UIThread.Post(RestoreWindow);
        TrayIcon.SetIcons(app, new TrayIcons { tray });
        SingleInstanceGuard.ActivateRequest = RestoreWindow;

        if (OperatingSystem.IsWindows())
            Win32Properties.AddWndProcHookCallback(window, OnWindowsMessage);

        if (app.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation)
        {
            activation.Activated += OnActivated;
            window.Closed += (_, _) => activation.Activated -= OnActivated;
        }

        window.Closing += (_, args) =>
        {
            if (exiting || args.IsProgrammatic
                || args.CloseReason is not (WindowCloseReason.WindowClosing or WindowCloseReason.ApplicationShutdown))
            {
                exiting = true;
                return;
            }

            args.Cancel = true;
            if (OperatingSystem.IsLinux())
                _ = HideLinuxWindowAsync();
            else
                window.Hide();
        };

        void OnActivated(object? sender, ActivatedEventArgs args)
        {
            if (args.Kind == ActivationKind.Reopen)
                Dispatcher.UIThread.Post(RestoreWindow);
        }

        nint OnWindowsMessage(nint handle, uint message, nint wParam, nint lParam, ref bool handled)
        {
            if (!exiting && message == WmSysCommand && (wParam.ToInt64() & SysCommandMask) == ScMinimize
                && GetSystemMetrics(SmRemoteSession) != 0)
            {
                // Avoid the native minimize transition inside an RDP session carried by this app.
                handled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!exiting)
                        window.Hide();
                });
            }

            return 0;
        }

        void RestoreWindow()
        {
            if (exiting)
                return;
            if (!window.IsVisible)
                window.Show();
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }

        async Task HideLinuxWindowAsync()
        {
            if (checkingTray)
                return;
            checkingTray = true;
            var canHide = tray.NativeMenuExporter is not null && await HasLinuxTrayHostAsync();
            checkingTray = false;
            if (exiting)
                return;
            if (canHide)
                window.Hide();
            else
                window.WindowState = WindowState.Minimized;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

#if WINDOWS_DESKTOP_ONLY
    private static Task<bool> HasLinuxTrayHostAsync() => Task.FromResult(false);
#else
    private static async Task<bool> HasLinuxTrayHostAsync()
    {
        try
        {
            var connection = DBusConnection.Session;
            const string watcher = "org.kde.StatusNotifierWatcher";
            Task<bool> registered;
            using (var request = connection.GetMessageWriter())
            {
                request.WriteMethodCallHeader(destination: watcher, path: "/StatusNotifierWatcher",
                    @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss");
                request.WriteString(watcher);
                request.WriteString("IsStatusNotifierHostRegistered");
                registered = connection.CallMethodAsync(request.CreateMessage(), static (message, _) =>
                    message.GetBodyReader().ReadVariantValue().GetBool());
            }
            return await registered.WaitAsync(TimeSpan.FromMilliseconds(750));
        }
        catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or TimeoutException or IOException
            or System.Net.Sockets.SocketException)
        {
            return false;
        }
    }
#endif
}
