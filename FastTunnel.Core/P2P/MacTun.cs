using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace FastTunnel.Core.P2P;

/// <summary>macOS 的 utun 控制套接字。关闭套接字时，内核拆除接口及绑定到它的路由。</summary>
internal sealed class MacTun : ITunDevice
{
    private const int HeaderSize = sizeof(uint);
    private const int Ipv4Family = 2;
    private const int Interrupted = 4;
    private const int WouldBlock = 35;
    private const int NoBufferSpace = 55;

    private readonly SafeFileHandle socket;
    private readonly Thread reader;
    private readonly Channel<byte[]> packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = true,
    });
    private int stopping;

    private MacTun(SafeFileHandle socket, string name)
    {
        this.socket = socket;
        Name = name;
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "FastTunnel utun" };
    }

    public string Name { get; }

    internal static MacTun? TryCreate(TunSetup setup, string network, ILogger logger)
    {
        SafeFileHandle? socket = null;
        try
        {
            var fd = Native.Socket(Native.SystemFamily, Native.Datagram, Native.ControlProtocol);
            if (fd < 0)
                throw NativeError("socket");

            socket = new SafeFileHandle(fd, ownsHandle: true);
            if (Native.SetCloseOnExec(socket) < 0)
                throw NativeError("fcntl");

            var control = new ControlInfo { Name = new byte[96] };
            Encoding.ASCII.GetBytes("com.apple.net.utun_control", control.Name);
            if (Native.GetControlId(socket, ref control) < 0)
                throw NativeError("CTLIOCGINFO");

            var address = new ControlAddress
            {
                Length = (byte)Marshal.SizeOf<ControlAddress>(),
                Family = Native.SystemFamily,
                SystemAddress = Native.ControlProtocol,
                Id = control.Id,
                // Unit 0 lets the kernel allocate the next available utun interface.
            };
            if (Native.Connect(socket, in address, address.Length) < 0)
                throw NativeError("connect utun");

            var nameBytes = new byte[16];
            uint nameLength = (uint)nameBytes.Length;
            if (Native.GetSocketOption(socket, Native.ControlProtocol, Native.InterfaceName, nameBytes, ref nameLength) < 0)
                throw NativeError("UTUN_OPT_IFNAME");

            var name = Encoding.ASCII.GetString(nameBytes, 0, (int)nameLength).TrimEnd('\0');
            Configure(name, setup, network);
            if (setup.Dns)
                logger.LogInformation("macOS utun 未配置系统 .ft 解析，请使用成员虚拟 IP");

            logger.LogInformation("虚拟网卡 {Name} 已就绪：{Address}/{Prefix}，MTU {Mtu}",
                name, setup.Address, setup.PrefixLength, setup.Mtu);
            var tun = new MacTun(socket, name);
            tun.reader.Start();
            socket = null;
            return tun;
        }
        catch (IOException ex)
        {
            logger.LogWarning("无法配置 macOS L3 虚拟网卡：{Reason}。请确认客户端以管理员权限运行，且虚拟路由不冲突", ex.Message);
            return null;
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private static void Configure(string name, TunSetup setup, string network)
    {
        // utun is point-to-point. Use a /32 for the local endpoint and bind the overlay routes to the interface.
        Run("/sbin/ifconfig", [name, "inet", setup.Address, setup.Address, "netmask", "255.255.255.255",
            "mtu", setup.Mtu.ToString(CultureInfo.InvariantCulture), "up"]);

        if (setup.MemberRoutes is null)
        {
            Run("/sbin/route", ["-n", "add", "-net", network, "-interface", name]);
            return;
        }

        foreach (var member in setup.MemberRoutes)
            Run("/sbin/route", ["-n", "add", "-host", member, "-interface", name]);
    }

    private static void Run(string file, string[] args)
    {
        var (code, error) = TunProcess.Run(file, args);
        if (code != 0)
            throw new IOException($"{file} {string.Join(' ', args)}：退出码 {code}，{error}");
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
    {
        while (await packets.Reader.WaitToReadAsync(token))
        {
            if (packets.Reader.TryRead(out var packet) && packet.Length <= buffer.Length)
            {
                packet.CopyTo(buffer);
                return packet.Length;
            }
        }

        return 0;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var length = HeaderSize + packet.Length;
        var frame = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(frame, Ipv4Family);
            packet.Span.CopyTo(frame.AsSpan(HeaderSize));
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var sent = Native.Send(socket, frame, (nuint)length, Native.DontWait);
                if (sent == length)
                    return ValueTask.CompletedTask;

                var error = Marshal.GetLastPInvokeError();
                // The kernel queue is full. Drop the IP packet like the receive queue does.
                if (sent < 0 && error is WouldBlock or NoBufferSpace)
                    return ValueTask.CompletedTask;
                if (sent >= 0 || error != Interrupted)
                    throw new IOException(sent < 0 ? $"写入 utun 失败：errno {error}" : "utun 未写入完整数据包");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    private void ReadLoop()
    {
        var frame = new byte[ushort.MaxValue + HeaderSize];
        var poll = new PollDescriptor { FileDescriptor = (int)socket.DangerousGetHandle(), Events = 1 };
        IOException? failure = null;
        try
        {
            while (Volatile.Read(ref stopping) == 0)
            {
                var ready = Native.Poll(ref poll, 1, 100);
                if (ready == 0 || (ready < 0 && Marshal.GetLastPInvokeError() == Interrupted))
                    continue;
                if (ready < 0)
                    throw NativeError("poll utun");
                if ((poll.ReturnedEvents & poll.Events) == 0)
                    break;

                var length = (int)Native.Receive(socket, frame, (nuint)frame.Length, Native.DontWait);
                if (length < 0)
                {
                    if (Marshal.GetLastPInvokeError() is Interrupted or WouldBlock)
                        continue;
                    throw NativeError("读取 utun");
                }

                if (length == 0)
                    break;
                if (length > HeaderSize && BinaryPrimitives.ReadUInt32BigEndian(frame) == Ipv4Family)
                    packets.Writer.TryWrite(frame.AsSpan(HeaderSize, length - HeaderSize).ToArray());
            }
        }
        catch (IOException ex)
        {
            failure = ex;
        }
        finally
        {
            packets.Writer.TryComplete(failure);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopping, 1) == 0)
        {
            // A bounded poll lets the reader retire before the descriptor can be reused by the OS.
            reader.Join();
            socket.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static IOException NativeError(string operation)
        => new($"{operation}：errno {Marshal.GetLastPInvokeError()}");

    [StructLayout(LayoutKind.Sequential)]
    private struct ControlInfo
    {
        internal uint Id;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 96)]
        internal byte[] Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControlAddress
    {
        internal byte Length;
        internal byte Family;
        internal ushort SystemAddress;
        internal uint Id;
        internal uint Unit;
        private uint reserved1;
        private uint reserved2;
        private uint reserved3;
        private uint reserved4;
        private uint reserved5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        internal int FileDescriptor;
        internal short Events;
        internal short ReturnedEvents;
    }

    private static class Native
    {
        private const string Library = "libSystem.B.dylib";
        private const uint ControlGetInfo = 0xc0644e03;
        private const int SetDescriptorFlags = 2;
        private const int CloseOnExec = 1;
        internal const byte SystemFamily = 32;
        internal const byte ControlProtocol = 2;
        internal const int Datagram = 2;
        internal const int InterfaceName = 2;
        internal const int DontWait = 0x80;

        internal static int GetControlId(SafeFileHandle fd, ref ControlInfo info)
            => RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? IoctlArm64(fd, ControlGetInfo, 0, 0, 0, 0, 0, 0, ref info)
                : Ioctl(fd, ControlGetInfo, ref info);

        internal static int SetCloseOnExec(SafeFileHandle fd)
            => RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? FcntlArm64(fd, SetDescriptorFlags, 0, 0, 0, 0, 0, 0, CloseOnExec)
                : Fcntl(fd, SetDescriptorFlags, CloseOnExec);

        // Darwin arm64 passes variadic arguments on the stack. Fill x2–x7 before the first variadic argument.
        [DllImport(Library, EntryPoint = "ioctl", SetLastError = true)]
        private static extern int IoctlArm64(SafeFileHandle fd, nuint request,
            nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, ref ControlInfo info);

        [DllImport(Library, EntryPoint = "ioctl", SetLastError = true)]
        private static extern int Ioctl(SafeFileHandle fd, nuint request, ref ControlInfo info);

        [DllImport(Library, EntryPoint = "fcntl", SetLastError = true)]
        private static extern int FcntlArm64(SafeFileHandle fd, int command,
            nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, int flags);

        [DllImport(Library, EntryPoint = "fcntl", SetLastError = true)]
        private static extern int Fcntl(SafeFileHandle fd, int command, int flags);

        [DllImport(Library, EntryPoint = "socket", SetLastError = true)]
        internal static extern int Socket(int domain, int type, int protocol);

        [DllImport(Library, EntryPoint = "connect", SetLastError = true)]
        internal static extern int Connect(SafeFileHandle fd, in ControlAddress address, uint length);

        [DllImport(Library, EntryPoint = "getsockopt", SetLastError = true)]
        internal static extern int GetSocketOption(SafeFileHandle fd, int level, int option, [Out] byte[] value, ref uint length);

        [DllImport(Library, EntryPoint = "poll", SetLastError = true)]
        internal static extern int Poll(ref PollDescriptor descriptors, uint count, int timeout);

        [DllImport(Library, EntryPoint = "recv", SetLastError = true)]
        internal static extern nint Receive(SafeFileHandle fd, [Out] byte[] data, nuint length, int flags);

        [DllImport(Library, EntryPoint = "send", SetLastError = true)]
        internal static extern nint Send(SafeFileHandle fd, byte[] data, nuint length, int flags);
    }
}
