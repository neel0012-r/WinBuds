using System.Runtime.InteropServices;
using WinBuds.Core.Ipc;
using WinBuds.Worker.Bluetooth;

namespace WinBuds.Worker.Tray;

internal sealed class TrayIconHost : IDisposable
{
    private const string HostClassName = "WinBudsTrayHostWindow";
    private const uint WM_TRAYICON = Win32Interop.WM_APP + 1;
    private const uint WM_MARSHAL_INVOKE = Win32Interop.WM_APP + 2;

    private const nuint MenuOpenUi = 1001;
    private const nuint MenuQuickAnc = 1002;
    private const nuint MenuConnect = 1003;
    private const nuint MenuExit = 1004;

    private readonly Win32Interop.WndProcDelegate _wndProc;
    private readonly nint _hwnd;
    private readonly nint _hTrayIcon;
    private readonly nint _hAppIcon;
    private readonly DeviceChangeMonitor _deviceMonitor;
    private readonly NativeQuickPanel _quickPanel;
    private readonly Queue<Action> _uiQueue = new();
    private readonly object _queueLock = new();

    private IpcSnapshot _snapshot = new();

    public event Action? OpenUiRequested;
    public event Action? BluetoothDeviceChanged;
    public event Action<IpcCommand>? CommandRequested;
    public event Action? ExitRequested;

    public TrayIconHost()
    {
        _wndProc = WndProc;
        var wc = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = _wndProc,
            hInstance = Win32Interop.GetModuleHandleW(null),
            lpszClassName = HostClassName
        };
        Win32Interop.RegisterClassExW(ref wc);

        _hwnd = Win32Interop.CreateWindowExW(
            0, HostClassName, "WinBudsTrayHost", 0,
            0, 0, 0, 0, nint.Zero, nint.Zero, Win32Interop.GetModuleHandleW(null), nint.Zero);

