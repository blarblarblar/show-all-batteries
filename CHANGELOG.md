# Changelog

All notable changes to **Show All Batteries** will be documented in this file.

## [2.1.0] - 2026-12-20

Desktop glanceability, multi-monitor ergonomics, and Li-ion battery longevity milestone delivering the **Compact Always-on-Top Mini-HUD Strip & Concentric Activity-Ring Island**, the **Prolonged Full-Charge Longevity Nudge**, universal mouse-wheel & keyboard scrolling, and zero-offscreen-surface WPF navigation/GPU optimizations — backed by an expanded **25-gate** automated E2E performance suite maintaining `< 0.5%` steady-state CPU and zero steady-state animations.

### Added
- **Compact Always-on-Top Mini-HUD Strip & Concentric Activity-Ring Island (`InlineBatteryStripWindow`, `MiniHudRadialIslandWindow`, `MiniHudRingTelemetryEngine`):**
  - **Why:** Give multi-monitor and Muelle / Windows 11 desktop setups zero-click battery glanceability in a compact `26 px` pill that expands effortlessly into rich runtime telemetry across 10+ connected devices without overlapping top menu-bar islands or hogging horizontal bar width.
  - **Unified Docked & Free-Floating Multi-Monitor Modes:** Seamlessly switch between **Dock Below Bar** (anchored below your top menu bar or native 4-edge Windows 11 taskbar) and **Free-Floating Mini-HUD** (draggable freely in 2D across any connected monitor with magnetic work-area edge/corner snapping, **Lock Position**, one-click **Reset Position**, mixed-DPI layout sync, and automatic `WM_DISPLAYCHANGE` / `SPI_SETWORKAREA` recovery when a secondary monitor is unplugged or resolution shrinks).
  - **Deterministic Category Grouping:** Automatically organizes common peripherals together (`Mice → Keyboards → Headphones → Gamepads → Generic`) across both the self-contained `26 px` resting Mini Pill and the expanded Island so device chips stay grouped logically and never shuffle on battery ticks.
  - **Muelle-Style Expand-on-Hover Concentric Activity-Ring Island:** Hover the resting `26 px` Mini Pill (`Expand on Hover` enabled by default; when disabled, click the Mini Pill to toggle) to expand a non-activating frosted Island where each device sits directly on a clean, unbroken canvas (illuminating a subtle selection pill strictly on tile hover) inside an equal-width (`182 DIP`) auto-wrapping Bento Grid:
    - **Inner Ring (Charge `%`):** Live `0–100%` battery arc with dynamic charging/healthy/low/critical coloring (closed circle at `100%`).
    - **Outer Ring (Projected Days Left):** Remaining runtime normalized against full-charge baseline (closing both concentric rings on a `100%` healthy device) with compact `~X.Xd left` / charging ETA readouts and stacked `L · R · C` summaries for multi-component AirPods Pro.
    - **Extensible `N`-Ring Plug-In Framework:** `IMiniHudRingMetricProvider` + `MiniHudRingTelemetryEngine` allow registering 3rd+ concentric telemetry rings (such as `BatteryHealthRingProvider`) dynamically with zero layout code changes.
    - **Direct Inspection & Quick Menu:** Click any device ring tile (or resting chip) to jump straight to its **Device Detail View**; right-click the Mini Pill for **Expand on Hover**, **Lock Position**, **Mode: Dock Below Bar / Free-Floating Mini-HUD**, **Reset Position**, **Refresh All Now**, **Open Dashboard**, **Mini-HUD Settings...**, and **Hide Mini-HUD Strip**.
