using System.Reflection;
using System.Text.Json;

namespace WinBuds.Core.Protocol.Oppo;

public static class OppoTypes
{
    public const ushort CmdHandshake = 0x0100;
    public const ushort CmdQueryProductId = 0x0103;
    public const ushort CmdQueryFirmware = 0x0105;
    public const ushort CmdQueryBattery = 0x0106;
    public const ushort CmdQueryKeyFunction = 0x0108;
    public const ushort CmdQueryWearing = 0x0109;
    public const ushort CmdQueryAnc = 0x010C;
    public const ushort CmdQueryStatus = 0x010D;
    public const ushort CmdQueryEq = 0x010F;
    public const ushort CmdQueryDevices = 0x0112;
    public const ushort CmdQueryCodec = 0x0114;
    public const ushort CmdQueryPersonalNoise = 0x011A;
    public const ushort CmdQueryEqAll = 0x0122;
    public const ushort CmdQueryCodecList = 0x0123;
    public const ushort CmdQueryBassWave = 0x0124;
    public const ushort CmdQuerySpatialType = 0x012A;
    public const ushort CmdQueryGameSound = 0x012B;
    public const ushort CmdQueryBassBands = 0x012C;
    public const ushort CmdBatch = 0x012F;
    public const ushort CmdBatchReply = 0x812F;
    public const ushort CmdQueryAlertVolume = 0x0130;
    public const ushort CmdQueryPreferred = 0x0132;
    public const ushort CmdQueryTapLevel = 0x0133;
    public const ushort CmdQueryHeadMotion = 0x0134;

    public const ushort CmdQueryBroadcast = 0x0200;
    public const ushort CmdRegisterOne = 0x0201;
    public const ushort EvtPush = 0x0204;
    public const ushort CmdRegisterNotify = 0x0205;

    public const ushort CmdFindBuds = 0x0400;
    public const ushort CmdSetKeyFunction = 0x0401;
    public const ushort CmdSetFeature = 0x0403;
    public const ushort CmdSetAnc = 0x0404;
    public const ushort CmdFitTest = 0x0405;
    public const ushort CmdSetEq = 0x0406;
    public const ushort CmdVolumeEnhancer = 0x0407;
    public const ushort CmdDeviceAction = 0x040B;
    public const ushort CmdGoldenDetect = 0x040D;
    public const ushort CmdPersonalNoise = 0x0412;
    public const ushort CmdDualFollowup = 0x0413;
    public const ushort CmdSaveCustomEq = 0x0418;
    public const ushort CmdSetCodec = 0x041A;
    public const ushort CmdSetBassWave = 0x041B;
    public const ushort CmdSpatialSource = 0x041E;
    public const ushort CmdGameEqState = 0x0420;
    public const ushort CmdSetSpatialType = 0x0422;
    public const ushort CmdGameSound = 0x0423;
    public const ushort CmdSetAlertVolume = 0x0427;
    public const ushort CmdMultiConnect = 0x0429;
    public const ushort CmdSetTapLevel = 0x042D;
    public const ushort CmdSetHeadMotion = 0x0431;

    public const ushort ReqTime = 0x0500;
    public const ushort ReqFindPhone = 0x0502;
    public const ushort EvtEqChanged = 0x0504;
    public const ushort EvtSpatialType = 0x0510;

    public const byte FeatureWear = 0x04;
    public const byte FeatureGameMode = 0x06;
    public const byte FeatureVoiceBoost = 0x09;
    public const byte FeatureHearing = 0x0B;
    public const byte FeaturePersonalNoise = 0x0C;
    public const byte FeatureDual = 0x11;
    public const byte FeatureLostReminder = 0x16;
    public const byte FeaturePowerSaving = 0x17;
    public const byte FeatureHiRes = 0x18;
    public const byte FeatureWindNoise = 0x1A;
    public const byte FeatureSpatial = 0x1B;
    public const byte FeatureAutoVolume = 0x1C;
    public const byte FeatureBassWave = 0x1D;
    public const byte FeatureGameEq = 0x21;
    public const byte FeatureFindPhone = 0x26;
    public const byte FeatureGameSound = 0x27;
    public const byte FeatureGameModeMain = 0x28;
    public const byte FeatureHoldVolume = 0x35;
    public const byte FeatureVirtualBass = 0x36;
    public const byte FeatureFastPair = 0x37;
    public const byte FeatureHeadGesture = 0x3B;

