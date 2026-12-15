using System.Buffers.Binary;
using System.Text;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;

namespace WinBuds.Core.Protocol.Soundcore;

public sealed class SoundcoreDriver : IBudsDriver
{
    public const ushort CustomEqId = 0xFEFE;
    private const ulong StateRetryMs = 1500;
    private const short EqMin = -120;
    private const short EqMax = 134;
    private const byte NoAction = 0x0F;

    private static readonly byte[] CmdRequestState = [0x01, 0x01];
    private static readonly byte[] CmdTwsStatus = [0x01, 0x02];
    private static readonly byte[] CmdBatteryLevel = [0x01, 0x03];
    private static readonly byte[] CmdBatteryCharging = [0x01, 0x04];
    private static readonly byte[] CmdFirmware = [0x01, 0x05];
    private static readonly byte[] CmdLdac = [0x01, 0x7F];
    private static readonly byte[] CmdSoundModes = [0x06, 0x01];
    private static readonly byte[] CmdSetSoundModes = [0x06, 0x81];

    private readonly SoundcorePacketReader _reader = new(checksum: true);
    private readonly List<DriverEffect> _out = [];
    private ScModel? _model;
    private List<(string Key, int Offset, int Len)> _at = [];
    private byte[] _state = [];
    private byte[]? _modesSent;
    private short[] _eqBands = new short[8];
    private readonly List<string> _firmware = [];
    private string? _serial;
    private bool _tws;
    private readonly List<DualDeviceDto> _devices = [];
    private bool _ready;
    private bool _resetPending;
    private ulong? _retryAtMs;
    private ulong? _noiseDeadlineMs;
    private byte? _ldac;
    private string? _manualModelId;

    public BrandId Brand => BrandId.Soundcore;
    public CommonState Common { get; private set; } = new();

    public ulong? NextWakeMs
    {
        get
        {
            if (_retryAtMs is null) return _noiseDeadlineMs;
            if (_noiseDeadlineMs is null) return _retryAtMs;
            return Math.Min(_retryAtMs.Value, _noiseDeadlineMs.Value);
        }
    }

    public IReadOnlyList<DriverEffect> OnConnected(ulong nowMs, string deviceName)
    {
        _reader.Reset();
        _model = null;
        _at = [];
        _state = [];
        _modesSent = null;
        _eqBands = new short[8];
        _firmware.Clear();
        _serial = null;
        _tws = false;
        _devices.Clear();
        _ready = false;
        _resetPending = false;
        _ldac = null;

        Common = new CommonState { Connected = true, Name = deviceName };
        Send(CmdRequestState, []);
        _retryAtMs = nowMs + StateRetryMs;
        _out.Add(new DriverEffect.StateChanged());
        return Flush();
    }

    public IReadOnlyList<DriverEffect> OnBytes(ulong nowMs, uint unixSeconds, ReadOnlySpan<byte> bytes)
    {
        bool changed = false;
        foreach (SoundcoreFrame f in _reader.Push(bytes))
        {
            if (f is SoundcoreFrame.Valid v)
            {
                changed |= HandlePacket(v.Packet);
            }
        }
        if (changed) _out.Add(new DriverEffect.StateChanged());
        return Flush();
    }

    public IReadOnlyList<DriverEffect> OnTick(ulong nowMs)
    {
        if (_retryAtMs is { } r && nowMs >= r)
        {
            _retryAtMs = null;
            Send(CmdRequestState, []);
        }
        if (_noiseDeadlineMs is { } n && nowMs >= n)
        {
            _noiseDeadlineMs = null;
            Common.NoisePending = null;
            _out.Add(new DriverEffect.StateChanged());
        }
        return Flush();
    }

    public IReadOnlyList<DriverEffect> OnDisconnected(ulong nowMs)
    {
        _model = null;
        _ready = false;
        _retryAtMs = null;
        _noiseDeadlineMs = null;
        Common = new CommonState();
        _out.Add(new DriverEffect.StateChanged());
        return Flush();
    }

    public void ApplyCaseStandIn(byte level) { }

