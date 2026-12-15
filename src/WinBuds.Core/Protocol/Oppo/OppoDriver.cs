using System.Buffers.Binary;
using System.Text.Json;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;

namespace WinBuds.Core.Protocol.Oppo;

public sealed class OppoDriver : IBudsDriver
{
    public const ulong BatteryPollMs = 5 * 60_000;
    private const ulong EngineTickMs = 500;

    private enum LinkPhase { Off, Init, Run }

    private abstract record Step
    {
        public sealed record Tx(ushort Cmd, byte? Seq, byte[] Payload) : Step;
        public sealed record Write(ushort Cmd, byte[] Payload, PendingKind Kind) : Step;
        public sealed record Wait(ulong Ms) : Step;
        public sealed record RunAction(Func<List<Step>> Fn) : Step;
        public sealed record ReadyStep() : Step;
    }

    private abstract record PendingKind(byte Key)
    {
        public sealed record Feature(byte Id, bool On) : PendingKind(Id);
        public sealed record Eq(byte Id) : PendingKind(0);
        public sealed record EqSave(OppoEqPreset Preset) : PendingKind(0);
        public sealed record Bass(sbyte Level, byte Band) : PendingKind(Band);
    }

    private readonly FeatureSync _engine = new();
    private readonly Dictionary<byte, uint> _wireSeq = [];
    private readonly HashSet<byte> _busyKeys = [];
    private readonly List<DriverEffect> _out = [];
    private readonly LinkedList<Step> _steps = [];
    private readonly List<(ushort Cmd, byte Seq, PendingKind Pending)> _acks = [];

    private OppoFramer _framer = new();
    private LinkPhase _phase = LinkPhase.Off;
    private ulong _nowMs;
    private ulong _lastTickMs;
    private ulong? _waitUntilMs;
    private ulong? _pollAtMs;
    private ulong? _ancDeadlineMs;
    private uint _ancDue;
    private uint _ancReads;
    private byte _seq;

    private JsonElement? _detectedModel;
    private JsonElement? _activeModel;
    private string? _productId;
    private string? _manualModelId;
    private string? _firmware;
    private Caps _caps = new();
    private byte[]? _offered;
    private AncModes _modes = new();
    private string? _ancLevel;
    private string? _ancLevelPending;
    private string? _anc;
    private string? _ancPending;
    private bool? _lowLatency;
    private readonly BatteryLevel?[] _battery = [null, null, null];
    private readonly WearState[] _wear = [WearState.Unknown, WearState.Unknown];
    private byte? _savedCaseLevel;
    private string? _lastBatteryDeviceName;
    private BatteryLevel?[]? _lastBatteryValues;

    private byte? _eqCurrent;
    private List<OppoEqPreset> _eqCustom = [];
    private bool? _bassOn;
    private sbyte? _bassLevel;
    private readonly sbyte?[] _bassBands = [null, null, null];
    private readonly Dictionary<byte, byte> _features = [];
    private bool _featuresRead;
    private bool _findingBuds;
    private List<OppoPairedDevice> _devices = [];
    private byte[]? _preferredMac;
    private List<byte[]>? _keyFn;
    private readonly Dictionary<byte, uint> _holdMasks = [];
    private byte? _alertVolume;
    private readonly Queue<IpcCommand> _deferredInitCommands = new();

    public BrandId Brand => BrandId.Oppo;
    public CommonState Common { get; private set; } = new();

    public void ConfigureSavedCaseLevel(byte? level, string? manualModelId = null)
    {
        _savedCaseLevel = level is > 0 ? level : null;
        _manualModelId = manualModelId;
    }

    public ulong? NextWakeMs
    {
        get
        {
            ulong? min = null;
            void Consider(ulong? v)
            {
                if (v is { } val && (min is null || val < min.Value)) min = val;
            }

            if (_engine.IsActive) Consider(_lastTickMs + EngineTickMs);
            if (_waitUntilMs is not null) Consider(_waitUntilMs);
            else if (_steps.Count > 0) Consider(_nowMs);
            if (_phase == LinkPhase.Run) Consider(_pollAtMs);
            Consider(_ancDeadlineMs);
            return min;
        }
    }

