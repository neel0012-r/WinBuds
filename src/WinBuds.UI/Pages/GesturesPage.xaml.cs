using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.UI.Services;

namespace WinBuds.UI.Pages;

public sealed partial class GesturesPage : Page, ISnapshotPage
{
    private bool _suppress;
    private string _gestureSignature = string.Empty;

    public GesturesPage()
    {
        InitializeComponent();
        OnSnapshot(WorkerClient.Instance.Latest);
    }

    public void OnSnapshot(IpcSnapshot snapshot)
    {
        _suppress = true;
        try
        {
            List<GestureRowDto> rows = snapshot.ActiveBrand == BrandId.Oppo
                ? snapshot.Oppo?.Gestures ?? []
                : snapshot.Soundcore?.Buttons ?? [];

            bool visible = snapshot.Common.Connected && rows.Count > 0;
            EmptyGesturesCard.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            GesturesListPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ResetBtn.Visibility = snapshot.Soundcore?.CanResetButtons == true ? Visibility.Visible : Visibility.Collapsed;

            if (!visible)
            {
                _gestureSignature = string.Empty;
                return;
            }

            string sig = string.Join('|', rows.Select(r =>
                $"{r.GroupKey}:{r.GestureKind}:{r.LeftAction}:{r.RightAction}:{r.PerBud}:{string.Join(',', r.Options.Select(o => o.ActionId))}"));
            if (sig == _gestureSignature) return;
            _gestureSignature = sig;

            GesturesListPanel.Children.Clear();
            foreach (GestureRowDto row in rows)
            {
                var card = new Border
                {
                    Style = (Style)Application.Current.Resources["SettingsCardStyle"]
                };

                var stack = new StackPanel { Spacing = 10 };
                stack.Children.Add(new TextBlock { Text = row.Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

                var grid = new Grid { ColumnSpacing = 12 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (row.PerBud) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                grid.Children.Add(BuildSidePicker("Left earbud", "left", row.GroupKey, row.GestureKind, row.LeftAction, row.Options, 0));
                if (row.PerBud)
                {
                    grid.Children.Add(BuildSidePicker("Right earbud", "right", row.GroupKey, row.GestureKind, row.RightAction, row.Options, 1));
                }

                stack.Children.Add(grid);
                card.Child = stack;
                GesturesListPanel.Children.Add(card);
            }
        }
        finally
        {
            _suppress = false;
        }
    }

    private ComboBox BuildSidePicker(string header, string side, string groupKey, int gestureKind, int? currentAction, List<GestureOptionDto> options, int col)
    {
        var combo = new ComboBox
        {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = options.Select(o => o.Label).ToList(),
            SelectedIndex = currentAction is { } cur ? options.FindIndex(o => o.ActionId == cur) : -1
        };

        combo.SelectionChanged += async (_, _) =>
        {
            if (_suppress || combo.SelectedIndex < 0) return;
            int actionId = options[combo.SelectedIndex].ActionId;
            await WorkerClient.Instance.SendCommandAsync(new IpcCommand
            {
                Action = "gesture",
                Key = side,
                StringValue = groupKey,
                IntValue = gestureKind,
                SecondaryIntValue = actionId
            });
        };

        Grid.SetColumn(combo, col);
        return combo;
    }

    private async void ResetBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "reset_buttons" });
}
