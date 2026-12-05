using System.Collections.Concurrent;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Queries Razer wireless mice and HyperPolling Wireless Dongles (including DeathAdder V4 Pro 0x00BF/0x00BE)
/// using the Razer 90-byte USB HID Feature Report protocol (Power Class 0x07: Battery 0x80, Charging 0x84).
/// Strictly validates echoed transaction/class/command IDs and CRC to prevent Razer Synapse contention
/// from being misread as 0% battery, and ignores wireless 0x00 sleep/no-telemetry sentinel values.
/// </summary>
public sealed class RazerHidProvider : IDeviceProvider
{
    private const ushort RazerVid = 0x1532;

    private sealed record RazerModelSpec(string Name, bool IsWired, byte PreferredTxId, ConnectionType ConnectionType, string ConnectionLabel);

    private sealed class CachedRazerState
    {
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

    private readonly ConcurrentDictionary<ushort, CachedRazerState> _cachedState = new();
    private readonly ConcurrentDictionary<ushort, byte> _workingTxId = new();

    public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DeviceInfo>>(() => PollInternal(cancellationToken), cancellationToken);
    }

    private List<DeviceInfo> PollInternal(CancellationToken ct)
    {
        var results = new List<DeviceInfo>();
        var hidDevices = NativeHid.EnumerateDevices(RazerVid);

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

        foreach (var endpoint in featureEndpoints)
        {
            if (ct.IsCancellationRequested) break;

            KnownModels.TryGetValue(endpoint.ProductId, out var spec);
            string displayName = spec?.Name ?? NormalizeRazerName(endpoint.Product);
            bool isWired = spec?.IsWired ?? false;
            var connType = spec?.ConnectionType ?? ConnectionType.RazerHyperPolling;
            var connLabel = spec?.ConnectionLabel ?? "Razer Wireless Dongle";

            var cache = _cachedState.GetOrAdd(endpoint.ProductId, _ => new CachedRazerState());
            var (online, batteryPct, isCharging) = QueryRazerPower(
                endpoint.DevicePath,
                endpoint.ProductId,
                spec?.PreferredTxId ?? 0x1F,
                isWired,
                cache);

            if (online && batteryPct.HasValue)
            {
                cache.LastBatteryPercent = batteryPct.Value;
            }

            // If connected wired via USB-C and mouse is responding, treat as Charging (unless already 100%)
            if (online && isWired && batteryPct.HasValue && batteryPct.Value < 100)
            {
                isCharging = true;
            }

            if (online && isCharging.HasValue)
            {
                cache.LastIsCharging = isCharging.Value;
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
                LastUpdated = DateTime.UtcNow
            });
        }

