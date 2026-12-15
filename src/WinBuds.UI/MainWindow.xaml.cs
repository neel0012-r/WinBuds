using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinBuds.Core.Ipc;
using WinBuds.Core.Storage;
using WinBuds.UI.Pages;
using WinBuds.UI.Services;

namespace WinBuds.UI;

public sealed partial class MainWindow : Window
{
    private long _lastNoticeSeq;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public static MainWindow? Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;

        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);
        VersionBadgeText.Text = WinBudsSettings.AppVersion;

        ApplyWindowBrandingAndSize();

        WorkerClient.Instance.SnapshotReceived += OnSnapshotReceived;
        WorkerClient.Instance.Start();

        Closed += (_, _) =>
        {
            WorkerClient.Instance.SnapshotReceived -= OnSnapshotReceived;
            SystemBackdrop = null;
            // Exit completely so closed UI consumes 0.0 MB RAM
            DispatcherQueue.TryEnqueue(() => Application.Current.Exit());
        };

        NavView.SelectedItem = NavView.MenuItems[0];
        NavigateTo("Home");
    }

    private void ApplyWindowBrandingAndSize()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(icoPath)) AppWindow.SetIcon(icoPath);

            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-192.png");
            if (File.Exists(pngPath)) TitleLogoImg.Source = new BitmapImage(new Uri(pngPath));

            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = GetDpiForWindow(hwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;

            int w = (int)Math.Round(940 * scale);
            int h = (int)Math.Round(650 * scale);
            DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            int x = area.WorkArea.X + (area.WorkArea.Width - w) / 2;
            int y = area.WorkArea.Y + (area.WorkArea.Height - h) / 2;
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
        }
        catch
        {
            // Keep default bounds if DisplayArea unavailable
        }
    }

    private void OnSnapshotReceived(IpcSnapshot snap)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SidebarDeviceName.Text = snap.Common.Connected && !string.IsNullOrEmpty(snap.Common.Name)
                ? snap.Common.Name
                : "No earbuds";
            SidebarStatusText.Text = snap.Common.Connected ? "Connected" : snap.StatusText;

            EqNavItem.IsEnabled = !snap.Common.Connected || snap.Common.Features.Contains("eq");
            GesturesNavItem.IsEnabled = !snap.Common.Connected || snap.Common.Features.Contains("controls");

            if (!string.IsNullOrEmpty(snap.LastNotice) && snap.NoticeSeq > _lastNoticeSeq)
            {
                _lastNoticeSeq = snap.NoticeSeq;
                NoticeBanner.Title = "Notice";
                NoticeBanner.Message = snap.LastNotice;
                NoticeBanner.IsOpen = true;
            }

            if (ContentFrame.Content is ISnapshotPage page)
            {
                page.OnSnapshot(snap);
            }
        });
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateTo(tag);
        }
    }

    public void NavigateTo(string tag)
    {
        Type target = tag switch
        {
            "Equalizer" => typeof(EqualizerPage),
            "Gestures" => typeof(GesturesPage),
            "Devices" => typeof(DevicesPage),
            "Settings" => typeof(SettingsPage),
            _ => typeof(HomePage)
        };

        if (ContentFrame.CurrentSourcePageType != target)
        {
            ContentFrame.Navigate(target);
        }

        if (ContentFrame.Content is ISnapshotPage page)
        {
            page.OnSnapshot(WorkerClient.Instance.Latest);
        }
    }
}

public interface ISnapshotPage
{
    void OnSnapshot(IpcSnapshot snapshot);
}
