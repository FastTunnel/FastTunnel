namespace FastTunnel.Core.P2P;

// 已认证数据报的两片重组（首片 + 尾片），单接收线程使用，非线程安全。
// id 从 1 起严格递增；64 槽环形表，每槽 byte[1500] 按需分配，仅交付时分配结果数组。
internal sealed class PeerIpReassembly
{
    const int SlotCount = 64;
    const int SlotMask = SlotCount - 1;
    const int SlotSize = 1500;
    const int MaxTail = SlotSize - PeerUdpPacket.MaxPayload;
    const int HeadBit = 1;
    const int TailBit = 2;
    const int BothBits = HeadBit | TailBit;

    readonly byte[]?[] buffers = new byte[SlotCount][];
    readonly ulong[] slotId = new ulong[SlotCount];
    readonly byte[] got = new byte[SlotCount];
    readonly ushort[] tailLen = new ushort[SlotCount];
    ulong highest;

    internal byte[]? Add(ulong id, bool tail, ReadOnlySpan<byte> part)
    {
        // id 从 1 开始递增；仅当 id 落后有效片最高 id >=64（超出环形窗口）才判过期
        if (id == 0)
            return null;
        if (id <= highest && highest - id >= SlotCount)
            return null;

        int len = part.Length;
        if (tail)
        {
            if ((uint)(len - 1) > (uint)(MaxTail - 1))
                return null;
        }
        else if (len != PeerUdpPacket.MaxPayload)
        {
            return null;
        }

        highest = Math.Max(highest, id);
        int slot = (int)(id & SlotMask);
        if (slotId[slot] != id)
        {
            // 同槽仅可能相差 64 的倍数，窗口 <64 故旧占用者已过期或已交付，直接复用
            slotId[slot] = id;
            got[slot] = 0;
        }

        byte bit = (byte)(tail ? TailBit : HeadBit);
        if ((got[slot] & bit) != 0)
            return null;

        var buf = buffers[slot] ??= new byte[SlotSize];
        part.CopyTo(buf.AsSpan(tail ? PeerUdpPacket.MaxPayload : 0, len));
        got[slot] |= bit;
        if (tail)
            tailLen[slot] = (ushort)len;

        if (got[slot] != BothBits)
            return null;

        int total = PeerUdpPacket.MaxPayload + tailLen[slot];
        var result = new byte[total];
        buf.AsSpan(0, total).CopyTo(result);
        // 保留 slotId 与完成位直到槽被复用，防同一 id 重复交付
        return result;
    }
}
