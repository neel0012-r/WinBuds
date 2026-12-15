using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace WinBuds.Core.Protocol.Oppo;

public abstract record OppoEvent
{
    public sealed record Firmware(string Version) : OppoEvent;
    public sealed record Offered(byte[] Codes) : OppoEvent;
    public sealed record EqCurrent(byte Id) : OppoEvent;
    public sealed record EqCustom(List<OppoEqPreset> Presets) : OppoEvent;
    public sealed record BassLevel(sbyte Level) : OppoEvent;
    public sealed record BassBands(List<(byte Band, sbyte Level)> Bands) : OppoEvent;
    public sealed record CapsEvent(Caps Caps) : OppoEvent;
    public sealed record ProductId(string Id) : OppoEvent;
    public sealed record Battery(List<(byte Part, byte Level, bool Charging)> Cells) : OppoEvent;
    public sealed record Wear(List<(byte Part, byte Status)> Parts, bool Fallen) : OppoEvent;
    public sealed record AncRaw(uint Raw) : OppoEvent;
    public sealed record SmartLevel(uint Mask) : OppoEvent;
    public sealed record GameMode(byte[] Payload) : OppoEvent;
    public sealed record Features(List<(byte Id, byte Value)> Items) : OppoEvent;
    public sealed record FeaturePush(List<(byte Id, byte Value)> Items) : OppoEvent;
    public sealed record AlertVolume(byte Level) : OppoEvent;
    public sealed record GameSound(byte Selected, byte[] OfferedTypes) : OppoEvent;
    public sealed record HeadMotion(byte Type) : OppoEvent;
    public sealed record SpatialType(byte Type) : OppoEvent;
    public sealed record TapLevel(byte Level, byte? Default) : OppoEvent;
    public sealed record Devices(List<OppoPairedDevice> List) : OppoEvent;
    public sealed record KeyFunctions(List<byte[]> Table) : OppoEvent;
    public sealed record HoldMask(byte Kind, uint Mask) : OppoEvent;
    public sealed record Preferred(byte[]? Mac) : OppoEvent;
}

public sealed class OppoFramer
{
    private readonly List<byte> _buf = [];
    private List<byte>? _slices;

    public List<byte> Discarded { get; } = [];

    public List<byte[]> Push(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) _buf.Add(b);
        var outPackets = new List<byte[]>();

        while (true)
        {
            int start = _buf.IndexOf(0xAA);
            if (start < 0)
            {
                Discarded.AddRange(_buf);
                _buf.Clear();
                break;
            }
            if (start > 0)
            {
                Discarded.AddRange(_buf.GetRange(0, start));
                _buf.RemoveRange(0, start);
            }

            if (!OppoProtocol.TryReadLeb128(_buf, 1, out int total, out int n))
            {
                if (_buf.Count >= 4)
                {
                    Discarded.Add(_buf[0]);
                    _buf.RemoveAt(0);
                    continue;
                }
                break;
            }

            if (_buf.Count < 2 + n) break;
            byte slice = _buf[1 + n];
            bool sliced = slice is >= 1 and <= 3;

            if (total < (sliced ? 4 : 7) || total > 4096)
            {
                Discarded.Add(_buf[0]);
                _buf.RemoveAt(0);
                continue;
            }

            int size = 1 + n + total;
            if (_buf.Count < size) break;

            byte[] frame = _buf.GetRange(0, size).ToArray();
            _buf.RemoveRange(0, size);

            if (sliced)
            {
                if (JoinSlice(slice, frame.AsSpan(1 + n + 3)) is { } joined)
                {
                    outPackets.Add(joined);
                }
            }
            else
            {
                outPackets.Add(frame);
            }
        }

