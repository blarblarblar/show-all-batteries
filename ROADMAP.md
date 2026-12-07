# Show All Batteries — Feature Roadmap & Hardware Backlog

This roadmap tracks upcoming hardware support and features for **Show All Batteries**, with full feature parity across all existing capabilities (live battery & charging, CC/CV charging ETA, 30-day history & discharge ETA, low/critical/full-charge notices with fullscreen DND, dynamic tray icon & quick-glance flyout, Fluent Light/Dark themes, colorway/model identity, and duplicate companion-app alert silencing).

---

## Priority 1 — Flagship Wireless Headphones Expansion

All six prioritized headphones will receive first-class support across every layer of the app:

| Priority | Model | Primary Protocols | Special Capabilities | Status |
| --- | --- | --- | --- | --- |
| 1 | **Apple AirPods Pro 3** | Apple Continuity BLE (`0x004C`/`0x07`, `0x2720` / PnP `0x2027`) + Windows BT PnP | **Multi-component battery (Left, Right, Charging Case)** with per-component charging indicators & lowest-bud alert evaluation | **Implemented** |
| 2 | **Apple AirPods Max 3** | Apple Continuity BLE (`0x004C`/`0x07`) + Windows BT PnP | Exact PnP PID & BLE model ID mapping, hardware colorway byte detection, charging detection while Classic audio sleeps | Planned |
| 3 | **Bose QC Ultra** | Windows BT PnP (`DEVPKEY_Bluetooth_Battery`) + BLE GATT (`0x180F`) + USB-C | Bose VID/PID identification, colorway/model metadata, USB-C charging & dual-transport deduplication | Planned |
| 4 | **Sony WH-1000XM6** | Windows BT PnP + BLE GATT (`0x180F`) + optional Sony BT telemetry | Sony VID (`0x054C`) / PID mapping, fast-charge CC/CV curve, charging status detection | Planned |
| 5 | **Sennheiser HDB 630** | Windows BT PnP + BLE GATT (`0x180F`) + USB/BTD dongle | Sennheiser/Sonova VID/PID & brand classification, dongle/BT deduplication | Planned |
| 6 | **Sennheiser Momentum 4** | Windows BT PnP + BLE GATT (`0x180F`) + USB-C / BTD dongle | 60-hour multi-day discharge ETA tuning, USB-C charging detection, colorway/model metadata | Planned |

### Per-Headphone Full Feature Parity Checklist
Every supported headphone model must integrate with:
- [ ] **Hardware Identification & Deduplication** (`HardwareIdentityCatalog`, `BluetoothBatteryProvider`, `DeviceMonitorService`) — exact VID/PID, Apple BLE Model ID, brand/category classification (`DeviceCategory.Headphones`), and dual-transport (BT + USB-C / dongle) deduplication.
- [ ] **Multi-Component Battery Support** *(AirPods Pro 3 & future earbuds)* — extend `DeviceInfo`, `DeviceCardControl`, `TrayFlyoutWindow`, and `DeviceDetailView` to display **Left / Right / Case** levels & charging states cleanly without cluttering single-battery devices.
- [ ] **Studio Artwork (Standard, Charging & Detail Poses)** (`Assets/Devices/`, `DeviceIconResolver`, `DeviceArtworkCache`, `.agents/rules/device-artwork-standard.md`) — photorealistic 512×512 transparent PNG renders matching Logitech/AirPods Max studio look & feel: straight-on/top-down in-use dashboard view, 3/4 charging view, and 3/4 device detail hero view (plus colorway variants where hardware reports finish).
- [ ] **Calibrated Charging & Discharge ETAs** (`ChargingEtaEstimator`, `BatteryHistoryService`) — realistic model-specific Li-ion CC/CV full-charge baselines and 24H / 7D / 30D history charts.
- [ ] **Unified Alerting & Companion App Silencing** (`LowBatteryAlertService`, `CompanionAlertService`) — Gentle/Critical/Full-Charge notices (with Fullscreen/DND suppression) plus 1-click muting of Windows Bluetooth and vendor companion alerts.
- [ ] **Preview States & Automated E2E Gates** (`MainWindow`, `Tests/ShowAllBatteries.PerfTests`) — simulated protocol parsing tests and `< 50 ms` rendering verification.

---

## Priority 2 — Per-Device Management & Recently Seen View

- **Custom Device Aliases:** Rename any device (e.g., *"Desk MX Master"* vs. *"Travel Mouse"*).
- **Pin, Reorder & Hide/Ignore:** Control dashboard & tray tooltip order, and hide unwanted paired Bluetooth devices permanently.
- **Per-Device Alert Overrides:** Set custom low-battery or charge-target thresholds per device.
- **Optional "Show Recently Inactive Devices" Toggle:** View sleeping/disconnected devices with last-known `%` and *"Last seen X ago"* using recorded history timestamps.

---

## Priority 3 — Everyday Polish & Power-User Controls

- **Global Hotkey:** Configurable shortcut (e.g., `Ctrl+Alt+B`) to toggle the quick-glance tray flyout or dashboard from any app.
- **Alert Snooze:** One-click *"Snooze 1 hr"* / *"Mute Until Charged"* directly on low-battery popups and in the tray menu.
- **Sleep / Wake Fast Refresh:** Hook `SystemEvents.PowerModeChanged` (`PowerModes.Resume`) for immediate hardware rescan on wake and cleaner drain-rate continuity across PC sleep.
- **History Export & In-App Diagnostics:** Export 30-day battery logs (CSV/JSON), clear per-device history, and run `--diag` directly from Settings.

---

## Priority 4 — Broader Hardware & Ecosystem Integrations

- **Game Controllers:** Xbox Wireless (XInput/BT), PlayStation DualSense / DualShock 4, and Nintendo Switch Pro.
- **Split Keyboards (Multi-Battery):** Left/Right half battery readouts for ZMK / BLE GATT multi-instance battery keyboards.
- **Optional Laptop / UPS System Battery:** Track laptop or USB HID UPS battery alongside wireless peripherals.
- **Compact Always-on-Top Mini-HUD Strip:** Minimal floating desk bar for multi-monitor setups.
- **Local JSON API / Webhook:** Opt-in localhost endpoint for Stream Deck, Rainmeter, and Home Assistant.