    public IReadOnlyList<DriverEffect> OnConnected(ulong nowMs, string deviceName)
    {
        _nowMs = nowMs;
        _lastTickMs = nowMs;
        _framer = new OppoFramer();
        _seq = 0;
        _ancLevel = null;
        _ancLevelPending = null;
        _anc = null;
        _ancPending = null;
        _ancDue = 0;
        _ancReads = 0;
        _ancDeadlineMs = null;
        _acks.Clear();
        _steps.Clear();
        _waitUntilMs = null;
        _pollAtMs = null;
        _wireSeq.Clear();
        _features.Clear();
        _featuresRead = false;
        _caps = new Caps();
        _offered = null;
        _firmware = null;
        _lowLatency = null;
        _findingBuds = false;
        _devices = [];
        _keyFn = null;
        _holdMasks.Clear();
        _alertVolume = null;
        _deferredInitCommands.Clear();

        if (_lastBatteryDeviceName == deviceName && _lastBatteryValues is not null)
        {
            Array.Copy(_lastBatteryValues, _battery, 3);
        }
        else
        {
            Array.Fill(_battery, null);
            if (_savedCaseLevel is { } savedCase)
            {
                _battery[2] = new BatteryLevel(savedCase, 100, false);
            }
        }
        Array.Fill(_wear, WearState.Unknown);

        _detectedModel = ModelCatalog.FindModel(null, deviceName);
        PickModel();

        _phase = LinkPhase.Init;
        ExecEngine(_engine.Reconnect(nowMs));

        Common = BuildCommon(deviceName);
        _out.Add(new DriverEffect.StateChanged());

        _steps.AddLast(new Step.Wait(300));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdHandshake, null, []));
        _steps.AddLast(new Step.Wait(200));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryProductId, null, []));
        _steps.AddLast(new Step.Wait(200));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryBroadcast, null, []));
        _steps.AddLast(new Step.Wait(200));
        _steps.AddLast(new Step.RunAction(BuildInitReads));

        Drive();
        return FlushEffects();
    }

    public IReadOnlyList<DriverEffect> OnBytes(ulong nowMs, uint unixSeconds, ReadOnlySpan<byte> bytes)
    {
        _nowMs = nowMs;
        bool changed = false;
        foreach (byte[] rawFrame in _framer.Push(bytes))
        {
            if (OppoProtocol.CmdOf(rawFrame) == OppoTypes.CmdBatchReply)
            {
                foreach (byte[] part in OppoProtocol.Unbatch(rawFrame))
                {
                    changed |= HandleFrame(part, unixSeconds);
                }
            }
            else
            {
                changed |= HandleFrame(rawFrame, unixSeconds);
            }
        }

        if (_framer.Discarded.Count > 0)
        {
            _framer.Discarded.Clear();
        }

        if (changed)
        {
            Common = BuildCommon(Common.Name);
            _out.Add(new DriverEffect.StateChanged());
        }

        Drive();
        return FlushEffects();
    }

    public IReadOnlyList<DriverEffect> OnTick(ulong nowMs)
    {
        _nowMs = nowMs;
        bool changed = false;

        if (_ancDeadlineMs is { } ancDl && nowMs >= ancDl)
        {
            SettleAnc();
            changed = true;
        }

        if (_engine.IsActive && nowMs - _lastTickMs >= EngineTickMs)
        {
            _lastTickMs = nowMs;
            changed |= ExecEngine(_engine.Tick(nowMs));
        }

        if (_phase == LinkPhase.Run && _pollAtMs is { } pollAt && nowMs >= pollAt)
        {
            _pollAtMs = nowMs + BatteryPollMs;
            if (_caps.Supports(OppoTypes.CmdQueryBattery))
            {
                _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryBattery, null, []));
            }
        }

        if (changed)
        {
            Common = BuildCommon(Common.Name);
            _out.Add(new DriverEffect.StateChanged());
        }

        Drive();
        return FlushEffects();
    }

    public IReadOnlyList<DriverEffect> OnDisconnected(ulong nowMs)
    {
        _nowMs = nowMs;
        if (_phase != LinkPhase.Off)
        {
            _lastBatteryDeviceName = Common.Name;
            _lastBatteryValues = (BatteryLevel?[])_battery.Clone();
            ExecEngine(_engine.Disconnect(nowMs));
        }

        _phase = LinkPhase.Off;
        SettleAnc();
        _steps.Clear();
        _waitUntilMs = null;
        _pollAtMs = null;
        _findingBuds = false;
        Common = BuildCommon(Common.Name);
        _out.Add(new DriverEffect.StateChanged());
        return FlushEffects();
    }

    public void ApplyCaseStandIn(byte level)
    {
        if (level == 0) return;
        _savedCaseLevel = level;
        _battery[2] = new BatteryLevel(level, 100, false);
        Common = BuildCommon(Common.Name);
    }

    public IReadOnlyList<DriverEffect> ExecuteCommand(ulong nowMs, IpcCommand cmd)
    {
        _nowMs = nowMs;
        if (_phase == LinkPhase.Off) return [];
        if (_phase == LinkPhase.Init && cmd.Action != "model_pick")
        {
            _deferredInitCommands.Enqueue(cmd);
            return [];
        }

        ApplyCommand(cmd);
        Drive();
        return FlushEffects();
    }

    private void ApplyCommand(IpcCommand cmd)
    {
        switch (cmd.Action)
        {
            case "anc" when cmd.StringValue is { } mode:
                QueueAnc(mode);
                break;

            case "low_latency" when cmd.BoolValue is { } llOn:
                QueueLowLatency(llOn);
                break;

            case "feature" when cmd.Key is { } fKey && cmd.BoolValue is { } fOn:
                QueueFeatureByKey(fKey, fOn);
                break;

            case "eq_builtin" when cmd.IntValue is { } presetId:
                if (_eqCustom.FirstOrDefault(x => x.Id == (byte)presetId) is { } matchedCustom)
                {
                    OppoEqPreset selectedCustom = matchedCustom with { Selected = true };
                    QueueEqWrite(new Step.Write(OppoTypes.CmdSaveCustomEq, selectedCustom.Encode(OppoTypes.EqSave), new PendingKind.EqSave(selectedCustom)));
                }
                else
                {
                    QueueEqWrite(new Step.Write(OppoTypes.CmdSetEq, [(byte)presetId], new PendingKind.Eq((byte)presetId)));
                }
                break;

            case "eq_save" when cmd.IntValue is { } saveId && cmd.DoubleValues is { } bands:
                SaveCustomEq(saveId, cmd.StringValue, bands);
                break;

            case "eq_create":
                CreateCustomEq(cmd.StringValue ?? "Custom");
                break;

            case "eq_delete" when cmd.IntValue is { } delId:
                DeleteCustomEq(delId);
                break;

            case "bass_wave" when cmd.BoolValue is { } bwOn:
                _steps.AddLast(new Step.Write(OppoTypes.CmdSetFeature, [OppoTypes.FeatureBassWave, (byte)(bwOn ? 1 : 0)], new PendingKind.Feature(OppoTypes.FeatureBassWave, bwOn)));
                _steps.AddLast(new Step.Wait(250));
                _steps.AddLast(StatusReadStep());
                break;

            case "bass_level" when cmd.IntValue is { } bassLvl:
                byte band = (byte)Math.Clamp(cmd.SecondaryIntValue ?? 0, 0, 3);
                sbyte sLvl = (sbyte)Math.Clamp(bassLvl, -6, 6);
                byte[] bp = band > 0 ? [0xFB, 0x05, unchecked((byte)sLvl), band] : [0xFB, 0x05, unchecked((byte)sLvl)];
                QueueEqWrite(new Step.Write(OppoTypes.CmdSetBassWave, bp, new PendingKind.Bass(sLvl, band)));
                break;

            case "find_buds" when cmd.BoolValue is { } findOn:
                _findingBuds = findOn;
                _steps.AddLast(new Step.Tx(OppoTypes.CmdFindBuds, null, [(byte)(findOn ? 1 : 0)]));
                Common = BuildCommon(Common.Name);
                _out.Add(new DriverEffect.StateChanged());
                break;

            case "gesture" when cmd.IntValue is { } gKind && cmd.SecondaryIntValue is { } actionId:
                SetGesture(cmd.Key ?? "left", cmd.StringValue, gKind, actionId);
                break;

            case "alert_volume" when cmd.IntValue is { } vol:
                byte clampedVol = (byte)Math.Clamp(vol, 1, 10);
                _steps.AddLast(new Step.Tx(OppoTypes.CmdSetAlertVolume, null, [clampedVol]));
                if (_caps.Supports(OppoTypes.CmdQueryAlertVolume))
                {
                    _steps.AddLast(new Step.Wait(250));
                    _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryAlertVolume, null, []));
                }
                break;

            case "dual_toggle" when cmd.BoolValue is { } dualOn:
                _steps.AddLast(new Step.Write(OppoTypes.CmdSetFeature, [OppoTypes.FeatureDual, (byte)(dualOn ? 1 : 0)], new PendingKind.Feature(OppoTypes.FeatureDual, dualOn)));
                _steps.AddLast(new Step.Wait(250));
                _steps.AddLast(StatusReadStep());
                _steps.AddLast(new Step.Wait(250));
                _steps.AddLast(new Step.Tx(OppoTypes.CmdDualFollowup, null, [0x08, 0x00, (byte)(dualOn ? 0 : 1)]));
                break;

            case "dual_priority":
                ExecuteDualPriority(cmd.Address);
                break;

            case "dual_device" when cmd.Address is { } macHex && cmd.StringValue is { } opStr:
                ExecuteDualDeviceAction(macHex, opStr);
                break;

            case "model_pick":
                _manualModelId = cmd.StringValue;
                PickModel();
                Common = BuildCommon(Common.Name);
                _out.Add(new DriverEffect.StateChanged());
                break;
        }
    }

    public OppoUiState GetUiState()
    {
        HashSet<string> rows = Common.Features;
        var profile = new ModelProfile(_activeModel);
        ushort[] freqs = profile.CustomEqBands() is { } freqArr
            ? freqArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => (ushort)x.GetUInt32()).ToArray()
            : OppoTypes.DefaultEqFreqs;

        var presets = new List<EqPresetDto>();
        foreach ((byte id, string key) in BuildEqBuiltins())
        {
            presets.Add(new EqPresetDto { Id = id, Name = OppoTypes.EqPresetDisplayName(key), IsCustom = false });
        }
        foreach (OppoEqPreset c in _eqCustom)
        {
            presets.Add(new EqPresetDto
            {
                Id = c.Id,
                Name = c.Name,
                IsCustom = true,
                Bands = c.Gains.Select(g => (double)g).ToList()
            });
        }

        byte? selectedEq = _eqCustom.FirstOrDefault(x => x.Selected)?.Id ?? _eqCurrent;

        var toggles = new List<ToggleRowDto>();
        foreach ((byte id, string key) in RowRules.SwitchRows)
        {
            if (id is OppoTypes.FeatureWear or OppoTypes.FeatureGameMode or OppoTypes.FeatureGameModeMain
                or OppoTypes.FeatureDual or OppoTypes.FeatureBassWave or OppoTypes.FeatureWindNoise)
                continue;
            if (!rows.Contains(key)) continue;
            string? title = OppoTypes.FeatureDisplayName(id);
            if (title is null) continue;
            bool val = _features.TryGetValue(id, out byte raw) && raw != 0;
            toggles.Add(new ToggleRowDto { Key = key, Title = title, Value = val, Busy = _busyKeys.Contains(id) });
        }

        return new OppoUiState
        {
            ModelName = string.IsNullOrEmpty(profile.Name) ? Common.Name : profile.Name,
            Firmware = _firmware,
            SupportsLowLatency = rows.Contains(RowRules.Game),
            SupportsWearDetection = rows.Contains(RowRules.Wear),
            WearDetection = _features.TryGetValue(OppoTypes.FeatureWear, out byte wearVal) && wearVal != 0,
            SupportsFindBuds = rows.Contains(RowRules.Find),
            FindingBuds = _findingBuds,
            SupportsWindNoise = rows.Contains(RowRules.Wind),
            WindNoise = _features.TryGetValue(OppoTypes.FeatureWindNoise, out byte windVal) && windVal != 0,
            SupportsDualConnection = rows.Contains(RowRules.Dual),
            DualConnection = _features.TryGetValue(OppoTypes.FeatureDual, out byte dualVal) && dualVal != 0,
            EqSelectedPreset = selectedEq,
            EqPresets = presets,
            EqBandFreqs = freqs.Select(f => (double)f).ToList(),
            SupportsCustomEq = rows.Contains(RowRules.EqCustom),
            SupportsBassWave = rows.Contains(RowRules.BassWave) || rows.Contains(RowRules.BassBands),
            BassWaveOn = _bassOn ?? (_features.TryGetValue(OppoTypes.FeatureBassWave, out byte bw) && bw != 0),
            BassLevel = _bassLevel ?? 0,
            SupportsAlertVolume = rows.Contains(RowRules.AlertVolume),
            AlertVolume = _alertVolume,
            CanSetDualPriority = _caps.Supports(OppoTypes.CmdQueryPreferred),
            Gestures = BuildGestureRows(),
            ExtraToggles = toggles,
            DualDevices = _devices.Select(d => new DualDeviceDto
            {
                Id = d.MacString,
                Name = d.Name,
                Connected = d.Connected,
                Priority = _preferredMac is not null && d.Mac.SequenceEqual(_preferredMac)
            }).ToList(),
            CanManageDualDevices = rows.Contains(RowRules.DualManage),
            CanForgetDualDevices = rows.Contains(RowRules.DualForget),
            BusyKeys = [.. _busyKeys]
        };
    }

    private List<Step> BuildInitReads()
    {
        var st = new List<Step>();
        var ids = new List<byte> { 1, 2, 3 };
        if (_caps.Supports(OppoTypes.CmdFitTest)) ids.Add(0x04);
        if (_caps.Supports(OppoTypes.CmdGoldenDetect)) ids.Add(0x08);
        if (_caps.Supports(OppoTypes.CmdPersonalNoise)) ids.Add(0x0B);
        if (_offered is not null) ids.RemoveAll(id => !_offered.Contains(id));

        if (ids.Count > 0)
        {
            if (_caps.Supports(OppoTypes.CmdRegisterNotify))
                st.Add(new Step.Tx(OppoTypes.CmdRegisterNotify, null, [(byte)ids.Count, .. ids]));
            else
                foreach (byte id in ids) st.Add(new Step.Tx(OppoTypes.CmdRegisterOne, null, [id]));
        }

        var queries = new List<(ushort Cmd, byte? Seq, byte[] Payload)>
        {
            (OppoTypes.CmdQueryStatus, 0x00, BuildStatusQueryPayload()),
            (OppoTypes.CmdQueryAnc, null, [1, 1])
        };
        if (_modes.Supports("ANC-Smart")) queries.Add((OppoTypes.CmdQueryAnc, null, [4, 1]));
        queries.Add((OppoTypes.CmdQueryBattery, 0xF0, []));
        queries.Add((OppoTypes.CmdQueryWearing, 0xF2, []));
        queries.Add((OppoTypes.CmdQueryKeyFunction, null, new ModelProfile(_activeModel).GestureQuery()));
        foreach (byte t in new ModelProfile(_activeModel).HoldTypes())
        {
            queries.Add((OppoTypes.CmdQueryAnc, null, [2, t]));
        }
        queries.Add((OppoTypes.CmdQueryFirmware, null, []));
        queries.Add((OppoTypes.CmdQueryDevices, null, []));
        queries.Add((OppoTypes.CmdQueryEq, null, []));
        queries.Add((OppoTypes.CmdQueryEqAll, null, []));
        queries.Add((OppoTypes.CmdQueryBassWave, null, []));
        queries.Add((OppoTypes.CmdQueryBassBands, null, []));
        queries.Add((OppoTypes.CmdQueryAlertVolume, null, []));
        queries.Add((OppoTypes.CmdQueryPreferred, null, [2]));

        bool batch = _caps.Supports(OppoTypes.CmdBatch);
        var batchItems = new List<(ushort Cmd, byte[] Payload)>();
        foreach ((ushort c, byte? sq, byte[] pl) in queries)
        {
            if (!_caps.Supports(c)) continue;
            if (batch) batchItems.Add((c, pl));
            else
            {
                st.Add(new Step.Wait(150));
                st.Add(new Step.Tx(c, sq, pl));
            }
        }

        if (batchItems.Count > 0)
        {
            var b = new List<byte> { (byte)batchItems.Count };
            foreach ((ushort c, byte[] pl) in batchItems)
            {
                b.Add((byte)(c & 0xFF));
                b.Add((byte)(c >> 8));
                b.Add((byte)(pl.Length & 0xFF));
                b.Add((byte)(pl.Length >> 8));
                b.AddRange(pl);
            }
            st.Add(new Step.Wait(150));
            st.Add(new Step.Tx(OppoTypes.CmdBatch, null, [.. b]));
        }

        st.Add(new Step.ReadyStep());
        return st;
    }

    private void Drive()
    {
        if (_phase == LinkPhase.Off) return;
        while (true)
        {
            if (_waitUntilMs is { } until)
            {
                if (_nowMs < until) return;
                _waitUntilMs = null;
            }
            if (_steps.Count == 0) return;

            Step step = _steps.First!.Value;
            _steps.RemoveFirst();

            switch (step)
            {
                case Step.Tx tx:
                    SendPacket(tx.Cmd, tx.Seq, tx.Payload);
                    break;
                case Step.Write wr:
                {
                    byte seq = SendPacket(wr.Cmd, null, wr.Payload);
                    _acks.RemoveAll(a => a.Cmd == wr.Cmd && a.Pending.Key == wr.Kind.Key);
                    if (_acks.Count > 16) _acks.RemoveAt(0);
                    _acks.Add((wr.Cmd, seq, wr.Kind));
                    break;
                }
                case Step.Wait w when w.Ms > 0:
                    _waitUntilMs = _nowMs + w.Ms;
                    break;
                case Step.RunAction ra:
                {
                    List<Step> next = ra.Fn();
                    for (int i = next.Count - 1; i >= 0; i--) _steps.AddFirst(next[i]);
                    break;
                }
                case Step.ReadyStep:
                    _phase = LinkPhase.Run;
                    _pollAtMs = _nowMs + BatteryPollMs;
                    _out.Add(new DriverEffect.Ready());
                    while (_deferredInitCommands.Count > 0)
                    {
                        ApplyCommand(_deferredInitCommands.Dequeue());
                    }
                    break;
            }
        }
    }

    private byte SendPacket(ushort cmd, byte? fixedSeq, byte[] payload)
    {
        byte seq = fixedSeq ?? (_seq = _seq >= 0xBF ? (byte)0x01 : (byte)(_seq + 1));
        byte[] pkt = OppoProtocol.BuildPacket(cmd, seq, payload);
        _out.Add(new DriverEffect.Send(pkt));
        return seq;
    }

    private bool HandleFrame(byte[] pkt, uint unixSeconds)
    {
        bool changed = false;
        ushort cmd = OppoProtocol.CmdOf(pkt);
        byte seq = OppoProtocol.SeqOf(pkt);
        ReadOnlySpan<byte> payload = OppoProtocol.PayloadOf(pkt);
        OppoEvent? ev = OppoProtocol.Decode(pkt);

        bool ancReply = cmd == (OppoTypes.CmdSetAnc | 0x8000);
        if (ancReply && _ancDue > 0)
        {
            if (payload.Length > 0 && payload[0] == 0)
            {
                if (_ancLevelPending is not null) _ancLevel = _ancLevelPending;
                _ancLevelPending = null;
            }
            else
            {
                _ancLevelPending = null;
            }
        }
        else if (ev is OppoEvent.AncRaw rawPush && cmd == OppoTypes.EvtPush && _modes.IsNc(rawPush.Raw))
        {
            if (_ancLevelPending is not null) _ancLevel = _ancLevelPending;
            _ancLevelPending = null;
        }

        if (OppoProtocol.AnswerFor(pkt, unixSeconds) is { } reply)
        {
            SendPacket(reply.Cmd, seq, reply.Payload);
        }

        bool refused = ancReply && payload.Length > 0 && payload[0] != 0;
        if (ancReply && _ancDue > 0)
        {
            _ancDue--;
            _ancReads++;
            _ancDeadlineMs = _nowMs + FeatureSync.AckMs;
            SendPacket(OppoTypes.CmdQueryAnc, null, [1, 1]);
        }
        else if (refused)
        {
            _ancReads++;
            _ancDeadlineMs = _nowMs + FeatureSync.AckMs;
            SendPacket(OppoTypes.CmdQueryAnc, null, [1, 1]);
            if (_ancPending is not null)
            {
                _ancPending = null;
                changed = true;
            }
            if (payload[0] == 0x0E)
            {
                _out.Add(new DriverEffect.NoticeMessage("Noise Control", "Put at least one earbud in your ear to change ANC.", true));
            }
        }

        if ((cmd & 0xFF00) == 0x8400)
        {
            byte status = payload.Length > 0 ? payload[0] : (byte)0xFF;
            changed |= ApplyWriteAck((ushort)(cmd & 0x7FFF), seq, status);
        }

        if (cmd == (OppoTypes.CmdSetFeature | 0x8000))
        {
            byte status = payload.Length > 0 ? payload[0] : (byte)0;
            if (TakeEngineSeq(seq) is { } engSeq)
            {
                changed |= ExecEngine(_engine.Ack(engSeq, status, _nowMs));
            }
        }

        if (cmd == OppoTypes.EvtPush && ev is OppoEvent.Wear wEvt)
        {
            bool z1 = wEvt.Parts.Any(x => x.Part == 1 && x.Status == 0);
            bool z2 = wEvt.Parts.Any(x => x.Part == 2 && x.Status == 0);
            bool z3 = wEvt.Parts.Any(x => x.Part == 3 && x.Status == 0);
            if (z1 && z2 && z3)
            {
                if (_caps.Supports(OppoTypes.CmdQueryBattery))
                {
                    SendPacket(OppoTypes.CmdQueryBattery, null, []);
                }
                _out.Add(new DriverEffect.LidClose());
            }
        }

        switch (ev)
        {
            case OppoEvent.Features fEvt:
                uint? rSeq = TakeEngineSeq(seq);
                changed |= ExecEngine(_engine.Report(fEvt.Items, rSeq, _nowMs, push: false));
                break;
            case OppoEvent.FeaturePush fpEvt:
                changed |= ExecEngine(_engine.Report(fpEvt.Items, null, _nowMs, push: true));
                break;
            case OppoEvent.GameMode gmEvt when OppoTypes.ParseGameOn(gmEvt.Payload, _productId) is { } gmOn:
                byte gKey = _caps.GameModeId;
                changed |= ExecEngine(_engine.Report([(gKey, (byte)(gmOn ? 1 : 0))], null, _nowMs, push: true));
                break;
        }

        if (cmd == (OppoTypes.CmdQueryAnc | 0x8000) && ev is OppoEvent.AncRaw && _ancReads > 0)
        {
            _ancReads--;
        }

        if (ev is not null)
        {
            changed |= ApplyEvent(ev);
        }

        if (_ancPending is not null && _ancDue == 0 && _ancReads == 0)
        {
            SettleAnc();
            changed = true;
        }

        return changed;
    }

    private bool ApplyEvent(OppoEvent ev)
    {
        switch (ev)
        {
            case OppoEvent.CapsEvent c:
                _caps = c.Caps;
                return true;

            case OppoEvent.ProductId pid:
                _productId = pid.Id;
                _detectedModel = ModelCatalog.FindModel(pid.Id, Common.Name);
                PickModel();
                return true;

            case OppoEvent.Firmware fw:
                _firmware = fw.Version;
                return true;

            case OppoEvent.Offered off:
                _offered = off.Codes;
                return false;

            case OppoEvent.EqCurrent eq:
                _eqCurrent = eq.Id;
                return true;

            case OppoEvent.EqCustom eqList:
                _eqCustom = eqList.Presets;
                return true;

            case OppoEvent.BassLevel bl:
                _bassLevel = bl.Level;
                return true;

            case OppoEvent.BassBands bb:
                foreach ((byte band, sbyte level) in bb.Bands)
                {
                    if (band is >= 1 and <= 3) _bassBands[band - 1] = level;
                }
                return true;

            case OppoEvent.Battery bat:
                foreach ((byte part, byte level, bool charging) in bat.Cells)
                {
                    if (part is < 1 or > 3) continue;
                    if (level == 0) continue;
                    _battery[part - 1] = new BatteryLevel(level, 100, charging);
                    if (part == 3 && _savedCaseLevel != level)
                    {
                        _savedCaseLevel = level;
                        _out.Add(new DriverEffect.SaveSetting("case_level", level.ToString()));
                    }
                }
                return true;

            case OppoEvent.Wear wear:
                foreach ((byte part, byte st) in wear.Parts)
                {
                    if (part is 1 or 2)
                    {
                        _wear[part - 1] = st switch
                        {
                            2 or 3 or 7 => WearState.InEar,
                            0 or 4 => WearState.InCase,
                            1 or 5 => WearState.Out,
                            _ => WearState.Unknown
                        };
                    }
                }
                return true;

            case OppoEvent.AncRaw ancRaw:
                if (_modes.ModeForRaw(ancRaw.Raw, _ancLevel) is { } mode)
                {
                    _anc = mode;
                    return true;
                }
                return false;

            case OppoEvent.GameMode gm when OppoTypes.ParseGameOn(gm.Payload, _productId) is { } on:
                _lowLatency = on;
                return true;

            case OppoEvent.Devices devs:
                _devices = devs.List;
                return true;

            case OppoEvent.Preferred pref:
                _preferredMac = pref.Mac;
                return true;

            case OppoEvent.KeyFunctions kf:
                _keyFn = kf.Table;
                return true;

            case OppoEvent.HoldMask hm:
                _holdMasks[hm.Kind] = hm.Mask;
                return true;

            case OppoEvent.AlertVolume av:
                _alertVolume = av.Level;
                return true;

            case OppoEvent.Features feats:
                _featuresRead = true;
                List<byte> asked = RowRules.AskIds(_activeModel);
                ApplyFeaturePairs(feats.Items.Where(x => asked.Contains(x.Id)));
                return true;

            case OppoEvent.FeaturePush push:
                ApplyFeaturePairs(push.Items);
                return true;
        }
        return false;
    }

    private void ApplyFeaturePairs(IEnumerable<(byte Id, byte Value)> items)
    {
        byte gameId = GetGameFeatureId();
        foreach ((byte id, byte v) in items)
        {
            _features[id] = v;
            if (id == gameId) _lowLatency = v != 0;
            if (id == OppoTypes.FeatureBassWave) _bassOn = v != 0;
        }
    }

    private bool ApplyWriteAck(ushort cmd, byte seq, byte status)
    {
        int idx = _acks.FindIndex(a => a.Cmd == cmd && a.Seq == seq);
        if (idx < 0 && new ModelProfile(_activeModel).Seqless)
        {
            idx = _acks.FindIndex(a => a.Cmd == cmd);
        }
        if (idx < 0) return false;

        PendingKind p = _acks[idx].Pending;
        _acks.RemoveAt(idx);
        if (status != 0)
        {
            if (p is PendingKind.Feature f)
            {
                string fname = OppoTypes.FeatureDisplayName(f.Id) ?? $"Setting 0x{f.Id:X2}";
                string fmsg = status == 1
                    ? $"{fname} is not supported on this device."
                    : $"{fname} could not be changed right now.";
                _out.Add(new DriverEffect.NoticeMessage(fname, fmsg, true));
                return true;
            }
            return false;
        }

        switch (p)
        {
            case PendingKind.Feature f:
                _features[f.Id] = (byte)(f.On ? 1 : 0);
                if (f.Id == OppoTypes.FeatureBassWave) _bassOn = f.On;
                return true;
            case PendingKind.Eq e:
                _eqCurrent = e.Id;
                return true;
            case PendingKind.EqSave es:
                _eqCurrent = es.Preset.Id;
                int eIdx = _eqCustom.FindIndex(x => x.Id == es.Preset.Id);
                if (eIdx >= 0) _eqCustom[eIdx] = es.Preset;
                return true;
            case PendingKind.Bass b when b.Band == 0:
                _bassLevel = b.Level;
                return true;
            case PendingKind.Bass b when b.Band is >= 1 and <= 3:
                _bassBands[b.Band - 1] = b.Level;
                return true;
        }
        return false;
    }

    private bool ExecEngine(IReadOnlyList<FeatureSyncOut> outs)
    {
        bool changed = false;
        foreach (FeatureSyncOut o in outs)
        {
            switch (o)
            {
                case FeatureSyncOut.Send s when _phase != LinkPhase.Off:
                {
                    byte ws = WireSeq(s.Seq);
                    _wireSeq[ws] = s.Seq;
                    SendPacket(OppoTypes.CmdSetFeature, ws, [s.Id, s.Value]);
                    break;
                }
                case FeatureSyncOut.Read r when _phase != LinkPhase.Off:
                {
                    byte ws = WireSeq(r.Seq);
                    _wireSeq[ws] = r.Seq;
                    SendPacket(OppoTypes.CmdQueryStatus, ws, BuildStatusQueryPayload());
                    break;
                }
                case FeatureSyncOut.Changed c when _phase != LinkPhase.Off:
                    _features[c.Id] = c.Value;
                    if (c.Id == GetGameFeatureId()) _lowLatency = c.Value != 0;
                    changed = true;
                    break;
                case FeatureSyncOut.Busy b:
                    if (b.On) _busyKeys.Add(b.Key);
                    else _busyKeys.Remove(b.Key);
                    changed = true;
                    break;
                case FeatureSyncOut.Toast t:
                    string name = OppoTypes.FeatureDisplayName(t.Key) ?? $"Setting 0x{t.Key:X2}";
                    string msg = t.Kind switch
                    {
                        ToastKind.RefusedMissing => $"{name} is not supported on this device.",
                        ToastKind.RefusedNow => $"{name} could not be changed right now.",
                        ToastKind.NotChanged => $"{name} did not change on earbuds.",
                        ToastKind.NoAnswer => $"{name} timed out waiting for earbuds.",
                        _ => $"{name} failed."
                    };
                    _out.Add(new DriverEffect.NoticeMessage(name, msg, true));
                    changed = true;
                    break;
            }
        }
        return changed;
    }

    private uint? TakeEngineSeq(byte seq)
    {
        if (_wireSeq.Remove(seq, out uint engSeq)) return engSeq;
        if (!new ModelProfile(_activeModel).Seqless || _wireSeq.Count == 0) return null;
        KeyValuePair<byte, uint> newest = _wireSeq.MaxBy(kv => kv.Value);
        _wireSeq.Remove(newest.Key);
        return newest.Value;
    }

    private static byte WireSeq(uint seq) => (byte)(0xC0 + (seq % 0x20));

    private void PickModel()
    {
        JsonElement? manual = !string.IsNullOrEmpty(_manualModelId)
            ? ModelCatalog.FindModel(_manualModelId, null)
            : null;
        _activeModel = manual ?? _detectedModel;
        _modes = AncModes.Of(_activeModel);
    }

    private byte GetGameFeatureId() =>
        new ModelProfile(_activeModel).GameId ?? _caps.GameModeId;

    private byte[] BuildStatusQueryPayload()
    {
        List<byte> ids = RowRules.AskIds(_activeModel);
        return [(byte)ids.Count, .. ids];
    }

    private Step StatusReadStep() => new Step.Tx(OppoTypes.CmdQueryStatus, 0x00, BuildStatusQueryPayload());

    private void QueueAnc(string mode)
    {
        if (_modes.BitOf(mode) is not { } bit) return;
        if (OppoTypes.AncLevels.Contains(mode)) _ancLevelPending = mode;
        _ancDue++;
        _ancDeadlineMs = _nowMs + FeatureSync.AckMs;
        _ancPending = mode;
        byte[] p = new byte[2 + bit / 8 + 1];
        p[0] = 1;
        p[1] = 1;
        p[2 + bit / 8] = (byte)(1 << (bit % 8));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdSetAnc, null, p));
        Common = BuildCommon(Common.Name);
        _out.Add(new DriverEffect.StateChanged());
    }

    private void QueueLowLatency(bool on)
    {
        byte key = GetGameFeatureId();
        ConfirmMode confirm = new ModelProfile(_activeModel).GameConfirmRead ? ConfirmMode.Read : ConfirmMode.Push;
        var op = new FeatureSyncOperation(key, [(key, (byte)(on ? 1 : 0))], confirm);
        if (ExecEngine(_engine.Tap(op, _nowMs)))
        {
            Common = BuildCommon(Common.Name);
            _out.Add(new DriverEffect.StateChanged());
        }
    }

    private void QueueFeatureByKey(string key, bool on)
    {
        byte? id = key switch
        {
            RowRules.Wear => OppoTypes.FeatureWear,
            RowRules.Wind => OppoTypes.FeatureWindNoise,
            _ => RowRules.SwitchRows.FirstOrDefault(r => r.Key == key).Id is var match && match != 0 ? match : null
        };
        if (id is null) return;
        _steps.AddLast(new Step.Write(OppoTypes.CmdSetFeature, [id.Value, (byte)(on ? 1 : 0)], new PendingKind.Feature(id.Value, on)));
        _steps.AddLast(new Step.Wait(250));
        _steps.AddLast(StatusReadStep());
    }

    private void QueueEqWrite(Step writeStep)
    {
        while (_steps.Last is { } last && IsPendingEqStep(last.Value))
        {
            _steps.RemoveLast();
        }
        _steps.AddLast(writeStep);
        _steps.AddLast(new Step.Wait(250));
        foreach (ushort c in new[] { OppoTypes.CmdQueryEq, OppoTypes.CmdQueryEqAll, OppoTypes.CmdQueryBassWave, OppoTypes.CmdQueryBassBands })
        {
            if (!_caps.Supports(c)) continue;
            _steps.AddLast(new Step.Tx(c, null, []));
            _steps.AddLast(new Step.Wait(120));
        }
    }

    private static bool IsPendingEqStep(Step s) => s switch
    {
        Step.Write wr => wr.Cmd is OppoTypes.CmdSetEq or OppoTypes.CmdSaveCustomEq or OppoTypes.CmdSetBassWave,
        Step.Tx tx => tx.Cmd is OppoTypes.CmdSaveCustomEq or OppoTypes.CmdQueryEq or OppoTypes.CmdQueryEqAll or OppoTypes.CmdQueryBassWave or OppoTypes.CmdQueryBassBands,
        Step.Wait => true,
        _ => false
    };

    private void SaveCustomEq(int presetId, string? name, List<double> gains)
    {
        OppoEqPreset? existing = _eqCustom.FirstOrDefault(x => x.Id == presetId);
        if (existing is null) return;
        sbyte[] newGains = gains.Select(g => (sbyte)Math.Clamp((int)Math.Round(g), -6, 6)).ToArray();
        OppoEqPreset updated = existing with
        {
            Name = string.IsNullOrWhiteSpace(name) ? existing.Name : name,
            Gains = newGains,
            Selected = true
        };
        QueueEqWrite(new Step.Write(OppoTypes.CmdSaveCustomEq, updated.Encode(OppoTypes.EqSave), new PendingKind.EqSave(updated)));
    }

    private void CreateCustomEq(string name)
    {
        var profile = new ModelProfile(_activeModel);
        ushort[] freqs = profile.CustomEqBands() is { } arr
            ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => (ushort)x.GetUInt32()).ToArray()
            : OppoTypes.DefaultEqFreqs;
        var preset = OppoEqPreset.CreateNew(name, freqs);
        QueueEqWrite(new Step.Tx(OppoTypes.CmdSaveCustomEq, null, preset.Encode(OppoTypes.EqCreate)));
    }

    private void DeleteCustomEq(int presetId)
    {
        OppoEqPreset? existing = _eqCustom.FirstOrDefault(x => x.Id == presetId);
        if (existing is null) return;
        QueueEqWrite(new Step.Tx(OppoTypes.CmdSaveCustomEq, null, existing.Encode(OppoTypes.EqDelete)));
    }

    private void SetGesture(string sideStr, string? scope, int gestureKind, int actionId)
    {
        var profile = new ModelProfile(_activeModel);
        if (scope == "call")
        {
            byte[] single = [1, 4, (byte)gestureKind, 2, (byte)actionId];
            _steps.AddLast(new Step.Tx(OppoTypes.CmdSetKeyFunction, null, single));
            _steps.AddLast(new Step.Wait(400));
            _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryKeyFunction, null, []));
            return;
        }

        byte dev = sideStr.Equals("right", StringComparison.OrdinalIgnoreCase) ? (byte)2 : (byte)1;
        byte act = (byte)gestureKind;
        byte fn = (byte)actionId;

        if (profile.SparseGestures)
        {
            _keyFn ??= [];
            byte[]? entry = _keyFn.FirstOrDefault(r => r[0] == dev && r[1] == OppoTypes.ButtonPrimary && r[2] == act);
            if (entry is not null) entry[3] = fn;
            else _keyFn.Add([dev, OppoTypes.ButtonPrimary, act, fn]);

            byte[] p = [1, dev, OppoTypes.ButtonPrimary, act, fn];
            _steps.AddLast(new Step.Tx(OppoTypes.CmdSetKeyFunction, null, p));
            _steps.AddLast(new Step.Wait(600));
            _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryKeyFunction, null, profile.GestureQuery()));
            Common = BuildCommon(Common.Name);
            _out.Add(new DriverEffect.StateChanged());
            return;
        }

        if (_keyFn is null) return;
        bool updated = false;
        foreach (byte[] row in _keyFn)
        {
            if (row[0] == dev && row[2] == act && row[1] != OppoTypes.ButtonOnCall)
            {
                row[3] = fn;
                updated = true;
            }
        }
        if (!updated) return;

        var bytes = new List<byte> { (byte)_keyFn.Count };
        foreach (byte[] r in _keyFn) bytes.AddRange(r);
        _steps.AddLast(new Step.Tx(OppoTypes.CmdSetKeyFunction, null, [.. bytes]));
        _steps.AddLast(new Step.Wait(600));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryKeyFunction, null, profile.GestureQuery()));
        Common = BuildCommon(Common.Name);
        _out.Add(new DriverEffect.StateChanged());
    }

    private void ExecuteDualPriority(string? macHex)
    {
        if (string.IsNullOrWhiteSpace(macHex))
        {
            _steps.AddLast(new Step.Tx(OppoTypes.CmdMultiConnect, null, [4, 0]));
        }
        else
        {
            byte[] mac = macHex.Split(':').Select(h => Convert.ToByte(h, 16)).ToArray();
            if (mac.Length != 6) return;
            _steps.AddLast(new Step.Tx(OppoTypes.CmdMultiConnect, null, [4, 1, .. mac]));
        }
        _steps.AddLast(new Step.Wait(250));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryPreferred, null, [2]));
    }

    private void ExecuteDualDeviceAction(string macHex, string action)
    {
        byte[] mac = macHex.Split(':').Select(h => Convert.ToByte(h, 16)).ToArray();
        if (mac.Length != 6) return;
        DeviceActionKind act = action switch
        {
            "connect" => DeviceActionKind.Connect,
            "disconnect" => DeviceActionKind.Disconnect,
            "forget" => DeviceActionKind.Forget,
            _ => DeviceActionKind.Connect
        };
        var p = new ModelProfile(_activeModel);
        string fnName = act == DeviceActionKind.Forget ? "unpairDevice" : "connectDisconnectDevice";
        ushort? route = RowRules.DeviceRoute(p.DualDevice(fnName), p.DeviceAction, c => _caps.Supports(c));
        if (route is null) return;

        byte[] payload;
        if (route == OppoTypes.CmdMultiConnect)
        {
            byte code = act switch { DeviceActionKind.Connect => 1, DeviceActionKind.Disconnect => 2, _ => 3 };
            payload = [code, .. mac];
        }
        else
        {
            byte code = act switch { DeviceActionKind.Disconnect => 0, DeviceActionKind.Connect => 1, _ => 2 };
            byte[] rev = [.. mac];
            Array.Reverse(rev);
            payload = [1, .. rev, code];
        }
        _steps.AddLast(new Step.Tx(route.Value, null, payload));
        _steps.AddLast(new Step.Wait(800));
        _steps.AddLast(new Step.Tx(OppoTypes.CmdQueryDevices, null, []));
    }

    private List<(byte Id, string Key)> BuildEqBuiltins()
    {
        var p = new ModelProfile(_activeModel);
        bool alt = p.EqAltNames || p.EqKind == 2;
        var entries = new List<(long Order, byte Slot, string Key)>();

        if (_activeModel is { } m)
        {
            long version = ParseMinFirmwareVersion(_firmware);
            foreach (string listKey in new[] { "eqPresetsCompat", "eqPresetsByFirmware", "eqPresets" })
            {
                if (!m.TryGetProperty(listKey, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    if (!item.TryGetProperty("mode", out JsonElement modeEl) || !item.TryGetProperty("slot", out JsonElement slotEl))
                        continue;
                    long minFw = item.TryGetProperty("minFirmware", out JsonElement fwEl) && fwEl.ValueKind == JsonValueKind.Number
                        ? fwEl.GetInt64()
                        : 0;
                    if (minFw > version) continue;

                    long mode = modeEl.GetInt64();
                    byte slot = (byte)slotEl.GetUInt32();
                    long order = item.TryGetProperty("order", out JsonElement ord) ? ord.GetInt64() : 0;
                    string? key = MapEqPresetKey(mode, alt, p.EqGentle4);
                    if (key is not null) entries.Add((order, slot, key));
                }
            }
            return entries.OrderBy(e => e.Order).Select(e => (e.Slot, e.Key)).DistinctBy(e => e.Slot).ToList();
        }

        // Default Buds 4 fallback when model id wasn't matched
        return
        [
            (0, "eq_balanced"),
            (1, "eq_clear_vocals"),
            (2, "eq_bass")
        ];
    }

    private static long ParseMinFirmwareVersion(string? firmware)
    {
        if (string.IsNullOrWhiteSpace(firmware)) return 0;
        long[] nums = firmware.Split('.').Select(s => long.TryParse(s, out long n) ? n : 0L).ToArray();
        if (nums.Length == 3)
        {
            long[] nonZero = nums.Take(2).Where(n => n != 0).ToArray();
            return nonZero.Length > 0 ? nonZero.Min() : 0;
        }
        return nums.Length > 0 ? nums[0] : 0;
    }

    private static string? MapEqPresetKey(long mode, bool alt, bool gentle4) => mode switch
    {
        1 => alt ? "eq_nature_balance" : "eq_classic",
        2 => alt ? "eq_bass_boost" : "eq_dynamic_bass",
        3 or 14 or 32 => "eq_clear_vocals",
        4 => gentle4 ? "eq_gentle" : "eq_clear",
        5 or 35 => "eq_default",
        6 or 36 => "eq_dyn_simple",
        7 or 37 => "eq_dyn_warm",
        8 or 38 => "eq_dyn_punchy",
        9 or 39 => "eq_dyn_real",
        10 => "eq_hisaishi",
        11 or 17 => "eq_balanced",
        12 => "eq_bass",
        13 => "eq_bold",
        15 => "eq_gentle",
        16 => "eq_enco_x_classic",
        18 => "eq_reno_dawn",
        19 => "eq_hans_zimmer",
        20 => "eq_natural_inspiration",
        21 => "eq_reno_sunrise",
        22 => "eq_nature_balance",
        23 => "eq_punchy",
        24 => "eq_spacious",
        25 => "eq_reno_galaxy",
        26 => "eq_ultimate",
        27 => "eq_hd_clarity",
        28 => "eq_pure_vocals",
        29 => "eq_thundering_bass",
        30 => "eq_dyn_featured",
        31 => "eq_bass_boost",
        33 => "eq_galactic",
        34 => "eq_vibrant",
        40 => "eq_dyn_vocal",
        41 => "eq_clear_crisp",
        101 => "eq_nature_balance",
        102 => "eq_bass_boost",
        103 => "eq_clear_vocals",
        104 => "eq_clear_bass",
        _ => null
    };

    private List<GestureRowDto> BuildGestureRows()
    {
        var result = new List<GestureRowDto>();
        if (_keyFn is null) return result;
        var profile = new ModelProfile(_activeModel);
        if (profile.Gestures() is not { } gestureArray) return result;

        (byte Act, string Label, int[] MatchingTypes)[] rows =
        [
            (1, "Single tap", [1, 16]),
            (2, "Double tap", [2, 17]),
            (3, "Triple tap", [3, 18]),
            (4, "Touch & hold", [4]),
            (5, "Slide", [5]),
            (6, "Extra long hold", [6])
        ];

        (int Bit, byte Fn, string Label)[] actions =
        [
            (512, 0x00, "None"),
            (4, 0x01, "Play / Pause"),
            (32, (byte)(profile.OldTrackBytes ? 0x04 : 0x05), "Previous track"),
            (64, (byte)(profile.OldTrackBytes ? 0x05 : 0x06), "Next track"),
            (1, 0x03, "Voice assistant"),
            (8, 0x0B, "Volume up"),
            (16, 0x0C, "Volume down"),
            (1024, 0x07, "Volume"),
            (4096, 0x0D, "Switch device"),
            (8192, 0x11, "Low latency")
        ];

        foreach ((byte act, string label, int[] types) in rows)
        {
            JsonElement? entry = null;
            foreach (JsonElement item in gestureArray.EnumerateArray())
            {
                if (item.TryGetProperty("gesture", out JsonElement gEl) && types.Contains((int)gEl.GetInt64()))
                {
                    entry = item;
                    break;
                }
            }
            if (entry is null) continue;

            long support = entry.Value.TryGetProperty("options", out JsonElement optEl) ? optEl.GetInt64() : 0;
            var opts = actions.Where(a => (support & a.Bit) != 0)
                .Select(a => new GestureOptionDto { ActionId = a.Fn, Label = a.Label })
                .ToList();
            if (opts.Count == 0) continue;

            byte? left = _keyFn.FirstOrDefault(e => e[0] == 1 && e[2] == act && e[1] != OppoTypes.ButtonOnCall)?[3];
            byte? right = _keyFn.FirstOrDefault(e => e[0] == 2 && e[2] == act && e[1] != OppoTypes.ButtonOnCall)?[3];

            result.Add(new GestureRowDto
            {
                GestureKind = act,
                Label = label,
                LeftAction = left,
                RightAction = right,
                Options = opts,
                PerBud = !profile.OneButton
            });
        }
        return result;
    }

    private void SettleAnc()
    {
        _ancDue = 0;
        _ancReads = 0;
        _ancDeadlineMs = null;
        _ancPending = null;
    }

    private CommonState BuildCommon(string name)
    {
        HashSet<string> rows = _phase != LinkPhase.Off
            ? RowRules.GetRows(new RowRulesInput
            {
                Model = _activeModel,
                Reply = _featuresRead || _features.Count > 0 ? _features : null,
                Bitmap = _caps.Commands?.ToArray(),
                ProductAnc = !_modes.IsEmpty,
                Firmware = _firmware
            })
            : [];

        string? modelId = _activeModel is { } m && m.TryGetProperty("id", out JsonElement idEl)
            ? idEl.GetString()
            : _productId;

        return new CommonState
        {
            Connected = _phase != LinkPhase.Off,
            Name = name,
            ModelId = modelId,
            Battery = (BatteryLevel?[])_battery.Clone(),
            Wear = (WearState[])_wear.Clone(),
            Noise = _anc,
            NoisePending = _ancPending,
            NoiseModes = _modes.Names,
            LowLatency = _lowLatency,
            Features = rows
        };
    }

    private IReadOnlyList<DriverEffect> FlushEffects()
    {
        if (_out.Count == 0) return [];
        DriverEffect[] copy = [.. _out];
        _out.Clear();
        return copy;
    }
}
