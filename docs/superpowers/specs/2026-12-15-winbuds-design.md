# WinBuds — Architecture & Design Specification

**Date:** 2026-12-15  
**License:** `GPL-3.0-or-later` (Derived from [spizganed/QuickBuds](https://github.com/spizganed/QuickBuds) & OpenSCQ30)  
**Target Platform:** Windows 10 / 11 (`x64`, `.NET 10` + `Microsoft.WindowsAppSDK 2.3.1` / `WinUI 3`)

---

## 1. Intent & Why

Build **WinBuds**: a clean, native, Windows-first open-source companion app for **OPPO / OnePlus / realme / DIZO** (140+ models) and **Anker Soundcore** (40 models) earbuds/headphones — porting the battle-tested Bluetooth protocols from **QuickBuds** onto the **CrossBeam Split-Process Engine**:

- **Zero background bloat:** No WebView2, no Chromium, no Electron, no Tauri.
- **`0.0%` idle CPU** in the background worker (`WinBuds.Worker.exe`), using event-driven sockets, Win32 tray icon, and Named Pipe IPC.
- **`0.0 MB` UI RAM when closed:** `WinBuds.UI.exe` (`WinUI 3 + MicaBackdrop`) exits completely when the dashboard is closed, and reopens instantaneously from the system tray.
- **80–90% high-value features only:** Clean, intuitive Windows 11 Settings aesthetic without mobile/cross-platform clutter.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals
1. **Clean Native Windows 11 UX:** Windows 11 Settings-style `WinUI 3 + MicaBackdrop` dashboard (`Home`, `Equalizer`, `Gestures`, `Devices`, `Settings`) + fast lightweight **Tray Quick-Panel** on tray left-click so ANC & battery are 1 click away without opening the full dashboard.
2. **Ultra-Light Background Worker (`WinBuds.Worker`):** Headless `WinExe` running native Winsock Bluetooth (`AF_BTH` RFCOMM + SDP), tray icon, battery/connection toast notifications, and User-SID Named Pipe IPC.
3. **80–90% Core Earbud Features:**
   - Auto-detect & auto-connect paired earbuds (`OPPO/OnePlus/realme/DIZO` + `Soundcore`), manual device picker/reconnect, and remembered address fallback.
   - Live **Left / Right / Case** battery levels + charging/wear state (`InEar`, `Out`, `InCase`).
   - **Noise Control:** `Off`, `ANC` (with model-supported intensity levels: Low / Medium / High / Smart / Adaptive), `Transparency`.
   - **Equalizer:** Built-in presets, Custom 6/8-band EQ sliders, `BassWave` / Dynamic Sound sliders (where supported).
   - **Controls & Gestures:** Per-bud Single / Double / Triple Tap, Hold, Slide, and Call gesture mapping + Soundcore button reset.
   - **Quick Toggles & Settings:** Low Latency (Game Mode), Wear Detection / Auto Play-Pause, Wind Noise Reduction, Dual Connection device list (connect/disconnect/forget/priority), Find My Earbuds (locator tone), Prompt Volume / Touch Lock, Firmware & Model info.
   - **Windows Integration:** Startup toggle (`HKCU\...\Run` or Scheduled Task), Native Windows Toast Notifications (connected, low battery), Built-in GitHub Release Delta Updater.
4. **Online Installer (`WinBudsSetup.exe`):** Small online bootstrapper that fetches `WinBuds-win-x64.zip` + SHA-256 directly from GitHub Releases with a **WinUI 3-style Mica dark glass window and animated Gradient Blue Ambient Glow progress bar**.
5. **Full GPL-3.0-or-Later Compliance:** Preserves `LICENSE`, `spizganed` & `OpenSCQ30` copyright/credits, removes QuickBuds telemetry (`report-worker`) and QuickBuds self-updater URLs, and uses distinct WinBuds branding & app IDs.

### Non-Goals (Intentionally Dropped 10–20% Bloat)
- No Android/Linux/macOS code, no Tauri/WebView2.
- No 27-language localization files (clean English UI).
- No Pixel-Art / Glass-with-6-wallpapers / Material theme engine (clean native Windows 11 Dark/Light Mica).
- No Cloudflare telemetry (`usage_ping`) or remote feedback report worker.
- No Hearing Profile audio-tone generator test, Ear-tip Fit Test, Phone-side Spatializer, or Find-My-Phone ringer.
- No unfinished Samsung Galaxy Buds driver (`Brand::ALL` in QuickBuds also excludes Samsung).

### Anti-Goals
- Never keep a hidden WebView2 or hidden WinUI window alive in RAM when the user closes the dashboard.
- Never poll Bluetooth sockets in a tight CPU loop; use blocking/async wait + event-driven timers (`0.0%` idle CPU).
- Never point auto-updates or telemetry at `spizganed/QuickBuds` servers.

---

## 3. Constraints & Technical Decisions

### Toolchain Constraint (Verified on Machine)
- `.NET 10 SDK` + `Microsoft.WindowsAppSDK 2.3.1` (`WinUI 3`) + `.NET Framework 4.x csc.exe` are installed (`C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe`).
- `cargo` / `rustc` / `git` are **not** installed on this machine.

### Approaches Considered
1. **Approach 1 (Selected): Pure `.NET 10` + `WinUI 3` Split Engine (`WinBuds.Core` + `WinBuds.Worker` + `WinBuds.UI`)**
   - Ports QuickBuds's sans-IO Rust `core/` (`oppo` + `soundcore` + `feature_sync` + `models.json`) and `desktop-tauri/src/bt.rs` (Winsock `AF_BTH` RFCOMM + SDP) to clean C# `.NET 10`.
   - Builds and tests natively today with zero Rust toolchain needed; guarantees CrossBeam-grade `0.0%` idle CPU and `0 MB` closed UI RAM.
2. **Approach 2 (Rejected): Hybrid Rust `buds_core.dll` + `.NET 10` Shell**
   - Requires installing `rustup` + MSVC C++ Linker before anything can compile.

### Key Installer Decision (Important Tradeoff to Confirm)
The user requested:
1. A lightweight online installer that fetches the app from GitHub Releases so the app storage isn't bundled in the installer.
2. WinUI 3 look & feel with an animated **Gradient Blue Ambient Glow** loading bar.

**Technical Reality:**
- Compiling the installer *itself* as a self-contained `.NET 10 + WinUI 3` executable bundles the `.NET 10` + `Windows App SDK` runtime (~80–100 MB), defeating the "lightweight online installer without app storage inside" goal (and framework-dependent WinUI 3 won't run on a fresh PC that lacks `.NET 10` + WASDK).
- **Recommended Solution (Best of Both Worlds):**
  - Build `WinBudsSetup.exe` the same way `CrossBeamSetup.cs` works: a **`~75 KB` standalone native-ready `.NET Framework 4.x` WPF executable** (compiled via `csc.exe`, runs on 100% of Windows 10/11 PCs with zero prerequisites).
  - Style it to match **WinUI 3 + Windows 11 Mica Dark** (`DwmSetWindowAttribute` dark titlebar + Mica/Acrylic backdrop, Fluent rounded cards/buttons, Segoe UI Variable typography) featuring a smooth **animated Gradient Blue Ambient Glow progress bar** (`#0EA5E9` → `#38BDF8` → `#60A5F5` with soft radial bloom sweeping forward during download/extract).
  - Fetches `WinBuds-win-x64.zip` + `.sha256` from GitHub Releases (also supports `--local-zip` for offline testing, `--update` for delta patches, and `--uninstall`).

*(If the user strictly prefers a `.NET 10 + WinUI 3` project for the installer despite the ~80–100 MB runtime size, that can be swapped later — we highlight this clearly for sign-off.)*

---

## 4. System Architecture

```
┌────────────────────────────────────────────────────────────────────┐
│                        WinBuds.Core (.NET 10)                      │
│  • Brand & RFCOMM Transport (Win32 Bluetooth + Winsock AF_BTH/SDP) │
│  • OppoDriver (OPPO/OnePlus/realme/DIZO + embedded models.json)    │
│  • SoundcoreDriver (40 models table + packet codec + presets)      │
│  • FeatureSync engine (optimistic pending + ACK/push confirmation) │
│  • Named Pipe IPC protocol (User-SID ACL), SettingsStore, Updater  │
└───────────────────▲──────────────────────────────▲─────────────────┘
                    │                              │
     ┌──────────────┴──────────────┐    ┌──────────┴──────────────────┐
     │   WinBuds.Worker.exe        │    │     WinBuds.UI.exe          │
     │   (Headless WinExe)         │◄──►│   (WinUI 3 + MicaBackdrop)  │
     │ • 0.0% idle CPU             │IPC │ • Launches on demand        │
     │ • Native Win32 Tray Icon    │Pipe│ • Home / EQ / Gestures /    │
     │ • Native Tray Quick-Flyout  │    │   Devices / Settings        │
     │ • Native Toast Alerts       │    │ • Exits to 0 MB RAM on close│
     │ • Auto-connect BT ACL watch │    └─────────────────────────────┘
     └─────────────────────────────┘
```

### Component Breakdown

1. **`WinBuds.Core`** (`src/WinBuds.Core`)
   - **`Bluetooth/`**: P/Invoke wrapper for `Ws2_32.dll` and `Bthprops.cpl` matching `QuickBuds/desktop-tauri/src/bt.rs`:
     - `BluetoothFindFirstDevice` with `fIssueInquiry = 0` (paired/cached only), `BluetoothSetServiceState` (`0x110B` A2DP + `0x111E` HFP) on manual connect.
     - **OPPO (`connect_oppo`):** `connect()` with `port = 0` and `serviceClassId` (`0x079A...` → `0x1107...` using OPPO base UUID), falling back to `PLAIN_SPP` (`0x1101`) only if both return `WSAEADDRNOTAVAIL`.
     - **Soundcore (`connect_listed`):** `WSALookupServiceBeginW(NS_BTH, L2CAP 0x0100, LUP_FLUSHCACHE | LUP_RETURN_BLOB)` + binary SDP element parser matching Soundcore vendor UUIDs (`0CF12D31-FAC3-4553-BD80-D6832E7xxxxx`) or `PLAIN_SPP`, then `connect()` with resolved RFCOMM `port`.
     - Socket `SO_RCVTIMEO = 50 ms` (`WSAETIMEDOUT` is a non-fatal read boundary).
   - **`Protocol/Common/`**: `IBudsDriver`, `CommonState` (battery normalized to `%` or raw step+max, wear, noise mode, low latency, active feature keys), `FeatureSync` state machine (`ACK_MS = 3000`, `WAIT_MS = 3000`, `RESTART_MS = 15000`, per-key busy lock, FIFO queue, `Confirm::Read`/`Push`/`Ack`, `ToastKind`).
   - **`Protocol/Oppo/`**: `OppoFramer` / `OppoProtocol` (`0xAA` frame parser, `0x010D`, `0x0403` switches, ANC modes, 6-band EQ + BassWave, gestures, `0x040B` dual device, embedded `models.json` + `ModelProfile` + `RowRules`).
   - **`Protocol/Soundcore/`**: `SoundcorePacket`, `SoundcoreModels` (40-model field table), `SoundcorePresets`, `SoundcoreDriver` (sound modes, 8-band DRC EQ, buttons, dual connection, one-byte settings).
   - **`Ipc/` & `Storage/` & `Updates/`**:
     - `WorkerIpcProtocol` over User-SID `NamedPipeServerStream` (`MaxNumberOfServerInstances = 8`, 4-byte length-prefixed JSON framing: async non-blocking state broadcast `push` + request/ACK `command` messages, with UI pipe retry/backoff on Worker cold-start).
     - Brand-aware IPC DTOs (`CommonState` + `OppoState` / `SoundcoreState` payloads for EQ, Gestures, Dual Connection, and `FeatureSync` error/toast notices) so UI gates sub-controls cleanly per model/brand.
     - `%LocalAppData%\WinBuds\settings.json` (last case level per MAC, remembered buds, user preferences).
     - `UpdateChecker` queries GitHub Releases API only; actual binary replacement delegates to `WinBudsSetup.exe --update` (copied to `%TEMP%` so locked binaries and `WinBudsSetup.exe` itself can update safely).

2. **`WinBuds.Worker`** (`src/WinBuds.Worker`)
   - Single-instance mutex (`Local\WinBuds.Worker.{UserSID}`).
   - Event-driven Bluetooth session thread:
     - **True `0.0%` Idle CPU when Disconnected:** Subscribes to `RegisterDeviceNotification` (`WM_DEVICECHANGE` / `GUID_BTHPORT_DEVICE_INTERFACE`) on the worker message loop so no polling timer runs while disconnected; wakes on BT radio/ACL changes.
     - Implements `8000 ms` `Silent` service skip (in-memory skip set cleared on manual `Connect`), `Brand.Detect` fallback for remembered MACs / known names, and immediate `LidClose` reconnect suppression.
     - Relies on `OppoDriver`'s internal `5 min` `0x0106` battery poll timer (`next_wake()`/`tick()`) without adding a duplicate Worker timer.
   - **Native Win32 System Tray Icon & Quick-Panel:**
     - **Left-click:** Opens a crisp, DPI-aware native Win32 layered/GDI+ **Quick-Panel Popup** above the tray (connected buds, L/R/Case battery bars, 1-click `ANC / Transparency / Off` pills, Low Latency toggle, "Open WinBuds" button), dismissing cleanly on outside click or `Escape` — **zero WebView2 / WPF / WinForms**.
     - **Right-click:** Context menu (`Open WinBuds`, `Quick ANC Cycle`, `Connect / Disconnect`, `Quit` with `Shell_NotifyIcon(NIM_DELETE)` cleanup).
   - **Native Windows Toast Notifications:** Optional notification on earbuds connect / low battery (< 20%).
   - **Idle Footprint:** Working-set trim (`SetProcessWorkingSetSize(-1, -1)`), `0.0%` idle CPU.

3. **`WinBuds.UI`** (`src/WinBuds.UI` — `WinUI 3` + `MicaBackdrop`)
   - Connects to `WinBuds.Worker` via Named Pipe IPC with short retry/backoff on cold launch (auto-launches `WinBuds.Worker.exe` silently if not running).
   - **NavigationView (Windows 11 Settings style, compact & scroll-free Home):**
     - **Home:** Connected earbud card (device name, model badge, L / R / Case battery rings + wear badges), Noise Control segmented selector (`Off` / `ANC` + depth selector when supported / `Transparency`), Quick Toggles (`Low Latency`, `Wear Detection`, `Wind Noise Reduction`, `Find My Buds` button).
     - **Equalizer:** Preset selector + 6/8-band vertical EQ sliders + `BassWave` / Dynamic Sound controls (gated by connected brand/model capabilities).
     - **Gestures:** Left & Right bud tap/double/triple/hold/slide dropdowns + call gesture switches + reset button (gated by model).
     - **Devices:** Paired Bluetooth earbuds switcher (Connect / Reconnect / Remembered list) + Dual Connection manager (connect/disconnect/forget/priority).
     - **Settings:** Canonical **Windows Startup** toggle using Windows Scheduled Task (`\WinBuds\WinBudsWorker`, matching `WinBudsSetup` so there is zero registry/task drift), Tray Quick-Panel & Notifications toggles, Check for Updates (launches `%TEMP%\WinBudsSetup.exe --update`), Open-Source Credits & GPL-3.0-or-later License info.
   - **Close Behavior:** Closing the window **terminates `WinBuds.UI.exe` cleanly** (`0.0 MB` UI RAM); the Worker stays alive in the tray.

4. **`WinBudsSetup.exe`** (`installer/WinBudsSetup.cs`)
   - Standalone online installer (`.NET Framework 4.x` WPF + `DwmExtendFrameIntoClientArea` + `DWMWA_USE_IMMERSIVE_DARK_MODE` + `DWMWA_SYSTEMBACKDROP_TYPE` Dark Mica, with `#FF1C1C1E` fallback on Win10/RDP).
   - **Gradient Blue Ambient Glow Loading Bar:** Smooth animated blue/cyan gradient fill with soft radial/linear ambient bloom outside the clipped progress track (`0%` → `100%`).
   - Fetches `WinBuds-win-x64.zip` + `.sha256` from configured GitHub Releases (`--repo` configurable; `--local-zip` validates `coreclr.dll` for full vs delta patch + optional sibling `.sha256`; `--update` reads `InstallLocation` from Uninstall registry; `--uninstall` cleans Scheduled Task, shortcuts, registry, and files).
   - **Graceful Process Stop:** Filters processes by current `SessionId`, sends graceful close so tray icons clean up (`NIM_DELETE`), waits ~1.5s, then falls back to terminate before overwriting binaries.
   - Registers Scheduled Task `\WinBuds\WinBudsWorker`, creates Start Menu & Desktop shortcuts, registers Add/Remove Programs uninstall entry, and launches `WinBuds.Worker.exe` + `WinBuds.UI.exe`.

5. **`WinBuds.Tests`** (`tests/WinBuds.Tests`)
   - xUnit tests verifying:
     - `OppoProtocol` framing/decoding & `RowRules` against QuickBuds's own `testdata/row_fixtures.json` & `feature_sync_scenarios.json`.
     - `SoundcoreDriver` packet parsing against QuickBuds's recorded `demo.rs` packets.
     - `WorkerIpcProtocol` serialization & `SettingsStore` persistence.

---

## 5. Build, Packaging & GPL-3.0 Compliance

- `build-release.ps1` (modeled on `CrossBeam/build-release.ps1`):
  - Runs `WinBuds.Tests`.
  - Publishes `WinBuds.Worker` and `WinBuds.UI` (`win-x64`, self-contained `.NET 10 + WASDK 2.3.1`), merges into `publish/app/`, strips `.pdb`, stamps `.runtime-id`.
  - Outputs `WinBuds-win-x64.zip` (+ `.sha256`), lightweight delta patch `WinBuds-app.zip` (+ `.sha256`), and `WinBudsSetup.exe`.
- **GPL-3.0-or-later Compliance:**
  - Root `LICENSE` = GNU GPL v3.
  - `NOTICE` / `README.md` / Settings → About clearly credit `spizganed/QuickBuds` (`Copyright (C) 2026 spizganed`, GPL-3.0-or-later) and `OpenSCQ30` (`Kyle Scheuing`, GPL-3.0-or-later).

---

## 6. Left to Implementation Plan

- Exact mapping of QuickBuds's `oppo/` and `soundcore/` test fixtures into `WinBuds.Tests`.
- Custom vector/XAML icons for L/R earbuds, charging case, ANC states, and `WinBuds.ico` / `tray.ico` generation.
- GitHub repo owner/slug placeholder configuration in `UpdateChecker` & `WinBudsSetup.cs` (defaulting cleanly and overrideable via `--repo` / settings until the user pushes to their GitHub repo).