- **Prolonged Full-Charge Longevity Nudge (*"Unplug to Protect Battery Life"*) (`LowBatteryAlertService`, `LowBatteryNoticeWindow`, `DeviceDetailView`, `SettingsView`):**
  - **Why:** Help extend wireless Li-ion battery lifespan by gently reminding you when a mouse, keyboard, or headset has remained plugged in at `100%` (or your custom `FullChargeTargetPercent`, `70–100%`) well past full charge.
  - **Configurable Dwell, Snooze & Per-Device Opt-Out:** Enabled by default with a selectable dwell window (`30 min`, `1 hr`, `90 min` default, `2 hr`, or `4 hr`), one-click **Snooze 2 hr** and **Mute for this device** actions directly on the non-focus-stealing notice, a per-device **Unplug Reminder** toggle inside `DeviceDetailView` (ideal for dock-parked or permanently wired peripherals), and a bulk **Restore All** action in `SettingsView`.
  - **Zero Extra I/O & DND Discipline:** Evaluates passively on existing poll ticks (`0` extra HID/BLE traffic), defers cleanly during fullscreen apps/games and Windows Focus Assist (`UserNotificationStateService`), honors custom device aliases, and extends `--test-alerts` CLI self-tests.
- **Expanded Automated E2E Performance Suite (25 Gates):**
  - Added **Gate 24** (`Prolonged Full-Charge Longevity Nudge`: dwell windows, unplug/drop/disconnect reset, fullscreen DND deferral, 1-click Snooze & per-device opt-out persistence, custom aliases, and 0 extra hardware polls) and **Gate 25** (`Mini-HUD Multi-Monitor Clamping, Activity-Ring Island & GPU Hygiene`: 3-monitor `200%/150%/100%` mixed-DPI geometry, Muelle + 4-edge Win11 dual-shell bounds, category grouping, 10-device + 3-AirPods-Pro equal-width clean-canvas Bento scaling, 2- & 3-ring telemetry, `< 50 ms` tick latency, and `0` GPU `DropShadowEffect`s).

### Fixed
- **WPF Render-Thread CPU/GPU Memory Spikes & Device Click Navigation (`MainWindow`, `DeviceCardControl`, `DeviceDetailView`, `SettingsView`, `BatteryHistoryChartControl`, `ChargingPulseHelper`, `InlineBatteryStripWindow`, `MiniHudRadialIslandWindow`):**
  - Replaced full-subtree `Opacity` view transitions with zero-offscreen-surface `TranslateTransform.Y` slides (`30 FPS`) and removed GPU `DropShadowEffect`s and `BitmapCache` layers across Dashboard cards, Detail View, Settings View, and History charts — eliminating D3D9 offscreen render-target bloat (`-57%` post-navigation private memory, `+0.1 MB` animated navigation delta vs. `+157.6 MB`).
  - Lowered `ChargingPulseController` halo cadence inside the Acrylic Dashboard from `24 FPS` to `12 FPS` with clean reset on view exit, and cached monitor screen geometry across Mini-HUD drag moves.
  - Added reliable Win32 `SetForegroundWindow` + `Topmost` foreground activation when opening `DeviceDetailView` from `WS_EX_NOACTIVATE` Mini-HUD / Radial Island overlays, ensured legacy `ToggleFlyout` settings never block direct device chip clicks, and moved `DeviceCardControl` press/click handlers onto the stationary outer container so press-down motion never drops clicks.
- **Universal Mouse-Wheel & Keyboard Scrolling (`MainWindow`, `DeviceDetailView`, `SettingsView`, `TrayFlyoutWindow`):**
  - Routed mouse-wheel events reliably through nested cards, history charts, sliders, and badges across Dashboard, Device Detail View, Settings View, and Quick-Glance Tray Flyout, and added responsive keyboard scrolling (`Up`/`Down`, `PageUp`/`PageDown`, `Home`/`End`) whenever text inputs are not focused.

