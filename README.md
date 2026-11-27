# Show All Batteries

A lightweight, native Windows 11 desktop & system tray app that monitors live battery levels, charging status, estimated time to full charge, and battery health across all of your wireless peripherals in one clean dark-mode dashboard.

![Platform](https://img.shields.io/badge/platform-Windows%2011%20(x64)-0078D4)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)
![Version](https://img.shields.io/badge/version-1.0.0-10B981)

## Features

- **Unified Multi-Protocol Hardware Monitoring**
  - **Logitech HID++ 2.0**: Logi Bolt (`0xC548`), Unifying (`0xC52B`/`0xC532`), Lightspeed receivers, and direct USB connections — reads receiver pairing tables (`0xB5`) and caches resolved identities so sleep cycles or Logi Options+ contention never fall back to generic names or icons.
  - **Razer 90-Byte HID Protocol**: Razer HyperPolling Wireless Dongles and USB-C wired modes (DeathAdder V4 Pro, DeathAdder V3 Pro, Viper V3 Pro, Viper V2 Pro, Basilisk V3 Pro, and standalone HyperPolling dongles) with strict transaction/command/CRC validation to prevent Razer Synapse contention glitches.
  - **Keychron Ultra-Link 8K & Raw HID**: Instant paired-device identification and Connected/Inactive detection over `0xFFC1` (`0xB5/0x03`) without colliding with Keychron Launcher (`0xFF60`), plus optional `0xA4` keyboard battery and `0xB3/0x06` wireless mouse battery queries.
  - **Bluetooth Classic & Bluetooth LE**: Standard Windows PnP (`DEVPKEY_Bluetooth_Battery`) and BLE GATT Battery Service (`0x180F` / `0x2A19`), BLE Battery Health telemetry (`0x2BEA` / `0x2BEB`), plus passive Apple Continuity BLE beacon decoding (`0x004C` / `0x07`) for **Apple AirPods Max** (Lightning & USB-C) and AirPods models correlated with paired Windows Bluetooth devices.
- **Smart Deduplication & Stability**
  - Automatically deduplicates dual-transport devices (e.g., switching between Logi Bolt and Bluetooth, or plugging in a wireless mouse via USB-C to charge).
  - Active-to-inactive sleep hysteresis and charging-contention grace periods prevent flickering during brief wireless sleep cycles.
  - Automatically hides inactive/disconnected devices so only currently active devices appear on screen, and reacts instantaneously to USB/Bluetooth plug/unplug events via `WM_DEVICECHANGE`.
- **Charging ETA & Battery Health Detail View**
  - Live Li-ion CC/CV charging curve ETA tooltips blended with observed real-time charge rates.
  - Click any device card to inspect its dedicated **Device Detail View** showing overall health (`Good` ≥ 80%, `Fair` 60–79%, `Poor` < 60%), relative max capacity, and charge cycle count when exposed by hardware.
  - Back navigation via the Back button, `Esc`, `Alt+Left`, or Mouse Back (`XButton1`).
- **Two-Tier Low Battery Notices**
  - Non-focus-stealing, dark-themed on-screen notices with click-to-inspect:
    - **Gentle (< 25%)**: Once per hour.
    - **Critical (< 10%)**: Immediate escalation, repeating every 15 minutes.
  - Automatically suppresses alerts for charging, inactive, or non-battery-reporting devices, and dismisses open notices as soon as a device starts charging or recovers.
  - Toggleable at any time from the system tray menu.
- **Low Startup Impact & System Tray Integration**
  - Enforces a single running instance (launching again brings the existing window to the foreground).
  - Adaptive polling cadence: **5 seconds** in the foreground, **30 seconds** minimized to the system tray.
  - Live tray tooltip summary and `--startup` / `--minimized` support for silent tray launch at login.
  - Built-in **Preview Mode** toggle to preview Connected, Charging, Inactive, and Battery Health states without needing live hardware.

## Installation

### Download Prebuilt Executable (Recommended)
1. Download `ShowAllBatteries-v1.0.0-win-x64.zip` from the [Releases](../../releases) page.
2. Extract and run `ShowAllBatteries.exe` (self-contained .NET 8 `win-x64` ReadyToRun single-file executable — no separate .NET runtime installation required).

### Build from Source

**Requirements**
- Windows 10 (build 19041+) or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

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
| `--diag` | Run hardware & Apple BLE beacon discovery and write `diag_output.txt` |
| `--test-alerts` | Run built-in low-battery alert throttling self-tests (`alert_test_output.txt`) |

## Automated End-to-End Performance Test Suite

Every Release build automatically runs `Tests/ShowAllBatteries.PerfTests`, verifying 9 end-to-end gates:
1. Inactive device filtering & live connect/disconnect transitions
2. Peak scale (10 connected devices, 3 charging) under 50 ms
3. Growth scale (15 connected devices, 5 charging) under 50 ms
4. Single-device detail navigation & charging animation pause
5. GPU hygiene & adaptive foreground/background polling
6. Tray restore / window open latency under 50 ms
7. Steady-state memory stability across repeated poll and detail navigation cycles
8. Real-process low startup CPU impact
9. Real-process single-instance enforcement

## Project Structure

- `App.xaml` / `App.xaml.cs` — Single-instance activation, CLI modes, and shared dark theme resources
- `MainWindow.xaml` / `MainWindow.xaml.cs` — Device grid, Preview Mode, system tray icon, `WM_DEVICECHANGE` hook, and detail host
- `Controls/` — Custom battery meter, charging pulse animation helper, connection badge, device card, detail view, and low-battery notice popup
- `Models/` — `DeviceInfo` observable model and enums
- `Services/` — `DeviceMonitorService`, hardware providers (`LogitechHidppProvider`, `RazerHidProvider`, `KeychronHidProvider`, `BluetoothBatteryProvider`), `NativeHid`, `ChargingEtaEstimator`, `LowBatteryAlertService`, `LowBatteryNoticeManager`, and `DeviceIconResolver`
- `Assets/` — Application icon and device artwork (standard & charging variants)
- `Tests/ShowAllBatteries.PerfTests/` — Automated E2E WPF performance and stability test suite