    public const byte ButtonOnCall = 0x06;
    public const byte ButtonPrimary = 0x01;
    public const byte HoldTypeShared = 1;
    public const byte HoldTypeLeft = 3;
    public const byte HoldTypeRight = 4;

    public const byte EqCreate = 0x01;
    public const byte EqSave = 0x02;
    public const byte EqDelete = 0x03;

    public static readonly ushort[] DefaultEqFreqs = [62, 250, 1000, 4000, 8000, 16000];
    public static readonly string[] AncLevels = ["ANC-Light", "ANC-Medium", "ANC-Deep", "ANC-Smart"];
    public static readonly string[] StateAt3Models = ["062410", "062810", "063010", "063410"];

    public static uint FoldProductId(uint id) => id switch
    {
        >= 0x100100 and <= 0x100102 => 0x060414,
        >= 0x100200 and <= 0x100202 => 0x060814,
        >= 0x108100 and <= 0x108102 => 0x068414,
        >= 0x108200 and <= 0x108202 => 0x068814,
        _ => id
    };

    public static string FormatProductId(uint id) => $"{FoldProductId(id):X6}";

    public static bool? ParseGameOn(byte[] payload, string? productId)
    {
        int idx = productId is not null && StateAt3Models.Any(x => x.Equals(productId, StringComparison.OrdinalIgnoreCase))
            ? 3
            : 1;
        return idx < payload.Length ? payload[idx] != 0 : null;
    }

    public static string? FeatureDisplayName(byte id) => id switch
    {
        0x04 => "Wear detection (Auto play/pause)",
        0x06 => "Low latency",
        0x07 => "Party mode",
        0x08 => "Auto-answer calls",
        0x09 => "Vocal enhancement",
        0x0C => "Personalized ANC",
        0x11 => "Dual connection",
        0x16 => "Lost reminder",
        0x17 => "Power saving",
        0x18 => "High-quality audio",
        0x1A => "Wind noise reduction",
        0x1B => "3D audio",
        0x1C => "Smart volume",
        0x1D => "BassWave",
        0x21 => "Game equalizer",
        0x27 => "Game sound effects",
        0x28 => "Low latency",
        0x30 => "Adaptive volume",
        0x31 => "Adaptive ear",
        0x32 => "Conversation awareness",
        0x35 => "Hold for volume",
        0x36 => "Virtual bass",
        0x37 => "Swift Pair",
        0x38 => "Hearing optimization",
        0x3A => "Pause when asleep",
        0x3B => "Head gestures",
        _ => null
    };

    public static string EqPresetDisplayName(string key) => key switch
    {
        "eq_balanced" => "Balanced",
        "eq_clear_vocals" => "Clear Vocals",
        "eq_bass" => "Bass",
        "eq_bass_boost" => "Bass Boost",
        "eq_dynamic_bass" => "Dynamic Bass",
        "eq_nature_balance" => "Serenade / Natural",
        "eq_classic" => "Classic",
        "eq_clear" => "Clear",
        "eq_clear_bass" => "Clear Bass",
        "eq_clear_crisp" => "Clear & Crisp",
        "eq_gentle" => "Gentle",
        "eq_default" => "Default",
        "eq_bold" => "Bold",
        "eq_punchy" => "Punchy",
        "eq_spacious" => "Spacious",
        "eq_ultimate" => "Ultimate",
        "eq_hd_clarity" => "HD Clarity",
        "eq_pure_vocals" => "Pure Vocals",
        "eq_thundering_bass" => "Thundering Bass",
        "eq_galactic" => "Galactic",
        "eq_vibrant" => "Vibrant",
        "eq_hisaishi" => "Joe Hisaishi",
        "eq_hans_zimmer" => "Hans Zimmer",
        "eq_enco_x_classic" => "Enco X Classic",
        "eq_reno_dawn" => "Dynaudio Dawn",
        "eq_reno_sunrise" => "Dynaudio Sunrise",
        "eq_reno_galaxy" => "Dynaudio Galaxy",
        "eq_natural_inspiration" => "Natural Inspiration",
        "eq_dyn_simple" => "Dynaudio Simple",
        "eq_dyn_warm" => "Dynaudio Warm",
        "eq_dyn_punchy" => "Dynaudio Punchy",
        "eq_dyn_real" => "Dynaudio Real",
        "eq_dyn_featured" => "Dynaudio Featured",
        "eq_dyn_vocal" => "Dynaudio Vocal",
        _ => key
    };
}

