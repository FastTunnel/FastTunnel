using System.Threading;
using Avalonia.Threading;

namespace FastTunnel.Desktop;

// Close only hides the window, so relaunching the shortcut would otherwise spawn a
// fresh process and stack another tray icon. The first instance keeps this lock and
// surfaces its window when a second launch asks for it.
internal static class SingleInstanceGuard
{
    private const string MutexName = "Local\\FastTunnel.Desktop.SingleInstance";
    private const string ShowEventName = "Local\\FastTunnel.Desktop.Show";

    private static Mutex? instanceLock;
    private static EventWaitHandle? showRequested;

    internal static Action? ActivateRequest;

    // Returns false when another GUI instance is already running; the caller must exit.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static bool TryBecomePrimary()
    {
        try
        {
            instanceLock = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
            if (isFirst)
            {
                showRequested = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var listener = new Thread(WaitForActivate) { IsBackground = true };
                listener.Start();
                return true;
            }

            instanceLock.Dispose();
            instanceLock = null;
            NotifyExistingInstance();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // A differently elevated instance owns the lock; let this launch proceed
            // rather than blocking the user from opening the app.
            return true;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void WaitForActivate()
    {
        while (true)
        {
            try
            {
                if (showRequested!.WaitOne())
                    Dispatcher.UIThread.Post(() => ActivateRequest?.Invoke());
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void NotifyExistingInstance()
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(ShowEventName);
            existing.Set();
        }
        catch
        {
            // The running instance may not have published the handle yet or sits at a
            // higher integrity level; it still keeps its single tray icon.
        }
    }
}
