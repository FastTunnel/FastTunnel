using FastTunnel.Core.P2P;
using Xunit;

namespace FastTunnel.Core.Tests;

public class PeerIpReassemblyTests
{
    const int Head = PeerUdpPacket.MaxPayload;
    const int MaxTail = 1500 - Head;

    static byte[] Frag(byte fill, int len)
    {
        var data = new byte[len];
        data.AsSpan().Fill(fill);
        return data;
    }

    static void AssertPacket(byte[]? result, byte headFill, byte tailFill, int tailLen)
    {
        Assert.NotNull(result);
        Assert.Equal(Head + tailLen, result!.Length);
        Assert.True(result.AsSpan(0, Head).SequenceEqual(Frag(headFill, Head)));
        Assert.True(result.AsSpan(Head).SequenceEqual(Frag(tailFill, tailLen)));
    }

    [Fact]
    public void InOrder_DeliversOnce()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));
        AssertPacket(r.Add(1, true, Frag(0xB1, 10)), 0xA1, 0xB1, 10);
    }

    [Fact]
    public void OutOfOrder_TailBeforeHead_Delivers()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, true, Frag(0xB1, 7)));
        AssertPacket(r.Add(1, false, Frag(0xA1, Head)), 0xA1, 0xB1, 7);
    }

    [Fact]
    public void MissingHead_DoesNotBlockOtherIds()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, true, Frag(0xB1, 5))); // 1 缺首片，永不交付
        Assert.Null(r.Add(2, false, Frag(0xA2, Head)));
        AssertPacket(r.Add(2, true, Frag(0xB2, 9)), 0xA2, 0xB2, 9); // 其他 id 不受阻塞
    }

    [Fact]
    public void OutOfOrder_EarlierIdDeliversAfterLaterId()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));          // id1 首片，暂缺尾片
        Assert.Null(r.Add(2, false, Frag(0xA2, Head)));
        AssertPacket(r.Add(2, true, Frag(0xB2, 6)), 0xA2, 0xB2, 6); // 较晚 id2 先交付
        AssertPacket(r.Add(1, true, Frag(0xB1, 6)), 0xA1, 0xB1, 6); // 较早 id1 仍在窗口内，后交付不被丢弃
    }

    [Fact]
    public void InvalidFragments_Dropped()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(0, false, Frag(1, Head)));           // id 0 无效
        Assert.Null(r.Add(1, false, Frag(1, Head - 1)));       // 首片过短
        Assert.Null(r.Add(1, false, Frag(1, Head + 1)));       // 首片过长
        Assert.Null(r.Add(1, true, Frag(1, 0)));               // 尾片为空
        Assert.Null(r.Add(1, true, Frag(1, MaxTail + 1)));     // 尾片超长
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));
        AssertPacket(r.Add(1, true, Frag(0xB1, MaxTail)), 0xA1, 0xB1, MaxTail);
    }

    [Fact]
    public void DuplicateFragments_NotDeliveredTwice()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));
        AssertPacket(r.Add(1, true, Frag(0xB1, 20)), 0xA1, 0xB1, 20);
        Assert.Null(r.Add(1, true, Frag(0xB1, 20)));  // 已交付，重复丢弃
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));
        Assert.Null(r.Add(2, false, Frag(0xA2, Head)));
        Assert.Null(r.Add(2, false, Frag(0xA2, Head))); // 交付前重复首片
        AssertPacket(r.Add(2, true, Frag(0xB2, 3)), 0xA2, 0xB2, 3);
    }

    [Fact]
    public void OldPacket_CannotReplaceNewerSlotOwner()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));        // 槽 1 进行中
        Assert.Null(r.Add(65, false, Frag(0xAC, Head)));       // 新包替换旧残片
        Assert.Null(r.Add(1, true, Frag(0xB1, 4)));            // 旧包尾片被丢弃
        AssertPacket(r.Add(65, true, Frag(0xBC, 4)), 0xAC, 0xBC, 4);
    }

    [Fact]
    public void ExpiredId_AfterDelivery_Dropped()
    {
        var r = new PeerIpReassembly();
        Assert.Null(r.Add(1, false, Frag(0xA1, Head)));
        AssertPacket(r.Add(1, true, Frag(0xB1, 2)), 0xA1, 0xB1, 2);
        Assert.Null(r.Add(1, true, Frag(0xB9, 2))); // 过期 id
    }

    [Fact]
    public void RingReuse_AllIdsDeliver()
    {
        var r = new PeerIpReassembly();
        for (ulong id = 1; id <= 300; id++)
        {
            Assert.Null(r.Add(id, true, Frag((byte)id, (int)(id % MaxTail) + 1)));
            Assert.NotNull(r.Add(id, false, Frag((byte)(id * 3), Head)));
        }
    }
}
