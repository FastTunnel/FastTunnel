using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FastTunnel.Desktop;

[SupportedOSPlatform("windows")]
internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "FastTunnel.Desktop";

    internal static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Entry) is string;
    }

    internal static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定客户端启动路径。");
            var args = Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                ? $"\"{Path.Combine(AppContext.BaseDirectory, "FastTunnel.Desktop.dll")}\" --startup"
                : "--startup";
            key.SetValue(Entry, $"\"{executable}\" {args}", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(Entry, throwOnMissingValue: false);
        }
    }
}