        return outPackets;
    }

    private byte[]? JoinSlice(byte slice, ReadOnlySpan<byte> data)
    {
        if (slice == 1)
        {
            _slices = new List<byte>(data.Length);
            foreach (byte b in data) _slices.Add(b);
            return null;
        }

        if (_slices is null) return null;
        foreach (byte b in data) _slices.Add(b);
        if (slice != 3) return null;

        byte[] msg = [.. _slices];
        _slices = null;
        if (msg.Length < 5) return null;

        int payLen = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(3, 2)), msg.Length - 5);
        int totalLen = 2 + 5 + payLen;

        var whole = new List<byte>(1 + 3 + 2 + 5 + payLen) { 0xAA };
        int t = totalLen;
        do
        {
            byte lb = (byte)(t & 0x7F);
            t >>= 7;
            if (t != 0) lb |= 0x80;
            whole.Add(lb);
        } while (t != 0);

        whole.Add(0);
        whole.Add(0);
        whole.Add(msg[0]);
        whole.Add(msg[1]);
        whole.Add(msg[2]);
        whole.Add((byte)(payLen & 0xFF));
        whole.Add((byte)(payLen >> 8));
        for (int i = 0; i < payLen; i++) whole.Add(msg[5 + i]);
        return [.. whole];
    }
}

public static class OppoProtocol
{
    private static readonly ushort[][] BitmapBits =
    [
        [0x0105], [0x0106], [0x0107], [0x0108, 0x0401, 0x0416], [0x0109], [0x0400], [0x0402], [0x0403],
        [0x010C, 0x0404], [0x0405], [0x0406, 0x010F], [0x0407], [], [0x0408], [0x0409], [], [],
        [0x0114], [], [0x040E, 0x040D, 0x0115, 0x0116], [0x040F], [0x0410, 0x0119], [0x0205], [0x0F00],
        [], [0x0118, 0x0411], [0x011A, 0x0412], [0x011C, 0x0413], [], [0x0112, 0x040B],
        [0x011E, 0x011F, 0x0415], [0x040D], [], [0x0121, 0x0417], [0x0122, 0x0418], [0x0419],
        [0x011D, 0x0414], [0x0123, 0x041A], [0x0124, 0x041B], [0x0125, 0x041C, 0x0127, 0x041D, 0x041F],
        [0x0421, 0x0023, 0x0024, 0x0022, 0x0126, 0x0129], [0xEF01], [0xEF02], [0xEF03, 0x041E], [0x0420],
        [0x001C], [], [0x0422, 0x012A], [0xEF04], [0x0423, 0x012B], [], [0x0424], [0xEF06], [], [0x012C],
        [0x0425, 0x012E, 0x0426], [0x012F], [0x0427, 0x0130], [0x0131, 0x0428], [0x0429, 0x0132], [0x0014],
        [0x042D, 0x0133], [0x042E], [0xEF07], [0xEF08, 0x0136, 0x0433], [0xEF09], [0x0431, 0x0134],
        [0x0432, 0x0135, 0x0435], [0x0117]
    ];

    private static readonly ushort[] AlwaysCmds =
        [0x0100, 0x0101, 0x0102, 0x0103, 0x0104, 0x0106, 0x010B, 0x010D, 0x0F00, 0x0F03, 0x0F04];

    private static readonly HashSet<byte> NamedPushCodes =
        [1, 2, 3, 4, 5, 6, 8, 0x0A, 0x0B, 0x0D, 0x0E, 0x0F, 0xF1, 0xF2, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8];

    public static bool TryReadLeb128(IReadOnlyList<byte> buf, int offset, out int value, out int bytesRead)
    {
        value = 0;
        bytesRead = 0;
        for (int i = 0; i < 3 && offset + i < buf.Count; i++)
        {
            byte x = buf[offset + i];
            value |= (x & 0x7F) << (7 * i);
            if ((x & 0x80) == 0)
            {
                bytesRead = i + 1;
                return true;
            }
        }
        return false;
    }

    public static bool TryReadLeb128(ReadOnlySpan<byte> buf, int offset, out int value, out int bytesRead)
    {
        value = 0;
        bytesRead = 0;
        for (int i = 0; i < 3 && offset + i < buf.Length; i++)
        {
            byte x = buf[offset + i];
            value |= (x & 0x7F) << (7 * i);
            if ((x & 0x80) == 0)
            {
                bytesRead = i + 1;
                return true;
            }
        }
        return false;
    }

