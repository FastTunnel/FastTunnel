using FastTunnel.Core.Config;
using FastTunnel.Core.Security;
using Microsoft.Extensions.Options;

namespace FastTunnel.Server;

/// <summary>
/// P2P 授权管理：默认隔离下，两台入网设备之间必须先有一条授权才连得通。
/// 授权只写在服务端台账里，客户端不用配置，改完在下一次配对或拉取策略时生效。
/// 与 <see cref="PeerEnrollCommand"/> 一样，先合并磁盘上的外部改动再写，避免与服务端交替写入互相覆盖。
/// </summary>
internal static class PeerGrantCommand
{
    internal static int Run(string[] args)
    {
        var (verb, rest) = (args[0], args[1..]);
        var hasArguments = verb switch
        {
            "p2p-allow" => rest.Length is 2 or 3,
            "p2p-disallow" => rest.Length == 2,
            "p2p-policy" => rest.Length <= 1,
            _ => false,
        };

        if (!hasArguments)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var host = Program.CreateHostBuilder([]).Build();
        var config = host.Services.GetRequiredService<IOptionsMonitor<DefaultServerConfig>>().CurrentValue;
        if (!config.EnableP2P)
        {
            Console.Error.WriteLine("请先开启 FastTunnel:EnableP2P，授权只对 P2P 隧道有意义。");
            return 2;
        }

        var registry = host.Services.GetRequiredService<PeerRegistry>();
        registry.RefreshFromDisk();
        if (registry.StateFilePath == null)
        {
            Console.Error.WriteLine("未配置 FastTunnel:P2PEnrollment:StateFile，授权写不进台账文件，服务端重启即丢失。");
            return 2;
        }

        Console.WriteLine($"台账文件 {registry.StateFilePath}（当前 {registry.Peers.Count} 台设备）");
        return verb switch
        {
            "p2p-allow" => Allow(registry, rest),
            "p2p-disallow" => Disallow(registry, rest),
            _ => Show(registry, rest.Length == 1 ? rest[0] : null),
        };
    }

    private static string Usage =>
        "用法: p2p-allow <提供端> <访客> [端口]\n"
        + "      p2p-disallow <提供端> <访客>\n"
        + "      p2p-policy [设备]\n"
        + "端口省略即 *（全部端口，含 L3 组网）；也可写 22、80,3389、8000-8100。";

    private static int Allow(PeerRegistry registry, string[] rest)
    {
        try
        {
            registry.Allow(rest[0], rest[1], rest.Length > 2 ? rest[2] : null);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        Console.WriteLine($"已授权：{rest[1]} 可访问 {rest[0]} 的端口 {(rest.Length > 2 ? rest[2] : "*")}");
        Console.WriteLine("两端客户端会在下一次拉取策略时自动跟上，无需重启。");
        return 0;
    }

    private static int Disallow(PeerRegistry registry, string[] rest)
    {
        if (!registry.Disallow(rest[0], rest[1]))
        {
            Console.Error.WriteLine($"{rest[0]} 没有对 {rest[1]} 的授权");
            return 2;
        }

        Console.WriteLine($"已撤销 {rest[0]} → {rest[1]} 的授权");
        Console.WriteLine("进行中的隧道会在下一次授权复检（约 10 秒）时断开。");
        return 0;
    }

    /// <summary>列出台账授权。默认隔离，所以「没有任何授权」是正常状态而不是异常。</summary>
    private static int Show(PeerRegistry registry, string? device)
    {
        var targets = device == null
            ? registry.Peers.Select(x => x.Id)
            : registry.Peers.Where(x => string.Equals(x.Id, device, StringComparison.OrdinalIgnoreCase)).Select(x => x.Id).ToArray();

        if (!targets.Any())
        {
            Console.Error.WriteLine($"台账里没有设备 {device}，先用 p2p-enroll 签发入网码");
            return 2;
        }

        foreach (var id in targets)
        {
            var serve = registry.GrantsFrom(id);
            var reach = registry.GrantsTo(id);
            Console.WriteLine($"{id}：");
            Console.WriteLine(serve.Count == 0
                ? "  开放给  （无，默认隔离：别的设备连不进来）"
                : "  开放给  " + string.Join("、", serve.Select(x => $"{x.Peer}:{x.Ports}")));
            Console.WriteLine(reach.Count == 0
                ? "  可访问  （无，它还没被授予访问任何设备）"
                : "  可访问  " + string.Join("、", reach.Select(x => $"{x.Peer}:{x.Ports}")));
        }

        return 0;
    }
}
