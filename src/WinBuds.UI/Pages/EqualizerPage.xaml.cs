using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.UI.Services;

namespace WinBuds.UI.Pages;

public sealed partial class EqualizerPage : Page, ISnapshotPage
{
    private bool _suppress;
    private IpcSnapshot _snapshot = new();
    private List<EqPresetDto> _presets = [];
    private readonly List<Slider> _bandSliders = [];
    private readonly List<TextBlock> _bandValueTexts = [];
    private string _sliderSignature = string.Empty;
    private bool _dirtySliders;
    private CancellationTokenSource? _bassDebounceCts;

    public EqualizerPage()
    {
        InitializeComponent();
        OnSnapshot(WorkerClient.Instance.Latest);
    }

    public void OnSnapshot(IpcSnapshot snapshot)
    {
        _snapshot = snapshot;
        _suppress = true;
        try
        {
            bool hasEq = snapshot.Common.Connected && snapshot.Common.Features.Contains("eq");
            EmptyEqCard.Visibility = hasEq ? Visibility.Collapsed : Visibility.Visible;
            EqContentPanel.Visibility = hasEq ? Visibility.Visible : Visibility.Collapsed;
            if (!hasEq) return;

            if (snapshot.ActiveBrand == BrandId.Oppo && snapshot.Oppo is { } oppo)
            {
                _presets = oppo.EqPresets;
                PresetsCombo.ItemsSource = _presets.Select(p => p.Name).ToList();
                int idx = _presets.FindIndex(p => p.Id == oppo.EqSelectedPreset);
                PresetsCombo.SelectedIndex = idx;
                NewPresetBtn.Visibility = oppo.SupportsCustomEq ? Visibility.Visible : Visibility.Collapsed;

                EqPresetDto? activeCustom = idx >= 0 && _presets[idx].IsCustom ? _presets[idx] : null;
                DeletePresetBtn.Visibility = activeCustom is not null ? Visibility.Visible : Visibility.Collapsed;
                if (activeCustom is not null)
                {
                    BandsCard.Visibility = Visibility.Visible;
                    string sig = $"oppo:{activeCustom.Id}:{string.Join(',', oppo.EqBandFreqs)}";
                    SyncSliders(sig, oppo.EqBandFreqs, activeCustom.Bands, -6, 6, 1);
                }
                else
                {
                    BandsCard.Visibility = Visibility.Collapsed;
                    _sliderSignature = string.Empty;
                    _dirtySliders = false;
                }

                BassCard.Visibility = oppo.SupportsBassWave ? Visibility.Visible : Visibility.Collapsed;
                BassToggle.IsOn = oppo.BassWaveOn;
                BassSlider.Value = oppo.BassLevel;
                BassValueText.Text = $"{oppo.BassLevel:+#;-#;0}";
            }
            else if (snapshot.ActiveBrand == BrandId.Soundcore && snapshot.Soundcore is { } sc)
            {
                _presets = sc.EqPresets;
                var names = _presets.Select(p => p.Name).ToList();
                if (sc.SupportsCustomEq) names.Add("Custom");
                PresetsCombo.ItemsSource = names;

                if (sc.EqPresetId == 0xFEFE && sc.SupportsCustomEq)
                {
                    PresetsCombo.SelectedIndex = names.Count - 1;
                }
                else
                {
                    PresetsCombo.SelectedIndex = _presets.FindIndex(p => p.Id == sc.EqPresetId);
                }

                NewPresetBtn.Visibility = Visibility.Collapsed;
                DeletePresetBtn.Visibility = Visibility.Collapsed;
                BassCard.Visibility = Visibility.Collapsed;

                if (sc.SupportsCustomEq && sc.CustomEqBands.Count == 8)
                {
                    BandsCard.Visibility = Visibility.Visible;
                    double[] freqs = [100, 200, 400, 800, 1600, 3200, 6400, 12800];
                    string sig = $"sc:{sc.ModelId}:{sc.EqPresetId}";
                    SyncSliders(sig, freqs, sc.CustomEqBands, -12, 12, 0.5);
                }
                else
                {
                    BandsCard.Visibility = Visibility.Collapsed;
                    _sliderSignature = string.Empty;
                    _dirtySliders = false;
                }
            }
        }
        finally
        {
            _suppress = false;
        }
    }

