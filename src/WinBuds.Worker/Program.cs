using System.Diagnostics;
using System.Security.Principal;
using WinBuds.Core.Ipc;
using WinBuds.Core.Storage;
using WinBuds.Worker.Bluetooth;
using WinBuds.Worker.Ipc;
using WinBuds.Worker.Tray;

namespace WinBuds.Worker;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            var gdiSmoke = new Win32Interop.GdiplusStartupInput { GdiplusVersion = 1 };
            Win32Interop.GdiplusStartup(out nint smokeToken, ref gdiSmoke, nint.Zero);
            try
            {
                using var smokeTray = new TrayIconHost();
                return 0;
            }
            finally
            {
                if (smokeToken != nint.Zero) Win32Interop.GdiplusShutdown(smokeToken);
            }
        }

        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        string mutexName = $"Local\\WinBuds.Worker.{sid}";
        using var singleInstance = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        var gdiInput = new Win32Interop.GdiplusStartupInput { GdiplusVersion = 1 };
        Win32Interop.GdiplusStartup(out nint gdiToken, ref gdiInput, nint.Zero);

        try
        {
            var settingsStore = new SettingsStore();
            using var session = new BluetoothSessionManager(settingsStore);
            using var tray = new TrayIconHost();
            using var ipc = new WorkerIpcServer(
                () => session.CurrentSnapshot,
                cmd =>
                {
                    if (cmd.Action == "launch_ui")
                    {
                        LaunchUi();
                        return;
                    }
                    if (cmd.Action == "quit")
                    {
                        tray.InvokeOnMessageLoop(() => Win32Interop.PostQuitMessage(0));
                        return;
                    }
                    session.EnqueueCommand(cmd);
                });

            session.SnapshotChanged += snap =>
            {
                tray.UpdateSnapshot(snap);
                ipc.BroadcastSnapshot(snap);
            };
            session.NotificationRequested += (title, msg) => tray.ShowNotification(title, msg);

            tray.OpenUiRequested += LaunchUi;
            tray.BluetoothDeviceChanged += () => session.Wake();
            tray.CommandRequested += cmd => session.EnqueueCommand(cmd);
            tray.ExitRequested += () => Win32Interop.PostQuitMessage(0);

            ipc.Start();
            session.Start();

            // Trim idle working set once initialized
            Win32Interop.SetProcessWorkingSetSize(Win32Interop.GetCurrentProcess(), -1, -1);

            while (Win32Interop.GetMessageW(out Win32Interop.MSG msg, nint.Zero, 0, 0) > 0)
            {
                Win32Interop.TranslateMessage(ref msg);
                Win32Interop.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            Win32Interop.GdiplusShutdown(gdiToken);
        }

        return 0;
    }

    private static void LaunchUi()
    {
        string uiExe = Path.Combine(AppContext.BaseDirectory, "WinBuds.UI.exe");
        if (!File.Exists(uiExe)) return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uiExe,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore launch errors if UI is not adjacent during dev test
        }
    }
}
