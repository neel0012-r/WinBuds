using System.Text;

namespace WinBuds.Core.Protocol.Soundcore;

public sealed record ScFd(string Key, int Len, bool Opt = false);

public enum ScBatKind { Single, Dual, SingleLevel, DualLevel }

public readonly record struct ScScale(byte Max, byte Offset);

public enum ScEqWrite { Plain, Drc, Raw83, A3876, HearIdForce, HearIdOpt, A3035, A3040, A3062, A3947, A3953, A3954, D1402 }

public sealed record ScHid(int Len, int Bands, int N, int Time, int? Kind, int? Custom, (int Offset, int Size)? Genre);

public sealed record ScEq(
    int Channels,
    int Bands,
    SoundcorePreset[] Presets,
    ScEqWrite Write,
    bool Custom = true,
    ScHid? Hid = null,
    bool Dup = false,
    bool WholeDb = false,
    bool PresetOnly = false);

public enum ScEn { No, One, Tws }
public enum ScAct { One, Tws }
public enum ScOff { No, Pair, Each }

public sealed record ScPress(string Key, byte Id, ScEn En, ScAct Act, (byte Id, string Label)[] Actions, ScOff Off);

public sealed record ScButtons(
    string Key,
    ScPress[] Presses,
    (int PressIdx, byte Side)[] Order,
    bool SetAll = false,
    bool IgnoreEnabled = false,
    byte[]? Cmd = null)
{
    public byte[] Command => Cmd ?? [0x04, 0x81];
}

public enum ScModeKind { Byte, Hi, Lo, Bit0, Bit1, SliderAnc, SliderTransparency }

public sealed record ScModeField(
    string Key,
    int At,
    ScModeKind Kind,
    byte[] Values,
    (string Key, byte[] Values)[] Parent,
    (byte Val, string Label)[]? Labels = null);

public sealed record ScModes(
    ScModeField[] Fields,
    bool Enforce = false,
    int? Mirror = null,
    (int Idx, byte Val)[]? Fixed = null);

public enum ScCycle { No, Bits, Tws }

public enum ScSetKind { Switch, Inverted, Choice }

public sealed record ScSet(string Key, byte[] Cmd, ScSetKind Kind, byte[]? Values = null);

public sealed class ScModel
{
    public required string[] Ids { get; init; }
    public required string[] Names { get; init; }
    public required ScFd[] Fields { get; init; }
    public required (ScBatKind Kind, ScScale Scale) Battery { get; init; }
    public ScScale? Case { get; init; }
    public ScEq? Eq { get; init; }
    public ScButtons[] Buttons { get; init; } = [];
    public ScModes? Modes { get; init; }
    public ScCycle Cycle { get; init; } = ScCycle.No;
    public ScSet[] Sets { get; init; } = [];
    public bool Dual { get; init; }
    public byte[][] Reads { get; init; } = [];
}

public static class SoundcoreModels
{
    private const int GapSentinel = int.MaxValue;

    private static ScFd F(string key, int len) => new(key, len, false);
    private static ScFd O(string key, int len) => new(key, len, true);
    private static ScFd Skip(int len) => new("", len, false);
    private static int EqLen(int ch, int bands) => 2 + ch * bands;

    private static readonly ScScale S5 = new(5, 0);
    private static readonly ScScale S10 = new(10, 0);
    private static readonly ScScale S10_1 = new(10, 1);

    private static ScHid HidBasic(int n) => new(5 + n, 1, n, 1 + n, null, null, null);
    private static ScHid HidMid(int n) => new(7 + 2 * n, 1, n, 1 + n, 5 + n, 7 + n, (6 + n, 1));
    private static ScHid HidEnd(int n) => new(8 + 2 * n, 1, n, 1 + n, 5 + n, 6 + n, (6 + 2 * n, 2));
    private static ScHid HidA3035(int n) => new(7 + 2 * n, 1, n, 1 + n, 5 + n, 6 + n, (6 + 2 * n, 1));
    private static readonly ScHid HidA3040 = new(58, 1, 20, 21, 25, 26, (56, 2));
    private static readonly ScHid HidA3947 = new(48, 1, 20, 21, 25, 26, (46, 1));

