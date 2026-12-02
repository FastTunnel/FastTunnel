using System.Runtime.InteropServices;
using Avalonia.Media;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;

    private void MatchNativeTitleBarColors()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            TryGetPlatformHandle() is not { Handle: var windowHandle } ||
            Background is not ISolidColorBrush background || Foreground is not ISolidColorBrush foreground)
            return;

        SetDwmWindowAttribute(windowHandle, DwmCaptionColor, ToColorRef(background.Color), sizeof(uint));
        SetDwmWindowAttribute(windowHandle, DwmTextColor, ToColorRef(foreground.Color), sizeof(uint));
    }

    private static uint ToColorRef(Color color) =>
        (uint)(color.R | (color.G << 8) | (color.B << 16));

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static partial int SetDwmWindowAttribute(nint windowHandle, int attribute, in uint value, uint valueSize);
}
