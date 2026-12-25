# Show All Batteries

A lightweight, native Windows 11 desktop & system tray app — with first-class [Muelle](https://github.com/crafter-station/Muelle) top-bar support — that monitors live battery levels, charging status, estimated time to full charge, 30-day battery history & discharge insights, and battery health across all of your wireless peripherals in one clean Fluent UI dashboard.

![Platform](https://img.shields.io/badge/platform-Windows%2011%20(x64)-0078D4)
![.NET](https://img.shields.io/badge/.NET-10.0%20LTS%20WPF-512BD4)
![Shell](https://img.shields.io/badge/shell-Windows%2011%20%2B%20Muelle-0EA5E9)
![Version](https://img.shields.io/badge/version-2.1.0-10B981)

## Features

- **Unified Multi-Protocol Hardware Monitoring & Colorway Identity**
  - **Logitech HID++ 2.0**: Logi Bolt (`0xC548`), Unifying (`0xC52B`/`0xC532`), Lightspeed receivers, and direct USB connections — reads receiver pairing & live Bolt link-presence tables (`0xB5`, zero RF traffic) and `extendedModelId` SKU/colorways, recovering waking mice immediately without `WM_DEVICECHANGE`, deduplicating multi-slot pairings, and preserving active visibility across sleep cycles and `Logi Options+` / `openlogi-agent` contention.
  - **Razer 90-Byte HID Protocol**: Razer HyperPolling Wireless Dongles and USB-C wired modes (DeathAdder V4 Pro, DeathAdder V3 Pro, Viper V3 Pro, Viper V2 Pro, Basilisk V3 Pro, and standalone HyperPolling dongles) with strict transaction/command/CRC validation to prevent Razer Synapse contention glitches.
  - **Keychron Ultra-Link 8K & Raw HID**: Instant paired-device identification and Connected/Inactive detection over `0xFFC1` (`0xB5/0x03`) without colliding with Keychron Launcher (`0xFF60`), plus optional `0xA4` keyboard battery and `0xB3/0x06` wireless mouse battery queries. Includes `Scripts/Set-KeychronSleepTimers.ps1` to view or adjust Keychron wireless idle/sleep timers over Raw HID.
  - **Bluetooth Classic, BLE GATT & Apple Continuity**: Windows PnP (`DEVPKEY_Bluetooth_Battery`), BLE GATT Battery Service (`0x180F` / `0x2A19`), plus passive Apple Continuity BLE beacon decoding (`0x004C` / `0x07`) for **Apple AirPods Pro 3** (with **Left / Right / Charging Case** multi-component readouts), **Apple AirPods Max** (Lightning & USB-C with hardware colorway grading), and AirPods models correlated with paired Windows Bluetooth devices.
- **Duplicate Companion-App Alert Silencing**
  - Automatically detects installed companion apps and system alert sources per device (**Logi Options+**, **Logitech G HUB**, **Razer Synapse**, **Keychron Launcher**, **Corsair iCUE**, **SteelSeries GG**, **MagicPods**, and **Windows Bluetooth Alerts**).
  - Provides a one-click, reversible **Other App Alerts** section inside each Device Detail View—plus a dismissible InfoBar when a newly added device has unmuted companion alerts—so only Show All Batteries notifies you.
- **Windows 11 Fluent Light & Dark Themes + Acrylic Backdrop**
  - Automatically follows your Windows Light/Dark mode preference by default (`System`, `Dark`, or `Light` selectable in Settings).
  - Native Windows 11 DWM Acrylic backdrops (`DWMWA_SYSTEMBACKDROP_TYPE`) with clean solid fallback when transparency effects are disabled.
- **Quick-Glance System Tray Flyout, Adaptive 4-Edge Taskbar & First-Class [Muelle](https://github.com/crafter-station/Muelle) Top-Bar Support**
  - Minimalist, icon-first tray flyout that automatically detects all 4 taskbar edges (**Top, Left, Right, Bottom**) and third-party macOS-style top menu bars (such as **[Muelle](https://github.com/crafter-station/Muelle)** and **MyDockFinder**), adjusting both anchor geometry and directional slide animations (`TaskbarEnvironmentService`).
  - High-DPI tray icon with 4 selectable styles in Settings (**Retro Cells**, **Fluent Spectrum**, **Monochrome Cells**, and **Classic Rainbow**) plus live battery level / charging indicators and automatic Windows Light/Dark taskbar contrast adaptation (`SystemUsesLightTheme`, tracked independently of App Theme). On proxy tray hosts like **Muelle**, non-blocking `NotifyIconSnapshotSync` keeps all 4 styles and Light/Dark transitions live inside the top menu bar with `0 ms` UI-thread overhead.
- **Compact Always-on-Top Mini-HUD & Concentric Activity-Ring Island**
  - Unified, razor-thin (`26 px`), hardware-composited Fluent battery pill supporting both **Dock Below Bar** mode (anchored cleanly below your top menu bar or desktop edge with zero overlap with Muelle's Notch, Bubble, Media Player, or AI Usage islands) and **Free-Floating Mini-HUD** mode (draggable freely in 2D across any connected monitor with magnetic work-area edge/corner snapping), grouping common peripheral categories together (`Mice → Keyboards → Headphones → Gamepads → Generic`).
  - **Muelle-Style Expand-on-Hover Concentric Activity-Ring Island (`MiniHudRadialIslandWindow`)**: Hover the resting `26 px` Mini Pill (`Expand on Hover` ON by default; click to toggle when OFF) to expand an Apple-Watch-inspired Concentric Activity-Ring Island on a clean, unbroken frosted canvas (illuminating a selection pill strictly on tile hover) in an equal-width auto-wrapping Bento Grid — displaying **Inner Charge `%`** and **Outer Projected Days Left** rings around each device's studio render (with an extensible `IMiniHudRingMetricProvider` plug-in framework for 3rd+ telemetry rings) plus compact `L · R · C` rows for multi-component AirPods Pro.
  - Supports **Lock Position**, mixed-DPI resize hygiene, automatic disconnected-monitor & shrunk-resolution `WorkArea` bounds clamping (`WM_DISPLAYCHANGE` / `SPI_SETWORKAREA`), click-device-to-inspect (`DeviceDetailView`), custom device alias tooltips, Fluent 2 right-click quick actions, and passive fullscreen auto-hide (`UserNotificationStateService`).
- **30-Day Battery History, Discharge Insights & Health Detail View**
  - Automatically records rolling 30-day battery snapshots to `%LocalAppData%\ShowAllBatteries\battery_history.json` (debounced persistence).
  - Interactive battery history chart with selectable time ranges plus observed discharge ETA, average drain rate, last-charged timestamp, and charge cadence.
  - Live Li-ion CC/CV charging curve ETA tooltips blended with observed real-time charge rates.
  - Per-device Detail View displaying overall health (`Good` ≥ 80%, `Fair` 60–79%, `Poor` < 60%), relative max capacity, and charge cycle count when exposed by hardware.
- **Smart Deduplication & Stability**
  - Automatically deduplicates dual-transport devices (e.g., switching between Logi Bolt and Bluetooth, or plugging in a wireless mouse via USB-C to charge).
  - Active-to-inactive sleep hysteresis and charging-contention grace periods prevent flickering during brief wireless sleep cycles.
  - Automatically hides inactive/disconnected devices, reacts instantaneously to USB/Bluetooth plug/unplug events via debounced `WM_DEVICECHANGE`, and performs a single coalesced fast refresh (~2 s) on PC wake via passive `SystemEvents.PowerModeChanged` (`Suspend` / `Resume`) while preserving accurate discharge rates across multi-hour PC sleep gaps.
- **Customizable Low-Battery & Full-Charge Notices (Focus-Assist Aware)**
  - Non-focus-stealing on-screen notices with click-to-inspect:
    - **Gentle Low Battery** (default `< 25%`, hourly — customizable threshold & cooldown).
    - **Critical Low Battery** (default `< 10%`, every 15 min — immediate escalation, optional alert sound).
    - **Full Charge Notice** (default `100%`, customizable target `70–100%`).
    - **Prolonged Full-Charge Longevity Nudge** (default `90 min` after reaching target charge — configurable `30 min`–`4 hr` dwell with one-click **Snooze 2 hr** and per-device **Mute** for docked/wired peripherals).
  - Automatically suppresses popups during fullscreen games/apps, presentations, Windows Quiet Time / Focus Assist, and lock screen via Win32 `SHQueryUserNotificationState`.
  - Dismisses open low-battery notices automatically as soon as a device starts charging or recovers.
- **Custom Device Aliases & Recently Inactive Devices Toggle**
  - Rename any device inline inside its Detail View (e.g., *"Desk MX Master"* or *"Travel AirPods"*) with one-click reset to the hardware default — persisted per canonical hardware key in `settings.json` and propagated across Dashboard cards, Sidebar nav, Tray Flyout, Tray Tooltip, and notices while preserving underlying hardware identity for icons, companion-app detection, and history logs.
  - Optional **Show Inactive** toggle (default OFF, synced between the Dashboard header and Settings) to surface recently disconnected or sleeping devices seen within the last 7 days in a visually separated, muted section with last-known `%` (including `L / R / Case`) and *"Last seen X ago"* timestamps — strictly excluded from low-battery/full-charge alerts, dynamic tray icons, tray tooltips, and charging animations.
- **Settings, Startup Registration & Low-Impact Tray Mode**
  - Dedicated Settings view persisted to `%LocalAppData%\ShowAllBatteries\settings.json`, including one-click **Start with Windows** (`HKCU\...\Run` with `--startup`).
  - Single-instance enforcement, adaptive polling (**5 seconds** foreground / **30 seconds** minimized to tray), live tray tooltip summary, and built-in **Preview Mode**.

## Installation

### Download Prebuilt Executable (Recommended)
1. Download `ShowAllBatteries-v2.1.0-win-x64.zip` from the [Releases](../../releases) page and verify its SHA-256 checksum listed in the release notes.
2. Extract `ShowAllBatteries.exe` to any folder (for example `%LocalAppData%\Programs\ShowAllBatteries\`) and run it — this is a self-contained **.NET 10 LTS** `win-x64` ReadyToRun single-file executable, so **no separate .NET runtime installation is required**.

### Upgrading & Rolling Back
All user configuration (`settings.json`), custom device aliases, hardware identities, and 30-day battery history (`battery_history.json`) are stored with atomic persistence under `%LocalAppData%\ShowAllBatteries\` and remain intact across upgrades and rollbacks.

- **Upgrade:**
  1. Right-click the Show All Batteries tray icon and choose **Exit**.
  2. Download the new release zip and replace `ShowAllBatteries.exe` in your existing folder.
  3. Launch `ShowAllBatteries.exe` — your settings, aliases, startup registration, and 30-day history carry over automatically.
- **Roll Back:**
  1. Right-click the tray icon and choose **Exit**.
  2. Replace `ShowAllBatteries.exe` with the executable from a previous release zip and relaunch.

> **Portable Distribution Note:** Show All Batteries intentionally ships as a portable, zero-installer folder executable with no background auto-update service or daemon; upgrades are clean, user-controlled binary swaps.

### Build from Source

**Requirements**
- Windows 10 (build 19041+) or Windows 11 (x64)
- [.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0) *(upgraded from .NET 8 in `v2.0.0`)*

**Build & Run Automated E2E Performance Tests**
```powershell
.\build.ps1
```

**Build & Publish Self-Contained Single-File Executable**
```powershell
.\build.ps1 -Publish
```
The published executable will be created in `publish\ShowAllBatteries.exe`.

**Skip E2E Perf Tests (Quick Build)**
```powershell
.\build.ps1 -SkipPerfTests
```

## Command-Line Options

| Flag | Description |
| --- | --- |
| `--startup` / `--minimized` | Launch silently into the system tray with low startup impact |
| `--diag` | Run hardware, Apple BLE beacon & Principle 0 hardware I/O telemetry audit (`diag_output.txt`) |
| `--test-alerts` | Run built-in low-battery alert throttling self-tests (`alert_test_output.txt`) |

## Hardware Stewardship (Principle 0)

> **Principle 0:** *Don't harm the battery (or the device) to learn about the battery.*

Every hardware provider routes active USB/HID/BLE probes through the centralized `DeviceTelemetryPolicy` guard (`Services/DeviceTelemetryPolicy.cs`):
- **Passive-first detection:** Wired USB presence uses passive OS enumeration with cached `HidDeviceDescriptor` metadata; Apple audio uses OS-filtered passive BLE scanning (`0x004C` + `[0x07, 0x19]`, `2 s` per-address sampling, `0` radio transmissions) and Windows PnP; Logitech Bolt/Unifying pairing and live Bolt link-presence reads use receiver-local tables (`0xB5`).
- **Decoupled active telemetry cadences:** Discharging wireless devices are queried at most every **3 minutes**, charging devices every **60 seconds**, and receiver-local status tables (`0xFFC1` / Bolt `0xB5`) every **15 seconds**.
- **Bounded backoff with instant event-driven recovery:** Companion-app contention yields cleanly (`15s → 30s → 60s` cap) and asleep wireless peripherals back off (`60s → 120s → 240s → 300s` cap) so radios are never nagged yet never wedge—and OS wake (`PowerModes.Resume`), USB/BT hot-plug (`WM_DEVICECHANGE`), or receiver-local Bolt link-up detection immediately resets backoff.
- **Attach-scoped negative capability caching:** Unsupported optional commands (such as Keychron `0xA4` on ZMK boards or BLE GATT `0x180F` on non-BAS devices) are probed at most once per physical attach and never re-sent; shared configuration channels (`0xFF60`) are never opened on stock ZMK boards (`0x12B0`/`0x12B1`).
- **Mandatory I/O budget gates for new devices:** Every new `IDeviceProvider` must expose a mockable transport seam, implement `IHardwareTelemetryProvider` for `--diag` telemetry, and pass multi-poll I/O budget assertions in `ShowAllBatteries.PerfTests`.

## Automated End-to-End Performance Test Suite

Every Release build automatically runs `Tests/ShowAllBatteries.PerfTests`, verifying 25 end-to-end gates:
1. Inactive device filtering & live connect/disconnect transitions
2. Peak scale (10 connected devices, 3 charging) under 50 ms
3. Growth scale (15 connected devices, 5 charging) under 50 ms
4. Single-device detail navigation & charging animation pause
5. GPU hygiene & adaptive foreground/background polling
6. Tray restore / window open latency under 50 ms
7. Steady-state memory stability across repeated poll and detail navigation cycles
8. Settings persistence, dynamic tray icon, flyout & alert gates
9. Battery history persistence, discharge ETA & chart ranges
10. Companion app alert detection, 1-click mute & newly-detected device banner
11. Apple AirPods Pro 3 BLE multi-component (`L / R / Case`) decoding & hardware identity
12. Sleep / wake burst coalescing, zero steady-state overhead & sleep-gap history continuity
13. Custom device aliases persistence, UI propagation across all surfaces & hardware-key isolation
14. Recently inactive devices toggle, 7-day hydration, `< 50 ms` latency & strict alert/tray/GPU guardrails
15. Adaptive 4-edge taskbar & Muelle top-bar flyout positioning and directional animation
16. `Monochrome Cells` Light/Dark rendering, restricted-tray host detection & 4-card Settings gating
17. Inline battery strip update latency (`< 50 ms`), fullscreen auto-hide, bounds clamping & GPU hygiene
18. Keychron HID guardrails (zero `0xFF60` spam on Q11 Ultra L/R, paired-slot cache persistence & rate limits)
19. All-provider Principle 0 I/O budgets (Razer, Logitech, BLE GATT, bounded contention/sleep backoff & wake recovery)
20. Real-process low startup CPU impact
21. Real-process single-instance enforcement
22. Logitech Bolt instant wake recovery (without `WM_DEVICECHANGE`), dual-slot + Bluetooth deduplication & 10-minute contention resilience
23. Real-process steady-state tray/strip soak CPU (`< 1%`), settled Working Set, `100%` charge pulse auto-stop & 1,000-frame BLE burst hygiene
24. Prolonged full-charge longevity nudge (dwell timers, unplug/drop/disconnect reset, fullscreen DND deferral, one-click Snooze & per-device opt-out persistence, custom aliases & zero extra hardware polls)
25. Free-floating Mini-HUD multi-monitor mixed-DPI placement, magnetic edge snapping, Lock Position, disconnected-monitor/shrunk-resolution bounds clamping, category grouping, 10-device Concentric Activity-Ring Island (clean-canvas Bento grid + extensible 3rd ring) & GPU hygiene

## Project Structure

- `App.xaml` / `App.xaml.cs` — Single-instance activation, CLI modes, and shared resources
- `MainWindow.xaml` / `MainWindow.xaml.cs` — Navigation shell, device grid, duplicate-alert InfoBar, Preview Mode, tray flyout host, `WM_DEVICECHANGE` hook, and detail/settings views
- `Themes/` — Windows 11 Fluent Dark (`FluentDark.xaml`) and Fluent Light (`FluentLight.xaml`) resource dictionaries
- `Controls/` — `TrayFlyoutWindow`, `InlineBatteryStripWindow`, `MiniHudRadialIslandWindow`, `SettingsView`, `DeviceDetailView`, `BatteryHistoryChartControl`, `BatteryHealthSection`, `DeviceCardControl`, `NavDeviceItemControl`, `BatteryMeterControl`, `ConnectionBadgeControl`, `ChargingPulseHelper`, and `LowBatteryNoticeWindow`
- `Models/` — `DeviceInfo`, `AppSettings`, `BatteryHistoryModels`, `CompanionAlertModels`, and enums
- `Services/` — `DeviceMonitorService`, `DeviceTelemetryPolicy`, `MiniHudRingTelemetryEngine`, hardware providers (`LogitechHidppProvider`, `RazerHidProvider`, `KeychronHidProvider`, `BluetoothBatteryProvider`), `NativeHid`, `HardwareIdentityCatalog`, `DeviceIdentityStore`, `DeviceArtworkCache`, `CompanionAlertService`, `BatteryHistoryService`, `ChargingEtaEstimator`, `LowBatteryAlertService`, `LowBatteryNoticeManager`, `UserNotificationStateService`, `TaskbarEnvironmentService`, `NotifyIconSnapshotSync`, `SettingsService`, `StartupRegistrationService`, `ThemeManager`, `TrayIconRenderer`, and `DeviceIconResolver`
- `Scripts/` — `Set-KeychronSleepTimers.ps1` Raw HID helper for Keychron idle/sleep timer configuration
- `Assets/` — Application icon and photorealistic 512×512 device studio artwork (straight-on/top-down standard, 3/4 charging, and 3/4 detail hero poses)
- `Tests/ShowAllBatteries.PerfTests/` — Automated 25-gate E2E WPF performance, hardware I/O budget, and stability test suite
- `ROADMAP.md` — Prioritized feature roadmap, milestone schedule, and hardware-gated backlog

## Community & Companion Ports

- **macOS (Native Swift):** Looking for a native macOS version? Check out [`vcdx71/show-all-batteries-macos`](https://github.com/vcdx71/show-all-batteries-macos) by [`@vcdx71`](https://github.com/vcdx71), a native Swift macOS port inspired by Show All Batteries.