    public static int HeaderLength(ReadOnlySpan<byte> pkt)
    {
        int n = TryReadLeb128(pkt, 1, out _, out int read) ? read : 1;
        return 1 + n + 7;
    }

    public static ushort CmdOf(ReadOnlySpan<byte> pkt)
    {
        int h = HeaderLength(pkt) - 7;
        return BinaryPrimitives.ReadUInt16LittleEndian(pkt.Slice(h + 2, 2));
    }

    public static byte SeqOf(ReadOnlySpan<byte> pkt) => pkt[HeaderLength(pkt) - 3];

    public static ReadOnlySpan<byte> PayloadOf(ReadOnlySpan<byte> pkt) => pkt[HeaderLength(pkt)..];

    public static byte[] BuildPacket(ushort cmd, byte seq, ReadOnlySpan<byte> payload)
    {
        var list = new List<byte>(12 + payload.Length) { 0xAA };
        int total = 7 + payload.Length;
        do
        {
            byte b = (byte)(total & 0x7F);
            total >>= 7;
            if (total != 0) b |= 0x80;
            list.Add(b);
        } while (total != 0);

        list.Add(0);
        list.Add(0);
        list.Add((byte)(cmd & 0xFF));
        list.Add((byte)(cmd >> 8));
        list.Add(seq);
        list.Add((byte)(payload.Length & 0xFF));
        list.Add((byte)(payload.Length >> 8));
        foreach (byte b in payload) list.Add(b);
        return [.. list];
    }

    public static List<byte[]> Unbatch(ReadOnlySpan<byte> pkt)
    {
        ReadOnlySpan<byte> pl = PayloadOf(pkt);
        byte seq = SeqOf(pkt);
        var result = new List<byte[]>();
        if (pl.Length < 2 || pl[0] != 0) return result;

        int count = pl[1];
        int pos = 2;
        for (int i = 0; i < count && pos + 4 <= pl.Length; i++)
        {
            ushort cmd = BinaryPrimitives.ReadUInt16LittleEndian(pl.Slice(pos, 2));
            int len = BinaryPrimitives.ReadUInt16LittleEndian(pl.Slice(pos + 2, 2));
            pos += 4;
            if (pos + len > pl.Length) break;
            result.Add(BuildPacket((ushort)(cmd | 0x8000), seq, pl.Slice(pos, len)));
            pos += len;
        }
        return result;
    }

