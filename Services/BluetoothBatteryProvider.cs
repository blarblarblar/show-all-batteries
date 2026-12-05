using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ShowAllBatteries.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace ShowAllBatteries.Services;

/// <summary>
/// Monitors Bluetooth Classic & Bluetooth LE wireless peripherals on Windows 11:
///  - Apple AirPods Max (Lightning 0x0A20 / USB-C 0x1F20) & AirPods family via Apple Continuity BLE Advertisements (0x004C / 0x07)
///    correlated with paired Windows Bluetooth devices (auto-removes when unpaired!).
///  - Standard Bluetooth LE / Classic peripherals via Windows PnP DEVPKEY_Bluetooth_Battery
///    and BLE GATT Battery Service (UUID 0x180F / Characteristic 0x2A19).
/// </summary>
public sealed class BluetoothBatteryProvider : IDeviceProvider
{
    // Disabled until Bluetooth / Logitech / Razer peripherals expose BAS v1.1 health characteristics (0x2BEA / 0x2BEB).
    // Skipping periodic GATT health reads avoids unnecessary WinRT BLE GATT sessions when PnP already reports battery %.
    public static readonly bool EnableBleBatteryHealthTelemetry = false;

    private const ushort AppleCompanyId = 0x004C;
    private static readonly Guid BatteryServiceUuid = new("0000180f-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryLevelCharUuid = new("00002a19-0000-1000-8000-00805f9b34fb");
    // Bluetooth SIG Battery Service v1.1 health characteristics (GATT Specification Supplement)
    private static readonly Guid BatteryHealthStatusCharUuid = new("00002bea-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryHealthInfoCharUuid = new("00002beb-0000-1000-8000-00805f9b34fb");

    // Windows DEVPKEY_Bluetooth_Battery = {104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2
    private const string PnpBatteryPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string PnpContainerIdKey = "System.Devices.ContainerId";
    private const string PnpConnectedKey = "System.Devices.Aep.IsConnected";

    private sealed class AirPodsBeaconState
    {
        public ushort ModelId { get; set; }
        public int? BatteryPercent { get; set; }
        public bool IsCharging { get; set; }
        public short Rssi { get; set; }
        public string RawHex { get; set; } = string.Empty;
        public DateTime LastSeenUtc { get; set; }
    }

    private sealed class CachedBleHealth
    {
        public int? RelativeMaxCapacityPercent { get; set; }
        public int? ChargeCycleCount { get; set; }
        public int? DesignedCycleCount { get; set; }
        public DateTime LastQueriedUtc { get; set; }
    }

    public IReadOnlyList<string> GetObservedAppleBeacons() =>
        _airPodsBeacons.Values.Select(b => $"Model=0x{b.ModelId:X4} Bat={b.BatteryPercent}% Chg={b.IsCharging} RSSI={b.Rssi} Raw={b.RawHex}").ToList();

    private BluetoothLEAdvertisementWatcher? _bleWatcher;
    private readonly object _watcherLock = new();
    private bool _watcherInitialized;
    private readonly ConcurrentDictionary<ushort, AirPodsBeaconState> _airPodsBeacons = new();
    private readonly ConcurrentDictionary<string, int> _lastKnownBattery = new();
    private readonly ConcurrentDictionary<string, CachedBleHealth> _lastKnownBleHealth = new();
    private bool _disposed;

    public BluetoothBatteryProvider()
    {
        // BLE watcher is started lazily on the first background poll to keep app startup impact minimal
    }

    private void EnsureAppleBleWatcherStarted()
    {
        if (_watcherInitialized || _disposed) return;
        lock (_watcherLock)
        {
            if (_watcherInitialized || _disposed) return;
            _watcherInitialized = true;
            StartAppleBleWatcher();
        }
    }

    private void StartAppleBleWatcher()
    {
        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Passive
            };

            var appleFilter = new BluetoothLEManufacturerData { CompanyId = AppleCompanyId };
            watcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(appleFilter);
            watcher.Received += OnBleAdvertisementReceived;
            watcher.Start();
            _bleWatcher = watcher;
        }
        catch
        {
            // Bluetooth radio may be unavailable or disabled
        }
    }

