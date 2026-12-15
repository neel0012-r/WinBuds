using System.Runtime.InteropServices;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;

namespace WinBuds.Worker.Tray;

/// <summary>
/// Ultra-lightweight native GDI+ Win11 Tray Quick-Panel popup (0 WebView2, 0 WPF).
/// Opens near the tray icon on left-click; dismisses on outside click or Escape.
/// </summary>
internal sealed class NativeQuickPanel : IDisposable
{
    private const string PanelClassName = "WinBudsNativeQuickPanel";
    private static bool _classRegistered;

    private readonly Win32Interop.WndProcDelegate _wndProc;
    private readonly nint _hwnd;
    private readonly nint _fontFamily;
    private readonly List<(Win32Interop.RECT Bounds, Action OnClick)> _hitTargets = [];

    private IpcSnapshot _snapshot = new();
    private double _dpiScale = 1.0;
    private int _hoverIndex = -1;
    private bool _visible;

    public event Action<IpcCommand>? CommandRequested;
    public event Action? OpenDashboardRequested;

    public NativeQuickPanel()
    {
        _wndProc = WndProc;
        if (!_classRegistered)
        {
            var wc = new Win32Interop.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
                lpfnWndProc = _wndProc,
                hInstance = Win32Interop.GetModuleHandleW(null),
                lpszClassName = PanelClassName
            };
            Win32Interop.RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        Win32Interop.GdipCreateFontFamilyFromName("Segoe UI Variable Text", nint.Zero, out _fontFamily);
        if (_fontFamily == nint.Zero)
            Win32Interop.GdipCreateFontFamilyFromName("Segoe UI", nint.Zero, out _fontFamily);

        _hwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED,
            PanelClassName, "WinBuds Quick Panel", Win32Interop.WS_POPUP,
            0, 0, 340, 260, nint.Zero, nint.Zero, Win32Interop.GetModuleHandleW(null), nint.Zero);
    }

    public bool IsVisible => _visible;

    public void UpdateSnapshot(IpcSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (_visible) Render();
    }

    public void Toggle(Win32Interop.POINT anchorPt)
    {
        if (_visible)
        {
            Hide();
            return;
        }

        uint dpi = Win32Interop.GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0 : 1.0;

        int w = S(344);
        int h = _snapshot.Common.Connected ? S(256) : S(168);

        var workArea = new Win32Interop.RECT();
        Win32Interop.SystemParametersInfoW(0x0030 /* SPI_GETWORKAREA */, 0, ref workArea, 0);

        int x = Math.Clamp(anchorPt.X - w / 2, workArea.Left + S(12), Math.Max(workArea.Left + S(12), workArea.Right - w - S(12)));
        int y = Math.Clamp(workArea.Bottom - h - S(12), workArea.Top + S(12), Math.Max(workArea.Top + S(12), workArea.Bottom - h - S(12)));

        Render(x, y, w, h);
        Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_SHOW);
        Win32Interop.SetForegroundWindow(_hwnd);
        _visible = true;
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _hoverIndex = -1;
        Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
    }

    private int S(int dip) => Math.Max(1, (int)Math.Round(dip * _dpiScale));
    private float Sf(float dip) => Math.Max(1f, (float)(dip * _dpiScale));

    private void Render()
    {
        uint dpi = Win32Interop.GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0 : 1.0;
        var workArea = new Win32Interop.RECT();
        Win32Interop.SystemParametersInfoW(0x0030, 0, ref workArea, 0);
        int w = S(344);
        int h = _snapshot.Common.Connected ? S(256) : S(168);
        int x = workArea.Right - w - S(12);
        int y = workArea.Bottom - h - S(12);
        Render(x, y, w, h);
    }

    private void Render(int x, int y, int w, int h)
    {
        _hitTargets.Clear();
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        nint memDc = Win32Interop.CreateCompatibleDC(screenDc);

        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };

        nint hBmp = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out _, nint.Zero, 0);
        nint oldBmp = Win32Interop.SelectObject(memDc, hBmp);

        Win32Interop.GdipCreateFromHDC(memDc, out nint g);
        Win32Interop.GdipSetSmoothingMode(g, 4); // AntiAlias
        Win32Interop.GdipSetTextRenderingHint(g, 5); // ClearTypeGridFit

        // Background rounded dark glass card
        FillRoundedRect(g, 0, 0, w - 1, h - 1, Sf(14), 0xF5151922);
        StrokeRoundedRect(g, 0.5f, 0.5f, w - 2, h - 2, Sf(14), 0x4038BDF8, Sf(1));

        int pad = S(16);
        CommonState c = _snapshot.Common;

        // Header: Device Name + Status pill
        string title = string.IsNullOrEmpty(c.Name) ? "WinBuds" : c.Name;
        DrawText(g, title, Sf(14.5f), bold: true, 0xFFF1F5F9, pad, S(14), w - pad * 2 - S(90), S(24), leftAlign: true);

        string statusLabel = c.Connected ? "Connected" : (_snapshot.Connecting ? "Connecting" : "Offline");
        uint statusBg = c.Connected ? 0x3010B981u : 0x2894A3B8u;
        uint statusFg = c.Connected ? 0xFF34D399 : 0xFFCBD5E1;
        FillRoundedRect(g, w - pad - S(82), S(15), S(82), S(22), Sf(11), statusBg);
        DrawText(g, statusLabel, Sf(10.5f), bold: true, statusFg, w - pad - S(82), S(15), S(82), S(22), leftAlign: false);

        if (c.Connected)
        {
            // Battery row (L, R, Case)
            int cardY = S(48);
            int cardW = (w - pad * 2 - S(16)) / 3;
            int cardH = S(58);
            DrawBatteryTile(g, "Left", c.Battery[0], pad, cardY, cardW, cardH);
            DrawBatteryTile(g, "Right", c.Battery[1], pad + cardW + S(8), cardY, cardW, cardH);
            DrawBatteryTile(g, "Case", c.Battery[2], pad + (cardW + S(8)) * 2, cardY, cardW, cardH);

            // Noise Control segmented bar
            int ancY = S(120);
            DrawText(g, "Noise Control", Sf(11f), bold: false, 0xFF94A3B8, pad, ancY, S(150), S(18), leftAlign: true);

            int pillY = S(142);
            int pillH = S(34);
            string activeNoise = c.NoisePending ?? c.Noise ?? string.Empty;
            string[] pills = BuildNoisePills(c);
            int pillW = (w - pad * 2 - S(8) * (pills.Length - 1)) / pills.Length;

            for (int i = 0; i < pills.Length; i++)
            {
                string modeKey = pills[i];
                int px = pad + i * (pillW + S(8));
                bool selected = IsModeGroupActive(modeKey, activeNoise);
                bool hovered = _hitTargets.Count == _hoverIndex;
                uint bg = selected ? 0xFF0EA5E9u : (hovered ? 0x3538BDF8u : 0xFF1F2633u);
                uint fg = selected ? 0xFFFFFFFF : 0xFFE2E8F0;

                FillRoundedRect(g, px, pillY, pillW, pillH, Sf(9), bg);
                string label = modeKey.StartsWith("ANC", StringComparison.Ordinal) ? "ANC" : modeKey;
                DrawText(g, label, Sf(11.5f), bold: selected, fg, px, pillY, pillW, pillH, leftAlign: false);

                string targetMode = ResolveTargetMode(modeKey, c);
                var rect = new Win32Interop.RECT { Left = px, Top = pillY, Right = px + pillW, Bottom = pillY + pillH };
                _hitTargets.Add((rect, () => CommandRequested?.Invoke(new IpcCommand { Action = "anc", StringValue = targetMode })));
            }

            // Bottom row: Low Latency toggle + Open Dashboard CTA
            int botY = S(194);
            int botH = S(38);
            bool hasGame = c.Features.Contains("game");
            if (hasGame)
            {
                bool llOn = c.LowLatency == true;
                int halfW = (w - pad * 2 - S(8)) / 2;
                bool hov1 = _hitTargets.Count == _hoverIndex;
                FillRoundedRect(g, pad, botY, halfW, botH, Sf(10), llOn ? 0x3538BDF8 : (hov1 ? 0xFF283142 : 0xFF1E2430));
                if (llOn) StrokeRoundedRect(g, pad, botY, halfW, botH, Sf(10), 0xAA38BDF8, Sf(1));
                DrawText(g, llOn ? "Low Latency: On" : "Low Latency: Off", Sf(11.5f), bold: llOn, llOn ? 0xFF7DD3FC : 0xFFCBD5E1, pad, botY, halfW, botH, leftAlign: false);
                _hitTargets.Add((
                    new Win32Interop.RECT { Left = pad, Top = botY, Right = pad + halfW, Bottom = botY + botH },
                    () => CommandRequested?.Invoke(new IpcCommand { Action = "low_latency", BoolValue = !llOn })));

                int openX = pad + halfW + S(8);
                bool hov2 = _hitTargets.Count == _hoverIndex;
                FillRoundedRect(g, openX, botY, halfW, botH, Sf(10), hov2 ? 0xFF38BDF8 : 0xFF0284C7);
                DrawText(g, "Open WinBuds", Sf(12f), bold: true, 0xFFFFFFFF, openX, botY, halfW, botH, leftAlign: false);
                _hitTargets.Add((
                    new Win32Interop.RECT { Left = openX, Top = botY, Right = openX + halfW, Bottom = botY + botH },
                    () => { Hide(); OpenDashboardRequested?.Invoke(); }));
            }
            else
            {
                bool hov = _hitTargets.Count == _hoverIndex;
                FillRoundedRect(g, pad, botY, w - pad * 2, botH, Sf(10), hov ? 0xFF38BDF8 : 0xFF0284C7);
                DrawText(g, "Open WinBuds Dashboard", Sf(12f), bold: true, 0xFFFFFFFF, pad, botY, w - pad * 2, botH, leftAlign: false);
                _hitTargets.Add((
                    new Win32Interop.RECT { Left = pad, Top = botY, Right = w - pad, Bottom = botY + botH },
                    () => { Hide(); OpenDashboardRequested?.Invoke(); }));
            }
        }
        else
        {
            DrawText(g, _snapshot.StatusText, Sf(11.5f), bold: false, 0xFF94A3B8, pad, S(50), w - pad * 2, S(36), leftAlign: true);

            int botY = S(106);
            int botH = S(38);
            int halfW = (w - pad * 2 - S(8)) / 2;

            bool hov1 = _hitTargets.Count == _hoverIndex;
            FillRoundedRect(g, pad, botY, halfW, botH, Sf(10), hov1 ? 0xFF283142 : 0xFF1F2633);
            DrawText(g, "Reconnect", Sf(12f), bold: true, 0xFFE2E8F0, pad, botY, halfW, botH, leftAlign: false);
            _hitTargets.Add((
                new Win32Interop.RECT { Left = pad, Top = botY, Right = pad + halfW, Bottom = botY + botH },
                () => CommandRequested?.Invoke(new IpcCommand { Action = "connect" })));

            int openX = pad + halfW + S(8);
            bool hov2 = _hitTargets.Count == _hoverIndex;
            FillRoundedRect(g, openX, botY, halfW, botH, Sf(10), hov2 ? 0xFF38BDF8 : 0xFF0284C7);
            DrawText(g, "Open WinBuds", Sf(12f), bold: true, 0xFFFFFFFF, openX, botY, halfW, botH, leftAlign: false);
            _hitTargets.Add((
                new Win32Interop.RECT { Left = openX, Top = botY, Right = openX + halfW, Bottom = botY + botH },
                () => { Hide(); OpenDashboardRequested?.Invoke(); }));
        }

        Win32Interop.GdipDeleteGraphics(g);

        var ptDst = new Win32Interop.POINT { X = x, Y = y };
        var size = new Win32Interop.SIZE { cx = w, cy = h };
        var ptSrc = new Win32Interop.POINT { X = 0, Y = 0 };
        var blend = new Win32Interop.BLENDFUNCTION
        {
            BlendOp = Win32Interop.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32Interop.AC_SRC_ALPHA
        };

        Win32Interop.UpdateLayeredWindow(_hwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, Win32Interop.ULW_ALPHA);

        Win32Interop.SelectObject(memDc, oldBmp);
        Win32Interop.DeleteObject(hBmp);
        Win32Interop.DeleteDC(memDc);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);
    }

    private void DrawBatteryTile(nint g, string label, BatteryLevel? level, int x, int y, int w, int h)
    {
        FillRoundedRect(g, x, y, w, h, Sf(10), 0xFF1D2330);
        DrawText(g, label, Sf(10.5f), bold: false, 0xFF94A3B8, x + S(8), y + S(6), w - S(16), S(16), leftAlign: true);

        string pctText = level is null ? "—" : $"{level.Percent}%{(level.Charging ? " ⚡" : "")}";
        uint pctColor = level is null ? 0xFF64748B : (level.Percent <= 20 && !level.Charging ? 0xFFF87171 : 0xFFF8FAFC);
        DrawText(g, pctText, Sf(13.5f), bold: true, pctColor, x + S(8), y + S(22), w - S(16), S(20), leftAlign: true);

        int barY = y + h - S(9);
        int barW = w - S(16);
        FillRoundedRect(g, x + S(8), barY, barW, S(4), Sf(2), 0xFF2D3648);
        if (level is not null)
        {
            int fillW = Math.Max(S(4), (int)Math.Round(barW * (level.Percent / 100.0)));
            uint barCol = level.Percent <= 20 && !level.Charging ? 0xFFEF4444 : (level.Charging ? 0xFF34D399 : 0xFF38BDF8);
            FillRoundedRect(g, x + S(8), barY, fillW, S(4), Sf(2), barCol);
        }
    }

    private static string[] BuildNoisePills(CommonState c)
    {
        var list = new List<string>();
        if (c.NoiseModes.Contains("Off")) list.Add("Off");
        if (c.NoiseModes.Any(m => m.StartsWith("ANC", StringComparison.Ordinal)) || c.NoiseModes.Contains("Adaptive")) list.Add("ANC");
        if (c.NoiseModes.Contains("Transparency")) list.Add("Transparency");
        return list.Count > 0 ? [.. list] : ["Off", "ANC", "Transparency"];
    }

    private static bool IsModeGroupActive(string pillKey, string activeNoise) => pillKey switch
    {
        "ANC" => activeNoise.StartsWith("ANC", StringComparison.Ordinal) || activeNoise == "Adaptive",
        _ => string.Equals(pillKey, activeNoise, StringComparison.OrdinalIgnoreCase)
    };

    private static string ResolveTargetMode(string pillKey, CommonState c)
    {
        if (pillKey != "ANC") return pillKey;
        if (c.NoiseModes.Contains("ANC")) return "ANC";
        if (c.NoiseModes.Contains("ANC-Deep")) return "ANC-Deep";
        if (c.NoiseModes.Contains("ANC-Medium")) return "ANC-Medium";
        return c.NoiseModes.FirstOrDefault(m => m.StartsWith("ANC", StringComparison.Ordinal)) ?? "ANC";
    }

    private void FillRoundedRect(nint g, float x, float y, float w, float h, float r, uint argb)
    {
        nint path = CreateRoundedPath(x, y, w, h, r);
        Win32Interop.GdipCreateSolidFill(argb, out nint brush);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);
    }

    private void StrokeRoundedRect(nint g, float x, float y, float w, float h, float r, uint argb, float width)
    {
        nint path = CreateRoundedPath(x, y, w, h, r);
        Win32Interop.GdipCreatePen1(argb, width, 2, out nint pen);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeletePath(path);
    }

    private static nint CreateRoundedPath(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        Win32Interop.GdipCreatePath(0, out nint path);
        Win32Interop.GdipAddPathArc(path, x, y, d, d, 180, 90);
        Win32Interop.GdipAddPathArc(path, x + w - d, y, d, d, 270, 90);
        Win32Interop.GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
        Win32Interop.GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
        Win32Interop.GdipClosePathFigure(path);
        return path;
    }

    private void DrawText(nint g, string text, float ptSize, bool bold, uint argb, float x, float y, float w, float h, bool leftAlign)
    {
        if (_fontFamily == nint.Zero) return;
        Win32Interop.GdipCreateFont(_fontFamily, ptSize, bold ? 1 : 0, 2 /* UnitPixel */, out nint font);
        Win32Interop.GdipCreateStringFormat(0, 0, out nint fmt);
        Win32Interop.GdipSetStringFormatAlign(fmt, leftAlign ? 0 : 1);
        Win32Interop.GdipSetStringFormatLineAlign(fmt, 1);
        Win32Interop.GdipCreateSolidFill(argb, out nint brush);
        var rect = new Win32Interop.RectF(x, y, w, h);
        Win32Interop.GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeleteStringFormat(fmt);
        Win32Interop.GdipDeleteFont(font);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32Interop.WM_ACTIVATE:
                if (((int)wParam & 0xFFFF) == Win32Interop.WA_INACTIVE)
                {
                    Hide();
                }
                return nint.Zero;

            case Win32Interop.WM_KEYDOWN when (int)wParam == Win32Interop.VK_ESCAPE:
                Hide();
                return nint.Zero;

            case Win32Interop.WM_MOUSEMOVE:
            {
                int mx = (short)(lParam.ToInt64() & 0xFFFF);
                int my = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                int idx = HitTest(mx, my);
                if (idx != _hoverIndex)
                {
                    _hoverIndex = idx;
                    if (_visible) Render();
                }
                return nint.Zero;
            }

            case Win32Interop.WM_LBUTTONUP:
            {
                int mx = (short)(lParam.ToInt64() & 0xFFFF);
                int my = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                int idx = HitTest(mx, my);
                if (idx >= 0)
                {
                    _hitTargets[idx].OnClick();
                }
                return nint.Zero;
            }
        }
        return Win32Interop.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private int HitTest(int x, int y)
    {
        for (int i = 0; i < _hitTargets.Count; i++)
        {
            Win32Interop.RECT r = _hitTargets[i].Bounds;
            if (x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom) return i;
        }
        return -1;
    }

    public void Dispose()
    {
        if (_hwnd != nint.Zero) Win32Interop.DestroyWindow(_hwnd);
        if (_fontFamily != nint.Zero) Win32Interop.GdipDeleteFontFamily(_fontFamily);
    }
}
