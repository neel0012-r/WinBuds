using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.UI.Services;

namespace WinBuds.UI.Pages;

public sealed partial class DevicesPage : Page, ISnapshotPage
{
    private bool _suppress;

    public DevicesPage()
    {
        InitializeComponent();
        OnSnapshot(WorkerClient.Instance.Latest);
    }

    public void OnSnapshot(IpcSnapshot snapshot)
    {
        _suppress = true;
        try
        {
            PairedListPanel.Children.Clear();
            if (snapshot.PairedDevices.Count == 0)
            {
                PairedListPanel.Children.Add(new TextBlock
                {
                    Text = "No paired Bluetooth devices found.",
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
            }
            else
            {
                foreach (PairedDeviceDto dev in snapshot.PairedDevices.OrderByDescending(d => d.IsActive).ThenByDescending(d => d.AudioConnected))
                {
                    var row = new Border
                    {
                        Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 10, 12, 10)
                    };

                    var grid = new Grid { ColumnSpacing = 12 };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    info.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(dev.Name) ? dev.Address : dev.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    string sub = $"{dev.Address}  •  {(dev.Brand?.ToString() ?? "Auto / Generic")}  •  {(dev.IsActive ? "Active" : dev.AudioConnected ? "Audio connected" : "Paired")}";
                    info.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });

                    var btn = new Button
                    {
                        Content = dev.IsActive ? "Disconnect" : "Connect",
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    btn.Click += async (_, _) =>
                    {
                        await WorkerClient.Instance.SendCommandAsync(dev.IsActive
                            ? new IpcCommand { Action = "disconnect" }
                            : new IpcCommand { Action = "connect", Address = dev.Address, Brand = dev.Brand?.ToString() });
                    };

                    Grid.SetColumn(info, 0);
                    Grid.SetColumn(btn, 1);
                    grid.Children.Add(info);
                    grid.Children.Add(btn);
                    row.Child = grid;
                    PairedListPanel.Children.Add(row);
                }
            }

            bool hasDual = snapshot.Common.Connected && snapshot.Common.Features.Contains("dual");
            DualCard.Visibility = hasDual ? Visibility.Visible : Visibility.Collapsed;
            if (!hasDual) return;

            if (snapshot.ActiveBrand == BrandId.Oppo && snapshot.Oppo is { } oppo)
            {
                DualToggle.IsOn = oppo.DualConnection;
                RebuildDualDevices(oppo.DualDevices, oppo.CanManageDualDevices, oppo.CanForgetDualDevices, oppo.CanSetDualPriority);
            }
            else if (snapshot.ActiveBrand == BrandId.Soundcore && snapshot.Soundcore is { } sc)
            {
                DualToggle.IsOn = sc.DualConnection;
                RebuildDualDevices(sc.DualDevices, canManage: true, canForget: true, canPriority: false);
            }
        }
        finally
        {
            _suppress = false;
        }
    }

    private void RebuildDualDevices(List<DualDeviceDto> devices, bool canManage, bool canForget, bool canPriority)
    {
        DualDevicesPanel.Children.Clear();
        foreach (DualDeviceDto d in devices)
        {
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(d.Name) ? d.Id : d.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            string statusLine = d.Priority ? (d.Connected ? "Connected • Priority" : "Priority") : (d.Connected ? "Connected" : "Disconnected");
            info.Children.Add(new TextBlock { Text = statusLine, FontSize = 11.5, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            if (canPriority)
            {
                var priBtn = new Button { Content = d.Priority ? "Clear priority" : "Set priority" };
                priBtn.Click += async (_, _) => await WorkerClient.Instance.SendCommandAsync(new IpcCommand
                {
                    Action = "dual_priority",
                    Address = d.Priority ? null : d.Id
                });
                Grid.SetColumn(priBtn, 1);
                grid.Children.Add(priBtn);
            }

            if (canManage)
            {
                var actBtn = new Button { Content = d.Connected ? "Disconnect" : "Connect" };
                actBtn.Click += async (_, _) => await WorkerClient.Instance.SendCommandAsync(new IpcCommand
                {
                    Action = "dual_device",
                    Address = d.Id,
                    StringValue = d.Connected ? "disconnect" : "connect"
                });
                Grid.SetColumn(actBtn, 2);
                grid.Children.Add(actBtn);
            }

            if (canForget)
            {
                var fgtBtn = new Button { Content = "Forget" };
                fgtBtn.Click += async (_, _) => await WorkerClient.Instance.SendCommandAsync(new IpcCommand
                {
                    Action = "dual_device",
                    Address = d.Id,
                    StringValue = "forget"
                });
                Grid.SetColumn(fgtBtn, 3);
                grid.Children.Add(fgtBtn);
            }

            row.Child = grid;
            DualDevicesPanel.Children.Add(row);
        }
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "refresh_devices" });

    private async void DualToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand { Action = "dual_toggle", BoolValue = DualToggle.IsOn });
    }
}