### Upgrade & Rollback Notes
- **Configure & Operate:** Enable **Compact Always-on-Top Mini-HUD Strip** in **Settings → Startup & System Tray** (or from the tray right-click menu) to choose **Dock Below Bar** or **Free-Floating Mini-HUD**, toggle **Expand on Hover**, or **Lock Position**. Configure **Prolonged Full-Charge Unplug Reminder** and dwell duration under **Settings → Charging & Focus Protection** (or mute individual docked devices inside their **Device Detail View**).
- **Upgrade:** Exit the running app (Tray → **Exit**), replace `ShowAllBatteries.exe` with the executable from `ShowAllBatteries-v2.1.0-win-x64.zip`, and relaunch. All `%LocalAppData%\ShowAllBatteries\` settings, custom aliases, hardware identities, and 30-day battery history migrate automatically (`settings.json` expands backward-compatibly with sensible defaults).
- **Roll Back:** Exit, restore `ShowAllBatteries.exe` from a prior release zip (such as `v2.0.2`), and relaunch — persisted JSON schemas remain 100% backward-compatible.
- **Portable Distribution Exclusion:** As a portable zero-installer desktop utility, background auto-update daemons are intentionally omitted in favor of clean user-controlled binary replacement.

---

## [2.0.2] - 2026-12-16

Hardware stewardship, Logitech Bolt reliability, and multi-hour steady-state efficiency release introducing centralized **Principle 0** `DeviceTelemetryPolicy` budgets across all four hardware providers, zero-RF Logi Bolt link-presence wake recovery & companion-app contention resilience, and an OS-filtered Apple Continuity BLE pipeline that cuts multi-hour steady-state tray/strip CPU by over **25×** (`~5.0%` → `~0.18%`) and Working Set by **>50%** — backed by an expanded **23-gate** automated E2E performance suite.

### Added
- **Centralized Principle 0 Hardware Stewardship (`DeviceTelemetryPolicy`) & `--diag` I/O Telemetry Audit:**
  - Added shared `Services/DeviceTelemetryPolicy.cs` owned centrally across all hardware providers (`KeychronHidProvider`, `RazerHidProvider`, `LogitechHidppProvider`, `BluetoothBatteryProvider`), decoupling UI/presence refresh from active RF telemetry (`3 min` discharging, `60 s` charging, `15 s` receiver-local).
  - Implemented bounded contention backoff (`15s → 30s → 60s` cap) and bounded sleep backoff (`60s → 120s → 240s → 300s` cap) with automatic backoff reset on OS wake (`PowerModes.Resume`) and USB/BT hot-plug (`WM_DEVICECHANGE`), guarded by a `10 s` anti-spam floor.
  - Added lock-free per-provider I/O telemetry counters (`activeWrites` by endpoint, `passiveReads`, `cooldownSkips`, `negCacheSkips`, `contentionYields`, `sleepBackoffs`, `timeouts`) printed in `--diag` (`diag_output.txt`).
  - Expanded the automated Release E2E suite to **23 gates** with Gate 18 (`TestKeychronHidGuardrails`), Gate 19 (`TestAllProviderPrinciple0IoBudgets`), Gate 22 (`TestLogitechBoltWakeAndContentionRecovery`), and Gate 23 (`TestSteadyStateSoakCpuMemoryAndPulseHygiene`).
- **Event-Driven Passive Apple BLE Transition Refresh & OS-Filtered Continuity Watcher (`BluetoothBatteryProvider` / `DeviceMonitorService`):**
  - Added a transition-only `PassiveBeaconStateChanged` hook (rate-limited to `2 s` and debounced via the existing `700 ms` refresh timer) so Apple AirPods / AirPods Max charging and battery transitions update the system tray icon and Muelle snapshot within ~1–2 s without issuing extra RF/HID/GATT polls or resetting Principle 0 provider backoffs.
  - Configured `BluetoothLEAdvertisementWatcher` with an in-kernel `0x004C` + `[0x07, 0x19]` Proximity Pairing prefix filter, a `2 s` `SignalStrengthFilter.SamplingInterval`, zero steady-state hex-string allocations, and `Suspend`/`Resume` pause/restart—eliminating ~35 callbacks/sec (`~217 KB/s` WinRT marshaling churn) from nearby non-headphone Apple `0x0F`/`0x09`/`0x10`/`0x12` advertisements and dropping steady-state CPU from `~5.0%` to `< 0.5%`.

### Fixed
- **Dark-Mode Monochrome Charging Bolt & Alert Dot Clarity (`TrayIconRenderer`):**
  - Redesigned the tray charging bolt with a taller, bolder silhouette and true transparent alpha cutout (`CompositingMode.SourceCopy`) for both the bolt and Low/Critical dot (replacing the opaque dark halo), and switched `MonochromeCells` charging mode to a dimmed continuous fill behind the bolt so it stays sharp at 16 px on both Dark and Light Muelle/Windows taskbars.
- **Keychron Raw HID (`0xFF60`) Over-Polling & Paired-Slot Cache Eviction (`KeychronHidProvider`):**
  - Fixed a cache-eviction bug where paired Ultra-Link 8K keyboard PIDs (`0x12B0` behind receiver `0xD028`) were evicted from `_rawHidBatteryUnsupported` and `_lastKnownBattery` on every poll tick, re-sending unsupported `0xA4` packets onto `0xFF60` every cycle.
  - Eliminated active `0xFF60` probing on wired USB-C boards (using passive OS HID enumeration), skipped `0xFF60` completely on stock ZMK PIDs (`0x12B0` / `0x12B1`), and ignored peripheral-only flashing ports (`0x12B1`).
- **Razer Wireless Feature Report & Asleep TxID Sweep Storm (`RazerHidProvider`):**
  - Replaced unthrottled per-tick Feature Report polling and 3-TxID × 3×4 retry sweeps on asleep mice with single-TxID probing, `3 min`/`60 s` telemetry cooldowns, and clean contention/sleep yields.
- **Logitech Asleep Slot Double-Ping, Bolt Wake Recovery & Companion-App Contention Resilience (`LogitechHidppProvider`):**
  - Applied `3 min`/`60 s` telemetry cooldowns to active HID++ wireless battery reads and replaced repeated back-to-back wireless pings on sleeping devices with single-attempt bounded sleep backoff.
  - Parsed the receiver-local Logi Bolt `0xB5 (0x50 + slot)` encrypted link-status flag (byte 5 bit 6, zero wireless RF traffic) to skip RF pings on offline/stale paired slots, immediately clear `60s → 300s` sleep backoff as soon as a sleeping Bolt mouse reconnects on movement (without requiring `WM_DEVICECHANGE`), deduplicate multi-slot pairings sharing the same hardware serial, drain queued diverted HID++ input reports non-blockingly before requests, and keep active Bolt mice `Connected` with bounded `BusyContention` retries during `Logi Options+` / `openlogi-agent` HID++ contention.
- **Steady-State Tray/Strip Working Set, `100%` Charge Animation Stop, UI Open Latency & Enumeration Overhead (`ChargingPulseHelper`, `NativeHid`, `DeviceArtworkCache`, `CompanionAlertService`, `MainWindow`):**
  - Stopped `ChargingPulseController` 24 FPS halo animations automatically once a charging device reaches `100%` (*"Fully Charged"* steady solid glow).
  - Coalesced parallel `SetupDi` HID walks across providers and cached present `HidDeviceDescriptor` entries by `DevicePath` (eliminating repeated USB string-descriptor control transfers and idle receiver `CreateFile` opens), and throttled `BTH*` PnP device-node metadata refreshes (`25 s` TTL with instant connect-set invalidation).
  - Scaled in-memory decoded `.webp` UI bitmaps to `240 px` height, deduplicated unchanged `Shell_NotifyIcon` tray tooltip updates, replaced uncached `Process.GetProcesses()` companion-app probing & duplicate `OpenDeviceDetail` refreshes with cached Win32 Toolhelp32 snapshots, added single-`Reset` initial `BatchObservableCollection` population, hooked a pure-Win32 `NativeWindow` message sink on `--startup` for live `WM_DEVICECHANGE` / `WM_DISPLAYCHANGE` / `WM_SETTINGCHANGE` events before the Dashboard is opened, and added a debounced one-shot background tray working-set settle (`~316 MB` → `~21–30 MB` settled tray footprint).
- **Bluetooth Non-BAS GATT `0x180F` Re-Connect Loop (`BluetoothBatteryProvider`):**
  - Added attach-scoped negative caching (`gatt_bas_180f`) and `3 min` GATT read throttling so connected BLE peripherals without Battery Service `0x180F` are probed at most once per connection.

### Upgrade & Rollback Notes
- **Upgrade:** Exit the running app (Tray → **Exit**), replace `ShowAllBatteries.exe` (and bundled native DLLs) with the files from `ShowAllBatteries-v2.0.2-win-x64.zip`, and relaunch. All `%LocalAppData%\ShowAllBatteries\` settings, custom aliases, hardware identities, and 30-day battery history carry over automatically.
- **Roll Back:** Exit, restore the files from a prior release zip (e.g., `v2.0.0`), and relaunch — all persisted schemas remain 100% backward-compatible.
- **Portable Distribution Exclusion:** As a portable zero-installer desktop utility, `<200 ms` live background self-updating is intentionally omitted in favor of clean user-initiated binary replacement.

---

## [2.0.0] - 2026-12-12

Major platform, shell, and performance milestone upgrading to **.NET 10 LTS** (replacing end-of-life .NET 8), delivering Adaptive 4-Edge Taskbar & Alternative Shell support (including Muelle top-bar live `IconSnapshot` sync across all 4 tray styles and the hardware-composited `Below Menu Bar` Glanceable Inline Battery Percentage Strip), and slashing cold startup CPU & 15-device grid render latency — backed by an expanded 19-gate automated E2E performance suite.

### Breaking Changes (Contributors / Source Builds Only)
- **`.NET 10 SDK (LTS)` Required for Source Builds:** Target framework upgraded from `net8.0-windows10.0.19041.0` (EOL November 10, 2026) to `net10.0-windows10.0.19041.0` (runtime `10.0.16`, supported through November 2028) across `ShowAllBatteries.csproj`, `ShowAllBatteries.PerfTests.csproj`, and `build.ps1`.
- **Zero Impact for End Users:** Prebuilt releases remain self-contained single-file `win-x64` ReadyToRun executables (`ShowAllBatteries-v2.0.0-win-x64.zip`) with no separate .NET runtime required. Existing `%LocalAppData%\ShowAllBatteries\` settings and 30-day battery history carry over seamlessly.

### Added
- **Adaptive 4-Edge Taskbar & Alternative Shell Flyout Positioning (`TaskbarEnvironmentService`)**:
  - Combines Win32 `SHAppBarMessage(ABM_GETTASKBARPOS)`, per-monitor `WorkArea` vs. `MonitorBounds` insets, zero-allocation `CreateToolhelp32Snapshot` shell detection, and synchronous tray click cursor coordinates so both native Windows 11 movable taskbars (**Top, Left, Right, Bottom**) and third-party top menu bars (such as **Muelle** and **MyDockFinder**) anchor `TrayFlyoutWindow` cleanly on the active monitor.
  - Adapts flyout anchor geometry, drop-shadow margins, and slide-in/slide-out animations per edge (**Top**: drops down beneath the bar or below-bar strip; **Left**: slides in from the left; **Right** / **Bottom**: slides in from the right) and responds automatically to `WM_DISPLAYCHANGE` and `SPI_SETWORKAREA` layout changes.
- **Monochrome Cells Tray Icon & Live Muelle `IconSnapshot` Sync (`NotifyIconSnapshotSync`)**:
  - Added a 4th tray icon style (`MonochromeCells`) modeled on the `2A-1` Retro Cells geometry in crisp macOS-style monochrome (supporting both live 4-bar fill + charging bolt + Low/Critical dot and full 4-bar static mode) that automatically swaps dark ink (`#181A1F`) on Light menu bars and white ink (`#FFFFFF`) on Dark menu bars (`SystemUsesLightTheme`, independent of App Theme).
  - Added non-blocking, subkey-cached `NotifyIconSnapshotSync` that keeps **only this app's own** `HKCU\Control Panel\NotifyIconSettings\<id>\IconSnapshot` PNG in sync on proxy tray hosts (such as Muelle) — unlocking live battery updates, instant style switching across all 4 cards (`Retro Cells`, `Fluent Spectrum`, `Monochrome Cells`, `Classic Rainbow`), and instant Dark/Light transitions inside Muelle's top bar with 0 ms UI-thread overhead.