    public static Caps? ParseBitmap(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || payload[0] != 0) return null;
        ReadOnlySpan<byte> bytes = payload[1..];
        var cmds = new List<ushort>(AlwaysCmds);
        for (int bit = 0; bit < BitmapBits.Length; bit++)
        {
            int byteIdx = bit / 8;
            if (byteIdx < bytes.Length && ((bytes[byteIdx] >> (bit % 8)) & 1) == 1)
            {
                cmds.AddRange(BitmapBits[bit]);
            }
        }
        return new Caps(cmds);
    }

    public static OppoEvent? Decode(ReadOnlySpan<byte> pkt)
    {
        ushort cmd = CmdOf(pkt);
        ReadOnlySpan<byte> p = PayloadOf(pkt);
        if (cmd == OppoTypes.EvtPush) return DecodePush(p);

        switch (cmd)
        {
            case 0x8100:
                return ParseBitmap(p) is { } caps ? new OppoEvent.CapsEvent(caps) : null;

            case 0x8103:
                if (p.Length < 4 || p[0] != 0) return null;
                uint pid = (uint)(p[1] | (p[2] << 8) | (p[3] << 16));
                return new OppoEvent.ProductId(OppoTypes.FormatProductId(pid));

            case 0x8105:
            {
                if (p.Length < 2 || p[0] != 0) return null;
                string text = Encoding.UTF8.GetString(p[2..]);
                string[] parts = text.Split(',');
                var vers = new List<string>();
                for (int i = 0; i + 2 < parts.Length; i += 3)
                {
                    if (int.TryParse(parts[i + 1].Trim(), out int vt) && vt == 2)
                    {
                        vers.Add(parts[i + 2].Trim());
                    }
                }
                return vers.Count > 0 ? new OppoEvent.Firmware(string.Join(".", vers)) : null;
            }

            case 0x8200:
                if (p.Length < 2 || p[0] != 0 || 2 + p[1] > p.Length) return null;
                return new OppoEvent.Offered(p.Slice(2, p[1]).ToArray());

            case 0x8106:
                if (p.Length < 2 || p[0] != 0) return null;
                return ParseBattery(p[1..]);

            case 0x8109:
            {
                List<(byte, byte)>? list = ParsePairs(p);
                if (list is null || list.Any(x => x.Item1 is < 1 or > 3))
                {
                    list = p.Length > 1 ? ParsePairs(p[1..]) : null;
                }
                if (list is null || list.Any(x => x.Item1 is < 1 or > 3)) return null;
                return ParseWear(list);
            }

            case 0x810C:
                if (p.Length < 2 || p[0] != 0) return null;
                return ParseAnc(p[1..], allowHoldMask: true);

            case 0x8108:
            {
                if (p.Length < 2 || p[0] != 0) return null;
                int n = p[1];
                var table = new List<byte[]>();
                int pos = 2;
                for (int i = 0; i < n && pos + 4 <= p.Length; i++, pos += 4)
                {
                    table.Add([p[pos], p[pos + 1], p[pos + 2], p[pos + 3]]);
                }
                return table.Count > 0 ? new OppoEvent.KeyFunctions(table) : null;
            }

            case 0x810D:
                if (p.Length < 2 || p[0] != 0) return null;
                return ParsePairs(p[1..]) is { } feats ? new OppoEvent.Features(feats) : null;

            case 0x0503:
            {
                if (p.Length < 1) return null;
                int count = p[0];
                if (1 + count * 2 > p.Length) return null;
                var list = new List<(byte, byte)>(count);
                for (int i = 0; i < count; i++) list.Add((p[1 + i * 2], p[2 + i * 2]));
                return new OppoEvent.FeaturePush(list);
            }

            case 0x810F:
                return p.Length >= 2 && p[0] == 0 ? new OppoEvent.EqCurrent(p[1]) : null;
            case 0x0504:
                return p.Length >= 1 ? new OppoEvent.EqCurrent(p[0]) : null;
            case 0x8122:
                if (p.Length < 2 || p[0] != 0) return null;
                return ParsePresets(p[1..]) is { } eqList ? new OppoEvent.EqCustom(eqList) : null;
            case 0x0506:
                return ParsePresets(p) is { } pushEq ? new OppoEvent.EqCustom(pushEq) : null;

            case 0x8124:
                return p.Length >= 4 && p[0] == 0 ? new OppoEvent.BassLevel(unchecked((sbyte)p[3])) : null;
            case 0x812C:
            {
                if (p.Length < 2 || p[0] != 0) return null;
                ReadOnlySpan<byte> d = p[1..];
                if (d.Length < 1) return null;
                int n = d[0];
                if (n == 0 || 1 + n * 4 > d.Length) return null;
                var bands = new List<(byte, sbyte)>(n);
                for (int i = 0; i < n; i++)
                {
                    bands.Add((d[1 + i * 4 + 3], unchecked((sbyte)d[1 + i * 4 + 2])));
                }
                return new OppoEvent.BassBands(bands);
            }
            case 0x0508:
                return p.Length >= 4 ? new OppoEvent.BassBands([(p[3], unchecked((sbyte)p[2]))]) : null;

            case 0x8130:
                return p.Length >= 2 && p[0] == 0 ? new OppoEvent.AlertVolume(p[1]) : null;
            case 0x8427:
                return p.Length >= 2 && p[0] == 0 ? new OppoEvent.AlertVolume(p[1]) : null;
            case 0x8133:
                return p.Length >= 3 && p[0] == 0 ? new OppoEvent.TapLevel(p[1], p[2]) : null;
            case 0x812A:
                return p.Length >= 2 && p[0] == 0 ? new OppoEvent.SpatialType(p[1]) : null;
            case 0x0510:
                return p.Length >= 1 ? new OppoEvent.SpatialType(p[0]) : null;
            case 0x8134:
                return p.Length >= 2 && p[0] == 0 ? new OppoEvent.HeadMotion(p[1]) : null;
            case 0x812B:
            {
                if (p.Length < 3 || p[0] != 0) return null;
                int n = Math.Min(p[2], p.Length - 3);
                return new OppoEvent.GameSound(p[1], p.Slice(3, n).ToArray());
            }
            case 0x8112:
                if (p.Length < 2 || p[0] != 0) return null;
                return ParseDevices(p[1..]) is { } devs ? new OppoEvent.Devices(devs) : null;
            case 0x8132:
                if (p.Length < 3 || p[0] != 0 || p[1] != 2) return null;
                if (p[2] == 0) return new OppoEvent.Preferred(null);
                return p.Length >= 9 ? new OppoEvent.Preferred(p.Slice(3, 6).ToArray()) : null;
            default:
                return null;
        }
    }

    private static OppoEvent? DecodePush(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1) return null;
        byte code = p[0];
        ReadOnlySpan<byte> d = p[1..];
        return code switch
        {
            0x01 => ParseBattery(d),
            0x02 => ParsePairs(d) is { } list ? ParseWear(list) : null,
            0x03 => ParseAnc(d, allowHoldMask: false),
            0x05 when d.Length >= 1 => new OppoEvent.GameMode(d.ToArray()),
            0x06 => ParseDevices(d) is { } devs ? new OppoEvent.Devices(devs) : null,
            0x0F => DecodePublic(d),
            0xF5 when d.Length >= 1 => new OppoEvent.HeadMotion(d[0]),
            _ => NamedPushCodes.Contains(code) ? null : null
        };
    }

    private static OppoEvent? DecodePublic(ReadOnlySpan<byte> p)
    {
        if (p.Length < 3) return null;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(p[..2]);
        if ((flags & 1) != 0) return new OppoEvent.AlertVolume(p[2]);
        if ((flags & 16) != 0) return new OppoEvent.TapLevel(p[2], null);
        return null;
    }

    private static OppoEvent.Battery? ParseBattery(ReadOnlySpan<byte> p)
    {
        List<(byte, byte)>? pairs = ParsePairs(p);
        if (pairs is null) return null;
        var cells = pairs.Select(x => (x.Item1, (byte)(x.Item2 & 0x7F), (x.Item2 & 0x80) != 0)).ToList();
        return new OppoEvent.Battery(cells);
    }

    private static OppoEvent.Wear ParseWear(List<(byte, byte)> list)
    {
        bool fallen = list.Any(x => (x.Item2 & 8) != 0);
        return new OppoEvent.Wear(list.Select(x => (x.Item1, (byte)(x.Item2 & 7))).ToList(), fallen);
    }

    private static OppoEvent? ParseAnc(ReadOnlySpan<byte> d, bool allowHoldMask)
    {
        if (d.Length >= 3 && d[0] == 1 && d[1] == 1)
            return new OppoEvent.AncRaw(ReadLeN(d[2..]));
        if (allowHoldMask && d.Length >= 3 && d[0] == 2)
            return new OppoEvent.HoldMask(d[1], ReadLeN(d[2..]));
        if (d.Length >= 3 && d[0] == 4 && d[1] == 1)
            return new OppoEvent.SmartLevel(ReadLeN(d[2..]));
        return null;
    }

    private static uint ReadLeN(ReadOnlySpan<byte> b)
    {
        uint v = 0;
        int len = Math.Min(4, b.Length);
        for (int i = len - 1; i >= 0; i--) v = (v << 8) | b[i];
        return v;
    }

    private static List<(byte, byte)>? ParsePairs(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1) return null;
        int n = p[0];
        if (n == 0 || 1 + n * 2 > p.Length) return null;
        var list = new List<(byte, byte)>(n);
        for (int i = 0; i < n; i++) list.Add((p[1 + i * 2], p[2 + i * 2]));
        return list;
    }

    private static List<OppoEqPreset>? ParsePresets(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1) return null;
        int n = p[0];
        ReadOnlySpan<byte> rest = p[1..];
        var list = new List<OppoEqPreset>(n);
        for (int i = 0; i < n; i++)
        {
            if (rest.Length < 5) return null;
            bool selected = rest[0] == 1;
            byte tagMin = rest[1];
            byte tagMax = rest[2];
            byte id = rest[3];
            int nameLen = rest[4];
            if (rest.Length < 6 + nameLen) return null;
            string name = Encoding.UTF8.GetString(rest.Slice(5, nameLen));
            int bands = rest[5 + nameLen];
            if (rest.Length < 6 + nameLen + bands * 3) return null;
            ReadOnlySpan<byte> data = rest.Slice(6 + nameLen, bands * 3);
            var freqs = new ushort[bands];
            var gains = new sbyte[bands];
            for (int b = 0; b < bands; b++)
            {
                freqs[b] = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(b * 3, 2));
                gains[b] = unchecked((sbyte)data[b * 3 + 2]);
            }
            list.Add(new OppoEqPreset(id, name, freqs, gains, selected, tagMin, tagMax));
            rest = rest[(6 + nameLen + bands * 3)..];
        }
        return list;
    }

    private static List<OppoPairedDevice>? ParseDevices(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1) return null;
        int n = p[0];
        ReadOnlySpan<byte> rest = p[1..];
        var list = new List<OppoPairedDevice>(n);
        for (int i = 0; i < n; i++)
        {
            if (rest.Length < 10) return null;
            byte[] mac = rest[..6].ToArray();
            Array.Reverse(mac);
            bool connected = rest[7] == 2;
            byte flags = rest[8];
            int nameLen = rest[9];
            if (rest.Length < 10 + nameLen) return null;
            string name = Encoding.UTF8.GetString(rest.Slice(10, nameLen));
            list.Add(new OppoPairedDevice(mac, name, connected, (flags & 1) != 0));
            rest = rest[(10 + nameLen)..];
        }
        return list;
    }

    public static (ushort Cmd, byte[] Payload)? AnswerFor(ReadOnlySpan<byte> pkt, uint unixSeconds)
    {
        ushort cmd = CmdOf(pkt);
        if ((cmd & 0x8000) != 0) return null;
        ReadOnlySpan<byte> pl = PayloadOf(pkt);

        byte[]? answer = cmd switch
        {
            OppoTypes.ReqTime => [0x00, .. BitConverter.GetBytes(unixSeconds)],
            0x050C => [0, 1, 0],
            0x051C => [0, 0, 0],
            0x051D => [1],
            OppoTypes.EvtPush when pl.Length >= 1 && pl[0] == 0xF2 => [0, 0xF2],
            OppoTypes.EvtPush when pl.Length >= 1 && pl[0] == 0xF4 => JsonAck(pl[1..]),
            _ when !new ushort[] { 0x0100, 0x0200, 0x0300, 0x0400, 0x0500, 0x0F00 }.Contains((ushort)(cmd & 0x7F00)) => [1],
            _ => null
        };

        return answer is null ? null : ((ushort)(cmd | 0x8000), answer);
    }

    private static byte[] JsonAck(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty) return [0, 0xF4];
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json.ToArray());
            string echo = doc.RootElement.TryGetProperty("cmd", out JsonElement c) && c.ValueKind == JsonValueKind.String
                ? JsonSerializer.Serialize(new { cmd = c.GetString() })
                : "{}";
            return [0x00, 0xF4, .. Encoding.UTF8.GetBytes(echo)];
        }
        catch
        {
            return [0x01, 0xF4];
        }
    }
}
