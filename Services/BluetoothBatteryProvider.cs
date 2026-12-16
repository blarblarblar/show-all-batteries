using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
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
public sealed class BluetoothBatteryProvider : IDeviceProvider, IHardwareTelemetryProvider
{
    private const string CapGattBatteryService180F = "gatt_bas_180f";

    internal readonly record struct GattBatteryTelemetry(
        TelemetryProbeOutcome Outcome,
        int? BatteryPercent,
        int? RelativeMaxCapacityPercent,
        int? ChargeCycleCount,
        int? DesignedCycleCount);

    internal interface IBluetoothGattTransport
    {
        Task<GattBatteryTelemetry> ReadGattBatteryTelemetryAsync(string deviceId, bool readBatteryLevel, bool readHealth);
    }

    private sealed class NativeBluetoothGattTransport : IBluetoothGattTransport
    {
        public static readonly NativeBluetoothGattTransport Instance = new();

        public Task<GattBatteryTelemetry> ReadGattBatteryTelemetryAsync(string deviceId, bool readBatteryLevel, bool readHealth) =>
            TryReadGattBatteryTelemetryNativeAsync(deviceId, readBatteryLevel, readHealth);
    }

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
    // Canonical Windows Bluetooth PnP property keys (returned as dictionary keys by WinRT DeviceInformation)
    private const string PnpBtVidKey = "System.DeviceInterface.Bluetooth.VendorId";
    private const string PnpBtPidKey = "System.DeviceInterface.Bluetooth.ProductId";
    private const string PnpBtAddressKey = "System.DeviceInterface.Bluetooth.DeviceAddress";
    private const string PnpHardwareIdsKey = "System.Devices.HardwareIds";
    private const string PnpContainerIdKey = "System.Devices.ContainerId";
    private const string PnpConnectedKey = "System.Devices.Aep.IsConnected";

    private sealed class PnpBluetoothMetadata
    {
        public int? BatteryPercent { get; set; }
        public ushort? VendorId { get; set; }
        public ushort? ProductId { get; set; }
    }

    private sealed class AirPodsBeaconState
    {
        public ushort ModelId { get; set; }
        public byte? ColorCode { get; set; }
        public int? BatteryPercent { get; set; }
        public bool IsCharging { get; set; }
        public int? LeftBatteryPercent { get; set; }
        public bool IsLeftCharging { get; set; }
        public int? RightBatteryPercent { get; set; }
        public bool IsRightCharging { get; set; }
        public int? CaseBatteryPercent { get; set; }
        public bool IsCaseCharging { get; set; }
        public short Rssi { get; set; }
        public byte[]? RawFrame { get; set; }
        public string RawHex { get; set; } = string.Empty;
        public DateTime LastSeenUtc { get; set; }
    }

    internal readonly record struct ParsedAppleAudioPayload(
        int? BatteryPercent,
        bool IsCharging,
        byte? ColorCode,
        int? LeftBatteryPercent,
        bool IsLeftCharging,
        int? RightBatteryPercent,
        bool IsRightCharging,
        int? CaseBatteryPercent,
        bool IsCaseCharging);

    internal sealed class CachedBleHealth
    {
        public int? RelativeMaxCapacityPercent { get; set; }
        public int? ChargeCycleCount { get; set; }
        public int? DesignedCycleCount { get; set; }
        public DateTime LastQueriedUtc { get; set; }
    }

    public IReadOnlyList<string> GetObservedAppleBeacons() =>
        _airPodsBeacons.Values.Select(b =>
        {
            var variant = HardwareIdentityCatalog.ResolveAppleAudio(b.ModelId, null, b.ColorCode);
            string colorStr = b.ColorCode.HasValue
                ? $"0x{b.ColorCode.Value:X2} ({variant?.ColorName ?? "Unknown"}{(variant?.ModelCode != null ? $" / {variant.ModelCode}" : "")})"
                : "N/A";
            string subStr = b.LeftBatteryPercent.HasValue || b.RightBatteryPercent.HasValue || b.CaseBatteryPercent.HasValue
                ? $" [L={b.LeftBatteryPercent?.ToString() ?? "--"}%{(b.IsLeftCharging ? "⚡" : "")} R={b.RightBatteryPercent?.ToString() ?? "--"}%{(b.IsRightCharging ? "⚡" : "")} Case={b.CaseBatteryPercent?.ToString() ?? "--"}%{(b.IsCaseCharging ? "⚡" : "")}]"
                : string.Empty;
            string hex = !string.IsNullOrEmpty(b.RawHex)
                ? b.RawHex
                : (b.RawFrame is { Length: > 0 } rf ? BitConverter.ToString(rf, 0, Math.Min(27, rf.Length)) : string.Empty);
            return $"Model=0x{b.ModelId:X4} Color={colorStr} Bat={b.BatteryPercent}%{subStr} Chg={b.IsCharging} RSSI={b.Rssi} Raw={hex}";
        }).ToList();

    private static readonly TimeSpan PassiveBeaconNotifyCooldown = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BleAdvertisementSamplingInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PnpMetadataRefreshInterval = TimeSpan.FromSeconds(25);
    // Apple Continuity Proximity Pairing header (type 0x07, length 0x19 = 25 bytes; 4 + 27 = 31-byte full BLE Legacy Adv PDU)
    private static readonly byte[] ProximityPairingPrefix = { 0x07, 0x19 };

    /// <summary>
    /// Fired when a passive Apple Continuity BLE advertisement reports a brand-new audio model
    /// or a real charging/battery state change (rate-limited, never fires on unchanged steady-state frames).
    /// </summary>
    public event Action? PassiveBeaconStateChanged;