    public IReadOnlyList<DriverEffect> ExecuteCommand(ulong nowMs, IpcCommand cmd)
    {
        switch (cmd.Action)
        {
            case "anc" when cmd.StringValue is { } noiseKey:
            {
                byte val = noiseKey switch
                {
                    "ANC" => (byte)0,
                    "Transparency" => (byte)1,
                    "Off" => (byte)2,
                    _ => 255
                };
                if (val <= 2 && SetMode("noise", val))
                {
                    Common.NoisePending = noiseKey;
                    _noiseDeadlineMs = nowMs + FeatureSync.AckMs;
                }
                break;
            }

            case "low_latency" when cmd.BoolValue is { } ll:
                SetOneByteSetting("gaming", ll, null);
                break;

            case "feature" when cmd.Key is { } fKey && cmd.BoolValue is { } fOn:
                if (fKey == "wear") SetOneByteSetting("wearDetection", fOn, null);
                else SetOneByteSetting(fKey, fOn, null);
                break;

            case "sc_mode" when cmd.Key is { } mKey && cmd.IntValue is { } mVal:
                SetMode(mKey, (byte)mVal);
                break;

            case "eq_builtin" when cmd.IntValue is { } presetId:
                SetEqualizer((ushort)presetId, null);
                break;

            case "eq_save" when cmd.DoubleValues is { } bands:
                SetEqualizer(CustomEqId, bands.Select(b => (short)Math.Round(b * 10.0)).ToArray());
                break;

            case "gesture" when cmd.IntValue is { } pressId && cmd.SecondaryIntValue is { } actId:
                SetButton(cmd.StringValue ?? "buttons", cmd.Key ?? "left", pressId, actId);
                break;

            case "reset_buttons":
                Send([0x04, 0x82], []);
                _resetPending = true;
                break;

            case "dual_toggle" when cmd.BoolValue is { } dualOn:
                if (FindField("dual") is var (dAt, _))
                {
                    _state[dAt] = (byte)(dualOn ? 1 : 0);
                    Send([0x0B, 0x84], [(byte)(dualOn ? 1 : 0)]);
                    if (dualOn) Send([0x0B, 0x01], []);
                    else _devices.Clear();
                }
                break;

            case "dual_device" when cmd.Address is { } mac && cmd.StringValue is { } act:
                ExecuteDualDevice(act, mac);
                break;

            case "model_pick":
                _manualModelId = cmd.StringValue;
                if (Common.Connected && _model is null) Send(CmdRequestState, []);
                break;
        }

        _out.Add(new DriverEffect.StateChanged());
        return Flush();
    }

    public SoundcoreUiState GetUiState()
    {
        if (_model is null)
        {
            return new SoundcoreUiState { ModelName = Common.Name };
        }

        int? ancLevel = GetModeValue("ancLevel") is { } al ? al : null;
        int maxAnc = GetModeField("ancLevel")?.Values.Length > 0 ? GetModeField("ancLevel")!.Values.Max() : 0;

        var presets = new List<EqPresetDto>();
        List<double> customBands = [];
        ushort? curEq = null;
        bool supportsCustom = false;
        if (_model.Eq is { } eq)
        {
            curEq = GetEqPresetId();
            foreach (SoundcorePreset p in eq.Presets)
            {
                presets.Add(new EqPresetDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    IsCustom = false,
                    Bands = p.Bands.Select(b => b / 10.0).ToList()
                });
            }
            customBands = GetEqBands(eq).Select(b => b / 10.0).ToList();
            supportsCustom = eq.Custom;
        }

        var buttons = new List<GestureRowDto>();
        foreach (ScButtons grp in _model.Buttons)
        {
            string prefix = grp.Key == "callButtons" ? "On call • " : string.Empty;
            for (int pIdx = 0; pIdx < grp.Presses.Length; pIdx++)
            {
                ScPress press = grp.Presses[pIdx];
                int leftIdx = Array.FindIndex(grp.Order, o => o.PressIdx == pIdx && o.Side == 0);
                int rightIdx = Array.FindIndex(grp.Order, o => o.PressIdx == pIdx && o.Side == 1);
                var opts = press.Actions.Select(a => new GestureOptionDto { ActionId = a.Id, Label = a.Label }).ToList();
                if (press.Off != ScOff.No)
                {
                    opts.Insert(0, new GestureOptionDto { ActionId = NoAction, Label = "Off" });
                }

                buttons.Add(new GestureRowDto
                {
                    GroupKey = grp.Key,
                    GestureKind = press.Id,
                    Label = prefix + (press.Key switch
                    {
                        "single" => "Single tap",
                        "double" => "Double tap",
                        "triple" => "Triple tap",
                        "long" => "Touch & hold",
                        "short" => "Short press",
                        _ => press.Key
                    }),
                    LeftAction = leftIdx >= 0 ? (GetButtonAction(grp, leftIdx) ?? NoAction) : null,
                    RightAction = rightIdx >= 0 ? (GetButtonAction(grp, rightIdx) ?? NoAction) : null,
                    Options = opts,
                    PerBud = rightIdx >= 0
                });
            }
        }

        var switches = new List<ToggleRowDto>();
        foreach (ScSet s in _model.Sets)
        {
            if (GetKeyByte(s.Key) is not { } raw) continue;
            if (s.Kind == ScSetKind.Choice) continue;
            bool on = (raw != 0) != (s.Kind == ScSetKind.Inverted);
            switches.Add(new ToggleRowDto
            {
                Key = s.Key,
                Title = FormatSettingName(s.Key),
                Value = on
            });
        }