public enum DeviceActionKind
{
    Connect,
    Disconnect,
    Forget
}

public sealed record OppoEqPreset(
    byte Id,
    string Name,
    ushort[] Freqs,
    sbyte[] Gains,
    bool Selected,
    byte TagMin,
    byte TagMax)
{
    public static OppoEqPreset CreateNew(string name, ushort[] freqs) =>
        new(0, name, freqs, new sbyte[freqs.Length], false, unchecked((byte)(sbyte)(-6)), 6);

    public byte[] Encode(byte action)
    {
        byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(Name);
        var bytes = new List<byte>(6 + nameBytes.Length + Freqs.Length * 3)
        {
            action,
            TagMin,
            TagMax,
            Id,
            (byte)nameBytes.Length
        };
        bytes.AddRange(nameBytes);
        bytes.Add((byte)Freqs.Length);
        for (int i = 0; i < Freqs.Length; i++)
        {
            bytes.Add((byte)(Freqs[i] & 0xFF));
            bytes.Add((byte)(Freqs[i] >> 8));
            bytes.Add(i < Gains.Length ? unchecked((byte)Gains[i]) : (byte)0);
        }
        return [.. bytes];
    }
}

public sealed record OppoPairedDevice(byte[] Mac, string Name, bool Connected, bool ThisDevice)
{
    public string MacString => string.Join(":", Mac.Select(b => $"{b:X2}"));
}

public sealed record OppoBinding(byte Dev, byte Button, byte Act, byte Func);

public sealed class Caps
{
    private readonly HashSet<ushort>? _commands;

    public Caps(IEnumerable<ushort>? commands = null)
    {
        _commands = commands is null ? null : new HashSet<ushort>(commands);
    }

    public bool IsRead => _commands is not null;
    public IReadOnlyCollection<ushort>? Commands => _commands;
    public bool Supports(ushort cmd) => _commands is null || _commands.Contains(cmd);
    public byte GameModeId => Supports(OppoTypes.CmdGameSound) ? OppoTypes.FeatureGameModeMain : OppoTypes.FeatureGameMode;
}

public static class ModelCatalog
{
    private static readonly Lazy<(JsonElement[] WhiteList, JsonElement[] Soundcore)> Data = new(LoadEmbedded);

    private static (JsonElement[], JsonElement[]) LoadEmbedded()
    {
        Assembly asm = typeof(ModelCatalog).Assembly;
        string? resourceName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("models.json", StringComparison.OrdinalIgnoreCase));
        if (resourceName is null) return ([], []);

        using Stream? s = asm.GetManifestResourceStream(resourceName);
        if (s is null) return ([], []);

        using JsonDocument doc = JsonDocument.Parse(s);
        JsonElement root = doc.RootElement;

        JsonElement[] whiteList = root.TryGetProperty("whiteList", out JsonElement wl) && wl.ValueKind == JsonValueKind.Array
            ? wl.EnumerateArray().Select(e => e.Clone()).ToArray()
            : [];

        JsonElement[] soundcore = root.TryGetProperty("soundcore", out JsonElement sc) && sc.ValueKind == JsonValueKind.Array
            ? sc.EnumerateArray().Select(e => e.Clone()).ToArray()
            : [];

        return (whiteList, soundcore);
    }

    public static IReadOnlyList<JsonElement> WhiteList => Data.Value.WhiteList;
    public static IReadOnlyList<JsonElement> SoundcoreList => Data.Value.Soundcore;

    public static JsonElement? FindModel(string? id, string? name)
    {
        static bool ByName(JsonElement x, string? n) =>
            !string.IsNullOrEmpty(n) && x.TryGetProperty("name", out JsonElement nm) && nm.GetString() == n;

        static bool ById(JsonElement x, string? i) =>
            !string.IsNullOrEmpty(i) && x.TryGetProperty("id", out JsonElement idEl) &&
            string.Equals(idEl.GetString(), i, StringComparison.OrdinalIgnoreCase);

        foreach (JsonElement m in WhiteList)
        {
            if (ByName(m, name) && ById(m, id)) return m;
        }
        foreach (JsonElement m in WhiteList)
        {
            if (ByName(m, name)) return m;
        }
        foreach (JsonElement m in WhiteList)
        {
            if (ById(m, id)) return m;
        }
        return null;
    }

    public static bool IsKnownName(string name) =>
        WhiteList.Any(m => m.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name);
}