    private static readonly (byte, string)[] AMin = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (6, "Play / Pause")];
    private static readonly (byte, string)[] ANoModes = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (5, "Voice assistant"), (6, "Play / Pause")];
    private static readonly (byte, string)[] ACommon = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (4, "Noise control"), (5, "Voice assistant"), (6, "Play / Pause")];
    private static readonly (byte, string)[] AGame = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (4, "Noise control"), (5, "Voice assistant"), (6, "Play / Pause"), (9, "Gaming mode")];
    private static readonly (byte, string)[] AA3876 = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (5, "Voice assistant"), (6, "Play / Pause"), (14, "Lights")];
    private static readonly (byte, string)[] AA3909 = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (5, "Voice assistant")];
    private static readonly (byte, string)[] AD1101Multi = [(2, "Previous track"), (3, "Next track"), (5, "Voice assistant"), (6, "Play / Pause")];
    private static readonly (byte, string)[] AD1101Long = [(0, "Volume up"), (1, "Volume down"), (5, "Voice assistant")];
    private static readonly (byte, string)[] AD1301 = [(0, "Volume up"), (1, "Volume down"), (2, "Previous track"), (3, "Next track"), (6, "Play / Pause"), (8, "ANC"), (13, "Change mode")];
    private static readonly (byte, string)[] ABass = [(7, "BassUp")];

    private static readonly (int, byte)[] Lr2 = [(0, 0), (0, 1), (1, 0), (1, 1)];
    private static readonly (int, byte)[] Lr3 = [(0, 0), (0, 1), (1, 0), (1, 1), (2, 0), (2, 1)];
    private static readonly (int, byte)[] Lr4 = [(0, 0), (0, 1), (1, 0), (1, 1), (2, 0), (2, 1), (3, 0), (3, 1)];
    private static readonly (int, byte)[] CommonOrder = [(0, 0), (1, 0), (0, 1), (1, 1), (2, 0), (2, 1)];

    private static readonly ScButtons CommonButtons = new(
        "buttons",
        [
            new("double", 0, ScEn.One, ScAct.Tws, ACommon, ScOff.No),
            new("long", 1, ScEn.One, ScAct.Tws, ACommon, ScOff.No),
            new("single", 2, ScEn.One, ScAct.One, ACommon, ScOff.Pair)
        ],
        CommonOrder,
        SetAll: true);

    private static readonly ScButtons BassButton = new(
        "buttons",
        [new("double", 0, ScEn.No, ScAct.One, ABass, ScOff.Each)],
        [(0, 0)]);

    private static readonly (string, byte[])[] Nc = [("noise", [0])];
    private static readonly (string, byte[])[] Tr = [("noise", [1])];
    private static readonly (string, byte[])[] NcTr = [("noise", [0, 1])];
    private static readonly byte[] L5 = [1, 2, 3, 4, 5];
    private static readonly byte[] L3 = [1, 2, 3];
    private static readonly byte[] OnOff = [0, 1];
    private static readonly byte[] Noise3 = [0, 1, 2];

    private static readonly ScModes V1Noise = new([new("noise", 0, ScModeKind.Byte, Noise3, [])]);
    private static readonly ScModes V1Anc = new([new("noise", 0, ScModeKind.Byte, Noise3, []), new("ancMode", 1, ScModeKind.Byte, [0, 2, 1], Nc)]);
    private static readonly ScModes V1Full = new([new("noise", 0, ScModeKind.Byte, Noise3, []), new("ancMode", 1, ScModeKind.Byte, [0, 1, 2], Nc), new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr)]);
    private static readonly ScModes V1Custom = new([new("noise", 0, ScModeKind.Byte, Noise3, []), new("ancMode", 1, ScModeKind.Byte, [0, 2, 1, 3], Nc), new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr)]);
    private static readonly ScModes V1A3930 = new([new("noise", 0, ScModeKind.Byte, [1, 2], [])]);

    private static readonly ScModes A3936Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, OnOff, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L3, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ]);

    private static readonly ScModes A3957Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, [0, 2], Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Enforce: true);

    private static readonly ScModes A3035Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, OnOff, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyLevel", 5, ScModeKind.Byte, L5, Tr),
        new("windNoise", 4, ScModeKind.Byte, OnOff, NcTr)
    ], Enforce: true, Mirror: 2);

    private static readonly ScModes A3062Modes = A3035Modes with { Mirror = null };
    private static readonly ScModes A3040Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, OnOff, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Byte, OnOff, NcTr)
    ], Enforce: true);

    private static readonly ScModes A3947Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, Noise3, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Enforce: true);

    private static readonly ScModes A3952Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, OnOff, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L3, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Enforce: true);

    private static readonly ScModes A3953Modes = new([new("noise", 0, ScModeKind.Byte, Noise3, []), new("windNoise", 4, ScModeKind.Byte, OnOff, [])]);
    private static readonly ScModes A3954Modes = new([
        new("noise", 0, ScModeKind.Byte, [0, 1, 2, 3], []),
        new("ancLevel", 1, ScModeKind.SliderAnc, L5, Nc),
        new("transparencyLevel", 1, ScModeKind.SliderTransparency, L5, Tr),
        new("windNoise", 3, ScModeKind.Bit0, OnOff, [])
    ]);
    private static readonly ScModes A3955Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, Noise3, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Enforce: true);
    private static readonly ScModes A3959Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, Noise3, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Enforce: true, Mirror: 2);
    private static readonly ScModes A3968Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, OnOff, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L3, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Fixed: [(5, 0xFF)]);
    private static readonly ScModes D1202Modes = new([
        new("noise", 0, ScModeKind.Byte, Noise3, []),
        new("ancMode", 3, ScModeKind.Byte, Noise3, Nc),
        new("ancLevel", 1, ScModeKind.Hi, L5, [("noise", [0]), ("ancMode", [0])]),
        new("transparencyMode", 2, ScModeKind.Byte, OnOff, Tr),
        new("windNoise", 4, ScModeKind.Bit0, OnOff, NcTr)
    ], Fixed: [(5, 0)]);
    private static readonly ScModes D1402Modes = new([new("noise", 0, ScModeKind.Byte, Noise3, []), new("ancLevel", 1, ScModeKind.Hi, L5, Nc)], Enforce: true);

    private static readonly ScSet Touch = new("touchTone", [0x01, 0x83], ScSetKind.Switch);
    private static readonly ScSet Gaming = new("gaming", [0x01, 0x87], ScSetKind.Switch);
    private static readonly ScSet Gaming10 = new("gaming", [0x10, 0x85], ScSetKind.Switch);
    private static readonly ScSet Leak = new("leak", [0x10, 0x86], ScSetKind.Switch);
    private static readonly ScSet Surround = new("surround", [0x02, 0x86], ScSetKind.Switch);
    private static readonly ScSet AutoPlay = new("autoPlay", [0x01, 0x81], ScSetKind.Switch);
    private static readonly ScSet WearingTone = new("wearingTone", [0x01, 0x8C], ScSetKind.Switch);
    private static readonly ScSet TouchLock = new("touchLock", [0x04, 0x86], ScSetKind.Switch);
    private static readonly ScSet LowBattery = new("lowBattery", [0x10, 0x82], ScSetKind.Switch);
    private static readonly ScSet Wear = new("wearDetection", [0x01, 0x81], ScSetKind.Switch);
    private static readonly ScSet Voice = new("voicePrompt", [0x01, 0x90], ScSetKind.Switch);
    private static readonly ScSet VoiceAe = new("voicePrompt", [0x01, 0xAE], ScSetKind.Switch);
    private static readonly ScSet LowBatteryAf = new("lowBattery", [0x01, 0xAF], ScSetKind.Switch);
    private static readonly ScSet Ldac = new("ldac", [0x01, 0xFF], ScSetKind.Switch);
    private static readonly ScSet ButtonsOff = new("buttonsOff", [0x10, 0x94], ScSetKind.Inverted);

    public static readonly byte[] ReadLdac = [0x01, 0x7F];
    public static readonly byte[] ReadFirmware = [0x01, 0x05];

    public static readonly ScModel[] Models =
    [
        new() { Ids = ["3004"], Names = ["Soundcore Q20i"], Fields = [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), F("modes", 4)], Battery = (ScBatKind.Single, S5), Eq = new(1, 10, SoundcorePresets.Common, ScEqWrite.Drc), Modes = V1Noise },
        new() { Ids = ["3005"], Names = ["Soundcore Q11i"], Fields = [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), Skip(6), F("dual", 1), Skip(4), F("autoOff", 2)], Battery = (ScBatKind.Single, S10_1), Eq = new(1, 10, SoundcorePresets.A3005, ScEqWrite.Drc), Dual = true },
        new() { Ids = ["3027", "3030"], Names = ["Soundcore Life Q35", "Soundcore Life Tune Pro"], Fields = [F("battery", 2), F("eq", EqLen(1, 8)), F("gender", 1), F("age", 1), F("hearId", HidBasic(16).Len), F("modes", 4), F("fw", 5), F("serial", 16), F("wearDetection", 1), O("", 1)], Battery = (ScBatKind.Single, S5), Eq = new(1, 8, SoundcorePresets.Common, ScEqWrite.Plain), Modes = V1Anc, Sets = [Wear] },
        new() { Ids = ["3028", "3029"], Names = ["Soundcore Life Q30", "Soundcore Q30", "Soundcore Life Tune"], Fields = [F("battery", 2), F("eq", EqLen(1, 8)), F("gender", 1), F("age", 1), F("hearId", HidBasic(16).Len), F("modes", 4), F("fw", 5), F("serial", 16), O("", 3), O("autoOff", 2), O("", 2)], Battery = (ScBatKind.Single, S5), Eq = new(1, 8, SoundcorePresets.Common, ScEqWrite.Plain), Modes = V1Anc },
        new() { Ids = ["3031"], Names = ["Soundcore Vortex"], Fields = [F("tws", 2), F("battery", 4), F("eq", EqLen(2, 8)), Skip(12), F("modes", 4), Skip(1), F("touchTone", 1), F("autoOff", 2)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.Common, ScEqWrite.Plain), Modes = V1Anc, Sets = [Touch], Reads = [ReadFirmware] },
        new() { Ids = ["3033"], Names = ["Soundcore Life 2 Neo"], Fields = [F("battery", 2), F("eq", EqLen(1, 8)), F("fw", 5), F("serial", 16), F("wearDetection", 1)], Battery = (ScBatKind.Single, S5), Eq = new(1, 8, SoundcorePresets.Common, ScEqWrite.Plain), Sets = [Wear] },
        new() { Ids = ["3035"], Names = ["Soundcore Space One"], Fields = [F("battery", 1), Skip(1), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), Skip(2), F("hearId", HidA3035(10).Len), Skip(3), F("buttons", 1), F("cycle", 1), F("modes", 6), Skip(1), F("autoPlay", 1), Skip(4), F("ldac", 1), F("dual", 1), Skip(2), F("autoOff", 2), F("volumeLimit", 3), F("voicePrompt", 1), F("lowBattery", 1)], Battery = (ScBatKind.SingleLevel, S5), Eq = new(1, 10, SoundcorePresets.A3035, ScEqWrite.A3035, Hid: HidA3035(10)), Buttons = [BassButton], Modes = A3035Modes, Cycle = ScCycle.Bits, Sets = [AutoPlay, Ldac, VoiceAe, LowBatteryAf], Dual = true },
        new() { Ids = ["3040"], Names = ["Soundcore Space Q45"], Fields = [F("battery", 1), Skip(1), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), Skip(12), F("buttons", 1), F("cycle", 1), F("modes", 6), Skip(6), F("ldac", 1), F("dual", 1), Skip(2), F("autoOff", 2), F("volumeLimit", 3), F("voicePrompt", 1), F("lowBattery", 1), Skip(5), F("hearId", HidA3040.Len)], Battery = (ScBatKind.SingleLevel, S5), Eq = new(1, 10, SoundcorePresets.A3040, ScEqWrite.A3040, Hid: HidA3040), Buttons = [BassButton], Modes = A3040Modes, Cycle = ScCycle.Bits, Sets = [Ldac, VoiceAe, LowBatteryAf], Dual = true },
        new() { Ids = ["3062"], Names = ["Soundcore Space One Pro"], Fields = [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), Skip(2), F("hearId", HidEnd(10).Len), Skip(2), F("buttons", 1), F("cycle", 1), F("modes", 6), Skip(1), F("lowBattery", 1), F("dolby", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3), F("sideTone", 1), F("voicePrompt", 1)], Battery = (ScBatKind.Single, S10_1), Eq = new(1, 10, SoundcorePresets.A3062, ScEqWrite.A3062, Hid: HidEnd(10)), Buttons = [BassButton], Modes = A3062Modes, Cycle = ScCycle.Bits, Sets = [LowBattery, new("dolby", [0x02, 0x86], ScSetKind.Switch), Ldac, new("sideTone", [0x01, 0x84], ScSetKind.Switch), VoiceAe], Dual = true },
        new() { Ids = ["3330"], Names = ["Soundcore C30i"], Fields = [F("tws", 2), F("battery", 2), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), Skip(1), F("buttons", 6), Skip(1), F("surround", 1), F("touchTone", 1), F("lowBattery", 1), F("dual", 1), F("buttonsOff", 1), Skip(1), F("eq", EqLen(1, 10)), Skip(1), F("callButtons", 4)], Battery = (ScBatKind.DualLevel, S5), Case = S5, Eq = new(1, 10, SoundcorePresets.A3330, ScEqWrite.Drc), Buttons = [new("buttons", [new("double", 0, ScEn.No, ScAct.Tws, ANoModes, ScOff.Each), new("triple", 5, ScEn.No, ScAct.Tws, ANoModes, ScOff.Each), new("long", 1, ScEn.No, ScAct.Tws, ANoModes, ScOff.Each)], Lr3, IgnoreEnabled: true)], Sets = [Surround, Touch, LowBattery, ButtonsOff], Dual = true },
        new() { Ids = ["3388"], Names = ["Soundcore AeroClip"], Fields = [F("tws", 2), F("battery", 2), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), Skip(1), F("buttons", 4), Skip(3), F("surround", 1), F("touchTone", 1), F("lowBattery", 1), F("dual", 1), F("buttonsOff", 1), Skip(1), F("eq", EqLen(1, 10))], Battery = (ScBatKind.DualLevel, S10_1), Case = S10_1, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.Raw83, Dup: true), Buttons = [new("buttons", [new("double", 0, ScEn.No, ScAct.Tws, ANoModes, ScOff.Each), new("triple", 5, ScEn.No, ScAct.Tws, ANoModes, ScOff.Each)], Lr2, IgnoreEnabled: true)], Sets = [Surround, Touch, LowBattery, ButtonsOff], Dual = true },
        new() { Ids = ["3876"], Names = ["Soundcore V20i"], Fields = [F("tws", 2), F("battery", 2), F("fw", 10), F("serial", 16), Skip(6), F("eq", EqLen(2, 10)), Skip(1), F("buttons", 8), F("lights", 7), Skip(1), F("voicePrompt", 1), F("autoOff", 2), Skip(1), F("gaming", 1), F("volumeBalance", 1), F("dual", 1)], Battery = (ScBatKind.DualLevel, S10_1), Eq = new(2, 10, SoundcorePresets.A3876, ScEqWrite.A3876), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, AMin, ScOff.Each), new("double", 0, ScEn.No, ScAct.Tws, AA3876, ScOff.Each), new("triple", 5, ScEn.No, ScAct.Tws, AA3876, ScOff.Each), new("long", 1, ScEn.No, ScAct.Tws, AA3876, ScOff.Each)], Lr4, IgnoreEnabled: true)], Sets = [Voice, Gaming], Dual = true },
        new() { Ids = ["3909"], Names = ["Soundcore Liberty 2 Pro"], Fields = [F("tws", 2), F("battery", 4), F("eq", 2), F("gender", 1), F("age", 1), F("hearId", HidBasic(16).Len), F("buttons", 4)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.A3909, ScEqWrite.Plain, WholeDb: true, PresetOnly: true), Buttons = [new("buttons", [new("double", 0, ScEn.No, ScAct.One, AA3909, ScOff.No), new("long", 1, ScEn.No, ScAct.One, AA3909, ScOff.No)], [(0, 0), (1, 0), (0, 1), (1, 1)])], Reads = [ReadFirmware] },
        new() { Ids = ["3926"], Names = ["Soundcore Life Dot 2S"], Fields = [F("tws", 2), F("battery", 4), F("eq", EqLen(2, 8)), F("gender", 1), F("age", 1), F("hearId", HidBasic(16).Len), F("buttons", 12)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.Common, ScEqWrite.HearIdOpt, Hid: HidBasic(16)), Buttons = [CommonButtons], Reads = [ReadFirmware] },
        new() { Ids = ["3930"], Names = ["Soundcore Liberty 2 Pro+"], Fields = [F("tws", 2), F("battery", 4), F("eq", EqLen(2, 8)), F("gender", 1), F("age", 1), F("hearId", HidMid(16).Len), F("buttons", 12), F("modes", 4), Skip(1), O("", 2)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.Common, ScEqWrite.HearIdOpt, Hid: HidMid(16)), Buttons = [new("buttons", [new("double", 0, ScEn.One, ScAct.Tws, ANoModes, ScOff.No), new("long", 1, ScEn.One, ScAct.Tws, ANoModes, ScOff.No), new("single", 2, ScEn.One, ScAct.One, ANoModes, ScOff.No)], CommonOrder)], Modes = V1A3930, Reads = [ReadFirmware] },
        new() { Ids = ["3931", "3935"], Names = ["Soundcore Life Dot 2 NC", "Soundcore Life A2 NC"], Fields = [F("tws", 2), F("battery", 4), F("eq", EqLen(2, 8)), F("buttons", 12), F("modes", 4), Skip(1), F("touchTone", 1), F("autoOff", 2)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.Common, ScEqWrite.Drc), Buttons = [new("buttons", [new("double", 0, ScEn.One, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.One, ScAct.Tws, ACommon, ScOff.No), new("single", 2, ScEn.One, ScAct.One, ACommon, ScOff.No)], CommonOrder)], Modes = V1Full, Sets = [Touch], Reads = [ReadFirmware] },
        new() { Ids = ["3933", "3939"], Names = ["Soundcore Life Note 3", "Soundcore Life P3"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)), F("age", 1), F("hearId", 48), F("buttons", 12), F("cycle", 1), F("modes", 4), Skip(2), O("touchTone", 1), O("wearDetection", 1), O("gaming", 1), O("case", 1), O("", 2), O("windDetected", 1), O("", 3)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Common, ScEqWrite.Plain), Buttons = [CommonButtons], Modes = V1Full, Cycle = ScCycle.Bits, Sets = [Touch, Gaming, Wear] },
        new() { Ids = ["3936"], Names = ["Soundcore Space A40"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)), F("age", 1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 12), F("cycle", 1), F("modes", 6), F("touchTone", 1), F("case", 1), Skip(1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("gaming", 1)], Battery = (ScBatKind.Dual, S5), Case = S10, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.HearIdForce, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.Tws, ScAct.Tws, AMin, ScOff.Pair), new("double", 0, ScEn.Tws, ScAct.Tws, AGame, ScOff.Pair), new("long", 1, ScEn.Tws, ScAct.Tws, AGame, ScOff.Pair)], Lr3)], Modes = A3936Modes, Cycle = ScCycle.Bits, Sets = [Touch, Ldac, Gaming], Dual = true },
        new() { Ids = ["3944"], Names = ["Soundcore Life P2 Mini"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)), Skip(11), F("buttons", 12), Skip(5), F("touchTone", 1)], Battery = (ScBatKind.Dual, S5), Eq = new(1, 10, SoundcorePresets.A3944, ScEqWrite.Drc, Custom: false), Buttons = [new("buttons", [new("single", 2, ScEn.One, ScAct.One, ANoModes, ScOff.Each), new("double", 0, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each), new("long", 1, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each)], Lr3, IgnoreEnabled: true)], Sets = [Touch] },
        new() { Ids = ["3945"], Names = ["Soundcore Life Note 3S"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)), F("buttons", 12), F("touchTone", 1), F("wearDetection", 1), F("gaming", 1), F("case", 1), Skip(2)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Common, ScEqWrite.Plain), Buttons = [new("buttons", [new("double", 0, ScEn.One, ScAct.Tws, ANoModes, ScOff.No), new("long", 1, ScEn.One, ScAct.Tws, ANoModes, ScOff.No), new("single", 2, ScEn.One, ScAct.One, ANoModes, ScOff.Pair)], CommonOrder, SetAll: true)], Sets = [Touch, Wear, Gaming] },
        new() { Ids = ["3947"], Names = ["Soundcore Liberty 4 NC"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("eq", EqLen(2, 10)), Skip(1), F("hearId", HidA3947.Len), Skip(1), F("buttons", 16), F("cycle", 1), F("modes", 7), Skip(6), F("case", 1), Skip(1), F("leak", 1), Skip(1), F("gaming", 1), F("touchTone", 1), Skip(2), F("dual", 1), F("surround", 1), F("volumeLimit", 3), F("autoPlay", 1), F("wearingTone", 1), F("autoOff", 2), F("touchLock", 1), F("lowBattery", 1)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3947, Hid: HidA3947), Buttons = [new("buttons", [new("single", 2, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each), new("double", 0, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each), new("long", 1, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each), new("triple", 5, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each)], Lr4, IgnoreEnabled: true)], Modes = A3947Modes, Cycle = ScCycle.Bits, Sets = [Ldac, Leak, Gaming10, Touch, Surround, AutoPlay, WearingTone, TouchLock, LowBattery], Dual = true, Reads = [ReadLdac] },
        new() { Ids = ["3948"], Names = ["Soundcore A20i"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)), Skip(11), F("buttons", 12), Skip(5), F("touchTone", 1), Skip(15)], Battery = (ScBatKind.Dual, S5), Eq = new(1, 10, SoundcorePresets.Type2, ScEqWrite.Drc), Buttons = [new("buttons", [new("single", 2, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each), new("double", 0, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each), new("long", 1, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each)], Lr3, IgnoreEnabled: true)], Sets = [Touch] },
        new() { Ids = ["3949"], Names = ["Soundcore P20i", "Soundcore P25i", "Soundcore R50i"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)), Skip(11), F("buttons", 12), Skip(4), F("gaming", 1), F("touchTone", 1)], Battery = (ScBatKind.Dual, S5), Eq = new(1, 10, SoundcorePresets.Type2, ScEqWrite.Drc, Custom: false), Buttons = [new("buttons", [new("single", 2, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each), new("double", 0, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each), new("long", 1, ScEn.One, ScAct.Tws, ANoModes, ScOff.Each)], Lr3, IgnoreEnabled: true)], Sets = [Gaming, Touch] },
        new() { Ids = ["3951"], Names = ["Soundcore Liberty Air 2 Pro"], Fields = [F("tws", 2), F("battery", 4), F("eq", EqLen(2, 8)), F("gender", 1), F("age", 1), F("hearId", HidMid(16).Len), F("buttons", 12), F("modes", 4), Skip(1), F("wearDetection", 1), F("touchTone", 1), O("", 2), O("", 2)], Battery = (ScBatKind.Dual, S5), Eq = new(2, 8, SoundcorePresets.Common, ScEqWrite.HearIdOpt, Hid: HidMid(16)), Buttons = [CommonButtons], Modes = V1Custom, Sets = [Ldac, Touch, Wear], Reads = [ReadLdac, ReadFirmware] },
        new() { Ids = ["3952"], Names = ["Soundcore Liberty 3 Pro"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)), F("age", 1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 12), Skip(4), F("cycle", 1), F("modes", 6), F("touchTone", 1), F("wearDetection", 1), Skip(1), F("case", 1), Skip(2), F("ldac", 1), Skip(2), F("wearingTone", 1), Skip(1), F("autoOff", 2)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.A3952, ScEqWrite.HearIdOpt, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Pair), new("double", 0, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Pair), new("long", 1, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Pair)], Lr3)], Modes = A3952Modes, Cycle = ScCycle.Bits, Sets = [Ldac, Touch, Wear, WearingTone] },
        new() { Ids = ["3953"], Names = ["Soundcore Liberty 4"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)), F("hidStatus", 1), F("hearId", HidEnd(20).Len), F("gapBase", 1), F("buttons", 8), Skip(4), F("buttons", 4), F("gap", GapSentinel), F("cycle", 1), F("modes", 6), Skip(6), F("wearDetection", 1), Skip(2), F("case", 1), Skip(1), F("ldac", 1), F("dual", 1), F("autoOff", 2), Skip(1), F("wearingTone", 1), F("lowBattery", 1), F("ambientPrompt", 1), F("spatial", 3), Skip(5), O("", 1), O("pressSensitivity", 1)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3953, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each), new("double", 0, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each), new("triple", 5, ScEn.Tws, ScAct.Tws, ACommon, ScOff.Each)], Lr3, IgnoreEnabled: true)], Modes = A3953Modes, Cycle = ScCycle.Bits, Sets = [Wear, Ldac, WearingTone, LowBattery, new("ambientPrompt", [0x10, 0x83], ScSetKind.Switch)], Dual = true },
        new() { Ids = ["3954"], Names = ["Soundcore Liberty 4 Pro"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("caseFw", 5), F("case", 1), F("caseSerial", 6), F("eq", EqLen(2, 10)), Skip(1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 4), Skip(3), F("caseFeatures", 4), F("airPressure", 1), Skip(3), F("lowBattery", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3), F("spatial", 3), F("easyChat", 1), Skip(1), F("leak", 1), Skip(3), F("caseLanguage", 1), F("easyChatWait", 1), F("wearDetection", 1), Skip(1), F("slideButtons", 4)], Battery = (ScBatKind.Dual, new ScScale(100, 0)), Case = S10_1, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3954, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.No)], Lr4)], Modes = A3954Modes, Cycle = ScCycle.Bits, Sets = [LowBattery, Ldac, Leak, Wear], Dual = true },
        new() { Ids = ["3955"], Names = ["Soundcore P40i"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)), F("hidStatus", 1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 7), Skip(6), F("personalizedAnc", 1), Skip(1), F("touchTone", 1), F("dual", 1), F("volumeLimit", 3), F("autoOff", 2), Skip(1), F("lowBattery", 1)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3953, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.No)], Lr4)], Modes = A3955Modes, Cycle = ScCycle.Bits, Sets = [new("personalizedAnc", [0x03, 0x90], ScSetKind.Switch), Touch, LowBattery], Dual = true },
        new() { Ids = ["3957"], Names = ["Soundcore Liberty 5"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)), F("age", 1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 7), Skip(1), F("wearingTone", 1), F("lowBattery", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3), F("immersive", 1), Skip(6), F("leak", 1), F("wearDetection", 1), F("touchTone", 1), F("gaming", 1), F("pressure", 1), Skip(6)], Battery = (ScBatKind.Dual, S10_1), Case = S10_1, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3954, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.No)], Lr4)], Modes = A3957Modes, Cycle = ScCycle.Bits, Sets = [WearingTone, LowBattery, Ldac, Leak, Wear, Touch, Gaming10], Dual = true },
        new() { Ids = ["3959"], Names = ["Soundcore P30i", "Soundcore R50i NC"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)), Skip(11), F("buttons", 8), F("cycle", 1), F("modes", 7), Skip(1), F("touchTone", 1), F("dual", 1), F("surround", 1), F("autoOff", 2), F("lowBattery", 1), F("gaming", 1), Skip(12)], Battery = (ScBatKind.Dual, S10), Eq = new(1, 10, SoundcorePresets.Type2, ScEqWrite.Drc), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.No)], Lr4, IgnoreEnabled: true)], Modes = A3959Modes, Cycle = ScCycle.Bits, Sets = [Surround, Touch, LowBattery, Gaming], Dual = true },
        new() { Ids = ["3968"], Names = ["Soundcore Sport X20"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)), Skip(1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 6), F("cycle", 1), F("modes", 6), Skip(1), F("surround", 1), Skip(1), F("dual", 1), F("touchTone", 1), F("autoOff", 2)], Battery = (ScBatKind.Dual, S5), Case = S5, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.HearIdOpt, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, AMin, ScOff.Each), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.Each), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.Each)], Lr3, IgnoreEnabled: true)], Modes = A3968Modes, Cycle = ScCycle.Tws, Sets = [Surround, Touch], Dual = true },
        new() { Ids = ["1101"], Names = ["Soundcore C50i"], Fields = [F("tws", 2), F("battery", 2), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)), Skip(1), F("buttons", 8), Skip(1), F("lowBattery", 1), F("dual", 1), F("buttonsOff", 1), F("autoOff", 2), F("ldac", 1)], Battery = (ScBatKind.DualLevel, S10_1), Eq = new(2, 10, SoundcorePresets.D1101, ScEqWrite.Plain, Dup: true), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, ANoModes, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, AD1101Multi, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, AD1101Multi, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, AD1101Long, ScOff.No)], Lr4)], Sets = [LowBattery, ButtonsOff, Ldac], Dual = true },
        new() { Ids = ["1202"], Names = ["Soundcore P31i", "Soundcore R60i NC"], Fields = [F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)), Skip(1), F("hearId", HidEnd(20).Len), Skip(1), F("buttons", 8), Skip(1), F("modes", 8), Skip(1), F("touchTone", 1), F("lowBattery", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3), F("spatial", 2)], Battery = (ScBatKind.Dual, S10_1), Case = S10_1, Eq = new(2, 10, SoundcorePresets.Type2, ScEqWrite.A3954, Hid: HidEnd(20)), Buttons = [new("buttons", [new("single", 2, ScEn.No, ScAct.Tws, AMin, ScOff.No), new("double", 0, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, ACommon, ScOff.No), new("long", 1, ScEn.No, ScAct.Tws, ACommon, ScOff.No)], Lr4)], Modes = D1202Modes, Sets = [Touch, LowBattery, Ldac], Dual = true },
        new() { Ids = ["1301"], Names = ["Soundcore Sleep A30"], Fields = [F("tws", 2), F("battery", 2), F("fw", 10), F("serial", 16), Skip(6), F("caseFw", 5), Skip(5), F("buttons", 4), Skip(15), F("listeningMode", 1), F("defaultListeningMode", 1), Skip(2), F("lowBattery", 1), Skip(67), F("autoOffPrompt", 1), F("listeningModePrompt", 1), Skip(1), F("sleepAnc", 1), F("incomingCalls", 1), Skip(2), F("postSleep", 1), Skip(1), F("tapOff", 1), F("ancPrompt", 1), F("autoSwitchAsleep", 1)], Battery = (ScBatKind.DualLevel, S10_1), Buttons = [new("buttons", [new("double", 0, ScEn.No, ScAct.Tws, AD1301, ScOff.No), new("triple", 5, ScEn.No, ScAct.Tws, AD1301, ScOff.No)], Lr2)], Sets = [LowBattery] },
        new() { Ids = ["1402"], Names = ["Soundcore Space 2"], Fields = [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), F("eqByte", 1), F("age", 1), F("hearId", HidEnd(10).Len), Skip(2), F("buttons", 1), Skip(1), F("cycle", 1), F("mfb", 1), F("modes", 6), Skip(1), F("surround", 1), Skip(2), F("voicePrompt", 1), F("lowBattery", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3), Skip(3), F("autoPlay", 1), F("heyAnka", 1), Skip(8)], Battery = (ScBatKind.Single, S10_1), Eq = new(1, 10, SoundcorePresets.D1402, ScEqWrite.D1402, Hid: HidEnd(10)), Buttons = [BassButton], Modes = D1402Modes, Cycle = ScCycle.Bits, Sets = [Surround, VoiceAe, LowBattery, Ldac, AutoPlay], Dual = true }
    ];

    public static List<(string Key, int Offset, int Len)>? Layout(ScModel model, byte[] state)
    {
        int at = 0;
        var outList = new List<(string Key, int Offset, int Len)>();
        foreach (ScFd fd in model.Fields)
        {
            int len;
            if (fd.Len == GapSentinel)
            {
                int gapIdx = outList.FindIndex(x => x.Key == "gapBase");
                if (gapIdx < 0) return null;
                int baseOff = outList[gapIdx].Offset;
                if (baseOff >= state.Length) return null;
                len = Math.Max(0, state[baseOff] - 18);
            }
            else
            {
                len = fd.Len;
            }

            if (at + len > state.Length)
            {
                if (fd.Opt) break;
                return null;
            }
            if (!string.IsNullOrEmpty(fd.Key)) outList.Add((fd.Key, at, len));
            at += len;
        }
        return outList;
    }

    public static ScModel? BySerial(byte[] state)
    {
        foreach (ScModel m in Models)
        {
            List<(string Key, int Offset, int Len)>? l = Layout(m, state);
            if (l is null) continue;
            int sIdx = l.FindIndex(x => x.Key == "serial");
            if (sIdx < 0) continue;
            string serial = Encoding.ASCII.GetString(state, l[sIdx].Offset, l[sIdx].Len);
            if (m.Ids.Any(id => serial.StartsWith(id, StringComparison.Ordinal))) return m;
        }
        return null;
    }

    public static ScModel? ByName(string name)
    {
        string n = name.Trim();
        return Models.FirstOrDefault(m => m.Names.Any(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)));
    }

    public static (ScModel Model, string Id)? ById(string id)
    {
        if (id.Length < 2) return null;
        string num = id[1..];
        foreach (ScModel m in Models)
        {
            string? found = m.Ids.FirstOrDefault(x => x == num);
            if (found is not null) return (m, found);
        }
        return null;
    }
}
