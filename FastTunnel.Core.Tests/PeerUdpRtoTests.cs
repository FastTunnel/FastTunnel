using FastTunnel.Core.P2P;
using Xunit;

namespace FastTunnel.Core.Tests;

public class PeerUdpRtoTests
{
    [Fact]
    public void NoObservation_ReturnsInitial240()
    {
        var rto = new PeerUdpRto();
        Assert.Equal(240, rto.TimeoutMilliseconds(0));
    }

    [Fact]
    public void SingleObservation_ComputesCorrectly()
    {
        var rto = new PeerUdpRto();
        rto.Observe(100);
        // SRTT=100, RTTVAR=50, base=ceil(100+max(10,200))=300
        Assert.Equal(300, rto.TimeoutMilliseconds(0));
    }

    [Fact]
    public void MinClamp_80ms()
    {
        var rto = new PeerUdpRto();
        rto.Observe(1);
        // SRTT=1, RTTVAR=0.5, base=ceil(1+max(10,2))=11 → clamped to 80
        Assert.Equal(80, rto.TimeoutMilliseconds(0));
    }

    [Fact]
    public void MaxClamp_2400ms()
    {
        var rto = new PeerUdpRto();
        rto.Observe(5000);
        // SRTT=5000, RTTVAR=2500, base=ceil(5000+10000)=15000 → clamped to 2400
        Assert.Equal(2400, rto.TimeoutMilliseconds(0));
    }

    [Fact]
    public void Retry_Doubles()
    {
        var rto = new PeerUdpRto();
        rto.Observe(50);
        // SRTT=50, RTTVAR=25, base=ceil(50+max(10,100))=150
        int base0 = rto.TimeoutMilliseconds(0);
        Assert.Equal(150, base0);
        Assert.Equal(300, rto.TimeoutMilliseconds(1));
        Assert.Equal(600, rto.TimeoutMilliseconds(2));
    }

    [Fact]
    public void Retry_CapsAtMax()
    {
        var rto = new PeerUdpRto();
        rto.Observe(200);
        // base=ceil(200+max(10,400))=600
        // 600*2^2=2400, 600*2^3=4800→2400
        Assert.Equal(2400, rto.TimeoutMilliseconds(2));
        Assert.Equal(2400, rto.TimeoutMilliseconds(6));
    }

    [Fact]
    public void JitterIncreases_TimeoutGrows()
    {
        var rto = new PeerUdpRto();
        rto.Observe(100);
        int first = rto.TimeoutMilliseconds(0);

        rto.Observe(500);
        int afterJitter = rto.TimeoutMilliseconds(0);

        Assert.True(afterJitter > first);
    }

    [Fact]
    public void StableInput_Converges()
    {
        var rto = new PeerUdpRto();
        for (int i = 0; i < 50; i++)
            rto.Observe(100);
        // With constant 100ms, RTTVAR→0, base→ceil(100+10)=110
        int t = rto.TimeoutMilliseconds(0);
        Assert.InRange(t, 80, 2400);
        Assert.True(Math.Abs(t - 110) <= 1);
    }

    [Fact]
    public void NoObservation_RetriesDoubleFrom240()
    {
        var rto = new PeerUdpRto();
        Assert.Equal(240, rto.TimeoutMilliseconds(0));
        Assert.Equal(480, rto.TimeoutMilliseconds(1));
        Assert.Equal(960, rto.TimeoutMilliseconds(2));
        Assert.Equal(1920, rto.TimeoutMilliseconds(3));
        Assert.Equal(2400, rto.TimeoutMilliseconds(4));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void InvalidRetries_Throws(int retries)
    {
        var rto = new PeerUdpRto();
        Assert.Throws<ArgumentOutOfRangeException>(() => rto.TimeoutMilliseconds(retries));
    }
}