        _hTrayIcon = LoadIcon("tray.ico", 32);
        _hAppIcon = LoadIcon("app.ico", 64);

        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hTrayIcon,
            szTip = "WinBuds"
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_ADD, ref nid);

        _deviceMonitor = new DeviceChangeMonitor(_hwnd);
        _quickPanel = new NativeQuickPanel();
        _quickPanel.CommandRequested += cmd => CommandRequested?.Invoke(cmd);
        _quickPanel.OpenDashboardRequested += () => OpenUiRequested?.Invoke();
    }

    public void UpdateSnapshot(IpcSnapshot snapshot)
    {
        InvokeOnMessageLoop(() =>
        {
            _snapshot = snapshot;
            _quickPanel.UpdateSnapshot(snapshot);

            string tip = snapshot.Common.Connected && !string.IsNullOrEmpty(snapshot.Common.Name)
                ? $"WinBuds — {snapshot.Common.Name}"
                : "WinBuds — Waiting for earbuds";
            if (tip.Length > 120) tip = tip[..120];

            var nid = new Win32Interop.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = Win32Interop.NIF_TIP,
                szTip = tip
            };
            Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_MODIFY, ref nid);
        });
    }

    public void ShowNotification(string title, string message)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(message)) return;
        InvokeOnMessageLoop(() =>
        {
            var nid = new Win32Interop.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = Win32Interop.NIF_INFO,
                szTip = "WinBuds",
                szInfoTitle = title.Length > 60 ? title[..60] : title,
                szInfo = message.Length > 240 ? message[..240] : message,
                dwInfoFlags = Win32Interop.NIIF_USER | Win32Interop.NIIF_LARGE_ICON | Win32Interop.NIIF_RESPECT_QUIET_TIME,
                hBalloonIcon = _hAppIcon != nint.Zero ? _hAppIcon : _hTrayIcon
            };
            Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_MODIFY, ref nid);
        });
    }

    public void InvokeOnMessageLoop(Action action)
    {
        lock (_queueLock)
        {
            _uiQueue.Enqueue(action);
        }
        Win32Interop.PostMessageW(_hwnd, WM_MARSHAL_INVOKE, nint.Zero, nint.Zero);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32Interop.WM_CLOSE:
                Win32Interop.PostQuitMessage(0);
                return nint.Zero;

            case WM_MARSHAL_INVOKE:
                while (true)
                {
                    Action? act;
                    lock (_queueLock)
                    {
                        if (_uiQueue.Count == 0) break;
                        act = _uiQueue.Dequeue();
                    }
                    act();
                }
                return nint.Zero;

            case Win32Interop.WM_DEVICECHANGE:
                if (DeviceChangeMonitor.IsRelevantDeviceChange(wParam))
                {
                    BluetoothDeviceChanged?.Invoke();
                }
                return nint.Zero;

            case WM_TRAYICON:
            {
                int ev = (int)(lParam.ToInt64() & 0xFFFF);
                if (ev == Win32Interop.WM_LBUTTONUP)
                {
                    if (_snapshot.Settings.ShowQuickPanelOnTrayClick)
                    {
                        Win32Interop.GetCursorPos(out Win32Interop.POINT pt);
                        _quickPanel.Toggle(pt);
                    }
                    else
                    {
                        OpenUiRequested?.Invoke();
                    }
                }
                else if (ev == Win32Interop.WM_LBUTTONDBLCLK)
                {
                    _quickPanel.Hide();
                    OpenUiRequested?.Invoke();
                }
                else if (ev == Win32Interop.WM_RBUTTONUP)
                {
                    _quickPanel.Hide();
                    ShowContextMenu();
                }
                return nint.Zero;
            }
        }
        return Win32Interop.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        nint menu = Win32Interop.CreatePopupMenu();
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuOpenUi, "Open WinBuds");
        if (_snapshot.Common.Connected)
        {
            Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuQuickAnc, "Cycle Noise Control");
            Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuConnect, "Disconnect");
        }
        else
        {
            Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuConnect, "Connect Earbuds");
        }
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_SEPARATOR, 0, null);
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuExit, "Quit WinBuds");

        Win32Interop.GetCursorPos(out Win32Interop.POINT pt);
        Win32Interop.SetForegroundWindow(_hwnd);
        uint cmd = Win32Interop.TrackPopupMenuEx(
            menu,
            Win32Interop.TPM_RIGHTALIGN | Win32Interop.TPM_BOTTOMALIGN | Win32Interop.TPM_RETURNCMD,
            pt.X, pt.Y, _hwnd, nint.Zero);
        Win32Interop.DestroyMenu(menu);

        if (cmd == MenuOpenUi) OpenUiRequested?.Invoke();
        else if (cmd == MenuQuickAnc) CycleAnc();
        else if (cmd == MenuConnect) CommandRequested?.Invoke(new IpcCommand { Action = _snapshot.Common.Connected ? "disconnect" : "connect" });
        else if (cmd == MenuExit) ExitRequested?.Invoke();
    }

    private void CycleAnc()
    {
        var modes = _snapshot.Common.NoiseModes;
        if (modes.Count == 0) return;
        string? cur = _snapshot.Common.NoisePending ?? _snapshot.Common.Noise;
        int idx = cur is null ? -1 : modes.IndexOf(cur);
        string next = modes[(idx + 1) % modes.Count];
        CommandRequested?.Invoke(new IpcCommand { Action = "anc", StringValue = next });
    }

    private static nint LoadIcon(string fileName, int size)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path)) return nint.Zero;
        return Win32Interop.LoadImageW(nint.Zero, path, Win32Interop.IMAGE_ICON, size, size, Win32Interop.LR_LOADFROMFILE);
    }

    public void Dispose()
    {
        _quickPanel.Dispose();
        _deviceMonitor.Dispose();

        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref nid);

        if (_hwnd != nint.Zero) Win32Interop.DestroyWindow(_hwnd);
        if (_hTrayIcon != nint.Zero) Win32Interop.DestroyIcon(_hTrayIcon);
        if (_hAppIcon != nint.Zero) Win32Interop.DestroyIcon(_hAppIcon);
    }
}
