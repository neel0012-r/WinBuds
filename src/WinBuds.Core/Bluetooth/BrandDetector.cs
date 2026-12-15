using WinBuds.Core.Protocol.Common;

namespace WinBuds.Core.Bluetooth;

public static class BrandDetector
{
    public static readonly UInt128 BaseUuid = ((UInt128)0x0000_0000_0000_1000UL << 64) | 0x8000_0080_5F9B_34FBUL;
    public static readonly UInt128 RfcommUuid = (((UInt128)0x0003UL) << 96) | BaseUuid;
    public static readonly UInt128 L2CapUuid = (((UInt128)0x0100UL) << 96) | BaseUuid;
    public static readonly UInt128 PlainSpp = (((UInt128)0x1101UL) << 96) | BaseUuid;

    public static readonly UInt128[] OppoServices =
    [
        ((UInt128)0x0000079A_D102_11E1UL << 64) | 0x9B23_00025B00A5A5UL,
        ((UInt128)0x00001107_D102_11E1UL << 64) | 0x9B23_00025B00A5A5UL
    ];

    public static readonly BrandId[] AllBrands = [BrandId.Soundcore, BrandId.Oppo];

    public static bool IsSoundcoreService(UInt128 uuid) =>
        (uuid >> 20) == (((UInt128)0x0CF12D31_FAC3_4553UL << 44) | 0xBD80_D6832E7UL);

    public static bool Owns(BrandId brand, UInt128 uuid) => brand switch
    {
        BrandId.Oppo => OppoServices.Contains(uuid),
        BrandId.Soundcore => IsSoundcoreService(uuid),
        _ => false
    };

    public static bool Named(BrandId brand, string name) => brand switch
    {
        BrandId.Soundcore => name.TrimStart().StartsWith("soundcore", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    public static BrandId? Detect(IReadOnlyList<Guid> services, string name)
    {
        var uuids = services.Select(FromGuid).ToArray();
        foreach (BrandId brand in AllBrands)
        {
            if (uuids.Any(u => Owns(brand, u)) || Named(brand, name))
            {
                return brand;
            }
        }
        return null;
    }

    public static IReadOnlyList<UInt128> ServicesFor(BrandId brand, IReadOnlyList<UInt128> offered) => brand switch
    {
        BrandId.Oppo => offered.Count > 0 && !offered.Any(u => OppoServices.Contains(u))
            ? [.. OppoServices, PlainSpp]
            : OppoServices,
        BrandId.Soundcore => offered.Where(u => Owns(BrandId.Soundcore, u)).ToArray() is { Length: > 0 } own
            ? own
            : [PlainSpp],
        _ => [PlainSpp]
    };

    public static Guid ToGuid(UInt128 uuid)
    {
        uint a = (uint)(uuid >> 96);
        ushort b = (ushort)((uuid >> 80) & 0xFFFF);
        ushort c = (ushort)((uuid >> 64) & 0xFFFF);
        ulong lo = (ulong)(uuid & ulong.MaxValue);
        return new Guid(
            (int)a, (short)b, (short)c,
            (byte)(lo >> 56), (byte)(lo >> 48), (byte)(lo >> 40), (byte)(lo >> 32),
            (byte)(lo >> 24), (byte)(lo >> 16), (byte)(lo >> 8), (byte)lo);
    }

    public static UInt128 FromGuid(Guid g)
    {
        byte[] bytes = g.ToByteArray(); // little-endian first 3 fields, big-endian last 8 bytes
        uint d1 = BitConverter.ToUInt32(bytes, 0);
        ushort d2 = BitConverter.ToUInt16(bytes, 4);
        ushort d3 = BitConverter.ToUInt16(bytes, 6);
        ulong d4 = ((ulong)bytes[8] << 56) | ((ulong)bytes[9] << 48) | ((ulong)bytes[10] << 40) | ((ulong)bytes[11] << 32) |
                   ((ulong)bytes[12] << 24) | ((ulong)bytes[13] << 16) | ((ulong)bytes[14] << 8) | bytes[15];
        return ((UInt128)d1 << 96) | ((UInt128)d2 << 80) | ((UInt128)d3 << 64) | d4;
    }
}
