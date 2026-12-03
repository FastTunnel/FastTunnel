using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using Microsoft.Extensions.Logging;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

/// <summary>The elevated worker owns the network only while its authenticated desktop socket stays open.</summary>
internal static partial class UnixMeshProcess
{
    internal static bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    internal sealed record Settings(SuiDaoServer Server, string Token, PeerOptions Options, bool Cloud, byte[]? Certificate = null);

    internal static async Task RunAsync(Settings settings, Action<string> report, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || !IsSupported)
            throw new PlatformNotSupportedException();

        // Use a short path so it fits Darwin's sockaddr_un even when TMPDIR is long.
        var directory = $"/tmp/fasttunnel-{Guid.NewGuid():N}";
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = directory + "/mesh";
        try
        {
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            using var authorization = CancellationTokenSource.CreateLinkedTokenSource(token);
            authorization.CancelAfter(TimeSpan.FromMinutes(2));
            using var launcher = StartWorker(path);
            var connecting = listener.AcceptAsync(authorization.Token).AsTask();
            Socket socket;
            try
            {
                if (await Task.WhenAny(connecting, launcher.WaitForExitAsync(authorization.Token)) != connecting
                    && !authorization.IsCancellationRequested)
                    throw new IOException("管理员授权未完成，或 L3 进程无法启动。");
                socket = await connecting;
            }
            catch
            {
                await authorization.CancelAsync();
                await ((Task)connecting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (connecting.IsCompletedSuccessfully)
                    connecting.Result.Dispose();
                if (!launcher.HasExited)
                {
                    try { launcher.Kill(); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
                throw;
            }

            using (socket)
            using (var stream = new NetworkStream(socket))
            {
                if (PeerUser(socket) != 0)
                    throw new IOException("L3 进程未取得管理员权限。");

                await WriteAsync(stream, settings, UnixMeshJsonContext.Default.Settings, authorization.Token);
                if (settings.Certificate is { } certificate)
                    CryptographicOperations.ZeroMemory(certificate);
                authorization.CancelAfter(Timeout.InfiniteTimeSpan);

                try
                {
                    while (true)
                    {
                        var status = await ReadAsync(stream, MeshProtocolJsonContext.Default.Reply, token);
                        if (status is null || !status.Ok)
                            throw new IOException(status?.Status ?? "L3 进程已退出。");
                        report(status.Status);
                    }
                }
                catch (EndOfStreamException) when (!token.IsCancellationRequested)
                {
                    throw new IOException("L3 进程已退出。");
                }
                finally
                {
                    if (token.IsCancellationRequested)
                    {
                        // Let the worker tear down L3 before another session takes over the routes.
                        try { socket.Shutdown(SocketShutdown.Send); }
                        catch (SocketException) { }
                        using var stopped = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        var drain = new byte[4096];
                        try { while (await stream.ReadAsync(drain, stopped.Token) != 0) { } }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                    }
                }
            }
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static Process StartWorker(string socket)
    {
        var executable = Environment.ProcessPath ?? throw new IOException("无法定位 FastTunnel 桌面程序。");
        var args = new List<string> { executable };
        if (Path.GetFileName(executable) == "dotnet")
            args.Add(Path.Combine(AppContext.BaseDirectory, "FastTunnel.Desktop.dll"));
        args.AddRange(["--unix-mesh-worker", socket, EffectiveUser().ToString(CultureInfo.InvariantCulture)]);

        var launch = new ProcessStartInfo { WorkingDirectory = "/", UseShellExecute = false };
        if (EffectiveUser() == 0)
        {
            launch.FileName = args[0];
            args.RemoveAt(0);
        }
        else if (OperatingSystem.IsMacOS())
        {
            launch.FileName = "/usr/bin/osascript";
            launch.ArgumentList.Add("-e");
            launch.ArgumentList.Add("""
                on run arguments
                    set commandText to "cd / && exec /usr/bin/env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin"
                    repeat with argumentValue in arguments
                        set commandText to commandText & " " & quoted form of (contents of argumentValue)
                    end repeat
                    do shell script commandText with administrator privileges
                end run
                """);
        }
        else
        {
            launch.FileName = "/usr/bin/pkexec";
            if (!File.Exists(launch.FileName))
                throw new IOException("需要安装 polkit（pkexec）并启动桌面认证代理，才能授权 L3。");
            launch.ArgumentList.Add("--disable-internal-agent");
        }

        foreach (var arg in args)
            launch.ArgumentList.Add(arg);
        return Process.Start(launch) ?? throw new IOException("无法启动 L3 管理员授权。");
    }

    internal static int RunWorker(string path, string owner)
    {
        if (EffectiveUser() != 0 || !uint.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
            return 1;
        try
        {
            return RunWorkerAsync(path, user).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or JsonException)
        {
            return 1;
        }
    }

    private static async Task<int> RunWorkerAsync(string path, uint owner)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var handshake = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), handshake.Token);
        if (PeerUser(socket) != owner)
            return 1;

        using var stream = new NetworkStream(socket);
        var settings = await ReadAsync(stream, UnixMeshJsonContext.Default.Settings, handshake.Token);
        if (settings is null)
            return 1;
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var updates = Channel.CreateBounded<string>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest });
        using var logs = new MeshLogs(message => updates.Writer.TryWrite(message));
        var disconnected = stream.ReadAsync(new byte[1], token).AsTask();
        var reporting = ReportAsync();
        var mesh = StartMeshAsync(settings, (roster, error) =>
        {
            if (error is not null)
                updates.Writer.TryWrite(error);
            else if (roster is not null)
                updates.Writer.TryWrite(string.Join('\n', roster.Peers.Select(peer =>
                    $"{(peer.Id == roster.Self ? "本机" : peer.Name)}  {peer.Ip}")));
        }, logs, token);
        var completed = await Task.WhenAny(mesh, disconnected, reporting);
        await lifetime.CancelAsync();
        await Task.WhenAll(mesh, disconnected, reporting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (completed == mesh)
        {
            using var failed = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await WriteAsync(stream, new Reply(false, "L3 组网已停止，请检查节点凭据与虚拟网卡权限。"),
                MeshProtocolJsonContext.Default.Reply, failed.Token);
            return 1;
        }
        return 0;

        async Task ReportAsync()
        {
            await foreach (var message in updates.Reader.ReadAllAsync(token))
                await WriteAsync(stream, new Reply(true, message), MeshProtocolJsonContext.Default.Reply, token);
        }
    }

    private static async Task StartMeshAsync(Settings settings, Action<PeerNetworkRoster?, string?> report,
        ILoggerFactory logs, CancellationToken token)
    {
        var config = new DefaultClientConfig { Server = settings.Server, Token = settings.Token, P2P = settings.Options };
        if (!settings.Cloud)
        {
            await CloudMeshClient.RunSelfHostedAsync(config, report, logs, token);
            return;
        }
        var certificate = settings.Certificate ?? throw new InvalidDataException("Missing mesh certificate.");
        using var device = LoadCertificate(certificate);
        await CloudMeshClient.RunAsync(new TunnelSession.ClientOptions(config), device, report, logs, token);
    }

    private static X509Certificate2 LoadCertificate(byte[] bytes)
    {
        try { return CloudDeviceFiles.LoadSigningCertificate(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static uint PeerUser(Socket socket)
    {
        if (OperatingSystem.IsMacOS() && GetPeerEid((int)socket.Handle, out var macUser, out _) == 0)
            return macUser;
        if (OperatingSystem.IsLinux())
        {
            uint size = (uint)Marshal.SizeOf<LinuxPeerCredentials>();
            const int socketLevel = 1;
            const int peerCredentials = 17;
            if (GetSocketOption((int)socket.Handle, socketLevel, peerCredentials, out var linuxPeer, ref size) == 0)
                return linuxPeer.User;
        }
        throw new IOException("无法验证 L3 本地连接身份。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxPeerCredentials
    {
        internal int Process;
        internal uint User;
        internal uint Group;
    }

    private static uint EffectiveUser() => OperatingSystem.IsMacOS() ? EffectiveMacUser() : EffectiveLinuxUser();

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint EffectiveLinuxUser();

    [LibraryImport("libSystem.B.dylib", EntryPoint = "geteuid")]
    private static partial uint EffectiveMacUser();

    [LibraryImport("libSystem.B.dylib", EntryPoint = "getpeereid")]
    private static partial int GetPeerEid(int socket, out uint user, out uint group);

    [LibraryImport("libc", EntryPoint = "getsockopt")]
    private static partial int GetSocketOption(int socket, int level, int option, out LinuxPeerCredentials value, ref uint size);

    private sealed class MeshLogs(Action<string> report) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new MeshLog(report);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
    }

    private sealed class MeshLog(Action<string> report) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Warning and < LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                report(formatter(state, exception));
        }
    }
}

[JsonSerializable(typeof(UnixMeshProcess.Settings))]
internal sealed partial class UnixMeshJsonContext : JsonSerializerContext;
