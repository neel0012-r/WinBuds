using System.Collections.Concurrent;
using System.Diagnostics;
using WinBuds.Core.Bluetooth;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Protocol.Oppo;
using WinBuds.Core.Protocol.Soundcore;
using WinBuds.Core.Storage;

namespace WinBuds.Worker.Bluetooth;

internal sealed class BluetoothSessionManager : IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly OppoDriver _oppoRaw = new();
    private readonly SoundcoreDriver _soundcoreRaw = new();
    private readonly WatchedDriver _oppo;
    private readonly WatchedDriver _soundcore;

    private readonly ConcurrentQueue<IpcCommand> _commands = new();
    private readonly AutoResetEvent _wakeEvent = new(false);
    private readonly HashSet<ulong> _silentSkip = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;

    private IBudsDriver? _activeDriver;
    private BluetoothRfcommLink? _link;
    private ulong _activeAddress;
    private string _statusText = "Waiting for earbuds";
    private bool _connecting;
    private bool _userDisconnected;
    private ulong? _lidClosedMac;
    private string? _lastNotice;
    private long _noticeSeq;
    private List<PairedBluetoothDevice> _pairedCache = [];
    private bool _lowBatNotified;
    private string? _lastConnectedToastMac;
    private readonly byte[] _rxBuf = new byte[2048];

    internal bool IsLidCloseSuppressed => _lidClosedMac.HasValue;

    public event Action<IpcSnapshot>? SnapshotChanged;
    public event Action<string, string>? NotificationRequested;

    public IpcSnapshot CurrentSnapshot { get; private set; } = new();

    public BluetoothSessionManager(SettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        _oppo = new WatchedDriver(_oppoRaw);
        _soundcore = new WatchedDriver(_soundcoreRaw);

        _thread = new Thread(RunLoop)
        {
            Name = "WinBuds.BluetoothSession",
            IsBackground = true
        };
    }

    public void Start()
    {
        _thread.Start();
        Wake();
    }

    public void Wake()
    {
        try { _wakeEvent.Set(); } catch (ObjectDisposedException) { }
    }

    internal void SimulateLidCloseForTest(ulong mac)
    {
        _lidClosedMac = mac;
    }

    internal void UpdateLidSuppressionFromPairedCache(List<PairedBluetoothDevice> paired)
    {
        if (_lidClosedMac is { } closedMac)
        {
            PairedBluetoothDevice? match = paired.FirstOrDefault(d => d.Address == closedMac);
            if (match is null || !match.Connected)
            {
                _lidClosedMac = null;
            }
        }

        if (_lastConnectedToastMac is not null)
        {
            bool stillConnected = paired.Any(d => d.Connected && SettingsStore.FormatMac(d.Address).Equals(_lastConnectedToastMac, StringComparison.OrdinalIgnoreCase));
            if (!stillConnected)
            {
                _lastConnectedToastMac = null;
            }
        }
    }

    public void EnqueueCommand(IpcCommand cmd)
    {
        _commands.Enqueue(cmd);
        _wakeEvent.Set();
    }

    private ulong NowMs => (ulong)_clock.ElapsedMilliseconds;
    private static uint UnixSeconds => (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void RunLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            ProcessCommands();

            if (_link is not null && _activeDriver is not null)
            {
                RunConnectedTick();
                continue;
            }

            // Disconnected: refresh paired list once on wake, auto-connect if eligible, then sleep infinitely until Wake()
            if (!_userDisconnected && _lidClosedMac is null && _settingsStore.Load().AutoConnectOnWake)
            {
                TryAutoConnect();
                if (_link is not null) continue;
            }
            else
            {
                RefreshPairedCache();
                EmitSnapshot();
            }

            // True 0.0% idle CPU: blocks completely until WM_DEVICECHANGE or an IPC command arrives.
            _wakeEvent.WaitOne();
        }

        CloseLink(userRequested: false);
    }

    private void ProcessCommands()
    {
        while (_commands.TryDequeue(out IpcCommand? cmd))
        {
            switch (cmd.Action)
            {
                case "connect":
                    _userDisconnected = false;
                    _lidClosedMac = null;
                    _silentSkip.Clear();
                    if (!string.IsNullOrEmpty(cmd.Address) &&
                        ulong.TryParse(cmd.Address, System.Globalization.NumberStyles.HexNumber, null, out ulong targetAddr))
                    {
                        BrandId? brand = Enum.TryParse<BrandId>(cmd.Brand, true, out BrandId b) ? b : null;
                        ConnectSpecific(targetAddr, brand, bringUpAudio: true);
                    }
                    else
                    {
                        TryAutoConnect(forceManual: true);
                    }
                    break;

                case "disconnect":
                    _userDisconnected = true;
                    CloseLink(userRequested: true);
                    break;

                case "refresh_devices":
                    RefreshPairedCache();
                    EmitSnapshot();
                    break;

                case "set_setting":
                    HandleSettingMutation(cmd);
                    EmitSnapshot();
                    break;

                default:
                    if (_link is not null && _activeDriver is not null)
                    {
                        IReadOnlyList<DriverEffect> effects = _activeDriver is WatchedDriver wd
                            ? wd.Inner switch
                            {
                                OppoDriver od => od.ExecuteCommand(NowMs, cmd),
                                SoundcoreDriver sd => sd.ExecuteCommand(NowMs, cmd),
                                _ => []
                            }
                            : [];
                        HandleEffects(effects);
                    }
                    break;
            }
        }
    }

    private void HandleSettingMutation(IpcCommand cmd)
    {
        _settingsStore.Update(s =>
        {
            switch (cmd.Key)
            {
                case "autoConnectOnWake" when cmd.BoolValue is { } ac:
                    s.AutoConnectOnWake = ac;
                    break;
                case "showQuickPanelOnTrayClick" when cmd.BoolValue is { } qp:
                    s.ShowQuickPanelOnTrayClick = qp;
                    break;
                case "showBatteryNotifications" when cmd.BoolValue is { } bn:
                    s.ShowBatteryNotifications = bn;
                    break;
                case "showConnectNotifications" when cmd.BoolValue is { } cn:
                    s.ShowConnectNotifications = cn;
                    break;
                case "autoCheckUpdates" when cmd.BoolValue is { } au:
                    s.AutoCheckUpdates = au;
                    break;
                case "repoSlug" when !string.IsNullOrWhiteSpace(cmd.StringValue):
                    s.RepoSlug = cmd.StringValue.Trim();
                    break;
            }
        });
    }

    private void RefreshPairedCache()
    {
        try
        {
            _pairedCache = WinBluetoothTransport.GetPairedDevices();
            UpdateLidSuppressionFromPairedCache(_pairedCache);
        }
        catch
        {
            _pairedCache = [];
        }
    }

    private void TryAutoConnect(bool forceManual = false)
    {
        RefreshPairedCache();
        WinBudsSettings settings = _settingsStore.Load();

        static BrandId? ResolveBrand(PairedBluetoothDevice dev, WinBudsSettings s)
        {
            if (dev.Brand is { } explicitBrand) return explicitBrand;
            if (ModelCatalog.IsKnownName(dev.Name)) return BrandId.Oppo;
            string mac = SettingsStore.FormatMac(dev.Address);
            if (s.RememberedAddresses.Contains(mac, StringComparer.OrdinalIgnoreCase))
            {
                if (s.PreferredBrands.TryGetValue(mac, out string? savedBrand) &&
                    Enum.TryParse(savedBrand, true, out BrandId parsed))
                {
                    return parsed;
                }
                return BrandId.Oppo;
            }
            return null;
        }

        if (forceManual)
        {
            bool nudged = false;
            foreach (PairedBluetoothDevice dev in _pairedCache.Where(d => !d.Connected && ResolveBrand(d, settings) is not null))
            {
                WinBluetoothTransport.BringUpAudio(dev.Address);
                nudged = true;
            }
            if (nudged) RefreshPairedCache();
        }

        PairedBluetoothDevice? candidate = null;
        BrandId? chosenBrand = null;

        foreach (PairedBluetoothDevice dev in _pairedCache)
        {
            if (!dev.Connected) continue;
            if (!forceManual && _silentSkip.Contains(dev.Address)) continue;

            BrandId? b = ResolveBrand(dev, settings);
            if (b is null && forceManual) b = BrandId.Oppo;

            if (b is not null)
            {
                candidate = dev;
                chosenBrand = b;
                break;
            }
        }

        if (candidate is null || chosenBrand is null)
        {
            _statusText = "Waiting for paired earbuds";
            EmitSnapshot();
            return;
        }

        ConnectSpecific(candidate.Address, chosenBrand.Value, bringUpAudio: false, candidate.Name);
    }

    private void ConnectSpecific(ulong addr, BrandId? brandHint, bool bringUpAudio, string? knownName = null)
    {
        CloseLink(userRequested: false);
        RefreshPairedCache();
        PairedBluetoothDevice? paired = _pairedCache.FirstOrDefault(d => d.Address == addr);
        string name = knownName ?? paired?.Name ?? SettingsStore.FormatMac(addr);
        BrandId brand = brandHint ?? paired?.Brand ?? BrandId.Oppo;

        if (bringUpAudio && paired is { Connected: false })
        {
            WinBluetoothTransport.BringUpAudio(addr);
        }

        _connecting = true;
        _statusText = $"Connecting to {name}...";
        EmitSnapshot();

        BluetoothRfcommLink? link = WinBluetoothTransport.Connect(addr, brand, out string? error);
        _connecting = false;

        if (link is null)
        {
            _statusText = error ?? "Could not open RFCOMM link";
            EmitSnapshot();
            return;
        }

        _link = link;
        _activeAddress = addr;
        _lowBatNotified = false;

        if (brand == BrandId.Oppo)
        {
            WinBudsSettings st = _settingsStore.Load();
            _oppoRaw.ConfigureSavedCaseLevel((byte?)_settingsStore.GetCaseLevel(addr), st.ManualModelId);
            _activeDriver = _oppo;
        }
        else
        {
            _activeDriver = _soundcore;
        }

        _statusText = "Connected";
        IReadOnlyList<DriverEffect> initEffects = _activeDriver.OnConnected(NowMs, name);
        HandleEffects(initEffects);
        EmitSnapshot();
    }

    private void RunConnectedTick()
    {
        if (_link is null || _activeDriver is null) return;

        int n = _link.Read(_rxBuf, out string? readErr);
        if (n > 0)
        {
            HandleEffects(_activeDriver.OnBytes(NowMs, UnixSeconds, _rxBuf.AsSpan(0, n)));
        }
        else if (n < 0)
        {
            _statusText = readErr ?? "Disconnected";
            CloseLink(userRequested: false);
            return;
        }

        if (_activeDriver.NextWakeMs is { } next && NowMs >= next)
        {
            HandleEffects(_activeDriver.OnTick(NowMs));
        }
    }

    private void HandleEffects(IReadOnlyList<DriverEffect> effects)
    {
        bool changed = false;
        foreach (DriverEffect ef in effects)
        {
            switch (ef)
            {
                case DriverEffect.Send s:
                    if (_link is not null && !_link.Write(s.Bytes, out string? writeErr))
                    {
                        _statusText = writeErr ?? "Write error";
                        CloseLink(userRequested: false);
                        return;
                    }
                    break;

                case DriverEffect.StateChanged:
                    changed = true;
                    break;

                case DriverEffect.Ready:
                    changed = true;
                    string mac = SettingsStore.FormatMac(_activeAddress);
                    _settingsStore.RememberAddress(_activeAddress, _activeDriver?.Brand.ToString());
                    if (_settingsStore.Load().ShowConnectNotifications && _lastConnectedToastMac != mac)
                    {
                        _lastConnectedToastMac = mac;
                        string batText = FormatBatterySummary(_activeDriver!.Common);
                        NotificationRequested?.Invoke($"{_activeDriver.Common.Name} connected", batText);
                    }
                    break;

                case DriverEffect.SaveSetting sv when sv.Key == "case_level" && int.TryParse(sv.JsonValue, out int lvl):
                    _settingsStore.SaveCaseLevel(_activeAddress, lvl);
                    break;

                case DriverEffect.LidClose:
                    _lidClosedMac = _activeAddress != 0 ? _activeAddress : 1;
                    _statusText = "In closed case";
                    break;

                case DriverEffect.Silent:
                    _silentSkip.Add(_activeAddress);
                    _statusText = "No protocol response";
                    CloseLink(userRequested: false);
                    return;

                case DriverEffect.NoticeMessage nm:
                    _lastNotice = nm.Message;
                    _noticeSeq++;
                    NotificationRequested?.Invoke(nm.Title, nm.Message);
                    changed = true;
                    break;
            }
        }

        if (changed)
        {
            CheckLowBatteryToast();
            EmitSnapshot();
        }
    }

    private void CheckLowBatteryToast()
    {
        if (_lowBatNotified || _activeDriver is null || !_settingsStore.Load().ShowBatteryNotifications) return;
        CommonState c = _activeDriver.Common;
        int? minPct = new[] { c.Battery[0], c.Battery[1] }
            .Where(b => b is not null && !b.Charging)
            .Select(b => (int?)b!.Percent)
            .Min();

        if (minPct is <= 15)
        {
            _lowBatNotified = true;
            NotificationRequested?.Invoke($"{c.Name} battery low ({minPct}%)", FormatBatterySummary(c));
        }
    }

    private static string FormatBatterySummary(CommonState c)
    {
        var parts = new List<string>();
        if (c.Battery[0] is { } l) parts.Add($"L: {l.Percent}%");
        if (c.Battery[1] is { } r) parts.Add($"R: {r.Percent}%");
        if (c.Battery[2] is { } cs) parts.Add($"Case: {cs.Percent}%");
        return parts.Count > 0 ? string.Join("  •  ", parts) : "Ready";
    }

    private void CloseLink(bool userRequested)
    {
        _link?.Dispose();
        _link = null;
        if (_activeDriver is not null)
        {
            _activeDriver.OnDisconnected(NowMs);
            _activeDriver = null;
        }
        _activeAddress = 0;
        _connecting = false;
        if (userRequested) _statusText = "Disconnected";
        EmitSnapshot();
    }

    private void EmitSnapshot()
    {
        WinBudsSettings settings = _settingsStore.Load();
        string activeMac = SettingsStore.FormatMac(_activeAddress);

        var pairedDtos = _pairedCache.Select(d =>
        {
            string mac = SettingsStore.FormatMac(d.Address);
            return new PairedDeviceDto
            {
                Address = mac,
                Name = d.Name,
                AudioConnected = d.Connected,
                Brand = d.Brand,
                IsActive = _activeAddress != 0 && d.Address == _activeAddress,
                IsRemembered = settings.RememberedAddresses.Contains(mac, StringComparer.OrdinalIgnoreCase)
            };
        }).ToList();

        var snap = new IpcSnapshot
        {
            Common = _activeDriver?.Common ?? new CommonState(),
            ActiveBrand = _activeDriver?.Brand,
            ActiveAddress = _activeAddress != 0 ? activeMac : null,
            StatusText = _statusText,
            Connecting = _connecting,
            LastNotice = _lastNotice,
            NoticeSeq = _noticeSeq,
            PairedDevices = pairedDtos,
            Oppo = _activeDriver is WatchedDriver wd && wd.Inner is OppoDriver od ? od.GetUiState() : null,
            Soundcore = _activeDriver is WatchedDriver wd2 && wd2.Inner is SoundcoreDriver sd ? sd.GetUiState() : null,
            Settings = settings
        };

        CurrentSnapshot = snap;
        SnapshotChanged?.Invoke(snap);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _link?.Dispose(); } catch { }
        try { _wakeEvent.Set(); } catch { }
        bool exited = !_thread.IsAlive || _thread.Join(2000);
        if (exited)
        {
            _wakeEvent.Dispose();
            _cts.Dispose();
        }
    }
}
