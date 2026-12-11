using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FastTunnel.Client;

/// <summary>
/// 本机设备自报信息，配对登录时随 redeem 上报，供门户「客户端管理」台账展示。
/// 取不到时统一退让为空串/未知，绝不影响登录本身。
/// </summary>
internal static class DeviceFacts
{
    public static string Hostname()
    {
        try
        {
            return Dns.GetHostName();
        }
        catch
        {
            return Environment.MachineName;
        }
    }

    public static string Os() =>
        OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : OperatingSystem.IsLinux() ? "Linux"
        : RuntimeInformation.OSDescription;

    public static string Arch() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        _ => RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
    };

    public static string ClientVersion() =>
        typeof(DeviceFacts).Assembly.GetName().Version?.ToString(3)
        ?? typeof(DeviceFacts).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";
}
