# Show All Batteries — Feature Roadmap & Hardware Backlog

This roadmap tracks prioritized features, milestone releases, and hardware integrations for **Show All Batteries** (current release: **v2.1.0** — see [CHANGELOG.md](CHANGELOG.md) for shipped capabilities).

> **Hardware Verification Policy:** Hardware-specific integrations are prioritized only when physical hardware is on hand for end-to-end verification. Devices without hardware on hand remain in the **Hardware-Gated Backlog** until they can be tested live.

---

## Active Short-List (Prioritized by Effort & Impact)

| Rank | Milestone | Feature | Effort | Hardware Required | Status |
| :---: | :---: | :--- | :---: | :--- | :---: |
| **1** | `v1.4.0` | **Sleep / Wake Fast Refresh** | XS | None (PC sleep/wake) | Implemented |
| **2** | `v1.4.0` | **Custom Device Aliases** | S | None | Implemented |
| **3** | `v1.4.0` | **"Show Recently Inactive Devices" Toggle** | S–M | None | Implemented |
| **4** | `v2.0.0` | **`.NET 10 LTS` Runtime Upgrade, Adaptive 4-Edge Taskbar & First-Class [Muelle](https://github.com/crafter-station/Muelle) Top-Bar Support (Live 4-Style `IconSnapshot` Sync, Monochrome Cells & Below-Bar Inline `%` Strip)** | M–L | None | Implemented |
| **5** | `v2.0.2` | **Principle 0 Hardware I/O Stewardship (`DeviceTelemetryPolicy`), `--diag` I/O Audit & Logitech Bolt Wake/Contention Recovery** | M | On-hand devices | Implemented |
| **6** | `v2.0.2` | **Steady-State CPU & Memory Optimization (`< 0.5%` CPU / Lean Working Set Multi-Hour Soak & Passive Apple BLE Refresh)** | S–M | None | Implemented |
| **7** | `v2.1.0` | **Prolonged Full-Charge Longevity Nudge (*"Unplug to Protect Battery Life"*)** | S | None | Implemented |
| **8** | `v2.1.0` | **Compact Always-on-Top Mini-HUD Strip, Concentric Activity-Ring Island, WPF GPU Hygiene & Universal Scrolling** | M | None | Implemented |
| **9** | `v2.1.1` | **Multi-Day Tray/Mini-HUD Soak Memory & Kernel Handle Tuning (`WorkingSet` / `PrivateMemory` Settlement)** | S | None | Planned |
| **10** | `v2.2.0` | **Split Keyboards (Multi-Battery L/R — ZMK / Keychron Q11 Ultra 8K)** | M–L | Keychron Q11 Ultra 8K (on hand; firmware tracking upstream) | Planned |
| **11** | `v2.2.0` | **Game Controllers — Slice 1: Xbox Elite Wireless Controller Series 2** | M–L | Xbox Elite Series 2 (on hand) | Planned |

---

## Milestone `v1.4.0` — Reliability & Per-Device Controls

### 1. Sleep / Wake Fast Refresh
- Hook `Microsoft.Win32.SystemEvents.PowerModeChanged` (`Suspend` / `Resume`) — passive OS event with zero steady-state polling or extra background system calls.
- Coalesce `PowerModes.Resume` with any post-wake `WM_DEVICECHANGE` re-enumeration storm into a single debounced hardware rescan (~2 s after wake) so devices refresh cleanly without CPU spikes.
- Record suspend/resume boundaries in `BatteryHistoryService` so PC-asleep gaps do not skew observed drain rates or discharge ETAs.
- **Verification Gate:** Automated E2E perf test confirming zero steady-state call overhead, wake-burst coalescing, and clean drain-rate continuity across simulated sleep gaps.

### 2. Custom Device Aliases
- Allow renaming any device (e.g., *"Desk MX Master"* vs. *"Travel Mouse"*) via inline editing in `DeviceDetailView`, persisted in `settings.json` keyed by canonical hardware ID.
- Keep the underlying hardware name intact for icon resolution (`DeviceIconResolver`), hardware catalog lookups, companion-app detection, and battery history keys while surfacing the alias across Dashboard cards, Sidebar nav, Tray Flyout, Tray Tooltip, and Low-Battery / Full-Charge notices.
- One-click reset back to the default hardware name and automated E2E persistence/isolation test.

### 3. "Show Recently Inactive Devices" Toggle
- Optional toggle (persisted in `settings.json`, accessible in Dashboard / Settings) to display recently disconnected or sleeping devices using recorded `BatteryHistoryService` / `DeviceIdentityStore` snapshots.
- Render inactive devices visually muted (grayscale Standard artwork, last-known `%`, and *"Last seen X ago"* subtitle) separated from active devices.
- Guardrails: inactive devices never trigger low-battery notices, never tint or override the dynamic tray icon, and keep Gate 1 rendering under `< 50 ms` for both toggle states.

---

## Milestone `v2.0.0` — `.NET 10 LTS`, Adaptive 4-Edge Taskbar & First-Class Muelle Support

Upgraded the application runtime and SDK from end-of-life .NET 8 to **.NET 10 LTS** (`net10.0-windows10.0.19041.0`, runtime `10.0.16`, supported through November 2028) and delivered native-grade support for Windows 11 movable taskbars (**Top, Left, Right, Bottom**) and macOS-style Windows top menu bars — with first-class [Muelle](https://github.com/crafter-station/Muelle) integration:

### 4. First-Class Muelle Top-Bar Sync, Adaptive 4-Edge Taskbar & Inline Percentage Strip
- **Live 4-Style [Muelle](https://github.com/crafter-station/Muelle) Top-Bar Tray Sync (`NotifyIconSnapshotSync`):**
  - Non-blocking, subkey-cached `NotifyIconSnapshotSync` keeps **only this app's own** `HKCU\Control Panel\NotifyIconSettings\<id>\IconSnapshot` PNG in sync on proxy tray hosts such as **Muelle** — unlocking **live battery percentage updates**, **instant switching across all 4 tray icon styles** (`Retro Cells`, `Fluent Spectrum`, `Monochrome Cells`, `Classic Rainbow`), and **instant Dark/Light taskbar transitions** directly inside Muelle's top menu bar with `0 ms` UI-thread overhead.
- **Adaptive 4-Edge Taskbar & Top-Bar Flyout Positioning (`TaskbarEnvironmentService`):**
  - Combines Win32 `SHAppBarMessage(ABM_GETTASKBARPOS)`, per-monitor `WorkArea` vs. `MonitorBounds` insets, zero-allocation `CreateToolhelp32Snapshot` shell detection, and synchronous tray click cursor coordinates so both native Windows 11 taskbars (**Top, Left, Right, Bottom**) and third-party top menu bars (**Muelle**, **MyDockFinder**) anchor `TrayFlyoutWindow` cleanly on the active monitor.
  - Adapts flyout geometry, margins, and directional slide animations per edge (**Top**: drops down beneath the bar or below-bar strip; **Left**: slides in from the left; **Right / Bottom**: slides in from the right) and responds automatically to `WM_DISPLAYCHANGE` and `SPI_SETWORKAREA` changes.
- **Monochrome Cells Tray Icon (`MonochromeCells`) & Independent Taskbar Theme Tracking:**
  - Added a 4th macOS-inspired monochrome tray style modeled on the `2A-1` Retro Cells geometry (supporting both live 4-bar fill + charging bolt + Low/Critical alert dot and full 4-bar static mode) that automatically swaps dark ink (`#181A1F`) on Light menu bars and white ink (`#FFFFFF`) on Dark menu bars (`SystemUsesLightTheme`, tracked independently of App Theme).
- **Glanceable Below-Menu-Bar Inline Battery Percentage Strip (`InlineBatteryStripWindow`):**
  - Added a toggleable, hardware-composited Windows 11 Fluent Acrylic pill (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, zero steady-state animations) docked cleanly **Below Menu Bar** inside `WorkArea` so it never overlaps Muelle's Notch, Bubble, Media Player, or AI Usage islands — with drag-to-reposition, bounds clamping, fullscreen auto-hide (`UserNotificationStateService`), and click/right-click shortcuts (evolved in `v2.1.0` into the unified Free-Floating Mini-HUD & Concentric Activity-Ring Island).
- **Cold-Startup & Rendering Overhaul:**
  - Deferred `MainWindow.xaml` visual-tree, tray menu, and inline strip startup construction on `--startup` (~60% lower cold startup CPU), replaced per-card WPF reflection bindings with direct typed updates, added non-blocking atomic `SettingsService.SaveAsync`, and hardened sleep/wake scan coalescing.
- **Verification Gate:** Expanded the Release E2E suite to 19 gates (Gates 15–17) covering all 4 taskbar edges, Muelle top-bar geometry & live 4-style `IconSnapshot` sync, `Monochrome Cells` Light/Dark rendering, and `< 50 ms` inline strip updates with zero GPU bloat.

---

## Milestone `v2.0.2` — Hardware Stewardship & Steady-State Efficiency

### 5. Principle 0 Hardware I/O Stewardship (`DeviceTelemetryPolicy`) & Logitech Bolt Recovery
- Centralized `DeviceTelemetryPolicy` guard across all four hardware providers (`3 min` discharging / `60 s` charging / `15 s` receiver-local cadences, bounded contention & sleep backoff with instant wake/hot-plug reset, attach-scoped negative capability caching, and zero `0xFF60` traffic on stock ZMK Keychron boards).
- Surfaced lock-free per-provider I/O telemetry counters in `--diag` (`diag_output.txt`) and added Release Gates 18–19 enforcing strict HID/GATT write budgets.
- Resolved intermittent Logitech MX Master 4 visibility drops under Principle 0 backoff & `Logi Options+` / `openlogi-agent` contention via zero-RF Logi Bolt receiver-local link-presence reads (`0xB5 0x50+slot` bit 6), instant wake backoff reset without requiring `WM_DEVICECHANGE`, dual-slot same-serial deduplication, non-blocking `hid.dll` ring-buffer draining, and Release Gate 22.

### 6. Steady-State CPU & Memory Optimization (`< 0.5%` Multi-Hour Soak) & Tray Icon Polish
- Slashed steady-state tray/strip CPU by over **25×** (`~5.0%` → `~0.18%` in multi-hour soaks) and trimmed initial settled tray Working Set by **>50%**:
  - Filtered `BluetoothLEAdvertisementWatcher` in-kernel to Apple Continuity Proximity Pairing (`0x004C` + `[0x07, 0x19]`) with a `2 s` `SignalStrengthFilter.SamplingInterval`, zero steady-state hex-string allocations, `Suspend`/`Resume` watcher lifecycle management, and a transition-only `PassiveBeaconStateChanged` hook (updating tray + Muelle snapshot within ~1–2 s with zero extra RF traffic).
  - Coalesced parallel `SetupDi` walks & cached present `HidDeviceDescriptor` metadata across USB HID providers (`NativeHid`), bypassed idle receiver handle opens, and throttled `BTH*` PnP device-node metadata refreshes (`25 s` TTL with instant connect-set invalidation).
  - Stopped `ChargingPulseController` halo animations automatically once a charging device reaches `100%` (*"Fully Charged"* steady solid glow).
  - Scaled decoded `.webp` UI bitmaps to `240 px` height, deduplicated `Shell_NotifyIcon` tooltip IPC updates, hooked a zero-size Win32 message sink on `--startup` for live hot-plug/theme events, and added a debounced one-shot background tray working-set settle.
  - Upgraded dark-mode monochrome charging bolt & alert dot legibility (`TrayIconRenderer`) with a bolder silhouette and true transparent alpha cutout (`CompositingMode.SourceCopy`) at `16 px` on both Dark and Light Muelle/Windows taskbars.
- **Verification Gate:** Added Release Gate 23 in `ShowAllBatteries.PerfTests` proving `100%` charge pulse auto-stop, 1,000-frame BLE burst deduplication, sub-1% real-process steady-state tray/strip CPU, lean settled Working Set, and flat GDI/USER/kernel handles.

---

## Milestone `v2.1.0` — Desktop Glanceability, Battery Longevity & WPF GPU Hygiene

### 7. Prolonged Full-Charge Longevity Nudge (*"Unplug to Protect Battery Life"*)
- Extends `FullChargeNoticesEnabled` / `FullChargeTargetPercent` (`70–100%`) with an optional, non-focus-stealing battery-health reminder (enabled by default) when a peripheral remains plugged in at target charge past a configurable dwell window (`30 min`, `1 hr`, `90 min` default, `2 hr`, or `4 hr`).
- Ships with one-click **Snooze 2 hr** and **Mute for this device** directly on the popup, a per-device **Unplug Reminder** toggle inside `DeviceDetailView` (ideal for docked/wired peripherals), a bulk **Restore All** action in `SettingsView`, custom device alias support, Focus-Assist/fullscreen deferral, `0` extra hardware I/O polls, extended `--test-alerts` self-tests (`47/47` passing), and **Release Gate 24**.

### 8. Compact Always-on-Top Mini-HUD Strip & Concentric Activity-Ring Island
- Evolves the `v2.0.0` below-bar strip into a unified **Dock Below Bar** and **Free-Floating Mini-HUD** (`26 px` resting pill) across multi-monitor setups, grouping peripherals deterministically (`Mice → Keyboards → Headphones → Gamepads → Generic`).
- Adds Muelle-style **Expand on Hover** (enabled by default; click to toggle when disabled) into a non-activating **Concentric Activity-Ring Island** (`MiniHudRadialIslandWindow`) on a clean, unbroken frosted canvas (illuminating a selection pill strictly on tile hover) in an equal-width (`182 DIP`) auto-wrapping Bento Grid:
  - **Inner Ring:** Live Battery `%` (`0–100%`, dynamic charging/healthy/low/critical palette, closed circle at `100%`).
  - **Outer Ring:** Projected Remaining Days / Runtime normalized against full-charge baseline with compact `~X.Xd left` / charging ETA readouts, stacked `L · R · C` rows for multi-component AirPods Pro, and an extensible `IMiniHudRingMetricProvider` + `MiniHudRingTelemetryEngine` plug-in framework for 3rd+ telemetry rings.
- Persists placement mode, monitor ID + logical coordinates, magnetic work-area edge/corner snapping, **Lock Position**, **Reset Position**, and **Expand on Hover** with **mixed-DPI and disconnected-monitor / shrunk-resolution `WorkArea` bounds clamping** (`WM_DISPLAYCHANGE` / `SPI_SETWORKAREA`), click-to-inspect (`DeviceDetailView`), Fluent 2 right-click quick actions, and passive fullscreen auto-hide.
- **Verification Gate:** **Release Gate 25** verifying 3-monitor `200%/150%/100%` mixed-DPI clamping, Muelle + 4-edge Win11 dual-shell bounds, category grouping, 10-device + 3-AirPods-Pro equal-width Bento scaling, 2- & 3-ring telemetry, `< 50 ms` tick latency (`6.9 ms` measured), and `0` GPU `DropShadowEffect`s / `0` steady-state animations.

### Shipped Fixes & Performance Improvements (`v2.1.0`)
- **Zero-Offscreen-Surface WPF GPU & Memory Spike Elimination:** Replaced full-subtree `Opacity` view transitions with zero-offscreen-surface `TranslateTransform.Y` slides (`30 FPS`), removed GPU `DropShadowEffect`s and `BitmapCache` layers across Dashboard cards, Detail View, Settings View, and History charts (`-57%` post-navigation private memory, `+0.1 MB` animated navigation delta vs. `+157.6 MB`), lowered `ChargingPulseController` halo cadence inside the Acrylic Dashboard from `24 FPS` to `12 FPS` with clean reset on view exit, and cached monitor screen geometry across Mini-HUD drag moves.
- **Reliable Overlay & Card Click-to-Inspect Navigation:** Added Win32 `SetForegroundWindow` + `Topmost` foreground activation when opening `DeviceDetailView` from `WS_EX_NOACTIVATE` Mini-HUD / Radial Island overlays, ensured legacy `ToggleFlyout` settings never block direct device chip clicks, and moved `DeviceCardControl` press/click handlers onto the stationary outer container so press-down motion never drops clicks.
- **Universal Mouse-Wheel & Keyboard Scrolling:** Routed mouse-wheel events reliably through nested cards, history charts, sliders, and badges across Dashboard, Device Detail View, Settings View, and Quick-Glance Tray Flyout, plus responsive keyboard scrolling (`Up`/`Down`, `PageUp`/`PageDown`, `Home`/`End`) whenever text inputs are not focused.

---

## Milestone `v2.1.1` — Multi-Day Soak Memory & Handle Refinement (Planned)

### 9. Multi-Day Tray / Mini-HUD Soak Memory & Kernel Handle Tuning
- **Motivation:** Multi-day real-world `v2.1.0` soak telemetry (`4.5+ days` continuous uptime) confirmed rock-solid CPU (`~0.11%` average of 1 core, `0.00%` idle) and flat GUI handles (`GDI 48` / `USER 49`), while showing elevated steady-state tray memory (`~161 MB` Working Set / `~244 MB` committed Private Memory) and `~1,400` kernel handles after interactive Dashboard / Mini-HUD / Radial Island use.
- **Scope:**
  - Extend background memory settlement (`ScheduleBackgroundMemorySettle`) beyond `MainWindow` hide events to cover post-interaction `MiniHudRadialIslandWindow` and `TrayFlyoutWindow` sessions.
  - Profile committed WPF/D3D9 surface allocations, decoded artwork retention, and WinRT/BLE/HID handle lifecycles across multi-day background polls to keep long-running tray RAM and handle counts lean.
  - Add targeted regression checks to `ShowAllBatteries.PerfTests`.

---

## Milestone `v2.2.0` — Hardware Expansion (Hardware-Verified)

### 10. Split Keyboards (Multi-Battery L/R — ZMK / Keychron Q11 Ultra 8K)
- **2-Component (`Left / Right`) Multi-Battery UI & Model:** Generalize the AirPods Pro 3 3-column (`L / R / Case`) layout so split keyboards render a clean 2-column **LEFT / RIGHT** breakdown across `DeviceCardControl`, `DeviceDetailView`, `TrayFlyoutWindow`, tooltips, and lowest-half low-battery alerting (catching asymmetric drain where one half drains faster than the other).
- **BLE GATT Multi-Instance Support (`BluetoothBatteryProvider`):** Enumerate multiple `0x180F` Battery Service instances and `0x2901` / `0x2904` descriptors on ZMK-based wireless split keyboards without unnecessarily waking sleeping peripheral halves.
- **Keychron Q11 Ultra 8K Raw HID Extension (`KeychronHidProvider`):** Prepare extensible single- and per-half Raw HID battery parsing aligned with upstream `Keychron/zmk` firmware work, ready to validate live on the Q11 Ultra 8K as firmware telemetry lands.
- Include Preview Mode states and simulated protocol E2E tests.

### 11. Game Controllers — Slice 1: Xbox Elite Wireless Controller Series 2
- Introduce `GameControllerProvider` (`IDeviceProvider`) supporting:
  - **Bluetooth (BLE GATT `0x180F`)** for exact battery percentage when paired over Bluetooth.
  - **Xbox Wireless / XInput (`XInputGetBatteryInformation`)** when connected via Xbox Wireless Adapter.
  - **USB-C Wired / Charging detection** with dual-transport deduplication against `BluetoothBatteryProvider`.
- Full feature parity: `HardwareIdentityCatalog` entry, 3-pose studio artwork adhering to `.agents/rules/device-artwork-standard.md`, calibrated CC/CV charging ETA, 30-day history & discharge ETA, unified alerting, Preview Mode, and E2E gates.

---

## General Backlog (Unscheduled)

### Per-Device Management
- **Pin, Reorder & Hide/Ignore:** Control dashboard/flyout/tooltip ordering and permanently hide noisy or unwanted paired Bluetooth devices.
- **Per-Device Alert Overrides:** Custom low-battery or full-charge target thresholds per device.
- **Custom Device Icon Override:** Allow users to supply a custom transparent PNG for hardware without built-in studio renders.

### Everyday Polish & Power-User Controls
- **Global Hotkey:** Configurable shortcut (e.g., `Ctrl+Alt+B`) to toggle the quick-glance tray flyout or dashboard from any app.
- **Alert Snooze:** One-click *"Snooze 1 hr"* / *"Mute Until Charged"* directly on low-battery popups and in the tray menu.
- **History Export & In-App Diagnostics:** Export 30-day battery logs (CSV/JSON), clear per-device history, and run/copy `--diag` directly from Settings.
- **Optional Windows 11 Notification Center Mirroring:** Optionally mirror Critical or Full-Charge alerts to Action Center so missed notices persist when returning to the desk.

### Ecosystem & System Integrations
- **Optional Laptop / USB HID UPS System Battery:** Track laptop or USB HID UPS battery alongside wireless peripherals (`GetSystemPowerStatus` / HID UPS).
- **Local JSON API / Webhook:** Opt-in `127.0.0.1` localhost endpoint for Stream Deck, Rainmeter, Muelle/YASB widgets, and Home Assistant.

---

## Hardware-Gated Backlog (Deferred Until Hardware On Hand)

These hardware integrations will be scheduled once physical devices are available for end-to-end verification.

### Game Controllers (Future Slices)
- **PlayStation DualSense / DualSense Edge / DualShock 4:** USB & Bluetooth HID battery/charging report parsing (non-intrusive with Steam Input), dual-transport deduplication, and 3-pose studio artwork.
- **Nintendo Switch Pro Controller:** HID battery nibble + charging detection without disrupting Steam Input / BetterJoy.

### Flagship Wireless Headphones Expansion
*(Apple AirPods Pro 3 — **Implemented in v1.2.0 / v1.3.0**)*

| Model | Primary Protocols | Special Capabilities | Status |
| :--- | :--- | :--- | :---: |
| **Apple AirPods Max 3** | Apple Continuity BLE (`0x004C`/`0x07`) + Windows BT PnP | Exact PnP PID & BLE model ID mapping, hardware colorway byte detection, charging detection while Classic audio sleeps | Hardware-Gated |
| **Bose QC Ultra** | Windows BT PnP (`DEVPKEY_Bluetooth_Battery`) + BLE GATT (`0x180F`) + USB-C | Bose VID/PID identification, colorway/model metadata, USB-C charging & dual-transport deduplication | Hardware-Gated |
| **Sony WH-1000XM6** | Windows BT PnP + BLE GATT (`0x180F`) + optional Sony BT telemetry | Sony VID (`0x054C`) / PID mapping, fast-charge CC/CV curve, charging status detection | Hardware-Gated |
| **Sennheiser HDB 630** | Windows BT PnP + BLE GATT (`0x180F`) + USB/BTD dongle | Sennheiser/Sonova VID/PID & brand classification, dongle/BT deduplication | Hardware-Gated |
| **Sennheiser Momentum 4** | Windows BT PnP + BLE GATT (`0x180F`) + USB-C / BTD dongle | 60-hour multi-day discharge ETA tuning, USB-C charging detection, colorway/model metadata | Hardware-Gated |

### Additional Peripheral Brands
- **SteelSeries, Corsair & Apple Magic Peripherals** (Magic Keyboard / Trackpad / Mouse).

### Hardware Integration Full Feature Parity Checklist
Every newly supported hardware model must integrate with:
- [ ] **Hardware Identification & Deduplication** (`HardwareIdentityCatalog`, provider, `DeviceMonitorService`) — exact VID/PID / protocol model ID, brand/category classification, and dual-transport (BT + USB-C / dongle) deduplication.
- [ ] **Multi-Component Battery Support** *(where applicable — earbuds L/R/Case, split keyboards L/R)* — clean card, flyout, tooltip, detail view, and lowest-component alerting without cluttering single-battery devices.
- [ ] **Studio Artwork (Standard, Charging & Detail Poses)** (`Assets/Devices/`, `DeviceIconResolver`, `DeviceArtworkCache`, `.agents/rules/device-artwork-standard.md`) — photorealistic 512×512 transparent PNG renders across straight-on/top-down dashboard, 3/4 charging, and 3/4 detail hero poses.
- [ ] **Calibrated Charging & Discharge ETAs** (`ChargingEtaEstimator`, `BatteryHistoryService`) — realistic model-specific Li-ion CC/CV full-charge baselines and 24H / 7D / 30D history charts.
- [ ] **Unified Alerting & Companion App Silencing** (`LowBatteryAlertService`, `CompanionAlertService`) — Gentle/Critical/Full-Charge notices (with Fullscreen/DND suppression) plus 1-click muting of Windows Bluetooth and vendor companion alerts.
- [ ] **Principle 0 Hardware I/O Stewardship** (`DeviceTelemetryPolicy`, `IHardwareTelemetryProvider`, `Tests/ShowAllBatteries.PerfTests`) — passive-first presence, decoupled active telemetry cadences (`3 min` discharging / `60 s` charging), bounded contention & sleep backoff with wake/hot-plug reset, attach-scoped negative capability caching, `--diag` I/O telemetry counters, and an automated multi-poll I/O budget gate.
- [ ] **Preview States & Automated E2E Gates** (`MainWindow`, `Tests/ShowAllBatteries.PerfTests`) — simulated protocol parsing tests and `< 50 ms` rendering verification.
