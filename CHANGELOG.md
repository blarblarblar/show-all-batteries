# Changelog

All notable changes to **Show All Batteries** will be documented in this file.

## [1.1.0] - 2026-12-04

Major UI, customization, and telemetry update introducing Fluent Light/Dark theming, a Windows 11 tray flyout, 30-day battery history charts, and full in-app Settings.

### Added
- **Windows 11 Fluent Light & Dark Themes + Acrylic Backdrop**:
  - Added `ThemeManager`, `Themes/FluentDark.xaml`, and `Themes/FluentLight.xaml` with automatic Windows system theme sync (`System` default, plus manual `Dark` and `Light` modes).
  - Applied native Windows 11 DWM Acrylic backdrops (`DWMSBT_TRANSIENTWINDOW`) with clean solid fallback when transparency effects are disabled.
- **Quick-Glance System Tray Flyout**:
  - Added `TrayFlyoutWindow` anchored above the Windows 11 notification area with smooth slide/fade animations, live battery overview, click-to-inspect device, refresh, dashboard, and settings shortcuts.
- **Dynamic System Tray Icon**:
  - Added `TrayIconRenderer` to render a crisp high-DPI live battery level bar and low/critical warning badge directly on the tray icon, using immutable state keys for zero steady-state GDI allocations.
- **30-Day Battery History, Discharge Insights & Interactive Chart**:
  - Added `BatteryHistoryService`, `BatteryHistoryModels`, and `BatteryHistoryChartControl` to record rolling 30-day device snapshots (`%LocalAppData%\ShowAllBatteries\battery_history.json`) with debounced persistence.
  - Computes observed discharge ETA, average drain rate, last-charged timestamp, and charge cadence with multi-range interactive charts.
- **In-App Settings & Startup Registration**:
  - Added `SettingsView`, `SettingsService`, `AppSettings` (`%LocalAppData%\ShowAllBatteries\settings.json`), and `StartupRegistrationService` (`HKCU\...\Run` with `--startup`).
  - Supports customizing theme mode, dynamic tray icon, Start with Windows, Gentle/Critical thresholds and cooldowns, Critical alert sound, Full Charge notices (70–100% target), and fullscreen alert suppression.
- **Fullscreen & Focus Assist Alert Suppression**:
  - Added `UserNotificationStateService` using Win32 `SHQueryUserNotificationState` so popups never interrupt fullscreen apps/games, presentation mode, Windows Quiet Time / Focus Assist, or the lock screen.
- **Navigation & Modular Detail View**:
  - Added `NavDeviceItemControl` sidebar navigation and extracted `BatteryHealthSection` for cleaner device detail presentation.
- **Keychron Sleep Timer Helper Script**:
  - Added `Scripts/Set-KeychronSleepTimers.ps1` to read, customize, or reset idle/sleep timers on Keychron wireless keyboards over Raw HID.
- **Expanded E2E Test Coverage (11 Gates)**:
  - Added E2E gates for Settings persistence / Dynamic Tray Icon / Flyout / Alert rules and Battery History persistence / Discharge ETA / Chart ranges.

### Fixed
- Added `InvalidateStaleRuntimeConfigOnSelfContainedPublish` in `ShowAllBatteries.csproj` to prevent self-contained publishes from reusing a stale framework-dependent `runtimeconfig.json`.

---

## [1.0.0] - 2026-11-27

Initial public release of **Show All Batteries** for Windows 11.

### Highlights
- **Multi-Protocol Wireless Battery Monitoring**:
  - **Logitech HID++ 2.0**: Support for Logi Bolt, Unifying, Lightspeed receivers, and direct USB connections, including receiver-side pairing table (`0xB5`) lookups and identity caching to handle sleep cycles and Logi Options+ contention cleanly.
  - **Razer HID (90-Byte Feature Reports)**: Support for Razer HyperPolling Wireless Dongles and USB-C wired modes (DeathAdder V4 Pro, DeathAdder V3 Pro, Viper V3 Pro, Viper V2 Pro, Basilisk V3 Pro) with strict CRC and transaction/command validation against Synapse contention.
  - **Keychron Ultra-Link 8K & Raw HID**: Instant paired-device identification and live connection detection via `0xFFC1` without interfering with Keychron Launcher (`0xFF60`), plus support for `0xA4` and `0xB3/0x06` battery queries.
  - **Bluetooth Classic, BLE GATT & Apple Continuity**: Windows PnP battery reporting, BLE GATT Battery Service (`0x180F`/`0x2A19`), BLE Battery Health telemetry (`0x2BEA`/`0x2BEB`), and passive Apple Continuity BLE beacon decoding for AirPods Max (Lightning & USB-C) and AirPods.
- **Smart Deduplication & Connection Stability**:
  - Deduplicates multi-transport devices (e.g., wireless dongle + Bluetooth or USB-C charging).
  - Sleep hysteresis and charging-contention grace windows prevent UI flicker, while inactive devices are automatically hidden from the active dashboard.
  - Real-time hardware plug/unplug refresh via `WM_DEVICECHANGE`.
- **Charging ETA & Device Detail View**:
  - Li-ion CC/CV charging time-remaining tooltips dynamically refined by live observed charge rates.
  - Per-device Detail View displaying battery health tier (`Good` / `Fair` / `Poor`), relative maximum capacity, and charge cycle count when exposed by hardware.
- **Two-Tier Low Battery Notices**:
  - Non-intrusive, non-focus-stealing on-screen notices with click-to-inspect: **Gentle (< 25%, hourly)** and **Critical (< 10%, every 15 minutes)** with immediate escalation and automatic dismissal on charging or recovery.
  - Conveniently toggleable from the system tray menu.
- **Low-Impact System Tray Architecture**:
  - Native Windows 11 dark title bar and dark dashboard UI with custom device artwork (standard & charging variants) and Preview Mode.
  - Single-instance enforcement, silent tray startup (`--startup` / `--minimized`), live tray tooltip summary, and adaptive polling (5 s foreground / 30 s background).
- **Automated E2E Performance Verification**:
  - Ships with a 9-gate WPF end-to-end performance & stability test suite executed automatically during Release builds via `build.ps1`.
