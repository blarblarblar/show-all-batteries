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
| **4** | `v2.0.0` | **`.NET 10 LTS` Runtime Upgrade, Adaptive Taskbar & Alternative Shell Support (Top/Left/Right, Monochrome Icon & Inline `%` Strip)** | M–L | None | Implemented |
| **5** | `v2.0.1` | **Principle 0 Hardware I/O Stewardship (`DeviceTelemetryPolicy`), `--diag` I/O Audit & Logitech Recovery Fix** | M | On-hand devices | Implemented |
| **6** | `v2.0.2` | **Steady-State CPU & Memory Optimization (`< 0.5%` CPU / Lean Working Set Multi-Hour Soak)** | S–M | None | Implemented |
| **7** | `v2.1.0` | **Prolonged Full-Charge Longevity Nudge (*"Unplug to Protect Battery Life"*)** | S | None | Implemented |
| **8** | `v2.1.0` | **Compact Always-on-Top Mini-HUD Strip & Concentric Activity-Ring Island** | M | None | Implemented |
| **9** | `v2.2.0` | **Split Keyboards (Multi-Battery L/R — ZMK / Keychron Q11 Ultra 8K)** | M–L | Keychron Q11 Ultra 8K (on hand; firmware tracking upstream) | Planned |
| **10** | `v2.2.0` | **Game Controllers — Slice 1: Xbox Elite Wireless Controller Series 2** | M–L | Xbox Elite Series 2 (on hand) | Planned |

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

## Milestone `v2.0.0` — `.NET 10 LTS` & Adaptive Taskbar / Alternative Shell Support

