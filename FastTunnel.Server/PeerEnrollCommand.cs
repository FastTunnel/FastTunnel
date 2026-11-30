using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using FastTunnel.Core.Security;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Options;

namespace FastTunnel.Server;

/// <summary>
/// 签发设备入网码。台账文件是服务端进程持有的状态，这里先合并磁盘上的外部改动再写，
/// 避免 CLI 与服务端交替写入时互相覆盖。
/// </summary>
internal static class PeerEnrollCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3
            || (args.Length == 3 && !TryMinutes(args[2], out _)))
        {
            Console.Error.WriteLine("用法: p2p-enroll <设备名> [有效分钟数]");
            return 2;
        }

        using var host = Program.CreateHostBuilder([]).Build();
        var config = host.Services.GetRequiredService<IOptionsMonitor<DefaultServerConfig>>().CurrentValue;
        if (!config.EnableP2P)
        {
            Console.Error.WriteLine("请先开启 FastTunnel:EnableP2P，入网设备需要 P2P 信令与中继。");
            return 2;
        }

        if (string.IsNullOrEmpty(config.P2PInviteKey))
        {
            Console.Error.WriteLine("请先配置 FastTunnel:P2PInviteKey（可用 p2p-invite-key 生成）。");
            return 2;
        }

        var registry = host.Services.GetRequiredService<PeerRegistry>();
        var minutes = args.Length == 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : config.P2PEnrollment.EnrollMinutes;
        if (!TryMinutes(minutes, out _))
        {
            Console.Error.WriteLine($"有效分钟数应为 1–{PeerEnrollment.MaxMinutes}。");
            return 2;
        }

        registry.RefreshFromDisk();
        // fte2 自包含码：节点地址与证书指纹签进码里，设备端不需要填任何东西。
        // 地址取本机第一块在线网卡的 IPv4 + 配置的 BinPort；取不到时退回 fte1 老格式。
        var address = TryLocalAddress();
        var endpoint = address == null ? null : $"{address}:{config.BinPort}";
        var fingerprint = TryFingerprint(host.Services);
        var issued = registry.CreateTicket(config.P2PInviteKey, args[1], minutes, endpoint, fingerprint);

        Console.WriteLine($"设备名   {args[1]}");
        Console.WriteLine($"入网码   {issued.Code}");
        Console.WriteLine($"失效时间 {issued.Expires:yyyy-MM-dd HH:mm:ss} UTC（单次使用）");
        if (endpoint == null)
        {
            Console.WriteLine("未探测到本机网卡地址，码里没带节点地址。请把下面命令里的地址换成浏览器打开管理台用的那个再发给设备：");
            Console.WriteLine($"  FastTunnel.Client p2p-enroll https://<节点地址:端口> {issued.Code}{(fingerprint == null ? "" : " " + fingerprint)}");
        }
        else
        {
            Console.WriteLine("把这条命令发给设备操作者，对方粘贴运行即可，不需要填任何地址：");
            Console.WriteLine($"  FastTunnel.Client p2p-enroll {issued.Code}");
            Console.WriteLine("也可以只发入网码本身，让对方运行 FastTunnel.Client p2p-enroll 后把码粘贴进去。");
            var isPrivate = IsLanAddress(address);
            if (isPrivate)
            {
                Console.WriteLine($"注意：码里的地址 {endpoint} 是内网地址，公网设备连不上。请改在管理台「入网码」页签发（码里会带上你浏览器访问管理台的公网地址），或确认对方与节点在同一内网。");
            }
        }

        if (registry.StateFilePath != null)
        {
            Console.WriteLine($"台账文件 {registry.StateFilePath}");
        }

        return 0;
    }

    /// <summary>私网段（10.x / 172.16-31.x / 192.168.x）判定，用于提醒码里地址公网设备可能连不上。</summary>
    private static bool IsLanAddress(string address)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var bytes = ip.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>
    /// 探测一个能写进入网命令的本机地址：取第一块在线、非回环网卡上的 IPv4。
    /// 探测失败（例如容器里没有可用网卡）返回 null，签发退回 fte1 老格式而不是瞎猜。
    /// </summary>
    private static string? TryLocalAddress()
    {
        try
        {
            var address = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            return address?.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TryFingerprint(IServiceProvider services)
    {
        try
        {
            var provider = services.GetRequiredService<ServerCertificateProvider>();
            return provider.Options.Enabled ? TunnelCertificate.GetFingerprint(provider.GetCertificate()) : null;
        }
        catch (Exception)
        {
            // 证书还没准备好（例如首次运行在工作目录外执行），不影响入网码本身可用
            return null;
        }
    }

    private static bool TryMinutes(int minutes, out int value)
    {
        value = minutes;
        return minutes is >= 1 and <= PeerEnrollment.MaxMinutes;
    }

    private static bool TryMinutes(string value, out int minutes)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
           && minutes is >= 1 and <= PeerEnrollment.MaxMinutes;
}
