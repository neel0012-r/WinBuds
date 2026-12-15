using System.Text.Json;

namespace WinBuds.Core.Protocol.Oppo;

public sealed class RowRulesInput
{
    public JsonElement? Model { get; init; }
    public IReadOnlyDictionary<byte, byte>? Reply { get; init; }
    public IReadOnlyList<ushort>? Bitmap { get; init; }
    public bool ProductAnc { get; init; }
    public bool PhoneSpatialOk { get; init; }
    public bool Manual { get; init; }
    public bool? Gestures { get; init; }
    public string? Firmware { get; init; }
}

public static class RowRules
{
    public const string Wind = "wind";
    public const string Game = "game";
    public const string Hires = "hires";
    public const string Spatial = "spatial";
    public const string Golden = "golden";
    public const string Eq = "eq";
    public const string Dual = "dual";
    public const string Anc = "anc";
    public const string Earbuds = "earbuds";
    public const string Controls = "controls";
    public const string Wear = "wear";
    public const string Find = "find";
    public const string Fit = "fit";
    public const string AlertVolume = "alertVolume";
    public const string Firmware = "firmware";
    public const string TapLevel = "tapLevel";
    public const string PersonalAnc = "personalAnc";
    public const string GameSoundType = "gameSoundType";
    public const string GameEq = "gameEq";
    public const string HeadGestureType = "headGestureType";
    public const string EqPresets = "eqPresets";
    public const string EqCustom = "eqCustom";
    public const string BassWave = "bassWave";
    public const string BassBands = "bassBands";
    public const string DualPriority = "dualPriority";
    public const string DualDevices = "dualDevices";
    public const string DualManage = "dualManage";
    public const string DualForget = "dualForget";

    public static readonly (byte Id, string Key)[] SwitchRows =
    [
        (0x04, Wear),
        (0x09, "voiceBoost"),
        (0x27, "gameSound"),
        (0x1C, "autoVolume"),
        (0x30, "adaptiveVolume"),
        (0x31, "adaptiveEar"),
        (0x3A, "sleepPause"),
        (0x16, "lostReminder"),
        (0x32, "speechPerception"),
        (0x38, "hearingOptimize"),
        (0x35, "holdVolume"),
        (0x3B, "headGesture"),
        (0x37, "fastPair"),
        (0x17, "powerSaving"),
        (0x26, "findPhone"),
        (0x36, "virtualBass"),
        (OppoTypes.FeatureGameEq, GameEq)
    ];

    public static readonly (string Flag, string Key)[] WriteOnlyRows =
    [
        ("volumeEnhancer", "volumeEnhancer"),
        ("autoAnswer", "autoAnswer")
    ];

    private static readonly byte[] GameIds = [OppoTypes.FeatureGameMode, OppoTypes.FeatureGameModeMain];
    private const ushort BudsSpatialCmd = 0xEF03;

    public static readonly byte[] DefaultIds =
    [
        0x05, 0x04, 0x0B, 0x11, 0x13, 0x18, 0x06, 0x1B, 0x1C, 0x27, 0x28, 0x1D,
        0x09, 0x17, 0x30, 0x31, 0x3A, 0x32, 0x35, 0x37, 0x38, 0x3B, 0x0C
    ];

    private static bool HasArray(JsonElement? list) => list is { } a && a.GetArrayLength() > 0;
    private static bool InBitmap(IReadOnlyList<ushort>? bitmap, ushort cmd) => bitmap is not null && bitmap.Contains(cmd);

    public static bool FirmwareAtLeast(string? have, string? need)
    {
        if (need is null) return true;
        if (have is null) return false;

        static uint[]? ParseParts(string s)
        {
            string[] parts = s.Split('.');
            var nums = new uint[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!uint.TryParse(parts[i].Trim(), out nums[i])) return null;
            }
            return nums;
        }

        uint[]? a = ParseParts(have);
        uint[]? b = ParseParts(need);
        if (a is null || b is null) return false;

        int max = Math.Max(a.Length, b.Length);
        for (int i = 0; i < max; i++)
        {
            uint x = i < a.Length ? a[i] : 0;
            uint y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return true;
    }

    public static HashSet<string> GetRows(RowRulesInput i)
    {
        var outSet = new HashSet<string>(StringComparer.Ordinal) { Earbuds };
        foreach (string c in CommandRows(i)) outSet.Add(c);
        if (i.Reply is null) return outSet;

        JsonElement? m = i.Model;
        IReadOnlyList<ushort>? b = i.Bitmap;
        var p = new ModelProfile(m);
        bool Has(byte id) => i.Reply.ContainsKey(id);
        bool CapsHas(ushort cmd) => InBitmap(b, cmd);
        bool Accepts(ushort cmd) => CapsHas(cmd) || i.Manual;
        void Add(bool on, string key) { if (on) outSet.Add(key); }

        Add(Has(OppoTypes.FeatureWindNoise) && FirmwareAtLeast(i.Firmware, p.WindFirmware), Wind);
        Add(GameIds.Any(Has), Game);
        Add(Has(OppoTypes.FeatureHiRes) || CodecPicker(m, b), Hires);
        Add((Has(OppoTypes.FeatureSpatial) && (!PhoneSpatial(m, b) || i.PhoneSpatialOk)) || SpatialByType(m, b), Spatial);
        Add(Has(OppoTypes.FeatureHearing), Golden);
        Add(HasEqCustom(m, b) || HasEqPresets(m, b), Eq);
        Add(Has(OppoTypes.FeatureDual), Dual);
        Add(CapsHas(OppoTypes.CmdSetAnc) && (i.ProductAnc || HasArray(p.AncModes())), Anc);
        Add((!m.HasValue || p.PersonalAnc) && Has(OppoTypes.FeaturePersonalNoise) && Accepts(OppoTypes.CmdPersonalNoise), PersonalAnc);

        foreach ((byte id, string key) in SwitchRows)
        {
            Add(Has(id) && (id != OppoTypes.FeatureGameEq || CapsHas(OppoTypes.CmdGameEqState)), key);
        }

        Add(Has(0x27) && Accepts(OppoTypes.CmdGameSound), GameSoundType);
        Add(Has(0x3B) && CapsHas(OppoTypes.CmdSetHeadMotion), HeadGestureType);
        foreach ((string flag, string key) in WriteOnlyRows) Add(p.WriteOnly(flag), key);

        Add(HasEqPresets(m, b), EqPresets);
        Add(HasEqCustom(m, b), EqCustom);
        Add(p.BassEngine && CapsHas(OppoTypes.CmdSetBassWave), BassWave);
        Add(p.BassBands == 3, BassBands);
        Add(Has(OppoTypes.FeatureDual), DualDevices);
        bool priority = p.DualDevice("setPriorityDevice");
        Add(Has(OppoTypes.FeatureDual) && priority && Accepts(OppoTypes.CmdMultiConnect), DualPriority);
        Add(Has(OppoTypes.FeatureDual) && DeviceRoute(p.DualDevice("connectDisconnectDevice"), p.DeviceAction, Accepts) is not null, DualManage);
        Add(Has(OppoTypes.FeatureDual) && DeviceRoute(p.DualDevice("unpairDevice"), p.DeviceAction, Accepts) is not null, DualForget);

        return outSet;
    }