- **Glanceable Inline Battery Percentage Strip (`InlineBatteryStripWindow`)**:
  - Added a toggleable, hardware-composited Windows 11 Fluent Acrylic battery strip (`WindowChrome` + `DWMWCP_ROUND`, non-focus-stealing `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, zero animations, pooled chip slots) docked cleanly **Below Menu Bar** inside `WorkArea` so it never overlaps Muelle's Notch/Bubble/Media/AI Usage islands or loses Z-order to menu-bar repaints.
  - Supports horizontal drag-to-reposition with persisted bounds-clamped offset + one-click Reset Position, configurable left-click action (**Toggle Quick-Glance Flyout** or **Open Dashboard**), right-click quick menu, tray menu toggle, automatic Light/Dark theme sync, deferred startup initialization, and passive `EVENT_SYSTEM_FOREGROUND` fullscreen auto-hide (`UserNotificationStateService.IsFullscreenActive()`).
- **Expanded Automated E2E Performance Suite (19 Gates)**:
  - Added Gate 15 (Adaptive 4-edge taskbar, Muelle top-bar & below-bar strip flyout positioning), Gate 16 (`Monochrome Cells` Light/Dark rendering, live 4-style Muelle `IconSnapshot` PNG sync & Settings info banner), and Gate 17 (Inline battery strip `< 50 ms` update latency, below-bar non-overlapping placement, fullscreen auto-hide, bounds clamping & GPU hygiene).

### Performance & Reliability Improvements
- **Ultra-Low Silent Startup (`--startup`):** Deferred `MainWindow.xaml` visual-tree initialization, tray context-menu construction, and initial `InlineBatteryStripWindow` creation until needed (first interactive open or first completed background poll), eliminated duplicate `settings.json` and `FluentDark.xaml` startup loads in `App.xaml.cs` / `ThemeManager`, cutting silent startup CPU by ~60% (well under the `< 500 ms` Low Startup Impact gate).
- **Zero-Reflection Card & Sidebar Rendering:** Replaced per-card WPF `Binding` / `MultiBinding` / `DataTrigger` reflection overhead on `DeviceCardControl` and `NavDeviceItemControl` with direct typed `INotifyPropertyChanged` updates, batched `BatteryMeterControl`/`ConnectionBadgeControl` visual refreshes, and accelerated grayscale desaturation for inactive artwork (skipping transparent pixels with integer luminance).
- **Non-Blocking Atomic Settings Persistence:** Added serialized background `SettingsService.SaveAsync` + `Flush` on shutdown so dashboard/settings toggles never block the UI thread on filesystem or antivirus scans.
- **Sleep/Wake Coalescing Hardening:** Kept `_wakeRefreshPending` active across the full execution of the coalesced post-wake scan in `DeviceMonitorService` so trailing `WM_DEVICECHANGE` storms cannot trigger duplicate scans.

### Upgrade & Rollback Notes
- **Upgrade:** Exit the running app (Tray → **Exit**), replace `ShowAllBatteries.exe` with the `v2.0.0` binary, and relaunch.
- **Roll Back:** Exit, restore the prior `ShowAllBatteries.exe` binary, and relaunch. All settings and 30-day battery history remain intact.
- **Portable Distribution Exclusion:** As a portable zero-installer desktop utility, `<200 ms` live background self-updating is intentionally omitted in favor of clean user-initiated binary replacement.

---

## [1.4.0] - 2026-12-08

Reliability and per-device controls update introducing passive Sleep/Wake fast refresh with sleep-gap drain continuity, inline Custom Device Aliases, and an optional "Show Recently Inactive Devices" view—backed by an expanded 16-gate automated E2E performance suite.

### Added
- **Sleep / Wake Fast Refresh & Sleep-Gap Battery History Continuity**:
  - Hooked passive `Microsoft.Win32.SystemEvents.PowerModeChanged` (`Suspend` / `Resume`) in `MainWindow` with guaranteed unsubscribe on shutdown/teardown (zero steady-state polling or extra system calls).
  - Replaced per-event `Task.Run` / `Task.Delay` hardware-change debouncing in `DeviceMonitorService` with a single dormant `System.Threading.Timer` that coalesces back-to-back `PowerModes.Resume` notifications (`PBT_APMRESUMEAUTOMATIC` + `PBT_APMRESUMESUSPEND`) and post-wake `WM_DEVICECHANGE` USB/Bluetooth re-enumeration storms into one debounced hardware rescan (~2 s after wake).
  - Added persisted `SystemSleepGap` boundaries in `BatteryHistoryService` (`battery_history.json`) and zero-allocation `O(N + G)` segment splitting in `ComputeInsights` so multi-hour PC sleep gaps do not skew observed active drain rates or discharge ETAs.
- **Custom Device Aliases**:
  - Added `CustomDeviceAliases` in `AppSettings` (`settings.json`), keyed by canonical hardware device key with whitespace trimming and max-length normalization.
  - Added Fluent 2 inline rename & one-click reset controls in `DeviceDetailView` (displaying the underlying hardware name subtly when aliased), propagating aliases across Dashboard cards, Sidebar nav, Quick-Glance Tray Flyout, Tray Tooltip, and Low-Battery / Full-Charge notices while keeping underlying hardware identity intact for icon resolution, hardware catalog matching, companion-app detection, deduplication, and history logging.
- **"Show Recently Inactive Devices" Toggle**:
  - Added `ShowRecentlyInactiveDevices` (default `false`) in `AppSettings`, synced bidirectionally between an unobtrusive Dashboard header toggle and `SettingsView`.
  - Hydrates recently disconnected or sleeping devices seen within the last 7 days from `BatteryHistoryService` and `DeviceIdentityStore`, showing grayscale Standard artwork, last-known `%` (including `L / R / Case`), and *"Last seen X ago"* timestamps in a visually separated, muted section (with Preview Mode support).
  - Enforced strict guardrails so inactive devices never trigger low-battery or full-charge alerts, never tint or lower the dynamic system tray icon or inflate active tray tooltip counts, and never run charging pulse animations.
- **Expanded Automated E2E Performance Suite (16 Gates)**:
  - Added Gate 12 (Sleep/Wake burst coalescing, zero steady-state overhead & sleep-gap history continuity), Gate 13 (Custom device aliases persistence, UI propagation & hardware-key isolation), and Gate 14 (Recently inactive devices toggle, 7-day hydration, `< 50 ms` latency & strict alert/tray/GPU guardrails).

---

## [1.3.0] - 2026-12-07

Selectable high-DPI Windows 11 system tray icon styles with automatic taskbar theme adaptation, photorealistic 3-pose AirPods Pro 3 artwork & locked-in perspective design standard, and Apple AirPods Max Silver colorway / Bluetooth PnP fixes.

### Added
- **System Tray Icon Style Picker & Windows Taskbar Theme Adaptation**:
  - Added three selectable high-DPI system tray icon styles in Settings (`TrayIconStyle` in `AppSettings`): **Retro Cells** (4-bar segmented Google-palette cells in a thin Fluent shell, default), **Fluent Spectrum** (Windows 11 2025 capsule with smooth rainbow fill), and **Classic Rainbow** (original full-color app icon).
  - Added `ThemeManager.ReadSystemTaskbarUsesLightTheme()` (`SystemUsesLightTheme`) so tray icon outlines and contrast automatically adapt to the Windows 11 taskbar theme independently of the app's Light/Dark theme.

### Changed
- **Photorealistic AirPods Pro 3 Studio Artwork & Locked-In 3-Pose Design Standard**:
  - Replaced the flat illustrated AirPods Pro 3 icons with studio-calibrated 512×512 photorealistic transparent PNG renders matching the Logitech and AirPods Max visual language across both Fluent Dark and Fluent Light themes:
    - **Dashboard (In Use — Straight-On / Top-Down):** `airpods_pro_3.png` (open case with earbuds rising straight-on).
    - **Charging (Dashboard & Detail — 3/4 Perspective):** `airpods_pro_3_charging.png` (closed MagSafe USB-C charging case in 3/4 view).
    - **Device Detail View (Not Charging — 3/4 Hero Perspective):** `airpods_pro_3_detail.png` (open case with floating earbuds in 3/4 hero view).
  - Added `DeviceArtworkPose` (`Standard`, `Charging`, `Detail`) to `DeviceIconResolver` and `DeviceImageMultiConverter` so devices with distinct charging vs. non-charging 3/4 views resolve all three states cleanly while single-3/4 devices fall back automatically.
  - Locked in the perspective & studio quality guidelines in `.agents/rules/device-artwork-standard.md` and expanded Gate 11 in `Tests/ShowAllBatteries.PerfTests` to verify 3-pose URI resolution and fallback behavior.

### Fixed
- **Apple AirPods Max Silver (`MGYJ3AM`) Colorway & Continuity TLV Framing**:
  - Mapped live AirPods Max Lightning (`A2096`) BLE color byte `0x10` (alongside `0x06`/`0x00`) to **Silver (`MGYJ3AM`)** instead of Green (`MGYN3AM`), and refreshed stale cached identities automatically when catalog mappings change.
  - Added `BluetoothBatteryProvider.ExtractContinuityProximityPairingFrame(...)` TLV walker so standalone Nearby Info (`0x10`) or Nearby Action (`0x0F`) frames are rejected while concatenated Continuity payloads still extract the embedded Proximity Pairing (`0x07 0x19`) frame cleanly.
- **Windows Bluetooth PnP VID/PID & Battery Enumeration**:
  - Replaced an unsupported `System.Devices.EnumeratorName:=...` WinRT AQS filter with `System.Devices.Present:=System.StructuredQueryType.Boolean#True AND System.Devices.DeviceInstanceId:~<"BTH"` using canonical `System.DeviceInterface.Bluetooth.VendorId`, `ProductId`, and `DeviceAddress` keys so paired Bluetooth hardware IDs resolve reliably.

---

## [1.2.0] - 2026-12-04

Hardware identity & colorway matching, one-click companion-app alert silencing, and Apple AirPods Pro 3 multi-component (Left / Right / Charging Case) support.

### Added
- **Apple AirPods Pro 3 & Multi-Component Earbud Battery Support**:
  - Added Apple AirPods Pro 3 hardware recognition (`VID 0x004C` / PnP `PID 0x2027` → Apple Continuity BLE model `0x2720`) with full **Left Earbud**, **Right Earbud**, and **Charging Case** percentage and per-component charging-state decoding (supporting both normal and flipped Continuity byte orientations).
  - Added a 3-column **LEFT / RIGHT / CASE** battery meter breakdown inside `DeviceDetailView`, compact `L · R · Case` summaries on device cards, tooltips, and the quick-glance tray flyout, calibrated 60-minute charging ETA curves, and bundled studio artwork (`airpods_pro_3.png` / `airpods_pro_3_charging.png`).
  - Added strict AirPods family isolation so nearby AirPods Max and AirPods Pro models never cross-bleed beacon battery readings.
- **Duplicate Companion-App Alert Silencing**:
  - Added `CompanionAlertService` and `CompanionAppAlertSource` to detect installed companion software and Windows notification sources per device (**Logi Options+**, **Logitech G HUB**, **Razer Synapse**, **Keychron Launcher**, **Corsair iCUE**, **SteelSeries GG**, **MagicPods**, and **Windows Bluetooth Alerts**).
  - Added the **Other App Alerts** card in `DeviceDetailView` with one-click, reversible Windows 11 per-app notification muting (`HKCU\...\Notifications\Settings\<AppId>`), **Mute All**, **Open App**, and **Windows Notifications** shortcuts.
  - Added a dismissible Fluent 2 InfoBar on the dashboard when a newly detected device has an unmuted companion app installed, persisted via `DismissedCompanionBannerDeviceKeys` in `AppSettings`.
- **Hardware Colorway & Model Identity Catalog**:
  - Added `HardwareIdentityCatalog`, `DeviceIdentityStore`, and `DeviceArtworkCache` to resolve exact manufacturer SKUs/model codes and colorways across Apple AirPods Max (Lightning & USB-C color bytes), Logitech HID++ (`extendedModelId` + Logi Options+ WebP-to-PNG local asset caching), Razer, and Keychron hardware.
- **Hardware & Feature Roadmap**:
  - Added `ROADMAP.md` tracking upcoming flagship wireless headphones (`AirPods Max 3`, `Bose QC Ultra`, `Sony WH-1000XM6`, `Sennheiser HDB 630`, `Sennheiser Momentum 4`) and future feature priorities.
- **Expanded E2E Test Suite (13 Gates)**:
  - Added Gate 10 (Companion App Alert Detection, 1-Click Mute & New-Device Banner) and Gate 11 (AirPods Pro 3 BLE Multi-Component `L/R/Case` & Hardware Identity).

### Fixed
- Stripped full `" - Find My"` suffixes appended by Windows to paired Apple AirPods display names.

---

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
