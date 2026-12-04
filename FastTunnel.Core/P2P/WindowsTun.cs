using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.P2P;

/// <summary>
/// Windows 的 wintun 虚拟网卡（wintun.dll 0.14 及以上）。读取放在独立后台线程里轮询等待事件，
/// 地址和 MTU 用 <c>netsh</c> 下发；缺少 DLL、没有管理员权限或命令失败时只留日志并返回 null。
/// </summary>
internal sealed class WindowsTun : ITunDevice
{
    private const string Library = "wintun.dll";
    private static readonly string Netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
    private const uint RingCapacity = 0x400_000;
    private const uint WaitMilliseconds = 200;
    private const uint WaitEvent0 = 0x0000_0000;
    private const uint WaitTimeout = 0x0000_0102;

    private readonly Channel<byte[]> packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = true,
    });
    private readonly Thread reader;
    private nint adapter;
    private nint session;
    private nint readEvent;
    private volatile bool stopped;
    private readonly List<string> memberRoutes = [];
    private bool hasMeshDnsRule;
    private FirewallRule? meshRule;

    private const string MeshDnsLabel = "FastTunnel personal mesh";
    private const string RemoveMeshDns = "Get-DnsClientNrptRule | Where-Object DisplayName -eq '" + MeshDnsLabel
        + "' | ForEach-Object { Remove-DnsClientNrptRule -Name $_.Name -Force }";

    /// <summary>一条防火墙规则的下发与撤销参数：两者共用同一个名字，避免撤销时认错规则。</summary>
    internal sealed record FirewallRule(string Name, string? Add, string Remove);

    /// <summary>
    /// 同账号私网默认信任目录中成员的虚拟地址。自托管组网只放行本网段的回显请求。
    /// 规则同时匹配当前网卡和本机虚拟地址，网卡重建时重新下发。
    /// </summary>
    internal static FirewallRule? MeshFirewallRule(TunSetup setup)
    {
        if (!PeerTun.IsInterfaceName(setup.Name) || PeerNetworkCidr.Parse(setup.Cidr) is not { } network
            || !network.TryAddress(setup.Address, out var local))
            return null;

        var name = FirewallRuleName(setup.Name);
        var remove = RemoveFirewallRules($"'{name}'");
        var add = $"New-NetFirewallRule -Name '{name}' -DisplayName 'FastTunnel L3 ({setup.Name})'"
            + $" -Direction Inbound -Action Allow -Profile Any -Enabled True -EdgeTraversalPolicy Block"
            + $" -InterfaceAlias '{setup.Name}' -LocalAddress '{PeerNetworkCidr.FromUInt32(local)}'";
        if (setup.MemberRoutes is null)
            return new FirewallRule(name, $"{add} -Protocol ICMPv4 -IcmpType 8 -RemoteAddress '{network.Text}'", remove);

        var peers = new HashSet<uint>();
        foreach (var route in setup.MemberRoutes)
        {
            if (network.TryAddress(route, out var peer) && peer != local)
                peers.Add(peer);
        }

        var remotes = string.Join(',', peers.Select(peer => $"'{PeerNetworkCidr.FromUInt32(peer)}'"));
        return new FirewallRule(name, peers.Count > 0 ? $"{add} -Protocol Any -RemoteAddress {remotes}" : null, remove);
    }

    internal static int RemoveInstalledFirewallRules()
    {
        var names = $"'{FirewallRuleName(CloudMeshClient.InterfaceName)}','{FirewallRuleName(PeerTun.WindowsDefaultName)}'";
        var (code, error) = RunPowerShell(RemoveFirewallRules(names));
        if (code != 0)
            Console.Error.WriteLine(error);
        return code == 0 ? 0 : 1;
    }

    private static string FirewallRuleName(string interfaceName) => $"FastTunnel-L3-{interfaceName}";

    private static string RemoveFirewallRules(string names) =>
        $"Get-NetFirewallRule -Name {names} -ErrorAction SilentlyContinue | Remove-NetFirewallRule";

    private WindowsTun(string name)
    {
        Name = name;
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "FastTunnel wintun" };
    }

    public string Name { get; }

    internal static WindowsTun? TryCreate(TunSetup setup, ILogger logger)
    {
        WindowsTun? tun = null;
        try
        {
            tun = Create(setup, logger);
        }
        catch (DllNotFoundException)
        {
            logger.LogWarning("找不到 wintun.dll，L3 组网未启用；请从 wintun 发行包把 wintun.dll 放到客户端同目录");
            return null;
        }
        catch (EntryPointNotFoundException ex)
        {
            logger.LogWarning("wintun.dll 版本过低（缺少 {Entry}），L3 组网未启用；请更新到 0.14 或更高版本", ex.Message);
            return null;
        }

        if (tun == null)
        {
            return null;
        }

        if (!tun.Configure(setup, logger))
        {
            tun.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return null;
        }

        tun.reader.Start();
        logger.LogInformation("虚拟网卡 {Name} 已就绪：{Address}/{Mask}，MTU {Mtu}", setup.Name, setup.Address, setup.NetMask, setup.Mtu);
        return tun;
    }

    private static WindowsTun? Create(TunSetup setup, ILogger logger)
    {
        // Reuse an existing adapter if another run left it behind.
        var adapter = Native.OpenAdapter(setup.Name);
        if (adapter == 0)
            adapter = Native.CreateAdapter(setup.Name, "FastTunnel", 0);
        if (adapter == 0)
        {
            logger.LogWarning("创建虚拟网卡 {Name} 失败（Win32 错误 {Code}）。L3 组网需要管理员权限，请以管理员身份运行客户端",
                setup.Name, Marshal.GetLastPInvokeError());
            return null;
        }

        var tun = new WindowsTun(setup.Name) { adapter = adapter };
        tun.session = Native.StartSession(adapter, RingCapacity);
        if (tun.session == 0)
        {
            logger.LogWarning("启动 wintun 会话失败（Win32 错误 {Code}）", Marshal.GetLastPInvokeError());
            tun.Dispose();
            return null;
        }

        tun.readEvent = Native.GetReadWaitEvent(tun.session);
        if (tun.readEvent == 0)
        {
            logger.LogWarning("获取 wintun 读事件失败（Win32 错误 {Code}）", Marshal.GetLastPInvokeError());
            tun.Dispose();
            return null;
        }

        return tun;
    }

    /// <summary>写地址、MTU 并接通接口；netsh 失败通常是没有以管理员运行。</summary>
    private bool Configure(TunSetup setup, ILogger logger)
    {
        foreach (var args in new[]
        {
            new[] { "interface", "ipv4", "set", "address", $"name={setup.Name}", "source=static",
                $"address={setup.Address}", $"mask={setup.NetMask}", "store=active" },
            new[] { "interface", "ip", "set", "subinterface", setup.Name, $"mtu={setup.Mtu}", "store=active" },
        })
        {
            var (code, error) = TunProcess.Run(Netsh, args);
            if (code != 0)
            {
                logger.LogWarning("执行 netsh {Command} 失败（退出码 {Code}）：{Error}。配置虚拟网卡需要管理员权限",
                    string.Join(' ', args), code, error.Length == 0 ? "无输出" : error);
                return false;
            }
        }

        foreach (var route in setup.MemberRoutes ?? [])
        {
            var (code, error) = TunProcess.Run(Netsh,
                ["interface", "ipv4", "add", "route", route + "/32", $"interface={setup.Name}", "store=active"]);
            if (code != 0)
            {
                logger.LogWarning("无法添加虚拟地址 {Address} 的路由：{Error}", route, error);
                return false;
            }
            memberRoutes.Add(route);
        }

        ConfigureFirewall(setup, logger);

        if (setup.Dns)
        {
            if (setup.MemberRoutes is not null)
                ConfigureMeshDns(setup, logger);
            else
                ConfigureDns(setup, logger);
        }

        return true;
    }

    /// <summary>防火墙策略失败时保留网卡，记录错误以便检查 Windows 防火墙。</summary>
    private void ConfigureFirewall(TunSetup setup, ILogger logger)
    {
        if (MeshFirewallRule(setup) is not { } rule)
        {
            logger.LogWarning("组网地址 {Address} 或网段 {Cidr} 无法用于防火墙规则", setup.Address, setup.Cidr);
            return;
        }

        var command = rule.Add is null ? rule.Remove : $"{rule.Remove}; {rule.Add} | Out-Null";
        var (code, error) = RunPowerShell(command);
        if (code != 0)
        {
            logger.LogWarning("无法在虚拟网卡 {Name} 上应用 L3 入站规则：{Error}",
                setup.Name, error.Length == 0 ? "无输出" : error);
            return;
        }

        if (rule.Add is not null)
        {
            meshRule = rule;
            logger.LogInformation("虚拟网卡 {Name} 已应用 L3 入站规则 {Rule}", setup.Name, rule.Name);
        }
    }

    private void ConfigureMeshDns(TunSetup setup, ILogger logger)
    {
        if (!System.Net.IPAddress.TryParse(setup.Address, out var address))
            return;

        // Scope Windows DNS policy to the private suffix. Leave the system's default resolvers alone.
        var command = $"{RemoveMeshDns}; "
            + $"Add-DnsClientNrptRule -Namespace '.ft' -NameServers '{address}' -DisplayName '{MeshDnsLabel}'";
        var (code, error) = RunPowerShell(command);
        hasMeshDnsRule = code == 0;
        if (!hasMeshDnsRule)
            logger.LogWarning("未能设置个人私网 DNS：{Error}。仍可使用虚拟 IP", error);
    }

    private static (int Code, string Error) RunPowerShell(string command) =>
        TunProcess.Run(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command", $"$ErrorActionPreference = 'Stop'; {command}"]);

    /// <summary>
    /// 把这块网卡的解析指向本端虚拟地址，并声明它只负责 <c>.ft</c> 后缀，其余域名照旧走原来的网卡；
    /// <c>register=disabled</c> 不让虚拟地址参与动态域名注册，<c>validate=disabled</c> 关掉 DNSSEC，
    /// 否则我们现造的应答会被判成伪造。配不上只影响域名，不影响转发，所以不否决这块网卡。
    /// </summary>
    private static void ConfigureDns(TunSetup setup, ILogger logger)
    {
        var suffix = PeerSocks5.Suffix.TrimStart('.');
        foreach (var args in new[]
        {
            new[] { "interface", "ip", "add", "dns", $"interface={setup.Name}", setup.Address, "index=1", "register=disabled", "validate=disabled" },
            new[] { "interface", "ip", "add", "dnssuffix", $"interface={setup.Name}", suffix, "index=1" },
        })
        {
            var (code, error) = TunProcess.Run(Netsh, args);
            if (code != 0)
            {
                logger.LogWarning("执行 netsh {Command} 失败（退出码 {Code}）：{Error}；组网内仍可直接用虚拟 IP，域名解析请手工配置",
                    string.Join(' ', args), code, error.Length == 0 ? "无输出" : error);
                return;
            }
        }

        logger.LogInformation("组网域名已生效：查 *.{Suffix} 走 {Name} 上的 {Address}", suffix, setup.Name, setup.Address);
    }

    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token) => ReadCoreAsync(buffer, token);

    public ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var buffer = Native.AllocateSendPacket(session, (uint)packet.Length);
        if (buffer == 0)
        {
            throw new IOException($"虚拟网卡 {Name} 发送队列已满，丢弃 {packet.Length} 字节");
        }

        // Marshal.Copy 只能从托管数组取数，Ring 缓冲的写入必须先把包复制成数组
        var scratch = ArrayPool<byte>.Shared.Rent(packet.Length);
        try
        {
            packet.CopyTo(scratch.AsMemory(0, packet.Length));
            Marshal.Copy(scratch, 0, buffer, packet.Length);
            Native.SendPacket(session, buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }

        return ValueTask.CompletedTask;
    }

    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken token)
        => await packets.Reader.WaitToReadAsync(token) && packets.Reader.TryRead(out var packet)
            ? Copy(packet, buffer)
            : 0;

    private static int Copy(byte[] packet, Memory<byte> buffer)
    {
        packet.CopyTo(buffer);
        return packet.Length;
    }

    /// <summary>轮询读事件，每次把环形缓冲里已有的包全部取走；队列满时由 Channel 直接丢弃新包。</summary>
    private void ReadLoop()
    {
        while (!stopped)
        {
            var wait = Native.WaitForSingleObject(readEvent, WaitMilliseconds);
            if (stopped)
            {
                break;
            }

            if (wait != WaitEvent0 && wait != WaitTimeout)
            {
                break;
            }

            while (true)
            {
                var packet = Native.ReceivePacket(session, out var size);
                if (packet == 0)
                {
                    break;
                }

                try
                {
                    var buffer = new byte[size];
                    Marshal.Copy(packet, buffer, 0, (int)size);
                    packets.Writer.TryWrite(buffer);
                }
                finally
                {
                    Native.ReleaseReceivePacket(session, packet);
                }
            }
        }

        packets.Writer.TryComplete();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void Dispose()
    {
        stopped = true;
        packets.Writer.TryComplete();
        if (reader.IsAlive)
            reader.Join();
        foreach (var route in memberRoutes)
            TunProcess.Run(Netsh, ["interface", "ipv4", "delete", "route", route + "/32", $"interface={Name}", "store=active"]);
        memberRoutes.Clear();
        if (meshRule is { } rule)
        {
            RunPowerShell(rule.Remove);
            meshRule = null;
        }
        if (hasMeshDnsRule)
        {
            RunPowerShell(RemoveMeshDns);
            hasMeshDnsRule = false;
        }
        if (session != 0)
        {
            Native.EndSession(session);
            session = 0;
        }

        if (adapter != 0)
        {
            Native.CloseAdapter(adapter);
            adapter = 0;
        }
    }

    private static class Native
    {
        [DllImport(Library, EntryPoint = "WintunCreateAdapter", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        internal static extern nint CreateAdapter(string name, string tunnel, nint requestedGuid);

        [DllImport(Library, EntryPoint = "WintunOpenAdapter", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        internal static extern nint OpenAdapter(string name);

        [DllImport(Library, EntryPoint = "WintunStartSession", SetLastError = true)]
        internal static extern nint StartSession(nint adapter, uint capacity);

        [DllImport(Library, EntryPoint = "WintunGetReadWaitEvent", SetLastError = true)]
        internal static extern nint GetReadWaitEvent(nint session);

        [DllImport(Library, EntryPoint = "WintunReceivePacket", SetLastError = true)]
        internal static extern nint ReceivePacket(nint session, out uint size);

        [DllImport(Library, EntryPoint = "WintunReleaseReceivePacket")]
        internal static extern void ReleaseReceivePacket(nint session, nint packet);

        [DllImport(Library, EntryPoint = "WintunAllocateSendPacket", SetLastError = true)]
        internal static extern nint AllocateSendPacket(nint session, uint size);

        [DllImport(Library, EntryPoint = "WintunSendPacket")]
        internal static extern void SendPacket(nint session, nint packet);

        [DllImport(Library, EntryPoint = "WintunEndSession")]
        internal static extern void EndSession(nint session);

        [DllImport(Library, EntryPoint = "WintunCloseAdapter")]
        internal static extern void CloseAdapter(nint adapter);

        [DllImport("kernel32", EntryPoint = "WaitForSingleObject")]
        internal static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    }
}