    public static ushort? DeviceRoute(bool listed, bool realme, Func<ushort, bool> accepts)
    {
        if (listed && accepts(OppoTypes.CmdMultiConnect)) return OppoTypes.CmdMultiConnect;
        if (realme && accepts(OppoTypes.CmdDeviceAction)) return OppoTypes.CmdDeviceAction;
        return null;
    }

    private static IEnumerable<string> CommandRows(RowRulesInput i)
    {
        var p = new ModelProfile(i.Model);
        bool Cmd(ushort c) => i.Bitmap is null || i.Bitmap.Contains(c);

        if (Cmd(OppoTypes.CmdSetKeyFunction) && (i.Gestures ?? HasArray(p.Gestures()))) yield return Controls;
        if (Cmd(OppoTypes.CmdFindBuds) && !p.NoFind) yield return Find;
        if (Cmd(OppoTypes.CmdFitTest)) yield return Fit;
        if (Cmd(OppoTypes.CmdSetAlertVolume)) yield return AlertVolume;
        if (Cmd(OppoTypes.CmdQueryFirmware)) yield return Firmware;
        if (p.TapLevel && (Cmd(OppoTypes.CmdSetTapLevel) || i.Manual)) yield return TapLevel;
    }

    public static List<byte> AskIds(JsonElement? model)
    {
        var p = new ModelProfile(model);
        if (p.StatusQuery is not { } sq)
        {
            var list = new List<byte>(DefaultIds);
            if (p.WindMode) list.Add(OppoTypes.FeatureWindNoise);
            return list;
        }

        var ids = new SortedSet<byte>();
        foreach (string h in sq.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (byte.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out byte b))
            {
                ids.Add(b);
            }
        }

        if (p.GameId is { } g) ids.Add(g);
        else foreach (byte gid in GameIds) ids.Add(gid);

        (string Flag, byte Id)[] extraFlags =
        [
            ("windMode", OppoTypes.FeatureWindNoise),
            ("voiceBoost", OppoTypes.FeatureVoiceBoost),
            ("gameSoundFx", OppoTypes.FeatureGameSound),
            ("autoVolume", OppoTypes.FeatureAutoVolume),
            ("holdVolume", OppoTypes.FeatureHoldVolume),
            ("fastPair", OppoTypes.FeatureFastPair),
            ("personalAnc", OppoTypes.FeaturePersonalNoise),
            ("findPhone", OppoTypes.FeatureFindPhone),
            ("virtualBass", OppoTypes.FeatureVirtualBass)
        ];

        foreach ((string flag, byte id) in extraFlags)
        {
            if (p.Asks(flag)) ids.Add(id);
        }

        if (p.BassBands == 3) ids.Add(OppoTypes.FeatureBassWave);
        return [.. ids];
    }

    public static bool PhoneSpatial(JsonElement? model, IReadOnlyList<ushort>? bitmap)
    {
        var p = new ModelProfile(model);
        return p.HeyMelody && !p.SpatialToggle && bitmap is { Count: > 0 } && !bitmap.Contains(BudsSpatialCmd);
    }

    public static bool SpatialByType(JsonElement? model, IReadOnlyList<ushort>? bitmap)
    {
        var p = new ModelProfile(model);
        return !p.SpatialToggle && (InBitmap(bitmap, OppoTypes.CmdQuerySpatialType) || p.SpatialHeadTracking);
    }

    public static bool CodecPicker(JsonElement? model, IReadOnlyList<ushort>? bitmap)
    {
        var p = new ModelProfile(model);
        return p.HiRes && InBitmap(bitmap, OppoTypes.CmdQueryCodecList);
    }

    public static bool HasEqPresets(JsonElement? model, IReadOnlyList<ushort>? bitmap)
    {
        long kind = new ModelProfile(model).EqKind;
        return kind is >= 1 and <= 4 && InBitmap(bitmap, OppoTypes.CmdSetEq);
    }

    public static bool HasEqCustom(JsonElement? model, IReadOnlyList<ushort>? bitmap) =>
        new ModelProfile(model).CustomEq && InBitmap(bitmap, OppoTypes.CmdSaveCustomEq);
}