Upgrades the application runtime and SDK to **.NET 10 LTS** (`net10.0-windows10.0.19041.0`, supported through November 2028) and delivers first-class support for Windows 11 movable taskbars (**Top, Left, Right, Bottom**) and macOS-style Windows shell / menu-bar replacements (such as [Muelle](https://github.com/crafter-station/Muelle), YASB, or Seelen UI):

### 4. Taskbar-Aware Flyout, Monochrome Static Icon & Inline Percentage Strip
- **Taskbar- & Click-Aware Flyout Positioning (All 4 Edges):**
  - Dynamically detect the active taskbar / menu-bar edge (combining Win32 `SHAppBarMessage(ABM_GETTASKBARPOS)` with tray click cursor / `Shell_NotifyIconGetRect` coordinates so both native Windows 11 Top/Left/Right taskbars and third-party top menu bars like Muelle work reliably).
  - Anchor and animate `TrayFlyoutWindow` smoothly from the matching screen edge: **Top** (drops down from top bar near the tray icon), **Left** (slides in from left edge/corner), **Right** (slides in from right edge), and **Bottom** (default right-anchored slide-up/in).
- **Monochrome Static Tray Icon (`Monochrome Cells`) & Restricted-Tray Compatibility UX:**
  - Add a 4th tray icon style: a static, macOS-style **monochromatic** variant of the `2A-1` Retro Cells battery geometry (clean monochrome contrast, no dynamic per-tick GDI icon updates required).
  - When a restricted tray host is detected (e.g., Muelle or similar shells that cache static tray icons and suppress dynamic `HICON` updates & hover tooltips), automatically fall back to the Monochrome static icon (while preserving full-color UI inside the app).
  - Display all **4 tray icon styles** in Settings (`Retro Cells`, `Fluent Spectrum`, `Monochrome Cells`, `Classic Rainbow`), greying out / disabling the unsupported dynamic styles with a clear inline explanation note when running in a restricted tray environment while keeping `Monochrome Cells` and `Classic Rainbow` selectable.
- **Glanceable Inline Battery Percentage Strip (Menu-Bar Mode):**
  - Toggleable setting to display live connected-device battery percentages directly in a razor-thin, macOS-menu-bar-style inline strip (inspired by Muelle's system monitor widget) so users retain instant, zero-click glanceability even when dynamic tray icons and hover tooltips are unavailable.
  - Clicking the strip toggles the Flyout or jumps to the Dashboard; designed to share its core overlay architecture cleanly with the `v2.1.0` floating Mini-HUD Strip.
- **Verification Gate:** Automated E2E tests covering all 4 taskbar edges + third-party top-bar geometry, restricted-tray icon fallback/gating, and zero-regression GPU/CPU hygiene for the inline percentage strip.

---

## Milestone `v2.0.x` — Hardware Stewardship & Steady-State Efficiency

### 5. Principle 0 Hardware I/O Stewardship (`DeviceTelemetryPolicy`) & Logitech Recovery
- Centralized `DeviceTelemetryPolicy` guard across all four hardware providers (3 min discharging / 60 s charging / 15 s receiver-local cadences, bounded contention & sleep backoff with instant wake/hot-plug reset, attach-scoped negative capability caching, and zero `0xFF60` traffic on stock ZMK Keychron boards).
- Surfaced lock-free per-provider I/O telemetry counters in `--diag` (`diag_output.txt`) and added Release Gates 18–19 enforcing strict HID/GATT write budgets.
- Resolved intermittent Logitech MX Master 4 visibility drops under Principle 0 backoff & `Logi Options+` / `openlogi-agent` contention via zero-RF Logi Bolt receiver-local link-presence reads (`0xB5 0x50+slot` bit 6), instant wake backoff reset without requiring `WM_DEVICECHANGE`, dual-slot same-serial deduplication, non-blocking `hid.dll` ring-buffer draining, and Release Gate 22.

### 6. Steady-State CPU & Memory Optimization (`< 0.5%` Multi-Hour / Multi-Charging Soak)
- Eliminated the ~4.8–5.0% steady-state CPU and ~316 MB Working Set growth observed during multi-hour tray/strip soak runs:
  - Filtered `BluetoothLEAdvertisementWatcher` in-kernel to Apple Continuity Proximity Pairing (`0x004C` + `[0x07, 0x19]`) with a `2 s` `SignalStrengthFilter.SamplingInterval`, zero steady-state hex-string allocations, and `Suspend`/`Resume` watcher lifecycle management.
  - Coalesced parallel `SetupDi` walks & cached present `HidDeviceDescriptor` metadata across USB HID providers (`NativeHid`), bypassed idle receiver handle opens, and throttled `BTH*` PnP device-node metadata refreshes (`25 s` TTL with instant connect-set invalidation).
  - Stopped `ChargingPulseController` 24 FPS glow animations automatically once a charging device reaches `100%` (*"Fully Charged"* steady solid glow).
  - Scaled decoded `.webp` UI bitmaps to `240 px` height, deduplicated `Shell_NotifyIcon` tooltip IPC updates, hooked a zero-size Win32 message sink on `--startup` for live hot-plug/theme events, and added a debounced one-shot background tray working-set settle.
- **Verification Gate:** Added Release Gate 23 in `ShowAllBatteries.PerfTests` proving `100%` charge pulse auto-stop, 1,000-frame BLE burst deduplication, sub-1% real-process steady-state tray/strip CPU, lean settled Working Set, and flat GDI/USER/kernel handles.

---

## Milestone `v2.1.0` — Desktop Glanceability & Battery Longevity

### 7. Prolonged Full-Charge Longevity Nudge (*"Unplug to Protect Battery Life"*)
- Extends the existing `FullChargeNoticesEnabled` / `FullChargeTargetPercent` alert with an optional, non-focus-stealing battery-health suggestion when a peripheral remains plugged in at `100%` (or custom longevity target such as `80%`) past a configurable dwell window (e.g., 60–120 minutes): *"Still plugged in at 100% — unplug when charged to protect Li-ion battery health."*
- Supports one-click **Dismiss / Snooze** and per-device opt-out (for peripherals that live on a charging dock or stay wired intentionally), strictly respecting Focus Assist and fullscreen suppression.

### 8. Compact Always-on-Top Mini-HUD Strip & Concentric Activity-Ring Island
- Expands the `v2.0.0` inline strip architecture into a unified **Dock Below Bar** and **Free-Floating Mini-HUD** desk pill for multi-monitor setups, grouping common device categories together deterministically (`Mice → Keyboards → Headphones → Gamepads → Generic`).
- Supports Muelle-style **Expand on Hover** (or click-to-expand when disabled) into a non-activating **Concentric Activity-Ring Island** on a clean, unbroken frosted canvas (illuminating a selection pill strictly on tile hover) in an equal-width auto-wrapping Bento Grid:
  - **Inner Ring:** Current Battery `%` (`0–100%`, dynamic charging/healthy/low/critical palette).
  - **Outer Ring:** Projected Remaining Days / Runtime normalized against full-charge baseline, backed by an extensible `IMiniHudRingMetricProvider` framework for plug-in 3rd+ telemetry rings.
- Persists placement mode, monitor ID + logical coordinates, **Lock Position**, and **Expand on Hover** with **mixed-DPI and disconnected-monitor / shrunk-resolution bounds clamping**, click-to-inspect (`DeviceDetailView`), right-click quick actions, and passive fullscreen auto-hide (`UserNotificationStateService`).
- **Verification Gate:** Release Gate 25 verifying 3-monitor mixed-DPI clamping, 10-device + 3-AirPods-Pro equal-width Bento scaling, 2/3-ring rendering, `< 50 ms` tick latency, and Gate 5 GPU hygiene (`0` `DropShadowEffect`s / `0` steady-state animations).

---

## Milestone `v2.2.0` — Hardware Expansion (Hardware-Verified)

### 9. Split Keyboards (Multi-Battery L/R — ZMK / Keychron Q11 Ultra 8K)
- **2-Component (`Left / Right`) Multi-Battery UI & Model:** Generalize the AirPods Pro 3 3-column (`L / R / Case`) layout so split keyboards render a clean 2-column **LEFT / RIGHT** breakdown across `DeviceCardControl`, `DeviceDetailView`, `TrayFlyoutWindow`, tooltips, and lowest-half low-battery alerting (catching asymmetric drain where one half drains faster than the other).
- **BLE GATT Multi-Instance Support (`BluetoothBatteryProvider`):** Enumerate multiple `0x180F` Battery Service instances and `0x2901` / `0x2904` descriptors on ZMK-based wireless split keyboards without unnecessarily waking sleeping peripheral halves.
- **Keychron Q11 Ultra 8K Raw HID Extension (`KeychronHidProvider`):** Prepare extensible single- and per-half Raw HID battery parsing aligned with upstream `Keychron/zmk` firmware work, ready to validate live on the Q11 Ultra 8K as firmware telemetry lands.
- Include Preview Mode states and simulated protocol E2E tests.

### 10. Game Controllers — Slice 1: Xbox Elite Wireless Controller Series 2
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