    private void OnBleAdvertisementReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            foreach (var mfg in args.Advertisement.ManufacturerData)
            {
                if (mfg.CompanyId != AppleCompanyId) continue;
                byte[] data = mfg.Data.ToArray();
                // Apple Continuity Proximity Pairing message: type 0x07, payload length 0x19 (25 bytes -> total 27 bytes)
                if (data.Length < 27 || data[0] != 0x07 || data[1] != 0x19) continue;

                // Model ID at bytes 3..4 (e.g., 0x0A20 AirPods Max Lightning, 0x1F20 AirPods Max USB-C)
                ushort modelId = (ushort)((data[3] << 8) | data[4]);
                if (!IsAppleAudioModel(modelId)) continue;

                var (pct, isCharging) = ParseAppleAudioPayload(data, modelId);

                // Prefer closest beacon if multiple nearby Apple headphones exist
                string rawHex = BitConverter.ToString(data, 0, Math.Min(16, data.Length));
                _airPodsBeacons.AddOrUpdate(
                    modelId,
                    _ => new AirPodsBeaconState
                    {
                        ModelId = modelId,
                        BatteryPercent = pct,
                        IsCharging = isCharging,
                        Rssi = args.RawSignalStrengthInDBm,
                        RawHex = rawHex,
                        LastSeenUtc = DateTime.UtcNow
                    },
                    (_, existing) =>
                    {
                        bool stale = (DateTime.UtcNow - existing.LastSeenUtc).TotalSeconds > 20;
                        if (stale || args.RawSignalStrengthInDBm >= existing.Rssi - 8)
                        {
                            if (pct.HasValue) existing.BatteryPercent = pct;
                            existing.IsCharging = isCharging;
                            existing.Rssi = args.RawSignalStrengthInDBm;
                            existing.RawHex = rawHex;
                            existing.LastSeenUtc = DateTime.UtcNow;
                        }
                        return existing;
                    });
            }
        }
        catch
        {
            // Ignore malformed BLE frames
        }
    }

    public async Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        EnsureAppleBleWatcherStarted();

        var results = new List<DeviceInfo>();
        var pnpBatteries = await ReadPnpBluetoothBatteriesAsync(cancellationToken);

        // 1. Paired Bluetooth Classic devices (AirPods Max, Bluetooth headsets, controllers, etc.)
        try
        {
            string classicSelector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var classicProps = new[] { PnpContainerIdKey, PnpConnectedKey };
            var classicDevices = await DeviceInformation.FindAllAsync(classicSelector, classicProps);

            foreach (var di in classicDevices)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(di.Name)) continue;

                bool isConnected = di.Properties.TryGetValue(PnpConnectedKey, out var connObj) && connObj is true;
                string? containerId = di.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) ? cidObj?.ToString() : null;

                bool isAirPodsMax = di.Name.Contains("AirPods Max", StringComparison.OrdinalIgnoreCase);
                bool isAirPods = isAirPodsMax || di.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase);

                // Only trust Windows PnP DEVPKEY_Bluetooth_Battery while the device is actively connected;
                // Windows retains stale cached percentages on disconnected paired devices.
                int? batteryPct = isConnected ? TryLookupPnpBattery(pnpBatteries, di.Name, containerId) : null;
                bool isCharging = false;

                if (isAirPods)
                {
                    var beacon = FindFreshAirPodsBeacon(isAirPodsMax);
                    if (beacon != null)
                    {
                        if (isConnected || beacon.IsCharging)
                        {
                            if (beacon.BatteryPercent.HasValue) batteryPct = beacon.BatteryPercent;
                        }
                        isCharging = beacon.IsCharging;
                    }
                }

                // Skip non-wireless-peripheral classic BT devices (e.g. phones/PCs) unless they report battery or are audio/input
                var category = ClassifyBluetoothDevice(di.Name, isAirPods);
                if (!isAirPods && !batteryPct.HasValue && category == DeviceCategory.Generic)
                    continue;

                if (isConnected || isCharging)
                {
                    if (batteryPct.HasValue)
                        _lastKnownBattery[di.Id] = batteryPct.Value;
                    else if (_lastKnownBattery.TryGetValue(di.Id, out int cached))
                        batteryPct = cached;
                }
                else
                {
                    batteryPct = null;
                    _lastKnownBattery.TryRemove(di.Id, out _);
                }

                // AirPods Max charging while plugged in may drop Classic audio link while still broadcasting BLE charging beacon
                var state = isCharging
                    ? DeviceConnectionState.Charging
                    : isConnected
                        ? DeviceConnectionState.Connected
                        : DeviceConnectionState.Inactive;

                string cleanName = CleanBluetoothDisplayName(di.Name, isAirPodsMax);

                string brand = isAirPods ? "Apple" : GuessBrand(cleanName);
                string iconKey = (isConnected || isCharging)
                    ? DeviceIconResolver.ResolveIconKey(cleanName, brand, category, deviceIdOrMac: di.Id)
                    : "generic_bluetooth";

                results.Add(new DeviceInfo
                {
                    Id = $"bt:{di.Id}",
                    Name = cleanName,
                    Brand = brand,
                    Category = category,
                    State = state,
                    BatteryPercent = batteryPct,
                    IsCharging = isCharging,
                    ConnectionType = ConnectionType.Bluetooth,
                    ConnectionLabel = "Bluetooth",
                    IconKey = iconKey,
                    SortPriority = isAirPodsMax ? 40 : 60,
                    LastUpdated = DateTime.UtcNow
                });
            }
        }
        catch
        {
            // Ignore Bluetooth Classic enumeration failure
        }

        // 2. Paired Bluetooth LE devices (BLE mice, keyboards, headphones - including Logitech MX Master over BT & Keychron over BT!)
        try
        {
            string bleSelector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var bleProps = new[] { PnpContainerIdKey, PnpConnectedKey };
            var bleDevices = await DeviceInformation.FindAllAsync(bleSelector, bleProps);

            foreach (var di in bleDevices)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(di.Name)) continue;

                // Avoid duplicating Classic+LE dual-mode devices already added above
                if (results.Any(r => r.Name.Equals(di.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;

                bool isConnected = di.Properties.TryGetValue(PnpConnectedKey, out var connObj) && connObj is true;
                string? containerId = di.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) ? cidObj?.ToString() : null;

                // Only read Windows PnP cached battery when actively connected; disconnected BLE devices
                // often retain stale DEVPKEY_Bluetooth_Battery values (e.g. 100%) in Windows PnP.
                int? batteryPct = isConnected ? TryLookupPnpBattery(pnpBatteries, di.Name, containerId) : null;

                // Read BLE GATT Battery Service (0x180F): level (0x2A19) only if PnP didn't report it;
                // BAS v1.1 health reads (0x2BEA / 0x2BEB) are gated off until peripheral firmware supports them.
                CachedBleHealth? cachedHealth = null;
                bool needHealthRefresh = false;
                if (EnableBleBatteryHealthTelemetry)
                {
                    _lastKnownBleHealth.TryGetValue(di.Id, out cachedHealth);
                    needHealthRefresh = isConnected && (cachedHealth == null || (DateTime.UtcNow - cachedHealth.LastQueriedUtc).TotalSeconds >= 60);
                }
                bool needBatteryRead = isConnected && !batteryPct.HasValue;

                if (needBatteryRead || needHealthRefresh)
                {
                    var telemetry = await TryReadGattBatteryTelemetryAsync(di.Id, readBatteryLevel: needBatteryRead, readHealth: needHealthRefresh);
                    if (needBatteryRead && telemetry.BatteryPercent.HasValue)
                    {
                        batteryPct = telemetry.BatteryPercent;
                    }
                    if (needHealthRefresh)
                    {
                        cachedHealth ??= new CachedBleHealth();
                        if (telemetry.RelativeMaxCapacityPercent.HasValue)
                            cachedHealth.RelativeMaxCapacityPercent = telemetry.RelativeMaxCapacityPercent;
                        if (telemetry.ChargeCycleCount.HasValue)
                            cachedHealth.ChargeCycleCount = telemetry.ChargeCycleCount;
                        if (telemetry.DesignedCycleCount.HasValue)
                            cachedHealth.DesignedCycleCount = telemetry.DesignedCycleCount;
                        cachedHealth.LastQueriedUtc = DateTime.UtcNow;
                        _lastKnownBleHealth[di.Id] = cachedHealth;
                    }
                }

                var category = ClassifyBluetoothDevice(di.Name, isAirPods: false);
                if (!batteryPct.HasValue && category == DeviceCategory.Generic)
                    continue;

                if (isConnected)
                {
                    if (batteryPct.HasValue)
                        _lastKnownBattery[di.Id] = batteryPct.Value;
                    else if (_lastKnownBattery.TryGetValue(di.Id, out int cached))
                        batteryPct = cached;
                }
                else
                {
                    batteryPct = null;
                    _lastKnownBattery.TryRemove(di.Id, out _);
                }

                string bleBrand = GuessBrand(di.Name);
                string bleIconKey = isConnected
                    ? DeviceIconResolver.ResolveIconKey(di.Name, bleBrand, category, deviceIdOrMac: di.Id)
                    : "generic_bluetooth";

                results.Add(new DeviceInfo
                {
                    Id = $"ble:{di.Id}",
                    Name = di.Name.Trim(),
                    Brand = bleBrand,
                    Category = category,
                    State = isConnected ? DeviceConnectionState.Connected : DeviceConnectionState.Inactive,
                    BatteryPercent = batteryPct,
                    IsCharging = false,
                    ConnectionType = ConnectionType.Bluetooth,
                    ConnectionLabel = "Bluetooth",
                    IconKey = bleIconKey,
                    RelativeMaxCapacityPercent = cachedHealth?.RelativeMaxCapacityPercent,
                    ChargeCycleCount = cachedHealth?.ChargeCycleCount,
                    DesignedCycleCount = cachedHealth?.DesignedCycleCount,
                    SortPriority = 55,
                    LastUpdated = DateTime.UtcNow
                });
            }
        }
        catch
        {
            // Ignore BLE enumeration failure
        }

        return results;
    }

    private AirPodsBeaconState? FindFreshAirPodsBeacon(bool preferMax)
    {
        var now = DateTime.UtcNow;
        var fresh = _airPodsBeacons.Values
            .Where(b => (now - b.LastSeenUtc).TotalSeconds < 180)
            .ToList();

        if (preferMax)
        {
            var maxBeacon = fresh
                .Where(b => b.ModelId is 0x0A20 or 0x1F20)
                .OrderByDescending(b => b.LastSeenUtc)
                .FirstOrDefault();
            if (maxBeacon != null) return maxBeacon;
        }

        return fresh.OrderByDescending(b => b.LastSeenUtc).FirstOrDefault();
    }

    private readonly record struct GattBatteryTelemetry(
        int? BatteryPercent,
        int? RelativeMaxCapacityPercent,
        int? ChargeCycleCount,
        int? DesignedCycleCount);

    private static async Task<GattBatteryTelemetry> TryReadGattBatteryTelemetryAsync(
        string deviceId,
        bool readBatteryLevel,
        bool readHealth)
    {
        int? batteryPercent = null;
        int? relativeMaxCapacity = null;
        int? chargeCycleCount = null;
        int? designedCycleCount = null;

        try
        {
            using var ble = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (ble == null || ble.ConnectionStatus != BluetoothConnectionStatus.Connected)
                return default;

            var svcResult = await ble.GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Cached);
            if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
                return default;

            using var svc = svcResult.Services[0];

            if (readBatteryLevel)
            {
                var charResult = await svc.GetCharacteristicsForUuidAsync(BatteryLevelCharUuid, BluetoothCacheMode.Cached);
                if (charResult.Status == GattCommunicationStatus.Success && charResult.Characteristics.Count > 0)
                {
                    var valResult = await charResult.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (valResult.Status == GattCommunicationStatus.Success && valResult.Value.Length > 0)
                    {
                        byte pct = valResult.Value.ToArray()[0];
                        if (pct <= 100) batteryPercent = pct;
                    }
                }
            }

            if (readHealth)
            {
                // 0x2BEA: Battery Health Status (Flags + optional Health Summary %, Cycle Count uint16, Temp, Deep Discharge)
                var healthStatusChars = await svc.GetCharacteristicsForUuidAsync(BatteryHealthStatusCharUuid, BluetoothCacheMode.Cached);
                if (healthStatusChars.Status == GattCommunicationStatus.Success && healthStatusChars.Characteristics.Count > 0)
                {
                    var valResult = await healthStatusChars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (valResult.Status == GattCommunicationStatus.Success && valResult.Value.Length > 0)
                    {
                        byte[] data = valResult.Value.ToArray();
                        byte flags = data[0];
                        int offset = 1;

                        // Bit 0: Battery Health Summary Present (uint8, 0..100%; 101..255 = unknown/RFU)
                        if ((flags & 0x01) != 0 && offset < data.Length)
                        {
                            byte summary = data[offset++];
                            if (summary <= 100)
                                relativeMaxCapacity = summary;
                        }

                        // Bit 1: Cycle Count Present (uint16 little-endian; 0xFFFF = unknown)
                        if ((flags & 0x02) != 0 && offset + 1 < data.Length)
                        {
                            ushort cycles = (ushort)(data[offset] | (data[offset + 1] << 8));
                            offset += 2;
                            if (cycles < 0xFFFF)
                                chargeCycleCount = cycles;
                        }
                    }
                }

                // 0x2BEB: Battery Health Information (Flags + optional Cycle Count Designed Lifetime uint16)
                var healthInfoChars = await svc.GetCharacteristicsForUuidAsync(BatteryHealthInfoCharUuid, BluetoothCacheMode.Cached);
                if (healthInfoChars.Status == GattCommunicationStatus.Success && healthInfoChars.Characteristics.Count > 0)
                {
                    var valResult = await healthInfoChars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Cached);
                    if (valResult.Status == GattCommunicationStatus.Success && valResult.Value.Length > 0)
                    {
                        byte[] data = valResult.Value.ToArray();
                        byte flags = data[0];
                        if ((flags & 0x01) != 0 && data.Length >= 3)
                        {
                            ushort designed = (ushort)(data[1] | (data[2] << 8));
                            if (designed > 0 && designed < 0xFFFF)
                                designedCycleCount = designed;
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore transient GATT read failures
        }

        return new GattBatteryTelemetry(batteryPercent, relativeMaxCapacity, chargeCycleCount, designedCycleCount);
    }

    private static async Task<Dictionary<string, int>> ReadPnpBluetoothBatteriesAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Filter PnP query strictly to Bluetooth enumerators (~11x fewer devices than querying all PnP devices)
            const string aqs = "System.Devices.Present:=System.StructuredQueryType.Boolean#True "
                             + "AND (System.Devices.EnumeratorName:=\"BTHENUM\" "
                             + "OR System.Devices.EnumeratorName:=\"BTHLE\" "
                             + "OR System.Devices.EnumeratorName:=\"BTHLEDEVICE\")";
            var props = new[] { PnpBatteryPropertyKey, PnpContainerIdKey, "System.ItemNameDisplay" };
            var queryTask = DeviceInformation.FindAllAsync(aqs, props, DeviceInformationKind.Device).AsTask(cancellationToken);
            var completed = await Task.WhenAny(queryTask, Task.Delay(1500, cancellationToken));
            if (completed != queryTask) return map;

            var devices = await queryTask;
            foreach (var d in devices)
            {
                if (!d.Properties.TryGetValue(PnpBatteryPropertyKey, out var batObj) || batObj == null) continue;
                int pct = Convert.ToInt32(batObj);
                if (pct < 0 || pct > 100) continue;

                if (d.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) && cidObj != null)
                {
                    map[cidObj.ToString()!] = pct;
                }
                if (!string.IsNullOrWhiteSpace(d.Name))
                {
                    map[d.Name.Trim()] = pct;
                }
            }
        }
        catch
        {
            // Ignore PnP property read failures
        }
        return map;
    }

    private static int? TryLookupPnpBattery(Dictionary<string, int> pnpMap, string name, string? containerId)
    {
        if (!string.IsNullOrEmpty(containerId) && pnpMap.TryGetValue(containerId, out int byCid))
            return byCid;
        if (pnpMap.TryGetValue(name.Trim(), out int byName))
            return byName;
        return null;
    }

    internal static (int? batteryPercent, bool isCharging) ParseAppleAudioPayload(byte[] data, ushort modelId)
    {
        if (data.Length < 8) return (null, false);

        // Byte 6: battery nibbles (0..10 valid, 15 = unavailable)
        int hiNibble = (data[6] >> 4) & 0x0F;
        int loNibble = data[6] & 0x0F;

        // Byte 7: high nibble = charging flags (bit 0 = left/headset, bit 1 = right, bit 2 = case), low nibble = case battery
        int chargeFlags = (data[7] >> 4) & 0x0F;

        int? pct = null;
        bool isCharging;

        if (modelId is 0x0A20 or 0x1F20)
        {
            // AirPods Max has a single unified battery always encoded in the low nibble of byte 6 (0..10),
            // while the high nibble stays 0x0 regardless of byte 5 bit 5 (0x20). Do NOT flip nibbles here,
            // otherwise data[5]=0x20 with data[6]=0x0A reads hiNibble=0 and falsely reports 0%!
            int raw = loNibble <= 10 ? loNibble : (hiNibble <= 10 ? hiNibble : 15);
            if (raw <= 10)
            {
                pct = raw == 10 ? 100 : Math.Clamp(raw * 10, 0, 100);
            }
            bool leftChg = (chargeFlags & 0x01) != 0;
            bool rightChg = (chargeFlags & 0x02) != 0;
            isCharging = leftChg || rightChg;
        }
        else
        {
            // Dual-earbud AirPods: byte 5 bit 5 (0x20) indicates L/R nibble orientation (0 = flipped, 1 = normal)
            bool isFlipped = (data[5] & 0x20) == 0;
            int leftRaw = isFlipped ? loNibble : hiNibble;
            int rightRaw = isFlipped ? hiNibble : loNibble;

            var vals = new List<int>(2);
            if (leftRaw <= 10) vals.Add(leftRaw * 10);
            if (rightRaw <= 10) vals.Add(rightRaw * 10);
            if (vals.Count > 0) pct = vals.Min();
            isCharging = (chargeFlags & 0x03) != 0;
        }

        return (pct, isCharging);
    }

    private static bool IsAppleAudioModel(ushort modelId) => modelId is
        0x0A20 or // AirPods Max (Lightning)
        0x1F20 or // AirPods Max (USB-C)
        0x0220 or // AirPods 1
        0x0F20 or // AirPods 2
        0x1320 or // AirPods 3
        0x1920 or // AirPods 4
        0x1B20 or // AirPods 4 ANC
        0x0E20 or // AirPods Pro
        0x1420 or // AirPods Pro 2 (Lightning)
        0x2420;   // AirPods Pro 2 (USB-C)

    private static string CleanBluetoothDisplayName(string rawName, bool isAirPodsMax)
    {
        string cleaned = rawName.Trim();
        // Strip "- Find" suffix Windows sometimes appends to AirPods Max
        if (cleaned.EndsWith(" - Find", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^7].Trim();
        return string.IsNullOrWhiteSpace(cleaned) && isAirPodsMax ? "Apple AirPods Max" : cleaned;
    }

    private static DeviceCategory ClassifyBluetoothDevice(string name, bool isAirPods)
    {
        if (isAirPods) return DeviceCategory.Headphones;
        string l = name.ToLowerInvariant();
        if (l.Contains("mouse") || l.Contains("mx master") || l.Contains("mx anywhere") || l.Contains("deathadder") || l.Contains("viper") || l.Contains("basilisk") || l.Contains("trackpad") || l.Contains("trackball"))
            return DeviceCategory.Mouse;
        if (l.Contains("keyboard") || l.Contains("keychron") || l.Contains("mx keys") || l.Contains("mx mechanical") || l.Contains("q11") || l.Contains("k "))
            return DeviceCategory.Keyboard;
        if (l.Contains("headphone") || l.Contains("headset") || l.Contains("airpods") || l.Contains("buds") || l.Contains("wh-1000") || l.Contains("qc") || l.Contains("bose") || l.Contains("beats") || l.Contains("sony"))
            return DeviceCategory.Headphones;
        if (l.Contains("controller") || l.Contains("xbox") || l.Contains("dualsense") || l.Contains("dualshock") || l.Contains("gamepad"))
            return DeviceCategory.Gamepad;
        return DeviceCategory.Generic;
    }

    private static string GuessBrand(string name)
    {
        string l = name.ToLowerInvariant();
        if (l.Contains("mx ") || l.Contains("logi")) return "Logitech";
        if (l.Contains("razer") || l.Contains("deathadder") || l.Contains("viper")) return "Razer";
        if (l.Contains("keychron") || l.Contains("q11")) return "Keychron";
        if (l.Contains("airpods") || l.Contains("apple") || l.Contains("magic ")) return "Apple";
        if (l.Contains("xbox")) return "Microsoft";
        if (l.Contains("sony") || l.Contains("dualsense") || l.Contains("wh-")) return "Sony";
        return "Wireless";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_bleWatcher != null)
        {
            try
            {
                _bleWatcher.Received -= OnBleAdvertisementReceived;
                _bleWatcher.Stop();
            }
            catch { }
            _bleWatcher = null;
        }
    }
}
