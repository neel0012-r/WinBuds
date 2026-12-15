# WinBuds

**Native Windows 10/11 companion app for OnePlus, OPPO, realme, DIZO, and Soundcore earbuds.**  
*Ultra-light split engine (`0.0%` idle CPU, `0.0 MB` closed UI RAM, `WinUI 3 + MicaBackdrop`, zero WebView2).*

---

## Key Features

- **Split Process Architecture:**
  - `WinBuds.Worker.exe` — Headless Win32 system tray host with `WM_DEVICECHANGE` Bluetooth wake (`0.0%` idle CPU when disconnected), native GDI+ **Tray Quick-Panel** popup, and Windows alerts.
  - `WinBuds.UI.exe` — Native Windows 11 Settings-style `WinUI 3 + MicaBackdrop` dashboard (`Home`, `Equalizer`, `Gestures`, `Devices`, `Settings`) that exits completely (`0.0 MB` UI RAM) when closed.
- **Supported Earbuds (Over Windows Winsock `AF_BTH` RFCOMM — no driver required):**
  - **OnePlus / OPPO / realme / DIZO** (140+ models via embedded `models.json` & `FeatureSync` engine)
  - **Anker Soundcore** (40 models)
- **Focused Controls:** Live L / R / Case battery & wear detection, Noise Control (Off / ANC + depth / Transparency), Equalizer presets & custom sliders + BassWave, per-bud Gesture customization, Low Latency (Game Mode), Dual Connection manager, and Find My Earbuds.
- **Slim Dark Mica Online Installer (`WinBudsSetup.exe`, Rust `< 4 MB`):** Powered by Rust (`tao` + `wry` WebView2 + native Windows 11 Mica Alt), fetching `WinBuds-win-x64.zip` / `WinBuds-app.zip` delta patches from GitHub Releases with SHA-256 verification and an animated Gradient Blue Ambient Glow progress bar.

---

## Build & Package

Requires **.NET 10 SDK** (and **Rust** `cargo` to compile `installer-rs/` locally, or push/tag to build automatically via GitHub Actions) on Windows 10/11 (`x64`):

```powershell
# Run unit tests
& "C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe" test tests\WinBuds.Tests\WinBuds.Tests.csproj -p:Platform=x64 -c Release

# Build WinBudsSetup.exe + full & delta release zips in .\publish\
.\build-release.ps1
```

---

## License & Credits

Released under the **[GNU General Public License v3.0 or later](LICENSE)** (`GPL-3.0-or-later`).

- Derived from **[QuickBuds](https://github.com/spizganed/QuickBuds)** (`Copyright (C) 2026 spizganed`, `GPL-3.0-or-later`).
- Soundcore protocol tables derived from **[OpenSCQ30](https://github.com/Oppzippy/OpenSCQ30)** (`Copyright (C) 2026 Kyle Scheuing`, `GPL-3.0-or-later`).
- See [NOTICE](NOTICE) for full attributions and trademark disclaimers.
