using System.Text.Json;

namespace WinBuds.Core.Protocol.Oppo;

public readonly struct ModelProfile
{
    private readonly JsonElement? _model;

    public ModelProfile(JsonElement? model)
    {
        _model = model;
    }

    public bool HasModel => _model.HasValue;

    private bool Flag(string key) =>
        _model is { } m && m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.GetInt64() == 1;

    private long Int(string key) =>
        _model is { } m && m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    private string? Str(string key) =>
        _model is { } m && m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public JsonElement? Array(string key) =>
        _model is { } m && m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Array ? v : null;

    private bool HasStr(string key, string target)
    {
        if (Array(key) is not { } arr) return false;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() == target) return true;
        }
        return false;
    }

    public string Name => Str("name") ?? string.Empty;
    public string Brand => Name.Split(' ')[0];
    public bool HeyMelody => Brand is "OnePlus" or "OPPO";

    public string? StatusQuery => Str("statusQuery") is { } s && !string.IsNullOrWhiteSpace(s) ? s : null;
    public byte? GameId => Int("gameId") is > 0 and var g ? (byte)g : null;
    public bool GameConfirmRead => Str("gameConfirm") == "read";
    public bool Seqless => Flag("seqless");
    public bool Asks(string key) => Flag(key);

    public bool NoFind => Flag("noFind");
    public bool TapLevel => Flag("tapLevel");
    public bool PersonalAnc => Flag("personalAnc");
    public bool FindPhone => Flag("findPhone");
    public bool LostReminder => Flag("lostReminder");
    public bool WindMode => Flag("windMode");
    public string? WindFirmware => Str("windFirmware");
    public bool WriteOnly(string key) => Flag(key);
    public bool HiRes => Flag("hiRes");
    public bool SpatialToggle => Flag("spatialToggle");
    public bool TripleDevice => Flag("tripleDevice");
    public bool DualDevice(string fn) => HasStr("dualDevice", fn);
    public bool DeviceAction => Flag("deviceAction");
    public bool HearingScan => Flag("hearingScan");
    public JsonElement? Codecs() => Array("codecs");
    public bool KnownIssue(string key) => HasStr("knownIssues", key);
    public bool Confirmed(string key) => HasStr("confirmed", key);

    public bool SpatialHeadTracking
    {
        get
        {
            if (Array("spatialModes") is not { } arr) return false;
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.GetInt64() == 2) return true;
            }
            return false;
        }
    }

    public long EqKind => Int("eqKind");
    public bool CustomEq => Flag("customEq");
    public int CustomEqLimit => Int("customEqLimit") is > 0 and var n ? (int)n : 3;
    public JsonElement? CustomEqBands() => Array("customEqBands");
    public bool BassEngine => Flag("bassEngine");
    public long BassBands => Int("bassBands");
    public bool EqAltNames => Flag("eqAltNames");
    public bool EqGentle4 => Flag("eqGentle4");

    public JsonElement? Gestures() => Array("gestures");
    public JsonElement? CallGestures() => Array("callGestures");
    public JsonElement? AncModes() => Array("ancModes");
    public long HoldMask => Int("holdMask");
    public bool SharedHold => Flag("sharedHold");
    public bool HoldAncOne => Flag("holdAncOne");

    public byte? HoldType => Int("holdType") is > 0 and var t ? (byte)t : null;

    public List<byte> HoldTypes()
    {
        if (HoldType is { } t) return [t];
        if (HoldMask != 0 && !SharedHold) return [OppoTypes.HoldTypeLeft, OppoTypes.HoldTypeRight];
        return [OppoTypes.HoldTypeShared];
    }

    public byte[] GestureQuery()
    {
        string s = Str("gestureQuery") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(s)) return [];
        return s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(h => Convert.ToByte(h, 16))
            .ToArray();
    }

    public bool SparseGestures => Flag("sparseGestures");
    public bool OneButton => Flag("oneButton");
    public bool BothHold => Flag("bothHold");
    public bool OldTrackBytes => Flag("oldTrackBytes");
}
