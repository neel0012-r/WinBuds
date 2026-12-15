using System.Buffers.Binary;
using WinBuds.Core.Protocol.Common;

namespace WinBuds.Core.Bluetooth;

public sealed record SdpService(List<UInt128> Classes, byte? Channel);

public static class SdpParser
{
    private abstract record El
    {
        public sealed record Uint(ulong Value) : El;
        public sealed record Uuid(UInt128 Value) : El;
        public sealed record Seq(List<El> Items) : El;
        public sealed record Other() : El;
    }

    public static List<SdpService> ParseServices(ReadOnlySpan<byte> blob)
    {
        if (!TryReadElement(blob, out El? el, out _)) return [];
        if (el is not El.Seq seq) return [];

        if (seq.Items.Count > 0 && seq.Items.All(i => i is El.Seq))
        {
            return seq.Items.OfType<El.Seq>().Select(s => ParseRecord(s.Items)).ToList();
        }
        return [ParseRecord(seq.Items)];
    }

    public static byte? FindChannel(IReadOnlyList<SdpService> list, BrandId brand)
    {
        var offered = list.SelectMany(s => s.Classes).ToList();
        foreach (UInt128 targetUuid in BrandDetector.ServicesFor(brand, offered))
        {
            SdpService? match = list.FirstOrDefault(s => s.Classes.Contains(targetUuid) && s.Channel is not null);
            if (match is not null) return match.Channel;
        }
        return null;
    }

    private static SdpService ParseRecord(List<El> attrs)
    {
        var classes = new List<UInt128>();
        byte? channel = null;

        for (int i = 0; i + 1 < attrs.Count; i += 2)
        {
            if (attrs[i] is not El.Uint attrId) continue;

            if (attrId.Value == 1 && attrs[i + 1] is El.Seq classSeq)
            {
                classes.AddRange(classSeq.Items.OfType<El.Uuid>().Select(u => u.Value));
            }
            else if (attrId.Value == 4 && attrs[i + 1] is El.Seq protoSeq)
            {
                foreach (El.Seq layer in protoSeq.Items.OfType<El.Seq>())
                {
                    if (layer.Items.Count >= 2 &&
                        layer.Items[0] is El.Uuid u && u.Value == BrandDetector.RfcommUuid &&
                        layer.Items[1] is El.Uint ch)
                    {
                        channel = (byte)ch.Value;
                        break;
                    }
                }
            }
        }

        return new SdpService(classes, channel);
    }

    private static bool TryReadElement(ReadOnlySpan<byte> b, out El? element, out ReadOnlySpan<byte> after)
    {
        element = null;
        after = default;
        if (b.IsEmpty) return false;

        byte h = b[0];
        int ty = h >> 3;
        int size = h & 7;
        ReadOnlySpan<byte> rest = b[1..];

        int len;
        if (ty == 0)
        {
            len = 0;
        }
        else if (size <= 4)
        {
            len = 1 << size;
        }
        else if (size == 5)
        {
            if (rest.IsEmpty) return false;
            len = rest[0];
            rest = rest[1..];
        }
        else if (size == 6)
        {
            if (rest.Length < 2) return false;
            len = BinaryPrimitives.ReadUInt16BigEndian(rest[..2]);
            rest = rest[2..];
        }
        else
        {
            if (rest.Length < 4) return false;
            len = (int)BinaryPrimitives.ReadUInt32BigEndian(rest[..4]);
            rest = rest[4..];
        }

        if (len < 0 || rest.Length < len) return false;
        ReadOnlySpan<byte> v = rest[..len];
        after = rest[len..];

        static UInt128 ReadBigEndian(ReadOnlySpan<byte> span)
        {
            UInt128 acc = 0;
            foreach (byte x in span) acc = (acc << 8) | x;
            return acc;
        }

        if (ty == 1 && len <= 8)
        {
            element = new El.Uint((ulong)ReadBigEndian(v));
        }
        else if (ty == 3 && len is 2 or 4)
        {
            element = new El.Uuid((ReadBigEndian(v) << 96) | BrandDetector.BaseUuid);
        }
        else if (ty == 3 && len == 16)
        {
            element = new El.Uuid(ReadBigEndian(v));
        }
        else if (ty is 6 or 7)
        {
            var items = new List<El>();
            ReadOnlySpan<byte> sub = v;
            while (!sub.IsEmpty)
            {
                if (!TryReadElement(sub, out El? child, out ReadOnlySpan<byte> next) || child is null) return false;
                items.Add(child);
                sub = next;
            }
            element = new El.Seq(items);
        }
        else
        {
            element = new El.Other();
        }

        return true;
    }
}
