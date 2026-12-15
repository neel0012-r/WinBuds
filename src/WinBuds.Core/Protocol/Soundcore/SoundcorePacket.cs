using System.Buffers.Binary;

namespace WinBuds.Core.Protocol.Soundcore;

public sealed record SoundcorePacket(byte[] Cmd, byte[] Body);

public abstract record SoundcoreFrame
{
    public sealed record Valid(SoundcorePacket Packet) : SoundcoreFrame;
    public sealed record Bad(byte[] Bytes) : SoundcoreFrame;
}

public static class SoundcorePacketCodec
{
    public static readonly byte[] OutboundHeader = [0x08, 0xEE, 0x00, 0x00, 0x00];
    public static readonly byte[] InboundHeader = [0x09, 0xFF, 0x00, 0x00, 0x01];
    public const int HeadLength = 9;

    public static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (byte b in bytes) sum = unchecked((byte)(sum + b));
        return sum;
    }

    public static byte[] Encode(ReadOnlySpan<byte> cmd, ReadOnlySpan<byte> body, bool checksum = true)
    {
        int len = HeadLength + body.Length + (checksum ? 1 : 0);
        byte[] result = new byte[len];
        OutboundHeader.CopyTo(result, 0);
        result[5] = cmd[0];
        result[6] = cmd[1];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7, 2), (ushort)len);
        body.CopyTo(result.AsSpan(HeadLength));
        if (checksum)
        {
            result[len - 1] = Checksum(result.AsSpan(0, len - 1));
        }
        return result;
    }

    public static byte[] EncodeInbound(ReadOnlySpan<byte> cmd, ReadOnlySpan<byte> body)
    {
        byte[] b = Encode(cmd, body, checksum: true);
        InboundHeader.CopyTo(b, 0);
        b[^1] = Checksum(b.AsSpan(0, b.Length - 1));
        return b;
    }
}

public sealed class SoundcorePacketReader
{
    private readonly List<byte> _buf = [];
    private readonly bool _checksum;

    public SoundcorePacketReader(bool checksum = true)
    {
        _checksum = checksum;
    }

    public void Reset() => _buf.Clear();

    public List<SoundcoreFrame> Push(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) _buf.Add(b);
        var outs = new List<SoundcoreFrame>();
        byte[] hdr = SoundcorePacketCodec.InboundHeader;

        while (true)
        {
            int start = -1;
            for (int i = 0; i < _buf.Count; i++)
            {
                int n = Math.Min(_buf.Count - i, hdr.Length);
                bool match = true;
                for (int k = 0; k < n; k++)
                {
                    if (_buf[i + k] != hdr[k]) { match = false; break; }
                }
                if (match) { start = i; break; }
            }

            if (start < 0)
            {
                if (_buf.Count > 0)
                {
                    outs.Add(new SoundcoreFrame.Bad([.. _buf]));
                    _buf.Clear();
                }
                break;
            }
            if (start > 0)
            {
                outs.Add(new SoundcoreFrame.Bad(_buf.GetRange(0, start).ToArray()));
                _buf.RemoveRange(0, start);
            }

            if (_buf.Count < SoundcorePacketCodec.HeadLength) break;

            int len = _buf[7] | (_buf[8] << 8);
            int min = SoundcorePacketCodec.HeadLength + (_checksum ? 1 : 0);
            if (len < min)
            {
                outs.Add(new SoundcoreFrame.Bad([_buf[0]]));
                _buf.RemoveAt(0);
                continue;
            }

            if (_buf.Count < len) break;

            byte[] frame = _buf.GetRange(0, len).ToArray();
            _buf.RemoveRange(0, len);
            int end = len - (_checksum ? 1 : 0);
            if (_checksum && SoundcorePacketCodec.Checksum(frame.AsSpan(0, end)) != frame[end])
            {
                outs.Add(new SoundcoreFrame.Bad(frame));
                continue;
            }

            outs.Add(new SoundcoreFrame.Valid(new SoundcorePacket([frame[5], frame[6]], frame[SoundcorePacketCodec.HeadLength..end])));
        }

        return outs;
    }
}