        return new SoundcoreUiState
        {
            ModelId = Common.ModelId ?? string.Empty,
            ModelName = _model.Names[0],
            Firmware = _firmware.Count > 0 ? string.Join(" / ", _firmware) : null,
            Serial = _serial,
            AncIntensity = ancLevel,
            MaxAncIntensity = maxAnc,
            EqPresetId = curEq,
            EqPresets = presets,
            CustomEqBands = customBands,
            SupportsCustomEq = supportsCustom,
            SupportsButtons = buttons.Count > 0,
            Buttons = buttons,
            CanResetButtons = _model.Buttons.Any(g => g.Key == "buttons" && g.Presses.Length > 1),
            Switches = switches,
            SupportsDualConnection = _model.Dual && FindField("dual") is not null,
            DualConnection = GetKeyByte("dual") is > 0,
            DualDevices = [.. _devices]
        };
    }

    private bool HandlePacket(SoundcorePacket p)
    {
        if (p.Cmd.SequenceEqual(CmdRequestState))
        {
            return ParseStatePacket(p.Body);
        }
        if (_model is null) return false;

        if (p.Cmd.SequenceEqual(CmdSoundModes))
        {
            if (FindField("modes") is not var (at, len) || p.Body.Length != len) return false;
            p.Body.CopyTo(_state, at);
            _modesSent = null;
            RefreshCommon();
            return true;
        }

        if (p.Cmd.SequenceEqual(new byte[] { 0x04, 0x82 }) && p.Body.Length == 0 && _resetPending)
        {
            _resetPending = false;
            Send(CmdRequestState, []);
            return false;
        }

        if ((p.Cmd.SequenceEqual(new byte[] { 0x01, 0x11 }) || p.Cmd.SequenceEqual(CmdLdac) || p.Cmd.SequenceEqual(new byte[] { 0x01, 0x10 })) && p.Body.Length == 1)
        {
            string key = p.Cmd[1] == 0x11 ? "gaming" : p.Cmd[1] == 0x7F ? "ldac" : "voicePrompt";
            if (FindField(key) is var (at, _))
            {
                _state[at] = p.Body[0];
            }
            else if (key == "ldac" && _model.Reads.Any(r => r.SequenceEqual(SoundcoreModels.ReadLdac)))
            {
                _ldac = p.Body[0];
                Common.Features.Add("hires");
            }
            else return false;

            RefreshCommon();
            return true;
        }

        if (p.Cmd.SequenceEqual(new byte[] { 0x0B, 0x01 }))
        {
            if (ParseDevices(p.Body) is not var (total, index, list)) return false;
            if (index <= 1) _devices.Clear();
            _devices.AddRange(list);
            return index >= total;
        }

        if (p.Cmd.SequenceEqual(CmdTwsStatus) && p.Body.Length == 2)
        {
            _tws = p.Body[1] != 0;
            return true;
        }

        if (p.Cmd.SequenceEqual(CmdFirmware) && (p.Body.Length == 21 || p.Body.Length == 26))
        {
            int fwCount = p.Body.Length == 26 ? 2 : 1;
            var fws = new List<string>(fwCount);
            for (int i = 0; i < fwCount; i++)
            {
                string? fw = ParseFwString(p.Body, i * 5);
                if (fw is null) return false;
                fws.Add(fw);
            }
            string serial = Encoding.ASCII.GetString(p.Body, fwCount * 5, 16);
            _firmware.Clear();
            _firmware.AddRange(fws);
            _serial = serial;
            return true;
        }

        if (p.Cmd.SequenceEqual(CmdBatteryLevel) && p.Body.Length is >= 1 and <= 4)
        {
            int count = _model.Battery.Kind is ScBatKind.Single or ScBatKind.SingleLevel ? 1 : 2;
            for (int i = 0; i < Math.Min(count, p.Body.Length); i++)
            {
                bool chg = Common.Battery[i]?.Charging ?? false;
                Common.Battery[i] = MakeLevel(p.Body[i], _model.Battery.Scale, chg);
            }
            return true;
        }

        if (p.Cmd.SequenceEqual(CmdBatteryCharging) && p.Body.Length is 1 or 2)
        {
            for (int i = 0; i < p.Body.Length; i++)
            {
                if (Common.Battery[i] is { } existing)
                {
                    Common.Battery[i] = existing with { Charging = p.Body[i] == 1 };
                }
            }
            return true;
        }

        return false;
    }

    private bool ParseStatePacket(byte[] b)
    {
        _retryAtMs = null;
        (ScModel Model, string Id)? picked = _manualModelId is not null ? SoundcoreModels.ById(_manualModelId) : null;
        if (picked is not null && SoundcoreModels.Layout(picked.Value.Model, b) is null) picked = null;

        ScModel? found = SoundcoreModels.BySerial(b)
            ?? (SoundcoreModels.ByName(Common.Name) is { } byName && SoundcoreModels.Layout(byName, b) is not null ? byName : null);

        ScModel? m = found ?? picked?.Model;
        if (m is null) return false;

        List<(string Key, int Offset, int Len)>? layout = SoundcoreModels.Layout(m, b);
        if (layout is null) return false;

        _model = m;
        _at = layout;
        _state = [.. b];
        _modesSent = null;

        if (FindField("serial") is var (sOff, sLen))
        {
            _serial = Encoding.ASCII.GetString(b, sOff, sLen);
        }

        _firmware.Clear();
        if (FindField("fw") is var (fwOff, fwLen))
        {
            for (int i = 0; i + 5 <= fwLen; i += 5)
            {
                string fwStr = Encoding.ASCII.GetString(b, fwOff + i, 5);
                if (fwStr[2] == '.' && char.IsDigit(fwStr[0]) && char.IsDigit(fwStr[1]) && char.IsDigit(fwStr[3]) && char.IsDigit(fwStr[4]))
                {
                    _firmware.Add(fwStr);
                }
            }
        }

        _tws = FindField("tws") is var (tOff, _) && b[tOff + 1] != 0;
        string modelNum = (found is null ? picked?.Id : null)
            ?? (_serial is not null ? m.Ids.FirstOrDefault(id => _serial.StartsWith(id, StringComparison.Ordinal)) : null)
            ?? m.Ids[0];
        Common.ModelId = (modelNum.StartsWith('1') ? "D" : "A") + modelNum;

        ReadBattery();

        var noiseModes = new List<string>();
        if (GetModeField("noise") is { } nf)
        {
            if (nf.Values.Contains((byte)2)) noiseModes.Add("Off");
            if (nf.Values.Contains((byte)0)) noiseModes.Add("ANC");
            if (nf.Values.Contains((byte)1)) noiseModes.Add("Transparency");
        }
        Common.NoiseModes = noiseModes;

        var feats = new HashSet<string>(StringComparer.Ordinal);
        if (noiseModes.Count > 0) feats.Add("anc");
        if (m.Sets.Any(s => s.Key == "gaming") && GetKeyByte("gaming") is not null) feats.Add("game");
        if (m.Eq is not null) feats.Add("eq");
        if (m.Buttons.Length > 0 || m.Cycle != ScCycle.No) feats.Add("controls");
        if (m.Dual && FindField("dual") is not null) feats.Add("dual");
        if (m.Sets.Any(s => s.Key == "ldac") && GetKeyByte("ldac") is not null) feats.Add("hires");
        if (m.Sets.Any(s => s.Key == "wearDetection") && GetKeyByte("wearDetection") is not null) feats.Add("wear");
        Common.Features = feats;

        if (m.Eq is { PresetOnly: true } presetOnlyEq)
        {
            ushort id = GetEqPresetId();
            _eqBands = presetOnlyEq.Presets.FirstOrDefault(p => p.Id == id)?.Bands ?? new short[8];
        }

        RefreshCommon();

        if (m.Dual && GetKeyByte("dual") is > 0) Send([0x0B, 0x01], []);
        if (!_ready)
        {
            foreach (byte[] r in m.Reads) Send(r, []);
            _ready = true;
            _out.Add(new DriverEffect.Ready());
        }

        return true;
    }

    private void ReadBattery()
    {
        if (_model is null || FindField("battery") is not var (at, _)) return;
        (ScBatKind kind, ScScale scale) = _model.Battery;
        BatteryLevel?[] outBat = [null, null, null];
        switch (kind)
        {
            case ScBatKind.Single:
                outBat[0] = MakeLevel(_state[at], scale, _state[at + 1] == 1);
                break;
            case ScBatKind.SingleLevel:
                outBat[0] = MakeLevel(_state[at], scale, false);
                break;
            case ScBatKind.Dual:
                outBat[0] = MakeLevel(_state[at], scale, _state[at + 2] == 1);
                outBat[1] = MakeLevel(_state[at + 1], scale, _state[at + 3] == 1);
                break;
            case ScBatKind.DualLevel:
                outBat[0] = MakeLevel(_state[at], scale, false);
                outBat[1] = MakeLevel(_state[at + 1], scale, false);
                break;
        }
        if (_model.Case is { } cScale && GetKeyByte("case") is { } cRaw)
        {
            outBat[2] = MakeLevel(cRaw, cScale, false);
        }
        Common.Battery = outBat;
    }

    private void RefreshCommon()
    {
        if (GetModeValue("noise") is { } n)
        {
            Common.Noise = n switch
            {
                0 => "ANC",
                1 => "Transparency",
                _ => "Off"
            };
        }
        if (Common.NoisePending is not null && Common.NoisePending == Common.Noise)
        {
            Common.NoisePending = null;
            _noiseDeadlineMs = null;
        }
        if (_model?.Sets.Any(s => s.Key == "gaming") == true)
        {
            Common.LowLatency = GetKeyByte("gaming") is { } g && g != 0;
        }
    }

    private bool SetMode(string key, byte value)
    {
        if (_model?.Modes is not { } modes || GetModeField(key) is not { } f || FindField("modes") is not var (at, len))
            return false;
        if (!f.Values.Contains(value)) return false;

        byte[] group = _modesSent is not null ? [.. _modesSent] : _state[at..(at + len)];
        byte b = group[f.At];
        group[f.At] = f.Kind switch
        {
            ScModeKind.Byte => value,
            ScModeKind.Hi => (byte)((value << 4) | (b & 0x0F)),
            ScModeKind.Lo => (byte)((b & 0xF0) | value),
            ScModeKind.Bit0 => (byte)((b & ~1) | value),
            ScModeKind.Bit1 => (byte)((b & ~2) | (value << 1)),
            ScModeKind.SliderAnc => (byte)(6 - value),
            ScModeKind.SliderTransparency => (byte)(6 + value),
            _ => b
        };

        if (modes.Mirror is { } mi) group[mi] = group[0];
        if (modes.Fixed is not null)
        {
            foreach ((int fi, byte fv) in modes.Fixed) group[fi] = fv;
        }

        Send(CmdSetSoundModes, group);
        _modesSent = group;
        Send(CmdRequestState, []);
        return true;
    }

    private void SetOneByteSetting(string key, bool on, int? intVal)
    {
        ScSet? s = _model?.Sets.FirstOrDefault(x => x.Key == key);
        if (s is null) return;
        int? at = FindField(key)?.Offset;
        if (at is null && !(key == "ldac" && _ldac is not null)) return;

        byte value = s.Kind switch
        {
            ScSetKind.Switch => (byte)(on ? 1 : 0),
            ScSetKind.Inverted => (byte)(on ? 0 : 1),
            ScSetKind.Choice => (byte)(intVal ?? 0),
            _ => 0
        };

        if (at is { } off) _state[off] = value;
        else _ldac = value;

        Send(s.Cmd, [value]);
        RefreshCommon();
    }

    private void SetEqualizer(ushort presetId, short[]? customBands)
    {
        if (_model?.Eq is not { } eq || FindField("eq") is not var (at, len)) return;

        short[] shown;
        bool custom = presetId == CustomEqId;
        if (custom)
        {
            if (!eq.Custom || customBands is null || customBands.Length != 8) return;
            shown = customBands.Select(x => Math.Clamp(x, EqMin, EqMax)).ToArray();
        }
        else
        {
            SoundcorePreset? p = eq.Presets.FirstOrDefault(x => x.Id == presetId);
            if (p is null) return;
            shown = p.Bands;
        }

        var all = new short[eq.Bands];
        for (int i = 0; i < eq.Bands; i++)
        {
            all[i] = i < 8 ? shown[i] : (i == 8 ? (short)0 : (short)(custom ? 0 : -120));
        }

        byte[] bytes = all.Select(x => EncodeEqByte(eq.WholeDb, x)).ToArray();
        byte[] drc = ApplyDrc(all).Select(x => EncodeEqByte(eq.WholeDb, x)).ToArray();

        BinaryPrimitives.WriteUInt16LittleEndian(_state.AsSpan(at, 2), presetId);
        int chCount = (len - 2) / eq.Bands;
        for (int ch = 0; ch < chCount; ch++)
        {
            bytes.CopyTo(_state, at + 2 + ch * eq.Bands);
        }
        if (eq.PresetOnly) _eqBands = shown;

        byte[] eqAll = Enumerable.Range(0, eq.Channels).SelectMany(_ => bytes).ToArray();
        byte[] drcAll = Enumerable.Range(0, eq.Channels).SelectMany(_ => drc).ToArray();

        var body = new List<byte>();
        body.Add((byte)(presetId & 0xFF));
        body.Add((byte)(presetId >> 8));

        if (eq.Write == ScEqWrite.Plain)
        {
            body.AddRange(eqAll);
            Send([0x02, 0x81], [.. body]);
        }
        else if (eq.Write == ScEqWrite.Drc)
        {
            body.AddRange(eqAll);
            body.AddRange(drcAll);
            Send([0x02, 0x83], [.. body]);
        }
        else if (eq.Write == ScEqWrite.Raw83)
        {
            body.AddRange(eqAll);
            Send([0x02, 0x83], [.. body]);
        }
        else if (eq.Write == ScEqWrite.A3876)
        {
            body.AddRange(bytes);
            body.AddRange(drc);
            Send([0x02, 0x83], [.. body]);
        }
        else if (eq.Hid is { } hid)
        {
            SetEqualizerHearId(eq, hid, presetId, bytes, eqAll, drc, drcAll);
        }
    }

    private void SetEqualizerHearId(ScEq eq, ScHid hid, ushort presetId, byte[] bytes, byte[] eqAll, byte[] drc, byte[] drcAll)
    {
        if (FindField("hearId") is not var (ho, _)) return;
        _state[ho] = 0;

        byte[] RawSlice(int relAt, int count) => _state.AsSpan(ho + relAt, count).ToArray();
        byte[] HidBands(byte[] raw, bool zeroLast)
        {
            var res = new List<byte>(raw.Length);
            for (int off = 0; off < raw.Length; off += eq.Bands)
            {
                int chunkLen = Math.Min(eq.Bands, raw.Length - off);
                if (raw[off] == 0xFF)
                {
                    for (int k = 0; k < chunkLen; k++)
                    {
                        res.Add(zeroLast && k == chunkLen - 1 ? (byte)0 : (byte)0xFF);
                    }
                }
                else
                {
                    for (int k = 0; k < chunkLen; k++) res.Add(raw[off + k]);
                }
            }
            return [.. res];
        }

        byte[] genre = hid.Genre switch
        {
            (int gOff, 1) => [_state[ho + gOff], 0],
            (int gOff, _) => RawSlice(gOff, 2),
            null => [0, 0]
        };
        byte[] Hv(bool zero) => HidBands(RawSlice(hid.Bands, hid.N), zero);
        byte[] Hc(bool zero) => hid.Custom is { } cOff
            ? HidBands(RawSlice(cOff, hid.N), zero)
            : Enumerable.Repeat((byte)0xFF, hid.N).ToArray();
        byte[] time = RawSlice(hid.Time, 4);
        byte kind = hid.Kind is { } kOff ? _state[ho + kOff] : (byte)0;
        byte? age = GetKeyByte("age");

        var body = new List<byte>
        {
            (byte)(presetId & 0xFF),
            (byte)(presetId >> 8)
        };
        byte[] cmd;

        switch (eq.Write)
        {
            case ScEqWrite.HearIdForce:
            case ScEqWrite.HearIdOpt:
            {
                bool on = (age is { } aVal && aVal != 0xFF) || eq.Write == ScEqWrite.HearIdForce;
                byte[] wave = Enumerable.Repeat((byte)0xFF, eqAll.Length).ToArray();
                if (on) body.AddRange(genre);
                body.AddRange(eqAll);
                body.Add(on ? (GetKeyByte("gender") ?? 0) : (byte)0xFF);
                body.Add(on ? (age ?? 0) : (byte)0xFF);
                body.Add(0);
                body.AddRange(on ? Hv(false) : wave);
                body.AddRange(on ? time : new byte[4]);
                body.Add(kind);
                body.AddRange(on ? Hc(false) : wave);
                body.AddRange(drcAll);
                cmd = on ? [0x03, 0x87] : [0x03, 0x86];
                break;
            }
            case ScEqWrite.A3035:
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0xFF, 0xFF, 0]);
                body.AddRange(Hv(true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(true));
                body.AddRange(drcAll);
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            case ScEqWrite.A3040:
            {
                byte[] left = Hc(false)[..eq.Bands];
                body.AddRange(genre);
                body.AddRange(bytes);
                body.AddRange(bytes);
                body.AddRange([0, 1, 0]);
                body.AddRange(Hv(false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(left);
                body.AddRange(left);
                body.AddRange(drc);
                body.AddRange(drc);
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            }
            case ScEqWrite.A3062:
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(Hv(false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(false));
                body.AddRange(eqAll);
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            case ScEqWrite.A3947:
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(Hv(false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(false));
                for (int off = 0; off < drcAll.Length; off += eq.Bands)
                {
                    int len2 = Math.Min(eq.Bands, drcAll.Length - off);
                    byte[] c = drcAll.AsSpan(off, len2).ToArray();
                    if (c.Length > 9) c[9] = 0;
                    body.AddRange(c);
                }
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            case ScEqWrite.A3953:
            {
                bool init = GetKeyByte("hidStatus") is { } hs && hs is not 255 and not 254;
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange(init ? new byte[] { 0, 0 } : [0xFF, 0xFF]);
                body.Add(0);
                body.AddRange(Hv(true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(true));
                body.AddRange(drcAll);
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            }
            case ScEqWrite.A3954:
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(Hv(false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(false));
                foreach (byte x in eqAll)
                {
                    body.Add(x);
                    body.Add(0);
                }
                body.AddRange([0, 0]);
                cmd = [0x03, 0x87];
                break;
            case ScEqWrite.D1402:
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.Add(GetKeyByte("eqByte") ?? 0);
                body.Add(age ?? 0);
                body.Add(0);
                body.AddRange(Hv(true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(Hc(true));
                body.AddRange(drcAll);
                body.Add(0);
                cmd = [0x03, 0x87];
                break;
            default:
                return;
        }

        Send(cmd, [.. body]);
    }

    private static string? ParseFwString(byte[] buf, int offset)
    {
        if (offset + 5 > buf.Length) return null;
        string s = Encoding.ASCII.GetString(buf, offset, 5);
        return s[2] == '.' && char.IsAsciiDigit(s[0]) && char.IsAsciiDigit(s[1]) && char.IsAsciiDigit(s[3]) && char.IsAsciiDigit(s[4])
            ? s
            : null;
    }

    private void SetButton(string groupKey, string sideStr, int pressId, int actionId)
    {
        if (_model is null || _model.Buttons.Length == 0) return;
        ScButtons? grp = _model.Buttons.FirstOrDefault(g => g.Key == groupKey && g.Presses.Any(p => p.Id == pressId))
            ?? _model.Buttons.FirstOrDefault(g => g.Presses.Any(p => p.Id == pressId));
        if (grp is null) return;

        byte side = sideStr.Equals("right", StringComparison.OrdinalIgnoreCase) ? (byte)1 : (byte)0;
        int pi = Array.FindIndex(grp.Presses, p => p.Id == pressId);
        if (pi < 0) return;
        int i = Array.FindIndex(grp.Order, o => o == (pi, side));
        if (i < 0) return;

        ScPress press = grp.Presses[pi];
        byte? actByte = actionId == NoAction ? null : (byte)actionId;
        if (actByte is { } av && !press.Actions.Any(a => a.Id == av)) return;
        if (actByte is null && press.Off == ScOff.No) return;

        var before = new (byte? OnByte, byte ActByte)?[grp.Order.Length];
        for (int j = 0; j < grp.Order.Length; j++)
        {
            if (ButtonOffsets(grp, j) is var (oAt, aAt))
            {
                before[j] = (oAt is { } oa ? _state[oa] : null, _state[aAt]);
            }
        }

        PutButton(grp, i, actByte);

        if (press.Off == ScOff.Pair)
        {
            int partner = Array.FindIndex(grp.Order, o => o == (pi, (byte)(1 - side)));
            if (partner >= 0)
            {
                byte? partnerAction = GetButtonAction(grp, partner);
                if (actByte is null && partnerAction is not null)
                {
                    PutButton(grp, partner, null);
                }
                else if (actByte is { } chosenAct && partnerAction is null && ButtonOffsets(grp, partner) is var (_, pActAt))
                {
                    byte last = press.Act == ScAct.Tws ? Nibble(_state[pActAt]) : _state[pActAt];
                    byte keep = press.Actions.Any(a => a.Id == last) ? last : chosenAct;
                    PutButton(grp, partner, keep);
                }
            }
        }

        var changed = new List<int>();
        for (int j = 0; j < grp.Order.Length; j++)
        {
            if (ButtonOffsets(grp, j) is var (oAt, aAt))
            {
                (byte? OnByte, byte ActByte) now = (oAt is { } oa ? _state[oa] : null, _state[aAt]);
                if (before[j] != now) changed.Add(j);
            }
        }

        if (grp.SetAll && changed.Count > 1)
        {
            var body = _at.Where(f => f.Key == grp.Key).SelectMany(f => _state[f.Offset..(f.Offset + f.Len)]).ToArray();
            Send([0x04, 0x84], body);
            return;
        }

        foreach (int j in changed)
        {
            (int pIdx, byte s) = grp.Order[j];
            byte id = grp.Presses[pIdx].Id;
            if (ButtonOffsets(grp, j) is not var (onAt, actAt) || before[j] is not var (onBefore, actBefore)) continue;
            if (_state[actAt] != actBefore) Send(grp.Command, [s, id, _state[actAt]]);
            if (onAt is { } oa && _state[oa] != onBefore) Send([0x04, 0x83], [s, id, _state[oa]]);
        }
    }

    private void ExecuteDualDevice(string action, string mac)
    {
        string[] parts = mac.Split(':');
        if (parts.Length != 6) return;
        byte[] m = parts.Select(x => Convert.ToByte(x, 16)).ToArray();
        byte[]? cmd = action switch
        {
            "disconnect" => [0x0B, 0x81],
            "connect" => [0x0B, 0x82],
            "forget" => [0x0B, 0x83],
            _ => null
        };
        if (cmd is null) return;
        Send(cmd, m);
    }

    private (int? OnAt, int ActAt)? ButtonOffsets(ScButtons g, int i)
    {
        var segs = _at.Where(f => f.Key == g.Key).Select(f => (f.Offset, f.Len)).ToList();
        int rel = 0;
        for (int k = 0; k < i; k++)
        {
            rel += g.Presses[g.Order[k].PressIdx].En == ScEn.No ? 1 : 2;
        }
        int? Abs(int r)
        {
            foreach ((int off, int len) in segs)
            {
                if (r < len) return off + r;
                r -= len;
            }
            return null;
        }

        ScPress p = g.Presses[g.Order[i].PressIdx];
        int? onAt = null;
        if (p.En != ScEn.No)
        {
            onAt = Abs(rel);
            if (onAt is null) return null;
            rel++;
        }
        int? actAt = Abs(rel);
        return actAt is null ? null : (onAt, actAt.Value);
    }

    private byte? GetButtonAction(ScButtons g, int i)
    {
        if (ButtonOffsets(g, i) is not var (onAt, actAt)) return null;
        ScPress p = g.Presses[g.Order[i].PressIdx];
        byte act = p.Act == ScAct.Tws ? Nibble(_state[actAt]) : _state[actAt];
        bool on = (onAt, p.En) switch
        {
            ({ } oa, ScEn.One) when !g.IgnoreEnabled => _state[oa] != 0,
            ({ } oa, ScEn.Tws) when !g.IgnoreEnabled => Nibble(_state[oa]) == 1,
            _ => act != NoAction
        };
        return on ? act : null;
    }

    private void PutButton(ScButtons g, int i, byte? action)
    {
        if (ButtonOffsets(g, i) is not var (onAt, actAt)) return;
        ScPress p = g.Presses[g.Order[i].PressIdx];
        bool on = action is not null;
        byte actVal = action ?? NoAction;
        if (action is not null || onAt is null || g.IgnoreEnabled)
        {
            _state[actAt] = p.Act == ScAct.Tws ? WithNibble(_state[actAt], actVal) : actVal;
        }
        if (onAt is { } oa)
        {
            _state[oa] = p.En == ScEn.Tws ? WithNibble(_state[oa], (byte)(on ? 1 : 0)) : (byte)(on ? 1 : 0);
        }
    }

    private byte Nibble(byte b) => _tws ? (byte)(b & 0x0F) : (byte)(b >> 4);
    private byte WithNibble(byte b, byte v) => _tws ? (byte)((b & 0xF0) | (v & 0x0F)) : (byte)((b & 0x0F) | (v << 4));

    private ushort GetEqPresetId() =>
        FindField("eq") is var (at, _) ? BinaryPrimitives.ReadUInt16LittleEndian(_state.AsSpan(at, 2)) : (ushort)0;

    private short[] GetEqBands(ScEq eq)
    {
        if (eq.PresetOnly) return _eqBands;
        if (FindField("eq") is not var (at, _)) return new short[8];
        var res = new short[8];
        for (int i = 0; i < 8; i++)
        {
            byte b = _state[at + 2 + i];
            res[i] = eq.WholeDb ? (short)((b - 12) * 10) : (short)(b + EqMin);
        }
        return res;
    }

    private static byte EncodeEqByte(bool wholeDb, short v) => wholeDb
        ? (byte)(Math.Clamp((int)Math.Round(v / 10.0), -12, 12) + 12)
        : (byte)(Math.Clamp(v, EqMin, EqMax) - EqMin);

    private static short[] ApplyDrc(short[] v)
    {
        const double s = 0.85, l = 0.95;
        double[,] c =
        {
            { 1.26, -0.71 * s, 0.177, -0.0494, 0.0345, -0.0197, 0.0075, -0.00217 },
            { -0.71 * s, 1.73 * l, 0.0, 0.204, -0.068, 0.045, -0.0235, 0.0075 },
            { 0.177, -0.81 * s, 1.73 * l, -0.81 * s, 0.208, -0.07, 0.045, -0.0197 },
            { -0.0494, 0.204, 0.0, 1.73 * l, -0.82 * s, 0.208, -0.068, 0.0345 },
            { 0.0345, -0.068, 0.208, -0.82 * s, 1.73 * l, 0.0, 0.204, -0.0494 },
            { -0.0197, 0.045, -0.07, 0.208, -0.81 * s, 1.73 * l, -0.81 * s, 0.177 },
            { 0.0075, -0.0235, 0.045, -0.068, 0.204, 0.0, 1.83 * l, -0.71 * s },
            { -0.00217, 0.0075, -0.0197, 0.0345, -0.0494, 0.177, -0.71 * s, 1.5 }
        };
        double[] a = Enumerable.Range(0, 8).Select(i => i < v.Length ? v[i] / 10.0 : 0.0).ToArray();
        double lows = a[2] * 0.81 * s, highs = a[5] * 0.81 * s;
        var outArr = new short[v.Length];
        for (int band = 0; band < v.Length; band++)
        {
            if (band >= 8) { outArr[band] = band == 9 ? (short)-120 : (short)0; continue; }
            double sum = 0;
            for (int i = 0; i < 8; i++)
            {
                if ((band == 1 || band == 3) && i == 2) sum -= lows;
                else if ((band == 4 || band == 6) && i == 5) sum -= highs;
                else sum += a[i] * c[band, i];
            }
            outArr[band] = (short)Math.Round(sum);
        }
        return outArr;
    }

    private (int Offset, int Len)? FindField(string key)
    {
        int idx = _at.FindIndex(x => x.Key == key);
        return idx < 0 ? null : (_at[idx].Offset, _at[idx].Len);
    }

    private byte? GetKeyByte(string key) =>
        FindField(key) is var (at, _) ? _state[at] : (key == "ldac" ? _ldac : null);

    private ScModeField? GetModeField(string key) =>
        _model?.Modes?.Fields.FirstOrDefault(f => f.Key == key);

    private byte? GetModeValue(string key)
    {
        if (GetModeField(key) is not { } f || FindField("modes") is not var (at, _)) return null;
        byte b = _state[at + f.At];
        return f.Kind switch
        {
            ScModeKind.Byte => b,
            ScModeKind.Hi => (byte)(b >> 4),
            ScModeKind.Lo => (byte)(b & 0x0F),
            ScModeKind.Bit0 => (byte)(b & 1),
            ScModeKind.Bit1 => (byte)((b >> 1) & 1),
            ScModeKind.SliderAnc => b is >= 1 and <= 5 ? (byte)(6 - b) : null,
            ScModeKind.SliderTransparency => b is >= 7 and <= 11 ? (byte)(b - 6) : null,
            _ => null
        };
    }

    private static BatteryLevel MakeLevel(byte raw, ScScale s, bool charging) =>
        new((byte)Math.Min(s.Max, raw + s.Offset), s.Max, charging);

    private static (byte Total, byte Index, List<DualDeviceDto> List)? ParseDevices(byte[] b)
    {
        if (b.Length < 2) return null;
        byte total = b[0], index = b[1];
        int pos = 2;
        var list = new List<DualDeviceDto>();
        while (pos + 8 <= b.Length)
        {
            int n = Math.Min(Math.Max(0, b[pos] - 8), b.Length - pos - 8);
            string mac = string.Join(":", b[(pos + 2)..(pos + 8)].Select(x => $"{x:X2}"));
            byte[] nameSpan = b[(pos + 8)..(pos + 8 + n)];
            int z = Array.IndexOf(nameSpan, (byte)0);
            string name = Encoding.UTF8.GetString(z >= 0 ? nameSpan[..z] : nameSpan);
            list.Add(new DualDeviceDto { Id = mac, Name = name, Connected = b[pos + 1] != 0 });
            pos += 8 + n;
        }
        return (total, index, list);
    }

    private static string FormatSettingName(string key) => key switch
    {
        "touchTone" => "Touch tone",
        "wearDetection" => "Wear detection",
        "autoPlay" => "Auto play/pause",
        "wearingTone" => "Wearing tone",
        "lowBattery" => "Low battery tone",
        "touchLock" => "Touch lock",
        "surround" => "3D Surround sound",
        "leak" => "Sound leakage compensation",
        "voicePrompt" => "Voice prompt",
        "ldac" => "LDAC high-quality audio",
        "gaming" => "Gaming mode",
        "buttonsOff" => "Touch controls",
        _ => key
    };

    private void Send(byte[] cmd, byte[] body) =>
        _out.Add(new DriverEffect.Send(SoundcorePacketCodec.Encode(cmd, body, checksum: true)));

    private IReadOnlyList<DriverEffect> Flush()
    {
        if (_out.Count == 0) return [];
        DriverEffect[] copy = [.. _out];
        _out.Clear();
        return copy;
    }
}
