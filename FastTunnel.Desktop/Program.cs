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
        AppBuilder.Configure<DesktopApplication>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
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
            desktop.MainWindow = new MainWindow();

        base.OnFrameworkInitializationCompleted();
    }
}
