namespace WinBuds.Core.Protocol.Soundcore;

public sealed record SoundcorePreset(string Name, ushort Id, short[] Bands);

public static class SoundcorePresets
{
    public static readonly SoundcorePreset[] Common =
    [
        new("Soundcore Signature", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("Acoustic", 1, [40, 10, 20, 20, 40, 40, 40, 20]),
        new("Bass Booster", 2, [40, 30, 10, 0, 0, 0, 0, 0]),
        new("Bass Reducer", 3, [-40, -30, -10, 0, 0, 0, 0, 0]),
        new("Classical", 4, [30, 30, -20, -20, 0, 20, 30, 40]),
        new("Podcast", 5, [-30, 20, 40, 40, 30, 20, 0, -20]),
        new("Dance", 6, [20, -30, -10, 10, 20, 20, 10, -30]),
        new("Deep", 7, [20, 10, 30, 30, 20, -20, -40, -50]),
        new("Electronic", 8, [30, 20, -20, 20, 10, 20, 30, 30]),
        new("Flat", 9, [-20, -20, -10, 0, 0, 0, -20, -20]),
        new("HipHop", 10, [20, 30, -10, -10, 20, -10, 20, 30]),
        new("Jazz", 11, [20, 20, -20, -20, 0, 20, 30, 40]),
        new("Latin", 12, [0, 0, -20, -20, -20, 0, 30, 50]),
        new("Lounge", 13, [-10, 20, 40, 30, 0, -20, 20, 10]),
        new("Piano", 14, [0, 30, 30, 20, 40, 50, 30, 40]),
        new("Pop", 15, [-10, 10, 30, 30, 10, -10, -20, -30]),
        new("RnB", 16, [60, 20, -20, -20, 20, 30, 30, 40]),
        new("Rock", 17, [30, 20, -10, -10, 10, 30, 30, 30]),
        new("Small Speakers", 18, [40, 30, 10, 0, -20, -30, -40, -40]),
        new("Spoken Word", 19, [-30, -20, 10, 20, 20, 10, 0, -30]),
        new("Treble Booster", 20, [-20, -20, -20, -10, 10, 20, 20, 40]),
        new("Treble Reducer", 21, [0, 0, 0, -20, -30, -40, -40, -60])
    ];

    public static readonly SoundcorePreset[] Type2 =
    [
        .. Common[..17],
        new("Rock", 17, [30, 20, -10, -10, 10, 30, 40, 50]),
        .. Common[18..]
    ];

    public static readonly SoundcorePreset[] A3005 =
    [
        new("Soundcore Signature", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("Acoustic", 1, [40, 10, 20, 20, 40, 40, 40, 20]),
        .. Type2[3..],
        new("Bass Booster", 32382, [40, 30, 10, 0, 0, 0, 0, 0])
    ];

    public static readonly SoundcorePreset[] A3330 = [Common[0]];
    public static readonly SoundcorePreset[] A3040 = Type2[..21];
    public static readonly SoundcorePreset[] A3035 = [Common[0], Common[1], .. Type2[3..], new("Bass Booster", 32382, [40, 30, 10, 0, 0, 0, 0, 0])];
    public static readonly SoundcorePreset[] A3062 = A3035;
    public static readonly SoundcorePreset[] D1402 = A3035;
    public static readonly SoundcorePreset[] A3909 = Common;

    public static readonly SoundcorePreset[] A3876 =
    [
        Common[0], new("Balanced", 1, [53, -21, -9, -16, 12, -39, -32, 2]), Common[2], Common[4],
        new("Spoken Word", 5, [-30, 20, 40, 40, 30, 20, 0, -20]), .. Type2[6..19],
        new("Podcast", 19, [-30, -20, 10, 20, 20, 10, 0, -30]),
        new("Treble Booster", 20, [0, 0, -20, 0, -10, -50, 50, 10]), Type2[21],
        new("Volume Booster", 30, [20, 30, 40, 50, 60, 60, 50, 40])
    ];

    public static readonly SoundcorePreset[] A3944 =
    [
        Common[0], Common[1], new("Bass Booster", 2, [50, 50, 30, 10, 10, 20, -10, -20]), .. Type2[3..]
    ];

    public static readonly SoundcorePreset[] A3952 =
    [
        Common[0], new("Acoustic", 1, [30, -10, 0, 0, 20, 10, 10, -10]),
        new("Bass Booster", 2, [50, 30, 10, 0, 0, -10, -10, -10]), Common[3],
        new("Classical", 4, [30, 20, -30, -30, -10, 0, 10, 20]),
        new("Podcast", 5, [-40, 10, 30, 0, -40, -40, -30, -60]),
        Common[6], Common[7], new("Electronic", 8, [30, 10, -30, 10, 0, 0, 10, 10]), Common[9], Common[10],
        new("Jazz", 11, [10, 20, -20, -20, 0, 0, 10, 20]),
        new("Latin", 12, [-10, 0, -20, -20, -20, -20, 10, 30]),
        new("Lounge", 13, [-20, 20, 40, 30, 0, -30, 10, 0]),
        new("Piano", 14, [0, 0, 0, -30, -10, -40, -30, -60]), Common[15],
        new("RnB", 16, [40, 0, -40, -40, 0, 0, 0, 10]),
        new("Rock", 17, [20, 0, -30, -30, -10, 0, 10, 20]), Common[18],
        new("Spoken Word", 19, [-10, -20, 10, 20, -40, -30, -50, -60]),
        Common[20], new("Treble Reducer", 21, [0, 0, 0, -20, -30, -60, -40, -60])
    ];

    public static readonly SoundcorePreset[] D1101 =
    [
        Common[0], Common[2], Common[4], Common[5], Common[20], new("Volume Booster", 30, [20, 30, 40, 50, 60, 60, 50, 40])
    ];
}