    private void SyncSliders(string signature, IReadOnlyList<double> freqs, IReadOnlyList<double> gains, double min, double max, double step)
    {
        if (_sliderSignature != signature || _bandSliders.Count != gains.Count)
        {
            _sliderSignature = signature;
            _dirtySliders = false;
            BuildSliders(freqs, gains, min, max, step);
            return;
        }

        if (_dirtySliders) return;
        for (int i = 0; i < gains.Count && i < _bandSliders.Count; i++)
        {
            if (Math.Abs(_bandSliders[i].Value - gains[i]) > 0.01)
            {
                _bandSliders[i].Value = gains[i];
                _bandValueTexts[i].Text = $"{gains[i]:0.#}";
            }
        }
    }

    private void BuildSliders(IReadOnlyList<double> freqs, IReadOnlyList<double> gains, double min, double max, double step)
    {
        SlidersGrid.Children.Clear();
        SlidersGrid.ColumnDefinitions.Clear();
        _bandSliders.Clear();
        _bandValueTexts.Clear();

        for (int i = 0; i < gains.Count; i++)
        {
            SlidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var col = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };

            var valTxt = new TextBlock
            {
                Text = $"{gains[i]:0.#}",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = min,
                Maximum = max,
                StepFrequency = step,
                Height = 140,
                Value = gains[i]
            };
            slider.ValueChanged += (_, args) =>
            {
                valTxt.Text = $"{args.NewValue:0.#}";
                if (!_suppress) _dirtySliders = true;
            };

            double hz = i < freqs.Count ? freqs[i] : 0;
            string hzLabel = hz >= 1000 ? $"{hz / 1000:0.#}k" : $"{hz:0}";
            var freqTxt = new TextBlock
            {
                Text = hzLabel,
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                HorizontalAlignment = HorizontalAlignment.Center
            };

            col.Children.Add(valTxt);
            col.Children.Add(slider);
            col.Children.Add(freqTxt);
            Grid.SetColumn(col, i);
            SlidersGrid.Children.Add(col);
            _bandSliders.Add(slider);
            _bandValueTexts.Add(valTxt);
        }
    }

    private async void PresetsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || PresetsCombo.SelectedIndex < 0) return;
        _dirtySliders = false;

        if (_snapshot.ActiveBrand == BrandId.Soundcore && PresetsCombo.SelectedIndex >= _presets.Count)
        {
            await ApplyCurrentSlidersAsync();
            return;
        }

        if (PresetsCombo.SelectedIndex < _presets.Count)
        {
            EqPresetDto picked = _presets[PresetsCombo.SelectedIndex];
            if (picked.IsCustom)
            {
                await WorkerClient.Instance.SendCommandAsync(new IpcCommand
                {
                    Action = "eq_save",
                    IntValue = picked.Id,
                    StringValue = picked.Name,
                    DoubleValues = picked.Bands
                });
            }
            else
            {
                await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "eq_builtin", IntValue = picked.Id });
            }
        }
    }

    private async void ApplyBandsBtn_Click(object sender, RoutedEventArgs e)
    {
        _dirtySliders = false;
        await ApplyCurrentSlidersAsync();
    }

    private async Task ApplyCurrentSlidersAsync()
    {
        var values = _bandSliders.Select(s => s.Value).ToList();
        int? id = _snapshot.ActiveBrand == BrandId.Oppo && PresetsCombo.SelectedIndex >= 0 && PresetsCombo.SelectedIndex < _presets.Count
            ? _presets[PresetsCombo.SelectedIndex].Id
            : null;

        await WorkerClient.Instance.SendCommandAsync(new IpcCommand
        {
            Action = "eq_save",
            IntValue = id,
            DoubleValues = values
        });
    }

    private async void NewPresetBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "eq_create", StringValue = "Custom" });

    private async void DeletePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.ActiveBrand != BrandId.Oppo || PresetsCombo.SelectedIndex < 0 || PresetsCombo.SelectedIndex >= _presets.Count) return;
        EqPresetDto picked = _presets[PresetsCombo.SelectedIndex];
        if (!picked.IsCustom) return;
        _dirtySliders = false;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "eq_delete", IntValue = picked.Id });
    }

    private async void BassToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "bass_wave", BoolValue = BassToggle.IsOn });
    }

    private async void BassSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        BassValueText.Text = $"{(int)e.NewValue:+#;-#;0}";
        if (_suppress) return;
        _bassDebounceCts?.Cancel();
        _bassDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _bassDebounceCts = cts;
        int val = (int)e.NewValue;
        try
        {
            await Task.Delay(200, cts.Token);
            await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "bass_level", IntValue = val });
        }
        catch (OperationCanceledException) { }
    }
}