    private BluetoothLEAdvertisementWatcher? _bleWatcher;
    private readonly object _watcherLock = new();
    private bool _watcherInitialized;
    private long _lastPassiveNotifyTicks;
    private readonly IBluetoothGattTransport _gattTransport;
    private readonly Func<DateTime> _utcNow;
    private readonly DeviceTelemetryPolicy _policy;
    private readonly ConcurrentDictionary<ushort, AirPodsBeaconState> _airPodsBeacons = new();
    private readonly ConcurrentDictionary<string, int> _lastKnownBattery = new();
    private readonly ConcurrentDictionary<string, CachedBleHealth> _lastKnownBleHealth = new();
    private readonly object _pnpCacheLock = new();
    private Dictionary<string, PnpBluetoothMetadata>? _cachedPnpMetadata;
    private DateTime _cachedPnpMetadataUtc = DateTime.MinValue;
    private HashSet<string> _lastConnectedPairedIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public BluetoothBatteryProvider()
        : this(NativeBluetoothGattTransport.Instance, null)
    {
    }

    internal BluetoothBatteryProvider(IBluetoothGattTransport gattTransport, Func<DateTime>? utcNow = null)
    {
        _gattTransport = gattTransport ?? throw new ArgumentNullException(nameof(gattTransport));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _policy = new DeviceTelemetryPolicy("BluetoothBatteryProvider");
        // BLE watcher is started lazily on the first background poll to keep app startup impact minimal
    }

    public ProviderIoSnapshot GetIoTelemetrySnapshot() => _policy.GetSnapshot();

    public void NotifyWakeOrHotPlug(DateTime utcNow)
    {
        InvalidatePnpMetadataCache();
        _policy.ResetBackoffs(utcNow);
    }

    public void NotifySystemSuspend()
    {
        lock (_watcherLock)
        {
            if (_bleWatcher != null)
            {
                try { _bleWatcher.Stop(); } catch { }
            }
        }
    }

    public void NotifySystemResume(DateTime utcNow)
    {
        InvalidatePnpMetadataCache();
        _policy.ResetBackoffs(utcNow);
        lock (_watcherLock)
        {
            if (_disposed || _bleWatcher == null) return;
            try
            {
                if (_bleWatcher.Status is BluetoothLEAdvertisementWatcherStatus.Stopped or BluetoothLEAdvertisementWatcherStatus.Aborted)
                {
                    _bleWatcher.Start();
                }
            }
            catch { }
        }
    }

