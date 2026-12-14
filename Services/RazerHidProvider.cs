using System.Collections.Concurrent;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Queries Razer wireless mice and HyperPolling Wireless Dongles (including DeathAdder V4 Pro 0x00BF/0x00BE)
/// using the Razer 90-byte USB HID Feature Report protocol (Power Class 0x07: Battery 0x80, Charging 0x84).
/// Strictly validates echoed transaction/class/command IDs and CRC to prevent Razer Synapse contention
/// from being misread as 0% battery, ignores wireless 0x00 sleep/no-telemetry sentinel values, and
/// enforces Principle 0 telemetry cadences (3 min discharging / 60 s charging) plus bounded contention
/// and sleep backoff via <see cref="DeviceTelemetryPolicy"/>.
/// </summary>
public sealed class RazerHidProvider : IDeviceProvider, IHardwareTelemetryProvider
{
    private const ushort RazerVid = 0x1532;

    private sealed record RazerModelSpec(string Name, bool IsWired, byte PreferredTxId, ConnectionType ConnectionType, string ConnectionLabel);

    internal sealed record RazerPowerProbeResult(
        TelemetryProbeOutcome Outcome,
        bool Online,
        int? BatteryPercent,
        bool? IsCharging,
        byte? WorkingTxId,
        int FeatureWrites);

    internal interface IRazerHidTransport
    {
        List<HidDeviceDescriptor> EnumerateRazerDevices();
        RazerPowerProbeResult QueryPower(
            string devicePath,
            ushort pid,
            byte preferredTx,
            byte? cachedTx,
            bool isWired,
            int? lastKnownBatteryPercent);
    }

    private sealed class NativeRazerHidTransport : IRazerHidTransport
    {
        public static readonly NativeRazerHidTransport Instance = new();

        public List<HidDeviceDescriptor> EnumerateRazerDevices() => NativeHid.EnumerateDevices(RazerVid);

        public RazerPowerProbeResult QueryPower(
            string devicePath,
            ushort pid,
            byte preferredTx,
            byte? cachedTx,
            bool isWired,
            int? lastKnownBatteryPercent) =>
            QueryRazerPowerNative(devicePath, preferredTx, cachedTx, isWired, lastKnownBatteryPercent);
    }

    private sealed class CachedRazerState
    {
        public bool LastOnline { get; set; }
        public int? LastBatteryPercent { get; set; }
        public bool LastIsCharging { get; set; }
    }

