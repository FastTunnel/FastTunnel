using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

[SupportedOSPlatform("windows")]
internal static partial class MeshServiceClient
{
    internal static bool IsInstalled()
    {
        using var key = OpenRegistry();
        return key?.GetValue(OwnerValue) is string;
    }

    internal static bool IsInstalledDesktop()
    {
        using var key = OpenRegistry();
        return key?.GetValue("DesktopPath") is string path
            && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<Reply> RequestAsync(Request request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeAccessRights.ReadWrite,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        await pipe.ConnectAsync(timeout.Token);
        if (!IsServicePipe(pipe.SafePipeHandle))
            throw new UnauthorizedAccessException("The named pipe is not connected to the installed service.");
        await WriteAsync(pipe, request, MeshProtocolJsonContext.Default.Request, timeout.Token);
        return await ReadAsync(pipe, MeshProtocolJsonContext.Default.Reply, timeout.Token) ?? throw new IOException("No service response.");
    }

    private static bool IsServicePipe(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out var serverProcess))
            return false;
        using var manager = OpenSCManagerW(null, null, 1);
        if (manager.IsInvalid)
            return false;
        using var service = OpenServiceW(manager, ServiceName, 4);
        return !service.IsInvalid && QueryServiceStatusEx(service, 0, out var status,
            (uint)Marshal.SizeOf<ServiceStatus>(), out _)
            && status.State == 4 && status.ProcessId == serverProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, State, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial ServiceHandle OpenSCManagerW(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint access);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(ServiceHandle service, int level, out ServiceStatus status,
        uint size, out uint needed);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}
