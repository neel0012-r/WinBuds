using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.UI.Services;
using Windows.UI;

namespace WinBuds.UI.Pages;

public sealed partial class HomePage : Page, ISnapshotPage
{
    private bool _suppressUiEvents;
    private IpcSnapshot _snapshot = new();
    private bool _findingBuds;

    public HomePage()
    {
        InitializeComponent();
        OnSnapshot(WorkerClient.Instance.Latest);
    }

    public void OnSnapshot(IpcSnapshot snapshot)
    {
        _snapshot = snapshot;
        _suppressUiEvents = true;
        try
        {
            if (!WorkerClient.Instance.IsWorkerConnected)
            {
                DisconnectedCard.Visibility = Visibility.Visible;
                ConnectedPanel.Visibility = Visibility.Collapsed;
                DisconnectedTitle.Text = "Starting background service...";
                DisconnectedSubtitle.Text = "Connecting to WinBuds Worker";
                ConnectBtn.IsEnabled = false;
                return;
            }

            CommonState c = snapshot.Common;
            bool connected = c.Connected;
            DisconnectedCard.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            ConnectedPanel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;

            if (!connected)
            {
                DisconnectedTitle.Text = snapshot.Connecting ? "Connecting to earbuds..." : "No earbuds connected";
                DisconnectedSubtitle.Text = snapshot.StatusText;
                ConnectBtn.IsEnabled = !snapshot.Connecting;
                return;
            }

            BudsNameText.Text = string.IsNullOrEmpty(c.Name) ? "Earbuds" : c.Name;
            string? brandLabel = snapshot.ActiveBrand?.ToString();
            string? fw = snapshot.Oppo?.Firmware ?? snapshot.Soundcore?.Firmware;
            BudsModelText.Text = $"{brandLabel}  •  {c.ModelId ?? "Detected"}";
            BudsFirmwareText.Text = string.IsNullOrEmpty(fw) ? "" : $"Firmware {fw}";

            UpdateBattery(LeftRing, LeftPctText, LeftWearText, c.Battery[0], c.Wear[0]);
            UpdateBattery(RightRing, RightPctText, RightWearText, c.Battery[1], c.Wear[1]);
            UpdateCaseBattery(c.Battery[2]);

            bool hasAnc = c.Features.Contains("anc") || c.NoiseModes.Count > 0;
            AncCard.Visibility = hasAnc ? Visibility.Visible : Visibility.Collapsed;
            if (hasAnc)
            {
                UpdateAncControls(snapshot);
            }

            LowLatencyRow.Visibility = c.Features.Contains("game") ? Visibility.Visible : Visibility.Collapsed;
            LowLatencyToggle.IsOn = c.LowLatency == true;

            WearRow.Visibility = c.Features.Contains("wear") ? Visibility.Visible : Visibility.Collapsed;
            if (snapshot.Oppo is { } oppo)
            {
                WearToggle.IsOn = oppo.WearDetection;
                WindRow.Visibility = oppo.SupportsWindNoise ? Visibility.Visible : Visibility.Collapsed;
                WindToggle.IsOn = oppo.WindNoise;
                FindRow.Visibility = oppo.SupportsFindBuds ? Visibility.Visible : Visibility.Collapsed;
                _findingBuds = oppo.FindingBuds;
                FindBudsBtn.Content = _findingBuds ? "Stop ringing" : "Ring earbuds";
                RebuildExtraToggles(oppo.ExtraToggles);
            }
            else if (snapshot.Soundcore is { } sc)
            {
                ToggleRowDto? wearSw = sc.Switches.FirstOrDefault(s => s.Key == "wearDetection");
                WearToggle.IsOn = wearSw?.Value == true;
                WindRow.Visibility = Visibility.Collapsed;
                FindRow.Visibility = Visibility.Collapsed;
                RebuildExtraToggles(sc.Switches.Where(s => s.Key is not "wearDetection" and not "gaming").ToList());
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateBattery(ProgressRing ring, TextBlock pctText, TextBlock wearText, BatteryLevel? bat, WearState wear)
    {
        if (bat is null)
        {
            ring.Value = 0;
            pctText.Text = "—";
        }
        else
        {
            ring.Value = bat.Percent;
            pctText.Text = $"{bat.Percent}%{(bat.Charging ? " ⚡" : "")}";
        }

        wearText.Text = wear switch
        {
            WearState.InEar => "In ear",
            WearState.Out => "Out of case",
            WearState.InCase => "In case",
            _ => ""
        };
    }

    private void UpdateCaseBattery(BatteryLevel? bat)
    {
        if (bat is null)
        {
            CaseRing.Value = 0;
            CasePctText.Text = "—";
            CaseStatusText.Text = "Open case to read";
        }
        else
        {
            CaseRing.Value = bat.Percent;
            CasePctText.Text = $"{bat.Percent}%{(bat.Charging ? " ⚡" : "")}";
            CaseStatusText.Text = bat.Charging ? "Charging" : "Ready";
        }
    }

    private void UpdateAncControls(IpcSnapshot snap)
    {
        CommonState c = snap.Common;
        string active = c.NoisePending ?? c.Noise ?? "Off";
        AncStateText.Text = c.NoisePending is not null ? $"{active} (applying...)" : active;

        bool isOff = active == "Off";
        bool isTransp = active == "Transparency";
        bool isAnc = !isOff && !isTransp;

        StylePill(AncOffBtn, isOff);
        StylePill(AncOnBtn, isAnc);
        StylePill(AncTranspBtn, isTransp);

        AncOffBtn.IsEnabled = c.NoiseModes.Contains("Off");
        AncTranspBtn.IsEnabled = c.NoiseModes.Contains("Transparency");

        if (snap.ActiveBrand == BrandId.Oppo)
        {
            string[] depthModes = c.NoiseModes.Where(m => m.StartsWith("ANC", StringComparison.Ordinal) || m == "Adaptive").ToArray();
            if (depthModes.Length > 1)
            {
                AncLevelPanel.Visibility = Visibility.Visible;
                AncDepthCombo.ItemsSource = depthModes;
                AncDepthCombo.SelectedItem = depthModes.Contains(active) ? active : depthModes[0];
            }
            else
            {
                AncLevelPanel.Visibility = Visibility.Collapsed;
            }
        }
        else if (snap.Soundcore is { MaxAncIntensity: > 0 } sc && isAnc)
        {
            AncLevelPanel.Visibility = Visibility.Visible;
            var items = Enumerable.Range(1, sc.MaxAncIntensity).Select(i => $"Level {i}").ToArray();
            AncDepthCombo.ItemsSource = items;
            if (sc.AncIntensity is >= 1 and var lvl && lvl <= sc.MaxAncIntensity)
            {
                AncDepthCombo.SelectedIndex = lvl - 1;
            }
        }
        else
        {
            AncLevelPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static void StylePill(Button btn, bool active)
    {
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(255, 14, 165, 233))
            : (Brush)Application.Current.Resources["ControlFillColorDefaultBrush"];
        btn.Foreground = active
            ? new SolidColorBrush(Colors.White)
            : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
    }

    private void RebuildExtraToggles(IReadOnlyList<ToggleRowDto> toggles)
    {
        ExtraTogglesPanel.Children.Clear();
        foreach (ToggleRowDto t in toggles)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock { Text = t.Title, VerticalAlignment = VerticalAlignment.Center };
            var sw = new ToggleSwitch { IsOn = t.Value, OnContent = "", OffContent = "", MinWidth = 0, Tag = t.Key };
            sw.Toggled += async (s, _) =>
            {
                if (_suppressUiEvents) return;
                if (s is ToggleSwitch ts && ts.Tag is string key)
                {
                    await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "feature", Key = key, BoolValue = ts.IsOn });
                }
            };

            Grid.SetColumn(title, 0);
            Grid.SetColumn(sw, 1);
            grid.Children.Add(title);
            grid.Children.Add(sw);
            ExtraTogglesPanel.Children.Add(grid);
        }
    }

    private async void ConnectBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "connect" });

    private async void DisconnectBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "disconnect" });

    private async void AncBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        if (mode == "ANC" && _snapshot.ActiveBrand == BrandId.Oppo)
        {
            mode = _snapshot.Common.NoiseModes.FirstOrDefault(m => m.StartsWith("ANC", StringComparison.Ordinal))
                   ?? _snapshot.Common.NoiseModes.FirstOrDefault(m => m == "Adaptive")
                   ?? "ANC-Deep";
        }
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "anc", StringValue = mode });
    }

    private async void AncDepthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_snapshot.ActiveBrand == BrandId.Oppo && AncDepthCombo.SelectedItem is string mode)
        {
            await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "anc", StringValue = mode });
        }
        else if (_snapshot.ActiveBrand == BrandId.Soundcore && AncDepthCombo.SelectedIndex >= 0)
        {
            await WorkerClient.Instance.SendCommandAsync(new IpcCommand
            {
                Action = "sc_mode",
                Key = "ancLevel",
                IntValue = AncDepthCombo.SelectedIndex + 1
            });
        }
    }

    private async void LowLatencyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "low_latency", BoolValue = LowLatencyToggle.IsOn });
    }

    private async void WearToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        string key = _snapshot.ActiveBrand == BrandId.Soundcore ? "wearDetection" : "wear";
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "feature", Key = key, BoolValue = WearToggle.IsOn });
    }

    private async void WindToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "feature", Key = "wind", BoolValue = WindToggle.IsOn });
    }

    private async void FindBudsBtn_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_findingBuds;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "find_buds", BoolValue = next });
    }
}
