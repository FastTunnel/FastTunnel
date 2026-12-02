using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FastTunnel.Desktop;

/// <summary>
/// 读自己进程的完整性标签（<c>S-1-16-&lt;RID&gt;</c>），登录时要靠它决定能不能把链接交给系统浏览器：
/// 高于 Medium（为虚拟网卡提升过身份）直接打开会让 Edge 走权限交接、把用户已开的窗口重启掉；
/// 低于 Medium（构建目录带着受限安全标签的产物）系统根本不让这个进程接管浏览器。
/// </summary>
internal static partial class ProcessIntegrity
{
    internal const int LowRid = 0x1000;
    internal const int MediumRid = 0x2000;
    internal const int HighRid = 0x3000;

    private const int TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>读不到标签时按正常上下文算：判定失败不该堵住登录入口。</summary>
    internal static unsafe int Rid()
    {
        if (!OperatingSystem.IsWindows())
            return MediumRid;
        var token = IntPtr.Zero;
        var buffer = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, ref token)
                || (!GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var size)
                    && Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
                || size <= 0)
                return MediumRid;
            buffer = Marshal.AllocHGlobal(size);
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _))
                return MediumRid;
            // TOKEN_MANDATORY_LABEL.Label.Sid，完整性就是它的最后一个子授权（S-1-16-<RID>）。
            var sid = Marshal.ReadIntPtr(buffer);
            var count = GetSidSubAuthorityCount(sid);
            return count == null || *count == 0 ? MediumRid : (int)*GetSidSubAuthority(sid, (uint)(*count - 1));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or OutOfMemoryException)
        {
            return MediumRid;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            if (token != IntPtr.Zero)
                CloseHandle(token);
        }
    }

    [LibraryImport("kernel32.dll")]
    [SupportedOSPlatform("windows")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [SupportedOSPlatform("windows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, int access, ref IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr token, int infoClass, IntPtr buffer, int length, out int returned);

    [LibraryImport("advapi32.dll")]
    [SupportedOSPlatform("windows")]
    private static unsafe partial byte* GetSidSubAuthorityCount(IntPtr sid);

    [LibraryImport("advapi32.dll")]
    [SupportedOSPlatform("windows")]
    private static unsafe partial uint* GetSidSubAuthority(IntPtr sid, uint index);
}
