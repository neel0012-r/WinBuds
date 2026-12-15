using System.Runtime.InteropServices;
using WinBuds.Worker.Tray;

namespace WinBuds.Worker.Bluetooth;

/// <summary>
/// Listens for Windows WM_DEVICECHANGE Bluetooth radio / device arrival & removal events
/// so the background worker does zero polling when earbuds are disconnected (0.0% idle CPU).
/// </summary>
internal sealed class DeviceChangeMonitor : IDisposable
{
    // GUID_BTHPORT_DEVICE_INTERFACE {0850302A-B344-4fda-9BE9-90576B8D46F0}
    private static readonly Guid GuidBthPortDeviceInterface = new("0850302A-B344-4fda-9BE9-90576B8D46F0");
    // GUID_DEVINTERFACE_BLUETOOTH_LE_DEVICE / Audio generic
    private static readonly Guid GuidBluetoothAudio = new("6994AD04-93EF-11D0-A3CC-00A0C9223196");

    private readonly nint _hDevNotifyBth;
    private readonly nint _hDevNotifyAudio;

    public DeviceChangeMonitor(nint hwnd)
    {
        _hDevNotifyBth = RegisterForInterface(hwnd, GuidBthPortDeviceInterface);
        _hDevNotifyAudio = RegisterForInterface(hwnd, GuidBluetoothAudio);
    }

    private static nint RegisterForInterface(nint hwnd, Guid interfaceGuid)
    {
        var filter = new Win32Interop.DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = (uint)Marshal.SizeOf<Win32Interop.DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = Win32Interop.DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = interfaceGuid,
            dbcc_name = string.Empty
        };
        return Win32Interop.RegisterDeviceNotificationW(hwnd, ref filter, Win32Interop.DEVICE_NOTIFY_WINDOW_HANDLE);
    }

    public static bool IsRelevantDeviceChange(nint wParam)
    {
        uint ev = (uint)wParam.ToInt64();
        return ev is Win32Interop.DBT_DEVICEARRIVAL
            or Win32Interop.DBT_DEVICEREMOVECOMPLETE
            or Win32Interop.DBT_DEVNODES_CHANGED;
    }

    public void Dispose()
    {
        if (_hDevNotifyBth != nint.Zero) Win32Interop.UnregisterDeviceNotification(_hDevNotifyBth);
        if (_hDevNotifyAudio != nint.Zero) Win32Interop.UnregisterDeviceNotification(_hDevNotifyAudio);
    }
}