    private void InvalidatePnpMetadataCache()
    {
        lock (_pnpCacheLock)
        {
            _cachedPnpMetadata = null;
            _cachedPnpMetadataUtc = DateTime.MinValue;
        }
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

            // Coalesce high-frequency (~10 Hz) BLE bursts per address in the OS Bluetooth service before crossing WinRT ABI
            watcher.SignalStrengthFilter.SamplingInterval = BleAdvertisementSamplingInterval;

            // Filter in-kernel strictly to Apple Continuity Proximity Pairing (0x004C + [0x07, 0x19]) so nearby
            // iPhone/Mac/AirTag Nearby Action (0x0F), AirPlay (0x09), Nearby Info (0x10), and Find My (0x12) packets
            // never wake managed worker threads or allocate WinRT marshaling wrappers.
            var appleFilter = new BluetoothLEManufacturerData
            {
                CompanyId = AppleCompanyId,
                Data = ProximityPairingPrefix.AsBuffer()
            };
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
            var mfgList = args.Advertisement.ManufacturerData;
            int mfgCount = mfgList.Count;
            for (int i = 0; i < mfgCount; i++)
            {
                var mfg = mfgList[i];
                if (mfg.CompanyId != AppleCompanyId) continue;
                var buffer = mfg.Data;
                if (buffer == null || buffer.Length < 27) continue;

                byte[] rawPayload = buffer.ToArray();

                // Walk Apple Continuity TLV sub-messages (each is [type][length][value...]) so concatenated
                // frames (e.g. Nearby Info 0x10 + Proximity Pairing 0x07 0x19) are parsed cleanly without
                // ever mistaking a Nearby Info (0x10) or Nearby Action (0x0F) header for Proximity Pairing.
                byte[]? data = ExtractContinuityProximityPairingFrame(rawPayload);
                if (data == null) continue;

                // Model ID at bytes 3..4 (e.g., 0x0A20 AirPods Max Lightning, 0x1F20 AirPods Max USB-C)
                ushort modelId = (ushort)((data[3] << 8) | data[4]);
                if (!IsAppleAudioModel(modelId)) continue;

                var parsed = ParseAppleAudioPayloadFull(data, modelId);

                // Prefer closest beacon if multiple nearby Apple headphones exist (zero hex-string allocation in steady state)
                if (RecordAppleBeaconFrame(modelId, parsed, args.RawSignalStrengthInDBm, rawHex: null, _utcNow(), rawFrame: data))
                {
                    PassiveBeaconStateChanged?.Invoke();
                }
            }
        }
        catch
        {
            // Ignore malformed BLE frames
        }
    }

    internal bool RecordAppleBeaconFrame(
        ushort modelId,
        ParsedAppleAudioPayload parsed,
        short rssi,
        string? rawHex,
        DateTime nowUtc,
        byte[]? rawFrame = null)
    {
        bool stateChanged = false;

        _airPodsBeacons.AddOrUpdate(
            modelId,
            _ =>
            {
                stateChanged = true;
                return new AirPodsBeaconState
                {
                    ModelId = modelId,
                    ColorCode = parsed.ColorCode,
                    BatteryPercent = parsed.BatteryPercent,
                    IsCharging = parsed.IsCharging,
                    LeftBatteryPercent = parsed.LeftBatteryPercent,
                    IsLeftCharging = parsed.IsLeftCharging,
                    RightBatteryPercent = parsed.RightBatteryPercent,
                    IsRightCharging = parsed.IsRightCharging,
                    CaseBatteryPercent = parsed.CaseBatteryPercent,
                    IsCaseCharging = parsed.IsCaseCharging,
                    Rssi = rssi,
                    RawFrame = rawFrame,
                    RawHex = rawHex ?? string.Empty,
                    LastSeenUtc = nowUtc
                };
            },
            (_, existing) =>
            {
                bool stale = (nowUtc - existing.LastSeenUtc).TotalSeconds > 20;
                if (stale || rssi >= existing.Rssi - 8)
                {
                    if ((parsed.BatteryPercent.HasValue && existing.BatteryPercent != parsed.BatteryPercent)
                        || existing.IsCharging != parsed.IsCharging
                        || (parsed.LeftBatteryPercent.HasValue && existing.LeftBatteryPercent != parsed.LeftBatteryPercent)
                        || existing.IsLeftCharging != parsed.IsLeftCharging
                        || (parsed.RightBatteryPercent.HasValue && existing.RightBatteryPercent != parsed.RightBatteryPercent)
                        || existing.IsRightCharging != parsed.IsRightCharging
                        || (parsed.CaseBatteryPercent.HasValue && existing.CaseBatteryPercent != parsed.CaseBatteryPercent)
                        || existing.IsCaseCharging != parsed.IsCaseCharging)
                    {
                        stateChanged = true;
                    }

                    if (parsed.BatteryPercent.HasValue) existing.BatteryPercent = parsed.BatteryPercent;
                    if (parsed.ColorCode.HasValue) existing.ColorCode = parsed.ColorCode;
                    existing.IsCharging = parsed.IsCharging;
                    if (parsed.LeftBatteryPercent.HasValue) existing.LeftBatteryPercent = parsed.LeftBatteryPercent;
                    existing.IsLeftCharging = parsed.IsLeftCharging;
                    if (parsed.RightBatteryPercent.HasValue) existing.RightBatteryPercent = parsed.RightBatteryPercent;
                    existing.IsRightCharging = parsed.IsRightCharging;
                    if (parsed.CaseBatteryPercent.HasValue) existing.CaseBatteryPercent = parsed.CaseBatteryPercent;
                    existing.IsCaseCharging = parsed.IsCaseCharging;
                    existing.Rssi = rssi;
                    if (rawFrame != null)
                    {
                        existing.RawFrame = rawFrame;
                        if (stateChanged) existing.RawHex = string.Empty;
                    }
                    if (!string.IsNullOrEmpty(rawHex))
                    {
                        existing.RawHex = rawHex;
                    }
                    existing.LastSeenUtc = nowUtc;
                }
                return existing;
            });

        if (!stateChanged) return false;

        long nowTicks = nowUtc.Ticks;
        long prevTicks = Interlocked.Read(ref _lastPassiveNotifyTicks);
        if (prevTicks != 0 && (nowTicks - prevTicks) < PassiveBeaconNotifyCooldown.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastPassiveNotifyTicks, nowTicks, prevTicks) == prevTicks;
    }

    public async Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        EnsureAppleBleWatcherStarted();

        var results = new List<DeviceInfo>();
        DateTime nowUtc = _utcNow();
        var activeConnectedBleLifecycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _policy.RecordPassiveRead();

        // Enumerate paired Bluetooth Classic & LE endpoints first (small fast lists), then refresh the heavier
        // BTH* PnP device-node metadata map at <= 25s cadence OR immediately when any paired device connects/disconnects.
        DeviceInformationCollection? classicDevices = null;
        DeviceInformationCollection? bleDevices = null;
        var currentConnectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string classicSelector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var classicProps = new[] { PnpContainerIdKey, PnpConnectedKey };
            classicDevices = await DeviceInformation.FindAllAsync(classicSelector, classicProps);
            foreach (var di in classicDevices)
            {
                if (di.Properties.TryGetValue(PnpConnectedKey, out var cObj) && cObj is true)
                    currentConnectedIds.Add(di.Id);
            }
        }
        catch
        {
            // Ignore Bluetooth Classic enumeration failure
        }

        try
        {
            string bleSelector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var bleProps = new[] { PnpContainerIdKey, PnpConnectedKey };
            bleDevices = await DeviceInformation.FindAllAsync(bleSelector, bleProps);
            foreach (var di in bleDevices)
            {
                if (di.Properties.TryGetValue(PnpConnectedKey, out var cObj) && cObj is true)
                    currentConnectedIds.Add(di.Id);
            }
        }
        catch
        {
            // Ignore BLE enumeration failure
        }

        var pnpMeta = await GetOrRefreshPnpBluetoothMetadataAsync(currentConnectedIds, nowUtc, cancellationToken);

        // 1. Paired Bluetooth Classic devices (AirPods Max, Bluetooth headsets, controllers, etc.)
        if (classicDevices != null)
        {
            try
            {
                foreach (var di in classicDevices)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(di.Name)) continue;

                bool isConnected = di.Properties.TryGetValue(PnpConnectedKey, out var connObj) && connObj is true;
                string? containerId = di.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) ? cidObj?.ToString() : null;

                var pnp = TryLookupPnpMetadata(pnpMeta, di.Name, containerId, di.Id);
                ushort? pnpVid = pnp?.VendorId;
                ushort? pnpPid = pnp?.ProductId;

                bool isAppleVid = pnpVid == HardwareIdentityCatalog.AppleVid;
                bool isAirPodsMax = di.Name.Contains("AirPods Max", StringComparison.OrdinalIgnoreCase)
                                    || (isAppleVid && pnpPid.HasValue && HardwareIdentityCatalog.IsAirPodsMaxPnpPid(pnpPid.Value));
                bool isAirPods = isAirPodsMax || di.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
                                 || (isAppleVid && pnpPid.HasValue && HardwareIdentityCatalog.ResolveAppleAudio(null, pnpPid, null) != null);

                // Only trust Windows PnP DEVPKEY_Bluetooth_Battery while the device is actively connected;
                // Windows retains stale cached percentages on disconnected paired devices.
                int? batteryPct = isConnected ? pnp?.BatteryPercent : null;
                bool isCharging = false;
                AirPodsBeaconState? matchedBeacon = null;

                int? leftPct = null;
                bool leftChg = false;
                int? rightPct = null;
                bool rightChg = false;
                int? casePct = null;
                bool caseChg = false;

                if (isAirPods)
                {
                    ushort? expectedBleModel = pnpPid.HasValue ? HardwareIdentityCatalog.SwapBytes(pnpPid.Value) : null;
                    matchedBeacon = FindFreshAirPodsBeacon(isAirPodsMax, expectedBleModel);
                    if (matchedBeacon != null)
                    {
                        if (isConnected || matchedBeacon.IsCharging)
                        {
                            if (matchedBeacon.BatteryPercent.HasValue) batteryPct = matchedBeacon.BatteryPercent;
                            leftPct = matchedBeacon.LeftBatteryPercent;
                            leftChg = matchedBeacon.IsLeftCharging;
                            rightPct = matchedBeacon.RightBatteryPercent;
                            rightChg = matchedBeacon.IsRightCharging;
                            casePct = matchedBeacon.CaseBatteryPercent;
                            caseChg = matchedBeacon.IsCaseCharging;
                        }
                        isCharging = matchedBeacon.IsCharging;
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
                string brand = isAirPods || isAppleVid ? "Apple" : GuessBrand(cleanName, pnpVid);

                var (iconKey, colorName, modelCode) = ResolveBluetoothHardwareVariant(
                    cleanName,
                    brand,
                    category,
                    di.Id,
                    pnpVid,
                    pnpPid,
                    matchedBeacon);

                results.Add(new DeviceInfo
                {
                    Id = $"bt:{di.Id}",
                    Name = cleanName,
                    Brand = brand,
                    Category = category,
                    State = state,
                    BatteryPercent = batteryPct,
                    IsCharging = isCharging,
                    LeftBatteryPercent = leftPct,
                    IsLeftCharging = leftChg,
                    RightBatteryPercent = rightPct,
                    IsRightCharging = rightChg,
                    CaseBatteryPercent = casePct,
                    IsCaseCharging = caseChg,
                    ConnectionType = ConnectionType.Bluetooth,
                    ConnectionLabel = "Bluetooth",
                    IconKey = iconKey,
                    ColorName = colorName,
                    HardwareModelCode = modelCode,
                    SortPriority = isAirPodsMax ? 40 : (isAirPods ? 42 : 60),
                    LastUpdated = DateTime.UtcNow
                });
            }
            }
            catch
            {
                // Ignore Bluetooth Classic processing failure
            }
        }

        // 2. Paired Bluetooth LE devices (BLE mice, keyboards, headphones - including Logitech MX Master over BT & Keychron over BT!)
        if (bleDevices != null)
        {
            try
            {
                foreach (var di in bleDevices)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(di.Name)) continue;

                // Avoid duplicating Classic+LE dual-mode devices already added above
                if (results.Any(r => r.Name.Equals(di.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;

                bool isConnected = di.Properties.TryGetValue(PnpConnectedKey, out var connObj) && connObj is true;
                string? containerId = di.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) ? cidObj?.ToString() : null;

                var pnp = TryLookupPnpMetadata(pnpMeta, di.Name, containerId, di.Id);
                ushort? pnpVid = pnp?.VendorId;
                ushort? pnpPid = pnp?.ProductId;

                // Only read Windows PnP cached battery when actively connected; disconnected BLE devices
                // often retain stale DEVPKEY_Bluetooth_Battery values (e.g. 100%) in Windows PnP.
                int? batteryPct = isConnected ? pnp?.BatteryPercent : null;

                // Read BLE GATT Battery Service (0x180F): level (0x2A19) only if PnP didn't report it,
                // guarded by DeviceTelemetryPolicy (negative-cached if 0x180F is absent; 3 min cooldown if present).
                CachedBleHealth? cachedHealth = null;
                bool needHealthRefresh = false;
                if (EnableBleBatteryHealthTelemetry)
                {
                    _lastKnownBleHealth.TryGetValue(di.Id, out cachedHealth);
                    needHealthRefresh = isConnected && (cachedHealth == null || (nowUtc - cachedHealth.LastQueriedUtc).TotalSeconds >= 60);
                }

                if (isConnected)
                {
                    activeConnectedBleLifecycles.Add($"ble:{di.Id}");
                    batteryPct = await ResolveBleGattBatteryAsync(di.Id, batteryPct, needHealthRefresh, cachedHealth, nowUtc);
                }
                else
                {
                    batteryPct = null;
                    _lastKnownBattery.TryRemove(di.Id, out _);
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

                string bleBrand = GuessBrand(di.Name, pnpVid);
                var (bleIconKey, bleColorName, bleModelCode) = ResolveBluetoothHardwareVariant(
                    di.Name.Trim(),
                    bleBrand,
                    category,
                    di.Id,
                    pnpVid,
                    pnpPid,
                    beacon: null);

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
                    ColorName = bleColorName,
                    HardwareModelCode = bleModelCode,
                    RelativeMaxCapacityPercent = cachedHealth?.RelativeMaxCapacityPercent,
                    ChargeCycleCount = cachedHealth?.ChargeCycleCount,
                    DesignedCycleCount = cachedHealth?.DesignedCycleCount,
                    SortPriority = 55,
                    LastUpdated = DateTime.UtcNow
                });
            }
                _policy.EvictMissingLifecycles(activeConnectedBleLifecycles);
            }
            catch
            {
                // Ignore BLE processing failure
            }
        }

        return results;
    }

    private async Task<Dictionary<string, PnpBluetoothMetadata>> GetOrRefreshPnpBluetoothMetadataAsync(
        HashSet<string> currentConnectedIds,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        Dictionary<string, PnpBluetoothMetadata>? cached = null;
        lock (_pnpCacheLock)
        {
            bool connectionSetUnchanged = _lastConnectedPairedIds.SetEquals(currentConnectedIds);
            if (_cachedPnpMetadata != null
                && connectionSetUnchanged
                && (nowUtc - _cachedPnpMetadataUtc) < PnpMetadataRefreshInterval)
            {
                cached = _cachedPnpMetadata;
            }
        }

        if (cached != null)
            return cached;

        var fresh = await ReadPnpBluetoothMetadataAsync(cancellationToken);
        lock (_pnpCacheLock)
        {
            _cachedPnpMetadata = fresh;
            _cachedPnpMetadataUtc = nowUtc;
            _lastConnectedPairedIds = currentConnectedIds;
        }
        return fresh;
    }

    internal async Task<int?> ResolveBleGattBatteryAsync(
        string deviceId,
        int? pnpBatteryPercent,
        bool needHealthRefresh,
        CachedBleHealth? cachedHealth,
        DateTime nowUtc)
    {
        if (pnpBatteryPercent.HasValue && !needHealthRefresh)
            return pnpBatteryPercent;

        string lifecycleKey = $"ble:{deviceId}";
        string gattTarget = $"{lifecycleKey}:gatt_bat";
        bool needBatteryRead = !pnpBatteryPercent.HasValue;

        if (needBatteryRead && _policy.IsCapabilityUnsupported(lifecycleKey, CapGattBatteryService180F))
        {
            return null;
        }

        if (needBatteryRead && !_policy.CanPollActive(gattTarget, nowUtc))
        {
            return _lastKnownBattery.TryGetValue(deviceId, out int cachedBat) ? cachedBat : null;
        }

        _policy.RecordActiveWrite("ble:gatt_180f");
        var telemetry = await _gattTransport.ReadGattBatteryTelemetryAsync(deviceId, readBatteryLevel: needBatteryRead, readHealth: needHealthRefresh);

        if (needHealthRefresh)
        {
            cachedHealth ??= new CachedBleHealth();
            if (telemetry.RelativeMaxCapacityPercent.HasValue)
                cachedHealth.RelativeMaxCapacityPercent = telemetry.RelativeMaxCapacityPercent;
            if (telemetry.ChargeCycleCount.HasValue)
                cachedHealth.ChargeCycleCount = telemetry.ChargeCycleCount;
            if (telemetry.DesignedCycleCount.HasValue)
                cachedHealth.DesignedCycleCount = telemetry.DesignedCycleCount;
            cachedHealth.LastQueriedUtc = nowUtc;
            _lastKnownBleHealth[deviceId] = cachedHealth;
        }

        if (!needBatteryRead)
            return pnpBatteryPercent;

        if (telemetry.Outcome == TelemetryProbeOutcome.CapabilityUnsupported)
        {
            _policy.RecordOutcome(lifecycleKey, gattTarget, nowUtc, TelemetryProbeOutcome.CapabilityUnsupported, unsupportedCapability: CapGattBatteryService180F);
            return null;
        }

        if (telemetry.Outcome == TelemetryProbeOutcome.Success && telemetry.BatteryPercent.HasValue)
        {
            _lastKnownBattery[deviceId] = telemetry.BatteryPercent.Value;
            _policy.RecordOutcome(lifecycleKey, gattTarget, nowUtc, TelemetryProbeOutcome.Success);
            return telemetry.BatteryPercent;
        }

        if (telemetry.Outcome == TelemetryProbeOutcome.BusyContention)
        {
            _policy.RecordOutcome(lifecycleKey, gattTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
        }
        else
        {
            _policy.RecordTimeout();
            _policy.RecordOutcome(lifecycleKey, gattTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
        }

        return _lastKnownBattery.TryGetValue(deviceId, out int prior) ? prior : null;
    }

    internal void EvictDisconnectedBleLifecycle(string deviceId)
    {
        _lastKnownBattery.TryRemove(deviceId, out _);
        _policy.EvictMissingLifecycles(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    private static (string iconKey, string? colorName, string? modelCode) ResolveBluetoothHardwareVariant(
        string deviceName,
        string brand,
        DeviceCategory category,
        string deviceId,
        ushort? pnpVid,
        ushort? pnpPid,
        AirPodsBeaconState? beacon)
    {
        string? mac = ExtractBluetoothMac(deviceId);
        string? macKey = mac != null ? $"bt:{mac}" : null;

        // 1. Apple Bluetooth / AirPods hardware identity + BLE Continuity color byte
        if (brand.Equals("Apple", StringComparison.OrdinalIgnoreCase)
            || pnpVid == HardwareIdentityCatalog.AppleVid
            || beacon != null)
        {
            string? pidKey = pnpPid.HasValue ? $"apple:pid:{pnpPid.Value:x4}" : null;
            var remembered = DeviceIdentityStore.Instance.TryGet(macKey, pidKey);

            ushort? bleModel = beacon?.ModelId ?? remembered?.AppleBleModelId;
            ushort? pid = pnpPid ?? remembered?.ProductId;
            byte? colorByte = beacon?.ColorCode ?? remembered?.AppleColorByte;

            var variant = HardwareIdentityCatalog.ResolveAppleAudio(bleModel, pid, colorByte);
            if (variant != null)
            {
                // Persist newly discovered Apple model/color or refresh stale catalog mappings automatically
                bool identityChanged = remembered == null
                    || remembered.ColorName != variant.ColorName
                    || remembered.ModelCode != variant.ModelCode
                    || remembered.IconVariantKey != variant.IconVariantKey
                    || (pid.HasValue && remembered.ProductId != pid);

                if (macKey != null && (beacon?.ColorCode.HasValue == true || pid.HasValue || identityChanged))
                {
                    DeviceIdentityStore.Instance.Remember(
                        macKey,
                        new DeviceIdentityStore.PersistedDeviceIdentity
                        {
                            VendorId = HardwareIdentityCatalog.AppleVid,
                            ProductId = pid,
                            AppleBleModelId = bleModel,
                            AppleColorByte = colorByte,
                            ColorName = variant.ColorName,
                            ModelCode = variant.ModelCode,
                            IconVariantKey = variant.IconVariantKey
                        },
                        secondaryKey: pidKey);
                }

                string appleIcon = DeviceIconResolver.ResolveIconKey(
                    deviceName,
                    "Apple",
                    category,
                    deviceIdOrMac: deviceId,
                    explicitIconKey: variant.IconVariantKey);
                return (appleIcon, variant.ColorName, variant.ModelCode);
            }
        }

        // 2. Logitech Bluetooth LE / Classic hardware identity (PnP PID + devio_cache + persisted Bolt/USB identity)
        if (brand.Equals("Logitech", StringComparison.OrdinalIgnoreCase)
            || pnpVid == HardwareIdentityCatalog.LogitechVid)
        {
            var (cachedPid, cachedExt) = DeviceIconResolver.LookupLogiCachedIdentity(deviceName, pnpPid, deviceId);
            ushort? resolvedPid = pnpPid ?? cachedPid;
            string? pidKey = resolvedPid.HasValue ? $"logi:pid:{resolvedPid.Value:x4}" : null;
            var remembered = DeviceIdentityStore.Instance.TryGet(macKey, pidKey);

            resolvedPid ??= remembered?.ProductId;
            byte? resolvedExt = cachedExt ?? remembered?.LogiExtendedModel;

            var variant = HardwareIdentityCatalog.ResolveLogitech(resolvedPid, resolvedExt, deviceName);
            if (macKey != null && resolvedPid.HasValue)
            {
                DeviceIdentityStore.Instance.Remember(
                    macKey,
                    new DeviceIdentityStore.PersistedDeviceIdentity
                    {
                        VendorId = HardwareIdentityCatalog.LogitechVid,
                        ProductId = resolvedPid,
                        LogiExtendedModel = resolvedExt,
                        ColorName = variant?.ColorName,
                        ModelCode = variant?.ModelCode
                    },
                    secondaryKey: pidKey);
            }

            string logiIcon = DeviceIconResolver.ResolveIconKey(
                deviceName,
                "Logitech",
                category,
                logiPid: resolvedPid,
                logiExtModel: resolvedExt,
                deviceIdOrMac: deviceId);
            return (logiIcon, variant?.ColorName, variant?.ModelCode);
        }

        // 3. Other Bluetooth brands (Razer, Keychron, Sony, Xbox, etc.)
        string defaultIcon = DeviceIconResolver.ResolveIconKey(deviceName, brand, category, deviceIdOrMac: deviceId);
        string? genericModelCode = pnpVid.HasValue && pnpPid.HasValue
            ? $"VID {pnpVid.Value:X4} • PID {pnpPid.Value:X4}"
            : null;
        return (defaultIcon, null, genericModelCode);
    }

    private AirPodsBeaconState? FindFreshAirPodsBeacon(bool preferMax, ushort? preferredBleModelId = null)
    {
        var now = DateTime.UtcNow;
        var fresh = _airPodsBeacons.Values
            .Where(b => (now - b.LastSeenUtc).TotalSeconds < 180)
            .ToList();

        // When Windows PnP gave us the exact Bluetooth PID (e.g. 0x200A -> 0x0A20 AirPods Max,
        // or 0x2014 -> 0x1420 AirPods Pro 2), strictly match THAT hardware model so an AirPods Max
        // beacon never leaks battery/color onto a separate paired AirPods Pro!
        if (preferredBleModelId.HasValue)
        {
            return fresh
                .Where(b => b.ModelId == preferredBleModelId.Value)
                .OrderByDescending(b => b.LastSeenUtc)
                .FirstOrDefault();
        }

        if (preferMax)
        {
            return fresh
                .Where(b => b.ModelId is 0x0A20 or 0x1F20)
                .OrderByDescending(b => b.LastSeenUtc)
                .FirstOrDefault();
        }

        // Non-Max AirPods should never adopt an AirPods Max beacon
        return fresh
            .Where(b => b.ModelId is not (0x0A20 or 0x1F20))
            .OrderByDescending(b => b.LastSeenUtc)
            .FirstOrDefault();
    }

    private static async Task<GattBatteryTelemetry> TryReadGattBatteryTelemetryNativeAsync(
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
                return new(TelemetryProbeOutcome.AsleepOrUnreachable, null, null, null, null);

            var svcResult = await ble.GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Cached);
            if (svcResult.Status == GattCommunicationStatus.Success && svcResult.Services.Count == 0)
                return new(TelemetryProbeOutcome.CapabilityUnsupported, null, null, null, null);
            if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
                return new(TelemetryProbeOutcome.AsleepOrUnreachable, null, null, null, null);

            using var svc = svcResult.Services[0];

            if (readBatteryLevel)
            {
                var charResult = await svc.GetCharacteristicsForUuidAsync(BatteryLevelCharUuid, BluetoothCacheMode.Cached);
                if (charResult.Status == GattCommunicationStatus.Success && charResult.Characteristics.Count == 0)
                    return new(TelemetryProbeOutcome.CapabilityUnsupported, null, null, null, null);
                if (charResult.Status == GattCommunicationStatus.Success && charResult.Characteristics.Count > 0)
                {
                    var valResult = await charResult.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (valResult.Status == GattCommunicationStatus.Success && valResult.Value.Length > 0)
                    {
                        byte pct = valResult.Value.ToArray()[0];
                        if (pct <= 100) batteryPercent = pct;
                    }
                    else if (valResult.Status == GattCommunicationStatus.AccessDenied || valResult.Status == GattCommunicationStatus.ProtocolError)
                    {
                        return new(TelemetryProbeOutcome.CapabilityUnsupported, null, null, null, null);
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

        var outcome = batteryPercent.HasValue || !readBatteryLevel
            ? TelemetryProbeOutcome.Success
            : TelemetryProbeOutcome.AsleepOrUnreachable;
        return new GattBatteryTelemetry(outcome, batteryPercent, relativeMaxCapacity, chargeCycleCount, designedCycleCount);
    }

    private static async Task<Dictionary<string, PnpBluetoothMetadata>> ReadPnpBluetoothMetadataAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, PnpBluetoothMetadata>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Filter PnP query strictly to present Bluetooth nodes (BTHENUM / BTHLE / BTHLEDEVICE) via valid AQS prefix filter (~50 ms)
            const string aqs = "System.Devices.Present:=System.StructuredQueryType.Boolean#True "
                             + "AND System.Devices.DeviceInstanceId:~<\"BTH\"";
            var props = new[]
            {
                PnpBatteryPropertyKey,
                PnpBtVidKey,
                PnpBtPidKey,
                PnpBtAddressKey,
                PnpHardwareIdsKey,
                PnpContainerIdKey,
                "System.ItemNameDisplay"
            };
            var queryTask = DeviceInformation.FindAllAsync(aqs, props, DeviceInformationKind.Device).AsTask(cancellationToken);
            var completed = await Task.WhenAny(queryTask, Task.Delay(1500, cancellationToken));
            if (completed != queryTask) return map;

            var devices = await queryTask;
            foreach (var d in devices)
            {
                int? pct = null;
                if (d.Properties.TryGetValue(PnpBatteryPropertyKey, out var batObj) && batObj != null)
                {
                    int v = Convert.ToInt32(batObj);
                    if (v is >= 0 and <= 100) pct = v;
                }

                ushort? vid = TryConvertUshort(d.Properties.TryGetValue(PnpBtVidKey, out var vidObj) ? vidObj : null);
                ushort? pid = TryConvertUshort(d.Properties.TryGetValue(PnpBtPidKey, out var pidObj) ? pidObj : null);

                // Fallback 1: parse VID&... / PID&... directly from the PnP DeviceInstanceId (e.g. BTHENUM\{...}_VID&0001004C_PID&200A\...)
                if ((!vid.HasValue || !pid.HasValue) && !string.IsNullOrEmpty(d.Id))
                {
                    var (idVid, idPid) = ParseVidPidFromHardwareIds(new[] { d.Id });
                    vid ??= idVid;
                    pid ??= idPid;
                }

                // Fallback 2: parse VID&... / PID&... from System.Devices.HardwareIds (covers BTHLEDevice & BTHENUM service nodes)
                if ((!vid.HasValue || !pid.HasValue)
                    && d.Properties.TryGetValue(PnpHardwareIdsKey, out var hwObj)
                    && hwObj is IEnumerable<string> hwIds)
                {
                    var (hwVid, hwPid) = ParseVidPidFromHardwareIds(hwIds);
                    vid ??= hwVid;
                    pid ??= hwPid;
                }

                if (!pct.HasValue && !vid.HasValue && !pid.HasValue) continue;

                void MergeKey(string key)
                {
                    if (!map.TryGetValue(key, out var entry))
                    {
                        entry = new PnpBluetoothMetadata();
                        map[key] = entry;
                    }
                    if (pct.HasValue) entry.BatteryPercent = pct;
                    if (vid.HasValue && vid.Value != 0) entry.VendorId ??= vid;
                    if (pid.HasValue && pid.Value != 0) entry.ProductId ??= pid;
                }

                if (d.Properties.TryGetValue(PnpContainerIdKey, out var cidObj) && cidObj != null)
                {
                    string normalizedCid = NormalizeContainerId(cidObj.ToString());
                    if (!string.IsNullOrEmpty(normalizedCid))
                        MergeKey(normalizedCid);
                }
                if (d.Properties.TryGetValue(PnpBtAddressKey, out var addrObj) && addrObj != null)
                {
                    string? addrHex = NormalizeMac12(addrObj.ToString());
                    if (!string.IsNullOrEmpty(addrHex))
                        MergeKey("mac:" + addrHex);
                }
                if (!string.IsNullOrWhiteSpace(d.Id))
                {
                    string? idMac = ExtractMacFromInstanceId(d.Id);
                    if (!string.IsNullOrEmpty(idMac))
                        MergeKey("mac:" + idMac);
                }
                if (!string.IsNullOrWhiteSpace(d.Name))
                {
                    MergeKey(d.Name.Trim());
                }
            }
        }
        catch
        {
            // Ignore PnP property read failures
        }
        return map;
    }

    private static PnpBluetoothMetadata? TryLookupPnpMetadata(Dictionary<string, PnpBluetoothMetadata> pnpMap, string name, string? containerId, string? deviceId = null)
    {
        string normalizedCid = NormalizeContainerId(containerId);
        if (!string.IsNullOrEmpty(normalizedCid) && pnpMap.TryGetValue(normalizedCid, out var byCid))
            return byCid;
        string? mac = ExtractBluetoothMac(deviceId ?? string.Empty);
        if (!string.IsNullOrEmpty(mac) && pnpMap.TryGetValue("mac:" + mac, out var byMac))
            return byMac;
        if (pnpMap.TryGetValue(name.Trim(), out var byName))
            return byName;
        return null;
    }

    private static string? NormalizeMac12(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string clean = raw.Trim().Replace(":", string.Empty).Replace("-", string.Empty);
        return clean.Length == 12 && clean.All(Uri.IsHexDigit) ? clean.ToLowerInvariant() : null;
    }

    private static string? ExtractMacFromInstanceId(string instanceId)
    {
        var m = Regex.Match(instanceId, @"(?:DEV_|BLUETOOTHDEVICE_|&)([0-9a-fA-F]{12})(?:_|$|\\)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static string NormalizeContainerId(string? containerId) =>
        string.IsNullOrWhiteSpace(containerId) ? string.Empty : containerId.Trim().Trim('{', '}');

    internal static byte[]? ExtractContinuityProximityPairingFrame(byte[] manufacturerData)
    {
        if (manufacturerData == null || manufacturerData.Length < 27) return null;

        int pos = 0;
        while (pos + 2 <= manufacturerData.Length)
        {
            byte msgType = manufacturerData[pos];
            byte msgLen = manufacturerData[pos + 1];
            int frameLen = 2 + msgLen;
            if (msgLen == 0 || pos + frameLen > manufacturerData.Length)
                break;

            // Apple Continuity Proximity Pairing: type 0x07, length 0x19 (25 bytes -> 27-byte frame)
            // Strictly excludes Nearby Info (0x10) and Nearby Action (0x0F).
            if (msgType == 0x07 && msgLen == 0x19)
            {
                if (pos == 0 && manufacturerData.Length == 27)
                    return manufacturerData;

                byte[] slice = new byte[27];
                Array.Copy(manufacturerData, pos, slice, 0, 27);
                return slice;
            }

            pos += frameLen;
        }

        return null;
    }

    private static ushort? TryConvertUshort(object? obj)
    {
        if (obj == null) return null;
        try
        {
            uint v = Convert.ToUInt32(obj);
            return v is > 0 and <= 0xFFFF ? (ushort)v : null;
        }
        catch
        {
            return null;
        }
    }

    private static (ushort? vid, ushort? pid) ParseVidPidFromHardwareIds(IEnumerable<string> hwIds)
    {
        ushort? vid = null;
        ushort? pid = null;
        foreach (string id in hwIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!vid.HasValue)
            {
                var vm = Regex.Match(id, @"VID[_&](?:[0-9a-fA-F]{4})?([0-9a-fA-F]{4})", RegexOptions.IgnoreCase);
                if (vm.Success && ushort.TryParse(vm.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out ushort parsedVid) && parsedVid != 0)
                    vid = parsedVid;
            }
            if (!pid.HasValue)
            {
                var pm = Regex.Match(id, @"PID[_&]([0-9a-fA-F]{4})", RegexOptions.IgnoreCase);
                if (pm.Success && ushort.TryParse(pm.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out ushort parsedPid) && parsedPid != 0)
                    pid = parsedPid;
            }
            if (vid.HasValue && pid.HasValue) break;
        }
        return (vid, pid);
    }

    private static string? ExtractBluetoothMac(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        var matches = Regex.Matches(deviceId, @"([0-9a-fA-F]{2}(?::[0-9a-fA-F]{2}){5})");
        return matches.Count > 0 ? matches[^1].Groups[1].Value.Replace(":", string.Empty).ToLowerInvariant() : null;
    }

    internal static (int? batteryPercent, bool isCharging) ParseAppleAudioPayload(byte[] data, ushort modelId)
    {
        var (pct, isCharging, _) = ParseAppleAudioPayloadWithColor(data, modelId);
        return (pct, isCharging);
    }

    internal static (int? batteryPercent, bool isCharging, byte? colorCode) ParseAppleAudioPayloadWithColor(byte[] data, ushort modelId)
    {
        var full = ParseAppleAudioPayloadFull(data, modelId);
        return (full.BatteryPercent, full.IsCharging, full.ColorCode);
    }

    internal static ParsedAppleAudioPayload ParseAppleAudioPayloadFull(byte[] data, ushort modelId)
    {
        if (data.Length < 8) return default;

        // Byte 6: battery nibbles (0..10 valid, 15 = unavailable)
        int hiNibble = (data[6] >> 4) & 0x0F;
        int loNibble = data[6] & 0x0F;

        // Byte 7: high nibble = charging flags (bit 0 = left/headset, bit 1 = right, bit 2 = case), low nibble = case battery
        int chargeFlags = (data[7] >> 4) & 0x0F;
        int caseRaw = data[7] & 0x0F;

        // Byte 9 (in 27-byte 0x07 0x19 Continuity Proximity Pairing packets): Apple DeviceColor byte
        byte? colorCode = data.Length >= 10 ? data[9] : null;

        if (HardwareIdentityCatalog.IsAirPodsMaxBleModel(modelId))
        {
            // AirPods Max has a single unified battery always encoded in the low nibble of byte 6 (0..10),
            // while the high nibble stays 0x0 regardless of byte 5 bit 5 (0x20).
            int raw = loNibble <= 10 ? loNibble : (hiNibble <= 10 ? hiNibble : 15);
            int? maxPct = raw <= 10 ? (raw == 10 ? 100 : Math.Clamp(raw * 10, 0, 100)) : null;
            bool maxChg = (chargeFlags & 0x03) != 0;
            return new ParsedAppleAudioPayload(maxPct, maxChg, colorCode, null, false, null, false, null, false);
        }

        // Dual-earbud AirPods (AirPods Pro 3 / Pro 2 / Pro / AirPods 1-4):
        // Byte 5 bit 5 (0x20) indicates L/R nibble orientation (0 = flipped, 1 = normal)
        bool isFlipped = (data[5] & 0x20) == 0;
        int leftRaw = isFlipped ? loNibble : hiNibble;
        int rightRaw = isFlipped ? hiNibble : loNibble;

        int? leftPct = leftRaw <= 10 ? (leftRaw == 10 ? 100 : Math.Clamp(leftRaw * 10, 0, 100)) : null;
        int? rightPct = rightRaw <= 10 ? (rightRaw == 10 ? 100 : Math.Clamp(rightRaw * 10, 0, 100)) : null;
        int? casePct = caseRaw <= 10 ? (caseRaw == 10 ? 100 : Math.Clamp(caseRaw * 10, 0, 100)) : null;

        bool leftChg = isFlipped ? (chargeFlags & 0x02) != 0 : (chargeFlags & 0x01) != 0;
        bool rightChg = isFlipped ? (chargeFlags & 0x01) != 0 : (chargeFlags & 0x02) != 0;
        bool caseChg = (chargeFlags & 0x04) != 0;

        int? overallPct = null;
        if (leftPct.HasValue && rightPct.HasValue)
            overallPct = Math.Min(leftPct.Value, rightPct.Value);
        else if (leftPct.HasValue)
            overallPct = leftPct.Value;
        else if (rightPct.HasValue)
            overallPct = rightPct.Value;
        else if (casePct.HasValue)
            overallPct = casePct.Value;

        bool overallChg = leftChg || rightChg || (!leftPct.HasValue && !rightPct.HasValue && caseChg);

        return new ParsedAppleAudioPayload(
            overallPct,
            overallChg,
            colorCode,
            leftPct,
            leftChg,
            rightPct,
            rightChg,
            casePct,
            caseChg);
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
        0x2420 or // AirPods Pro 2 (USB-C)
        0x2720;   // AirPods Pro 3

    private static string CleanBluetoothDisplayName(string rawName, bool isAirPodsMax)
    {
        string cleaned = rawName.Trim();
        // Strip "- Find My" / "- Find" suffix Windows sometimes appends to AirPods
        if (cleaned.EndsWith(" - Find My", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^10].Trim();
        else if (cleaned.EndsWith(" - Find", StringComparison.OrdinalIgnoreCase))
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

    private static string GuessBrand(string name, ushort? pnpVid = null)
    {
        if (pnpVid.HasValue)
        {
            switch (pnpVid.Value)
            {
                case HardwareIdentityCatalog.AppleVid: return "Apple";
                case HardwareIdentityCatalog.LogitechVid: return "Logitech";
                case HardwareIdentityCatalog.RazerVid: return "Razer";
                case HardwareIdentityCatalog.KeychronVid: return "Keychron";
            }
        }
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
