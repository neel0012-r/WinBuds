using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinBuds.Core.Ipc;
using WinBuds.Core.Storage;
using WinBuds.Core.Updates;
using WinBuds.UI.Services;

namespace WinBuds.UI.Pages;

public sealed partial class SettingsPage : Page, ISnapshotPage
{
    private const string TaskName = @"\WinBuds\WinBudsWorker";
    private bool _suppress;
    private string _repoSlug = WinBudsSettings.DefaultRepoSlug;

    public SettingsPage()
    {
        InitializeComponent();
        OnSnapshot(WorkerClient.Instance.Latest);
        _ = RefreshStartupToggleAsync();
    }

    private async Task RefreshStartupToggleAsync()
    {
        bool present = await Task.Run(IsScheduledTaskPresent);
        DispatcherQueue.TryEnqueue(() =>
        {
            _suppress = true;
            try
            {
                StartupToggle.IsOn = present;
            }
            finally
            {
                _suppress = false;
            }
        });
    }

    public void OnSnapshot(IpcSnapshot snapshot)
    {
        _suppress = true;
        try
        {
            _repoSlug = snapshot.Settings.RepoSlug;
            QuickPanelToggle.IsOn = snapshot.Settings.ShowQuickPanelOnTrayClick;
            NotifToggle.IsOn = snapshot.Settings.ShowBatteryNotifications;
        }
        finally
        {
            _suppress = false;
        }
    }

    private static bool IsScheduledTaskPresent()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p?.WaitForExit(1500);
            return p?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SetScheduledTask(bool enable)
    {
        try
        {
            if (enable)
            {
                string workerExe = Path.Combine(AppContext.BaseDirectory, "WinBuds.Worker.exe");
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Create /TN \"{TaskName}\" /TR \"\\\"{workerExe}\\\"\" /SC ONLOGON /RL LIMITED /F",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                p?.WaitForExit(3000);
            }
            else
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Delete /TN \"{TaskName}\" /F",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                p?.WaitForExit(3000);
            }
        }
        catch { }
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        SetScheduledTask(StartupToggle.IsOn);
    }

    private async void QuickPanelToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand
        {
            Action = "set_setting",
            Key = "showQuickPanelOnTrayClick",
            BoolValue = QuickPanelToggle.IsOn
        });
    }

    private async void NotifToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand
        {
            Action = "set_setting",
            Key = "showBatteryNotifications",
            BoolValue = NotifToggle.IsOn
        });
        await WorkerClient.Instance.SendCommandAsync(new IpcCommand
        {
            Action = "set_setting",
            Key = "showConnectNotifications",
            BoolValue = NotifToggle.IsOn
        });
    }

    private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            UpdateReleaseInfo? rel = await UpdateChecker.CheckLatestAsync(_repoSlug, WinBudsSettings.AppVersion, CancellationToken.None);
            if (rel is null)
            {
                UpdateStatusText.Text = $"Version {WinBudsSettings.AppVersion} — Could not reach GitHub Releases ({_repoSlug}).";
                InstallUpdateBtn.Visibility = Visibility.Collapsed;
            }
            else if (rel.IsUpdateAvailable)
            {
                UpdateStatusText.Text = $"Update available: {rel.TagName} ({rel.AssetName})";
                InstallUpdateBtn.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Text = $"You are on the latest version ({WinBudsSettings.AppVersion}).";
                InstallUpdateBtn.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            UpdateStatusText.Text = "Update check failed.";
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void InstallUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!UpdateChecker.LaunchInstallerUpdate(AppContext.BaseDirectory, _repoSlug))
        {
            UpdateStatusText.Text = "WinBudsSetup.exe not found in installation folder.";
        }
    }
}
