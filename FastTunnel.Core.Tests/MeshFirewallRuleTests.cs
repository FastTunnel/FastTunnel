using FastTunnel.Core.P2P;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 虚拟网卡随建卡下发的 ICMPv4 放行规则。规则一旦写宽（<c>remoteip=any</c>）或撤销时认错名字，
/// 要么把这台机器整个暴露给入站探测，要么每次重建网卡都留下一条没人认领的规则。
/// </summary>
public class MeshFirewallRuleTests
{
    [Fact]
    public void 规则只放行这块网卡来自组网网段的回显请求()
    {
        var rule = WindowsTun.MeshFirewallRule("FastTunnelMesh", "100.64.0.0/10");

        Assert.NotNull(rule);
        Assert.Contains("dir=in", rule.Add);
        Assert.Contains("action=allow", rule.Add);
        Assert.Contains("protocol=icmpv4:8,any", rule.Add);
        Assert.Contains("remoteip=100.64.0.0/10", rule.Add);
        Assert.Contains("interface=FastTunnelMesh", rule.Add);
        Assert.DoesNotContain("remoteip=any", rule.Add);
        Assert.DoesNotContain("dir=out", rule.Add);
    }

    [Fact]
    public void 撤销与下发指向同一条规则名()
    {
        var rule = WindowsTun.MeshFirewallRule("FastTunnel", "100.64.0.0/16")!;

        Assert.Equal(["advfirewall", "firewall", "delete", "rule", $"name={rule.Name}"], rule.Remove);
        Assert.Contains($"name={rule.Name}", rule.Add);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("100.64.0.0/33")]
    [InlineData("8.8.8.8/24")]
    [InlineData("not-a-cidr")]
    public void 网段非法时不生成规则(string? cidr) => Assert.Null(WindowsTun.MeshFirewallRule("FastTunnelMesh", cidr));

    [Fact]
    public void 组网网段写进网卡参数供防火墙限定范围()
    {
        var setup = new TunSetup("FastTunnelMesh", "100.72.223.66", "255.255.255.255", 32, 1400, true,
            ["100.93.132.230"], "100.64.0.0/10");

        Assert.Equal("100.64.0.0/10", setup.Cidr);
    }
}
