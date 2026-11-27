# Changelog

All notable changes to **Show All Batteries** will be documented in this file.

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
