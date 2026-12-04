using FastTunnel.Core.P2P;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 验证虚拟网卡的入站规则、成员范围和清理规则使用的名称。
/// </summary>
public class MeshFirewallRuleTests
{
    [Fact]
    public void 规则只放行这块网卡来自组网网段的回显请求()
    {
        var rule = WindowsTun.MeshFirewallRule(Setup());

        Assert.NotNull(rule);
        Assert.Contains("-Direction Inbound -Action Allow", rule.Add);
        Assert.Contains("-Protocol ICMPv4 -IcmpType 8 -RemoteAddress '100.64.0.0/10'", rule.Add);
        Assert.Contains("-InterfaceAlias 'FastTunnelMesh' -LocalAddress '100.72.223.66'", rule.Add);
    }

    [Fact]
    public void 同账号规则只放行已授权成员的所有协议()
    {
        var setup = Setup() with { MemberRoutes = ["100.93.132.230", "100.71.0.2", "100.93.132.230",
            "100.72.223.66", "192.168.0.2", "Any"] };
        var rule = WindowsTun.MeshFirewallRule(setup)!;

        Assert.Contains("-InterfaceAlias 'FastTunnelMesh' -LocalAddress '100.72.223.66'", rule.Add);
        Assert.EndsWith("-Protocol Any -RemoteAddress '100.93.132.230','100.71.0.2'", rule.Add);

        var empty = WindowsTun.MeshFirewallRule(setup with { MemberRoutes = [] })!;
        Assert.Null(empty.Add);
        Assert.Equal(rule.Remove, empty.Remove);
    }

    [Fact]
    public void 撤销与下发指向同一条规则名()
    {
        var rule = WindowsTun.MeshFirewallRule(Setup())!;

        Assert.Contains($"Get-NetFirewallRule -Name '{rule.Name}'", rule.Remove);
        Assert.Contains($"New-NetFirewallRule -Name '{rule.Name}'", rule.Add);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("100.64.0.0/33")]
    [InlineData("8.8.8.8/24")]
    [InlineData("not-a-cidr")]
    public void 网段非法时不生成规则(string? cidr) => Assert.Null(WindowsTun.MeshFirewallRule(Setup() with { Cidr = cidr }));

    private static TunSetup Setup() => new("FastTunnelMesh", "100.72.223.66", "255.255.255.255", 32, 1400, false,
        Cidr: "100.64.0.0/10");

    [Fact]
    public void 组网网段写进网卡参数供防火墙限定范围()
    {
        var setup = new TunSetup("FastTunnelMesh", "100.72.223.66", "255.255.255.255", 32, 1400, true,
            ["100.93.132.230"], "100.64.0.0/10");

        Assert.Equal("100.64.0.0/10", setup.Cidr);
    }
}