        return results;
    }

    private (bool online, int? batteryPercent, bool? isCharging) QueryRazerPower(
        string path,
        ushort pid,
        byte preferredTx,
        bool isWired,
        CachedRazerState cache)
    {
        IntPtr handle = NativeHid.OpenForFeature(path);
        if (handle == NativeHid.InvalidHandle) return (false, null, null);

        try
        {
            byte[] candidateTx = _workingTxId.TryGetValue(pid, out byte cachedTx)
                ? new[] { cachedTx, (byte)0x1F, (byte)0x3F, (byte)0xFF }
                : new[] { preferredTx, (byte)0x3F, (byte)0xFF };

            foreach (byte tx in candidateTx.Distinct())
            {
                var batResp = SendRazerCommand(handle, tx, commandClass: 0x07, commandId: 0x80, dataSize: 0x02);
                if (batResp == null) continue;

                byte status = batResp[1];
                if (status == 0x02) // Success!
                {
                    int rawLevel = ExtractRawBatteryLevel(batResp);

                    // Razer wireless dongles often return status=0x02 with rawLevel=0x00 when the mouse
                    // is asleep, powering down, or hasn't synced telemetry yet — never report that as 0%!
                    if (!isWired && rawLevel == 0)
                    {
                        Thread.Sleep(100);
                        var retryResp = SendRazerCommand(handle, tx, commandClass: 0x07, commandId: 0x80, dataSize: 0x02);
                        if (retryResp != null && retryResp[1] == 0x02)
                        {
                            rawLevel = ExtractRawBatteryLevel(retryResp);
                        }

                        if (rawLevel == 0)
                        {
                            // Treat as asleep / no live telemetry so DeviceMonitorService holds last valid
                            // reading during brief sleep or settles cleanly to Inactive ("--") if off.
                            return (false, null, null);
                        }
                    }

                    int pct = Math.Clamp((int)Math.Round(rawLevel * 100.0 / 255.0), 0, 100);

                    // Guard against single-poll anomalous drops (e.g., sudden >15% drop or 0% glitch)
                    // by confirming with one extra read before accepting the lower reading.
                    if (cache.LastBatteryPercent.HasValue && pct + 15 < cache.LastBatteryPercent.Value)
                    {
                        Thread.Sleep(90);
                        var confirmResp = SendRazerCommand(handle, tx, commandClass: 0x07, commandId: 0x80, dataSize: 0x02);
                        if (confirmResp == null || confirmResp[1] != 0x02)
                        {
                            pct = cache.LastBatteryPercent.Value;
                        }
                        else
                        {
                            int confirmRaw = ExtractRawBatteryLevel(confirmResp);
                            if (!isWired && confirmRaw == 0)
                            {
                                return (false, null, null);
                            }
                            pct = Math.Clamp((int)Math.Round(confirmRaw * 100.0 / 255.0), 0, 100);
                        }
                    }

                    _workingTxId[pid] = tx;

                    bool? charging = null;
                    var chgResp = SendRazerCommand(handle, tx, commandClass: 0x07, commandId: 0x84, dataSize: 0x02);
                    if (chgResp != null && chgResp[1] == 0x02)
                    {
                        charging = chgResp[10] == 0x01 || chgResp[9] == 0x01;
                    }

                    return (true, pct, charging);
                }

                // 0x04 = wireless timeout (mouse is powered off or in deep sleep)
                if (status == 0x04 && tx == preferredTx)
                {
                    continue;
                }
            }

            return (false, null, null);
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }

    private static int ExtractRawBatteryLevel(byte[] batResp)
    {
        // Standard Razer battery byte is arg1 (index 10, scaled 0..255 -> 0..100%)
        int rawLevel = batResp[10];
        if (rawLevel == 0 && batResp[9] > 0) rawLevel = batResp[9];
        return rawLevel;
    }

    private static byte[]? SendRazerCommand(IntPtr handle, byte txId, byte commandClass, byte commandId, byte dataSize)
    {
        byte[] req = new byte[91];
        req[0] = 0x00; // HID Report ID
        req[1] = 0x00; // Status: new command
        req[2] = txId; // Transaction ID
        req[6] = dataSize;
        req[7] = commandClass;
        req[8] = commandId;
        req[89] = ComputeCrc(req);

        // Retry full SetFeature+GetFeature if Razer Synapse overwrote the shared USB control buffer mid-flight
        for (int sendTry = 0; sendTry < 3; sendTry++)
        {
            if (sendTry > 0) Thread.Sleep(60);
            if (!NativeHid.HidD_SetFeature(handle, req, 91)) return null;

            bool mismatched = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Thread.Sleep(attempt == 0 ? 55 : 80);
                byte[] resp = new byte[91];
                resp[0] = 0x00;
                if (!NativeHid.HidD_GetFeature(handle, resp, 91)) return null;

                // 0x01 = Busy -> wait and retry GetFeature
                if (resp[1] == 0x01) continue;

                // Verify response belongs to OUR command & has a valid checksum (guards against Synapse crosstalk!)
                if (resp[2] != txId
                    || resp[7] != commandClass
                    || resp[8] != commandId
                    || resp[89] != ComputeCrc(resp))
                {
                    mismatched = true;
                    break;
                }

                return resp;
            }

            if (!mismatched) return null;
        }

        return null;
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