public sealed class AncModes
{
    private readonly List<(string Mode, byte Bit)> _set = [];
    private readonly List<(byte Bit, string Mode)> _report = [];

    public bool IsEmpty => _set.Count == 0;
    public List<string> Names => _set.Select(x => x.Mode).ToList();
    public bool Supports(string mode) => _set.Any(x => x.Mode == mode);
    public byte? BitOf(string mode) => _set.FirstOrDefault(x => x.Mode == mode) is { Mode: not null } entry ? entry.Bit : null;
    public string? NameOfBit(byte bit) => _set.FirstOrDefault(x => x.Bit == bit).Mode;

    public IReadOnlyList<string> Levels => OppoTypes.AncLevels.Where(Supports).ToArray();

    public string? LevelForBit(byte bit) =>
        OppoTypes.AncLevels[..3].FirstOrDefault(l => BitOf(l) == bit);

    public bool IsNc(uint raw)
    {
        if (raw == 0) return false;
        byte bit = (byte)System.Numerics.BitOperations.TrailingZeroCount(raw);
        return _report.Any(r => r.Bit == bit && r.Mode == "ANC");
    }

    public string? ModeForRaw(uint raw, string? currentLevel)
    {
        if (raw == 0) return null;
        byte bit = (byte)System.Numerics.BitOperations.TrailingZeroCount(raw);
        int idx = _report.FindIndex(r => r.Bit == bit);
        if (idx < 0) return null;

        string mode = _report[idx].Mode;
        if (mode != "ANC") return mode;

        IReadOnlyList<string> levels = Levels;
        if (currentLevel is not null && levels.Contains(currentLevel)) return currentLevel;
        return levels.FirstOrDefault();
    }

    public static AncModes Of(JsonElement? model)
    {
        var profile = new ModelProfile(model);
        if (profile.AncModes() is not { } arr) return new AncModes();
        return Parse(arr);
    }

    private static AncModes Parse(JsonElement modes)
    {
        var result = new AncModes();
        void Put(string name, byte bit)
        {
            if (result._set.All(x => x.Mode != name))
            {
                result._set.Add((name, bit));
            }
        }

        foreach (JsonElement top in modes.EnumerateArray())
        {
            if (ModeOf(top) is not (string name, byte bit)) continue;
            string shown = name == "Voice" ? "Transparency" : name;
            bool decideByEar = top.TryGetProperty("decideByEarDevice", out JsonElement dbe) && dbe.ValueKind == JsonValueKind.True;
            if (!decideByEar) Put(name, bit);
            result._report.Add((bit, shown));

            if (top.TryGetProperty("variants", out JsonElement vars) && vars.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement child in vars.EnumerateArray())
                {
                    if (ModeOf(child) is not (string cn, byte cb)) continue;
                    if (cn != name) Put(cn, cb);
                    result._report.Add((cb, cn == "Voice" ? shown : cn));
                }
            }
        }

        int ncIdx = result._set.FindIndex(x => x.Mode == "ANC");
        if (ncIdx >= 0)
        {
            byte bit = result._set[ncIdx].Bit;
            result._set.RemoveAt(ncIdx);
            if (!OppoTypes.AncLevels.Any(result.Supports))
            {
                result._set.Add(("ANC-Medium", bit));
            }
        }

        result._set.RemoveAll(x => x.Mode == "Voice");
        return result;
    }

    private static (string Name, byte Bit)? ModeOf(JsonElement v)
    {
        if (!v.TryGetProperty("mode", out JsonElement m) || m.ValueKind != JsonValueKind.Number) return null;
        if (!v.TryGetProperty("slot", out JsonElement s) || s.ValueKind != JsonValueKind.Number) return null;
        string? name = m.GetInt64() switch
        {
            1 => "Off",
            2 => "Transparency",
            3 => "ANC-Light",
            8 => "ANC-Medium",
            4 => "ANC-Deep",
            5 => "ANC",
            10 => "Adaptive",
            7 => "ANC-Smart",
            6 => "Voice",
            _ => null
        };
        return name is null ? null : (name, (byte)s.GetUInt32());
    }
}