    private static readonly Dictionary<ushort, RazerModelSpec> KnownModels = new()
    {
        // DeathAdder V4 Pro (Wireless Gen-2 HyperPolling Dongle & Wired USB-C)
        [0x00BF] = new("Razer DeathAdder V4 Pro", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer HyperPolling Dongle"),
        [0x00BE] = new("Razer DeathAdder V4 Pro", true, 0x1F, ConnectionType.UsbWired, "USB-C Wired"),

        // Standalone HyperPolling Wireless Dongle
        [0x00B3] = new("Razer Wireless Mouse", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer HyperPolling Dongle"),

        // DeathAdder V3 Pro
        [0x00B7] = new("Razer DeathAdder V3 Pro", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer Wireless Dongle"),
        [0x00B6] = new("Razer DeathAdder V3 Pro", true, 0x1F, ConnectionType.UsbWired, "USB-C Wired"),

        // Viper V3 Pro
        [0x00C1] = new("Razer Viper V3 Pro", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer HyperPolling Dongle"),
        [0x00C0] = new("Razer Viper V3 Pro", true, 0x1F, ConnectionType.UsbWired, "USB-C Wired"),

        // Viper V2 Pro
        [0x00A6] = new("Razer Viper V2 Pro", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer Wireless Dongle"),
        [0x00A5] = new("Razer Viper V2 Pro", true, 0x1F, ConnectionType.UsbWired, "USB-C Wired"),

        // Basilisk V3 Pro
        [0x00AB] = new("Razer Basilisk V3 Pro", false, 0x1F, ConnectionType.RazerHyperPolling, "Razer Wireless Dongle"),
        [0x00AA] = new("Razer Basilisk V3 Pro", true, 0x1F, ConnectionType.UsbWired, "USB-C Wired"),
    };

    private readonly IRazerHidTransport _transport;
    private readonly Func<DateTime> _utcNow;
    private readonly DeviceTelemetryPolicy _policy;

    private readonly ConcurrentDictionary<ushort, CachedRazerState> _cachedState = new();
    private readonly ConcurrentDictionary<ushort, byte> _workingTxId = new();

    public RazerHidProvider()
        : this(NativeRazerHidTransport.Instance, null)
    {
    }

    internal RazerHidProvider(IRazerHidTransport transport, Func<DateTime>? utcNow = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _policy = new DeviceTelemetryPolicy("RazerHidProvider");
    }

    public ProviderIoSnapshot GetIoTelemetrySnapshot() => _policy.GetSnapshot();

    public void NotifyWakeOrHotPlug(DateTime utcNow) => _policy.ResetBackoffs(utcNow);

    public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DeviceInfo>>(() => PollInternal(cancellationToken), cancellationToken);
    }

    private static string LifecycleKeyForPid(ushort pid) => $"rz:{pid:X4}";

    private List<DeviceInfo> PollInternal(CancellationToken ct)
    {
        var results = new List<DeviceInfo>();
        DateTime nowUtc = _utcNow();
        var hidDevices = _transport.EnumerateRazerDevices();
        _policy.RecordPassiveRead();

        // Select HID collections with 91-byte Feature Report (1-byte Report ID + 90-byte Razer payload)
        var featureEndpoints = hidDevices
            .Where(d => d.FeatureReportByteLength == 91)
            .GroupBy(d => d.ProductId)
            .Select(g => g.First())
            .ToList();

        var activePids = new HashSet<ushort>(featureEndpoints.Select(e => e.ProductId));
        foreach (var pid in _cachedState.Keys.ToList())
        {
            if (!activePids.Contains(pid))
            {
                _cachedState.TryRemove(pid, out _);
                _workingTxId.TryRemove(pid, out _);
            }
        }
        _policy.EvictMissingLifecycles(new HashSet<string>(activePids.Select(LifecycleKeyForPid), StringComparer.OrdinalIgnoreCase));

        foreach (var endpoint in featureEndpoints)
        {
            if (ct.IsCancellationRequested) break;

            KnownModels.TryGetValue(endpoint.ProductId, out var spec);
            string displayName = spec?.Name ?? NormalizeRazerName(endpoint.Product);
            bool isWired = spec?.IsWired ?? false;
            var connType = spec?.ConnectionType ?? ConnectionType.RazerHyperPolling;
            var connLabel = spec?.ConnectionLabel ?? "Razer Wireless Dongle";
            string lifecycleKey = LifecycleKeyForPid(endpoint.ProductId);
            string targetKey = $"{lifecycleKey}:power";

            var cache = _cachedState.GetOrAdd(endpoint.ProductId, _ => new CachedRazerState());

            bool online;
            int? batteryPct;
            bool? isCharging;

            if (!_policy.CanPollActive(targetKey, nowUtc))
            {
                // Serve cached state with zero USB/RF traffic during telemetry cooldown or bounded backoff
                online = cache.LastOnline;
                batteryPct = cache.LastBatteryPercent;
                isCharging = cache.LastIsCharging;
            }
            else
            {
                byte? cachedTx = _workingTxId.TryGetValue(endpoint.ProductId, out byte txVal) ? txVal : null;
                var probe = _transport.QueryPower(
                    endpoint.DevicePath,
                    endpoint.ProductId,
                    spec?.PreferredTxId ?? 0x1F,
                    cachedTx,
                    isWired,
                    cache.LastBatteryPercent);

                if (probe.FeatureWrites > 0)
                    _policy.RecordActiveWrite("razer:feature_0x07", probe.FeatureWrites);

                if (probe.WorkingTxId.HasValue)
                    _workingTxId[endpoint.ProductId] = probe.WorkingTxId.Value;

                if (probe.Outcome == TelemetryProbeOutcome.BusyContention)
                {
                    // Yield immediately on Synapse contention — preserve last known state and retry cleanly via bounded backoff
                    _policy.RecordOutcome(lifecycleKey, targetKey, nowUtc, TelemetryProbeOutcome.BusyContention);
                    online = cache.LastOnline;
                    batteryPct = cache.LastBatteryPercent;
                    isCharging = cache.LastIsCharging;
                }
                else if (probe.Outcome == TelemetryProbeOutcome.AsleepOrUnreachable)
                {
                    _policy.RecordTimeout();
                    _policy.RecordOutcome(lifecycleKey, targetKey, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
                    online = false;
                    batteryPct = null;
                    isCharging = false;
                    cache.LastOnline = false;
                }
                else
                {
                    online = probe.Online;
                    batteryPct = probe.BatteryPercent;
                    isCharging = probe.IsCharging;

                    // If connected wired via USB-C and mouse is responding, treat as Charging (unless already 100%)
                    if (online && isWired && batteryPct.HasValue && batteryPct.Value < 100)
                    {
                        isCharging = true;
                    }

                    cache.LastOnline = online;
                    if (online && batteryPct.HasValue)
                        cache.LastBatteryPercent = batteryPct.Value;
                    if (online && isCharging.HasValue)
                        cache.LastIsCharging = isCharging.Value;

                    _policy.RecordOutcome(
                        lifecycleKey,
                        targetKey,
                        nowUtc,
                        TelemetryProbeOutcome.Success,
                        isCharging: online && (isCharging ?? cache.LastIsCharging));
                }
            }

            int? finalBattery = online ? (batteryPct ?? cache.LastBatteryPercent) : null;
            bool finalCharging = online && (isCharging ?? cache.LastIsCharging);

            DeviceConnectionState state = !online
                ? DeviceConnectionState.Inactive
                : finalCharging
                    ? DeviceConnectionState.Charging
                    : DeviceConnectionState.Connected;

            var variant = HardwareIdentityCatalog.ResolveRazer(endpoint.ProductId, displayName);

            results.Add(new DeviceInfo
            {
                Id = $"razer:{displayName.ToLowerInvariant().Replace(' ', '_')}",
                Name = displayName,
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = state,
                BatteryPercent = finalBattery,
                IsCharging = finalCharging,
                ConnectionType = connType,
                ConnectionLabel = connLabel,
                IconKey = DeviceIconResolver.ResolveIconKey(displayName, "Razer", DeviceCategory.Mouse, explicitIconKey: variant.IconVariantKey),
                ColorName = variant.ColorName,
                HardwareModelCode = variant.ModelCode,
                SortPriority = 20,
                LastUpdated = nowUtc
            });
        }

        return results;
    }

    private static RazerPowerProbeResult QueryRazerPowerNative(
        string path,
        byte preferredTx,
        byte? cachedTx,
        bool isWired,
        int? lastKnownBatteryPercent)
    {
        IntPtr handle = NativeHid.OpenForFeature(path);
        if (handle == NativeHid.InvalidHandle)
            return new(TelemetryProbeOutcome.BusyContention, false, null, null, null, 0);

        int writes = 0;
        try
        {
            // Once a working TxID is discovered for this PID, only probe that TxID (never sweep 3 TxIDs when asleep!).
            byte[] candidateTx = cachedTx.HasValue
                ? new[] { cachedTx.Value }
                : new[] { preferredTx, (byte)0x3F, (byte)0xFF };

            foreach (byte tx in candidateTx.Distinct())
            {
                var (batResp, batStatus, batWrites) = SendRazerCommandOnce(handle, tx, commandClass: 0x07, commandId: 0x80, dataSize: 0x02);
                writes += batWrites;

                if (batStatus == RazerSendStatus.Contention)
                    return new(TelemetryProbeOutcome.BusyContention, false, null, null, cachedTx, writes);

                if (batResp == null) continue;

                byte status = batResp[1];
                if (status == 0x02) // Success!
                {
                    int rawLevel = ExtractRawBatteryLevel(batResp);

                    // Razer wireless dongles return status=0x02 with rawLevel=0x00 when the mouse
                    // is asleep or hasn't synced telemetry yet — never report that as 0% and don't hammer it.
                    if (!isWired && rawLevel == 0)
                    {
                        return new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, null, tx, writes);
                    }

                    int pct = Math.Clamp((int)Math.Round(rawLevel * 100.0 / 255.0), 0, 100);

                    // Guard against single-poll anomalous drops (>15% sudden drop) with at most ONE confirmation read.
                    if (lastKnownBatteryPercent.HasValue && pct + 15 < lastKnownBatteryPercent.Value)
                    {
                        Thread.Sleep(90);
                        var (confirmResp, confirmStatus, confirmWrites) = SendRazerCommandOnce(handle, tx, commandClass: 0x07, commandId: 0x80, dataSize: 0x02);
                        writes += confirmWrites;
                        if (confirmStatus == RazerSendStatus.Contention || confirmResp == null || confirmResp[1] != 0x02)
                        {
                            pct = lastKnownBatteryPercent.Value;
                        }
                        else
                        {
                            int confirmRaw = ExtractRawBatteryLevel(confirmResp);
                            if (!isWired && confirmRaw == 0)
                                return new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, null, tx, writes);
                            pct = Math.Clamp((int)Math.Round(confirmRaw * 100.0 / 255.0), 0, 100);
                        }
                    }

                    bool? charging = null;
                    var (chgResp, chgStatus, chgWrites) = SendRazerCommandOnce(handle, tx, commandClass: 0x07, commandId: 0x84, dataSize: 0x02);
                    writes += chgWrites;
                    if (chgStatus == RazerSendStatus.Ok && chgResp != null && chgResp[1] == 0x02)
                    {
                        charging = chgResp[10] == 0x01 || chgResp[9] == 0x01;
                    }

                    return new(TelemetryProbeOutcome.Success, true, pct, charging, tx, writes);
                }

                // 0x04 = wireless timeout (mouse is powered off or in deep sleep) — stop immediately rather than sweeping TxIDs!
                if (status == 0x04)
                {
                    return new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, null, cachedTx, writes);
                }
            }

            return new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, null, cachedTx, writes);
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }

    private enum RazerSendStatus { Ok, Contention, Failed }

    private static int ExtractRawBatteryLevel(byte[] batResp)
    {
        // Standard Razer battery byte is arg1 (index 10, scaled 0..255 -> 0..100%)
        int rawLevel = batResp[10];
        if (rawLevel == 0 && batResp[9] > 0) rawLevel = batResp[9];
        return rawLevel;
    }

    /// <summary>
    /// Single clean SetFeature + bounded GetFeature poll. On Synapse CRC/TxId crosstalk, yields immediately
    /// as <see cref="RazerSendStatus.Contention"/> so <see cref="DeviceTelemetryPolicy"/> retries gently
    /// instead of blasting the shared control endpoint in a tight loop.
    /// </summary>
    private static (byte[]? resp, RazerSendStatus status, int writes) SendRazerCommandOnce(
        IntPtr handle, byte txId, byte commandClass, byte commandId, byte dataSize)
    {
        byte[] req = new byte[91];
        req[0] = 0x00; // HID Report ID
        req[1] = 0x00; // Status: new command
        req[2] = txId; // Transaction ID
        req[6] = dataSize;
        req[7] = commandClass;
        req[8] = commandId;
        req[89] = ComputeCrc(req);

        if (!NativeHid.HidD_SetFeature(handle, req, 91))
            return (null, RazerSendStatus.Failed, 1);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            Thread.Sleep(attempt == 0 ? 55 : 80);
            byte[] resp = new byte[91];
            resp[0] = 0x00;
            if (!NativeHid.HidD_GetFeature(handle, resp, 91))
                return (null, RazerSendStatus.Failed, 1);

            // 0x01 = Busy -> wait briefly for the single in-flight command to finish
            if (resp[1] == 0x01) continue;

            // Verify response belongs to OUR command & has a valid checksum (yield on Synapse crosstalk!)
            if (resp[2] != txId
                || resp[7] != commandClass
                || resp[8] != commandId
                || resp[89] != ComputeCrc(resp))
            {
                return (null, RazerSendStatus.Contention, 1);
            }

            return (resp, RazerSendStatus.Ok, 1);
        }

        return (null, RazerSendStatus.Contention, 1);
    }

    private static byte ComputeCrc(byte[] report)
    {
        byte crc = 0;
        for (int i = 3; i <= 88; i++) crc ^= report[i];
        return crc;
    }

    private static string NormalizeRazerName(string product)
    {
        if (string.IsNullOrWhiteSpace(product)) return "Razer Wireless Mouse";
        return product.StartsWith("Razer", StringComparison.OrdinalIgnoreCase) ? product : $"Razer {product}";
    }

    public void Dispose() { }
}
