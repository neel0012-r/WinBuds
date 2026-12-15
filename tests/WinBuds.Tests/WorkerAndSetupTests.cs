using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using WinBuds.Core.Bluetooth;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Storage;
using WinBuds.Worker.Bluetooth;
using WinBuds.Worker.Ipc;
using WinBuds.Worker.Tray;
using Xunit;

namespace WinBuds.Tests;

public sealed class WorkerAndSetupTests
{
    [Fact]
    public void ShellNotifyIconWTargetsShell32AndDoesNotThrowEntryPointNotFound()
    {
        MethodInfo? mi = typeof(Win32Interop).GetMethod(nameof(Win32Interop.Shell_NotifyIconW), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(mi);
        DllImportAttribute? attr = mi!.GetCustomAttribute<DllImportAttribute>();
        Assert.NotNull(attr);
        Assert.Equal("shell32.dll", attr!.Value, ignoreCase: true);

        // Invoke NIM_DELETE with zero HWND: must return false cleanly without EntryPointNotFoundException
        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = nint.Zero,
            uID = 1
        };
        bool ok = Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref nid);
        Assert.False(ok);
    }

    [Fact]
    public async Task WorkerIpcServerDropsStalledClientsAndDeliversLatestSnapshot()
    {
        IpcSnapshot latest = new() { StatusText = "initial" };
        using var server = new WorkerIpcServer(() => latest, _ => { }, $"WinBuds.TestPipe.{Guid.NewGuid():N}");
        server.Start();

        string pipeName = typeof(WorkerIpcServer)
            .GetField("_pipeName", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(server) as string ?? throw new InvalidOperationException();

        // Client 1: disconnects immediately mid-session
        using (var transient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await transient.ConnectAsync(2000);
            _ = await IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(transient, CancellationToken.None);
        }

        // Client 2: stays connected and verifies rapid bursts converge in-order to latest snapshot
        using var healthy = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await healthy.ConnectAsync(2000);
        IpcSnapshot? initial = await IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(healthy, CancellationToken.None);
        Assert.Equal("initial", initial?.StatusText);

        for (int i = 1; i <= 5; i++)
        {
            latest = new IpcSnapshot { StatusText = $"snap-{i}" };
            server.BroadcastSnapshot(latest);
        }

        IpcSnapshot? lastRead = null;
        using var readCts = new CancellationTokenSource(2000);
        while (!readCts.IsCancellationRequested)
        {
            lastRead = await IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(healthy, readCts.Token);
            if (lastRead?.StatusText == "snap-5") break;
        }
        Assert.Equal("snap-5", lastRead?.StatusText);
    }

    [Fact]
    public void BluetoothSessionManagerClearsLidSuppressionWhenDeviceDisconnects()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "winbuds-sess-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SettingsStore(Path.Combine(tempDir, "settings.json"));
            using var mgr = new BluetoothSessionManager(store);

            // Simulate LidClose suppression for MAC 0xAABBCCDDEEFF while still ACL connected
            mgr.SimulateLidCloseForTest(0xAABBCCDDEEFF);
            Assert.True(mgr.IsLidCloseSuppressed);

            // Re-evaluating with device still Connected=true keeps suppression active
            mgr.UpdateLidSuppressionFromPairedCache([new PairedBluetoothDevice(0xAABBCCDDEEFF, "OnePlus Buds 4", true, BrandId.Oppo)]);
            Assert.True(mgr.IsLidCloseSuppressed);

            // Once Windows reports device Disconnected (Connected=false), lid suppression clears for next case open
            mgr.UpdateLidSuppressionFromPairedCache([new PairedBluetoothDevice(0xAABBCCDDEEFF, "OnePlus Buds 4", false, BrandId.Oppo)]);
            Assert.False(mgr.IsLidCloseSuppressed);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
