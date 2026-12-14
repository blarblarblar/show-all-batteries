using System.Collections.Concurrent;
using System.Text;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Monitors Keychron wireless keyboards and Ultra-Link 8K receivers (VID 0x3434, e.g., PID 0xD028):
///  - Uses Ultra-Link 8K MI_04 (Usage Page 0xFFC1) Report 0xB5/0x03 -> 0xB6/0x03 with rate-limited
///    receiver polling for paired-device identification (e.g., PID 0x12B0 = Keychron Q11 Ultra 8K)
///    and live Connected/Inactive state without colliding with Keychron Launcher on 0xFF60.
///  - Strictly guards Usage Page 0xFF60 (Raw HID): never opens 0xFF60 for stock ZMK PIDs known to
///    omit 0xA4 battery telemetry (0x12B0/0x12B1), probes unknown PIDs at most once per attach
///    (preserving unsupported cache across paired Ultra-Link slot polls), and rate-limits supported
///    0xA4 / 0xB3 battery reads so background monitoring never interferes with keyboard input.
/// </summary>
public sealed class KeychronHidProvider : IDeviceProvider, IHardwareTelemetryProvider
{
    private const ushort KeychronVid = 0x3434;
    private const ushort UltraLink8kPid = 0xD028;

    private const byte ReportIdInfoCmd = 0xB5;
    private const byte ReportIdInfoResp = 0xB6;
    private const byte CmdRecvState = 0x03;

    private const byte ReportIdMouseCmd = 0xB3;
    private const byte ReportIdMouseResp = 0xB4;
    private const byte CmdMouseStatus = 0x06;

    private const string CapRawHidBattery0xA4 = "rawhid_0xA4";

    internal static readonly TimeSpan MinReceiverSlotQueryInterval = DeviceTelemetryPolicy.DefaultReceiverLocalInterval;
    internal static readonly TimeSpan MinBatteryQueryInterval = DeviceTelemetryPolicy.DefaultDischargingInterval;
    internal static readonly TimeSpan MinChargingBatteryQueryInterval = DeviceTelemetryPolicy.DefaultChargingInterval;
    internal static readonly TimeSpan MinFallbackLinkProbeInterval = TimeSpan.FromSeconds(30);

    internal sealed record PairedSlotInfo(ushort VendorId, ushort ProductId, bool IsConnected);
    private sealed record KeychronModelMeta(string Name, DeviceCategory Category);
    private sealed record CachedBatteryReading(int? Percent, bool IsCharging);
    private sealed record CachedFallbackState(bool Online, int? Percent, bool IsCharging, string? Detail);

    internal interface IKeychronHidTransport
    {
        List<HidDeviceDescriptor> EnumerateKeychronDevices();
        List<PairedSlotInfo> QueryUltraLinkPairedSlots(HidDeviceDescriptor ffc1);
        (int? percent, bool isCharging) QueryMouseBatteryOverFfc1(HidDeviceDescriptor ffc1);
        (bool supported, int? percent, bool isCharging) TryQueryRawHidBattery0xA4(HidDeviceDescriptor rawHid);
        (bool online, bool batterySupported, int? percent, bool isCharging) QueryRawHidLinkFallback(HidDeviceDescriptor rawHid, bool queryBattery0xA4);
    }

    private sealed class NativeKeychronHidTransport : IKeychronHidTransport
    {
        public static readonly NativeKeychronHidTransport Instance = new();

        public List<HidDeviceDescriptor> EnumerateKeychronDevices() => NativeHid.EnumerateDevices(KeychronVid);

        public List<PairedSlotInfo> QueryUltraLinkPairedSlots(HidDeviceDescriptor ffc1) =>
            KeychronHidProvider.QueryUltraLinkPairedSlotsNative(ffc1);

        public (int? percent, bool isCharging) QueryMouseBatteryOverFfc1(HidDeviceDescriptor ffc1) =>
            KeychronHidProvider.QueryMouseBatteryOverFfc1Native(ffc1);

        public (bool supported, int? percent, bool isCharging) TryQueryRawHidBattery0xA4(HidDeviceDescriptor rawHid) =>
            KeychronHidProvider.TryQueryRawHidBattery0xA4Native(rawHid);

        public (bool online, bool batterySupported, int? percent, bool isCharging) QueryRawHidLinkFallback(HidDeviceDescriptor rawHid, bool queryBattery0xA4) =>
            KeychronHidProvider.QueryRawHidLinkFallbackNative(rawHid, queryBattery0xA4);
    }

    private static readonly Dictionary<ushort, KeychronModelMeta> KnownModels = new()
    {
        [0x12B0] = new("Keychron Q11 Ultra 8K", DeviceCategory.Keyboard),
        [0xD048] = new("Keychron M5", DeviceCategory.Mouse),
        [0xD049] = new("Keychron M6 8K", DeviceCategory.Mouse),
    };

    // Stock Keychron ZMK Ultra 8K models that do not expose 0xA4 battery telemetry over USB/2.4 GHz.
    // Never touch their 0xFF60 Raw HID interface so ZMK firmware & Keychron Launcher remain undisturbed.
    private static readonly HashSet<ushort> KnownRawHidBatteryUnsupportedPids = new()
    {
        0x12B0, // Keychron Q11 Ultra 8K (Left / Central)
        0x12B1, // Keychron Q11 Ultra 8K R (Right / Peripheral)
    };

    // Split peripheral halves whose USB-C port exists solely for charging and Keychron Launcher flashing.
    private static readonly HashSet<ushort> PeripheralOnlyPids = new()
    {
        0x12B1, // Keychron Q11 Ultra 8K R
    };

    private readonly IKeychronHidTransport _transport;
    private readonly Func<DateTime> _utcNow;
    private readonly DeviceTelemetryPolicy _policy;

    private readonly ConcurrentDictionary<ushort, List<PairedSlotInfo>> _cachedReceiverSlots = new();
    private readonly ConcurrentDictionary<ushort, CachedBatteryReading> _cachedBattery = new();
    private readonly ConcurrentDictionary<ushort, CachedFallbackState> _cachedFallback = new();
    private readonly ConcurrentDictionary<ushort, int> _lastKnownBattery = new();

    public KeychronHidProvider()
        : this(NativeKeychronHidTransport.Instance, null)
    {
    }

    internal KeychronHidProvider(IKeychronHidTransport transport, Func<DateTime>? utcNow = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _policy = new DeviceTelemetryPolicy(
            "KeychronHidProvider",
            dischargingInterval: MinBatteryQueryInterval,
            chargingInterval: MinChargingBatteryQueryInterval);
    }

    public ProviderIoSnapshot GetIoTelemetrySnapshot() => _policy.GetSnapshot();

    public void NotifyWakeOrHotPlug(DateTime utcNow) => _policy.ResetBackoffs(utcNow);

    public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DeviceInfo>>(() => PollInternal(cancellationToken), cancellationToken);
    }

    private static string LifecycleKeyForPid(ushort pid) => $"kc:{pid:X4}";

    private bool IsRawHidBatteryUnsupported(ushort pid)
    {
        if (KnownRawHidBatteryUnsupportedPids.Contains(pid))
        {
            _policy.RecordNegativeCacheSkip();
            return true;
        }
        return _policy.IsCapabilityUnsupported(LifecycleKeyForPid(pid), CapRawHidBattery0xA4);
    }

    private List<DeviceInfo> PollInternal(CancellationToken ct)
    {
        var results = new List<DeviceInfo>();
        DateTime nowUtc = _utcNow();
        var hidDevices = _transport.EnumerateKeychronDevices();
        _policy.RecordPassiveRead();

        var activeUsbPids = new HashSet<ushort>(hidDevices.Select(d => d.ProductId));
        var seenPids = new HashSet<ushort>(activeUsbPids);

        // 1. Keychron Ultra-Link 8K Receiver(s) via MI_04 (Usage Page 0xFFC1) for low-impact state detection
        var handledReceiverPids = new HashSet<ushort>();
        var ffc1Endpoints = hidDevices
            .Where(d => d.UsagePage == 0xFFC1 && d.InputReportByteLength >= 64)
            .GroupBy(d => d.ProductId)
            .Select(g => g.First())
            .ToList();

        foreach (var ffc1 in ffc1Endpoints)
        {
            if (ct.IsCancellationRequested) break;

            bool isReceiver = ffc1.ProductId == UltraLink8kPid
                              || ffc1.Product.Contains("Ultra-Link", StringComparison.OrdinalIgnoreCase);

            if (!isReceiver) continue;

            string recvLifecycle = LifecycleKeyForPid(ffc1.ProductId);
            string recvTarget = $"{recvLifecycle}:ffc1_slots";

            List<PairedSlotInfo> slots;
            if (!_policy.CanPollActive(recvTarget, nowUtc) && _cachedReceiverSlots.TryGetValue(ffc1.ProductId, out var cachedSlots))
            {
                slots = cachedSlots;
            }
            else
            {
                _policy.RecordActiveWrite("0xFFC1:slot_state");
                slots = _transport.QueryUltraLinkPairedSlots(ffc1);
                if (slots.Count > 0)
                {
                    _cachedReceiverSlots[ffc1.ProductId] = slots;
                    _policy.RecordOutcome(recvLifecycle, recvTarget, nowUtc, TelemetryProbeOutcome.Success, customSuccessInterval: MinReceiverSlotQueryInterval);
                }
                else
                {
                    _policy.RecordTimeout();
                    _policy.RecordOutcome(recvLifecycle, recvTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
                    if (_cachedReceiverSlots.TryGetValue(ffc1.ProductId, out var priorSlots))
                        slots = priorSlots;
                }
            }

            if (slots.Count == 0) continue;

            handledReceiverPids.Add(ffc1.ProductId);

            // Matching Raw HID endpoint (0xFF60) on the same receiver, if present (for optional 0xA4 battery query)
            var rawHidSibling = hidDevices.FirstOrDefault(d =>
                d.ProductId == ffc1.ProductId && d.UsagePage == 0xFF60 && d.Usage == 0x0061);

            foreach (var slot in slots)
            {
                if (ct.IsCancellationRequested) break;

                seenPids.Add(slot.ProductId);
                string slotLifecycle = LifecycleKeyForPid(slot.ProductId);
                string slotBatTarget = $"{slotLifecycle}:battery";

                var meta = ResolvePairedModel(slot.ProductId, ffc1);
                int? batteryPct = null;
                bool isCharging = false;
                string? detail = null;

                if (slot.IsConnected)
                {
                    if (meta.Category == DeviceCategory.Mouse)
                    {
                        if (!_policy.CanPollActive(slotBatTarget, nowUtc) && _cachedBattery.TryGetValue(slot.ProductId, out var cachedBat))
                        {
                            batteryPct = cachedBat.Percent;
                            isCharging = cachedBat.IsCharging;
                        }
                        else
                        {
                            _policy.RecordActiveWrite("0xFFC1:mouse_bat");
                            var (pct, chg) = _transport.QueryMouseBatteryOverFfc1(ffc1);
                            batteryPct = pct;
                            isCharging = chg;
                            if (pct.HasValue)
                            {
                                _cachedBattery[slot.ProductId] = new CachedBatteryReading(pct, chg);
                                _policy.RecordOutcome(slotLifecycle, slotBatTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: chg);
                            }
                            else
                            {
                                _policy.RecordTimeout();
                                _policy.RecordOutcome(slotLifecycle, slotBatTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
                            }
                        }
                    }
                    else if (rawHidSibling != null && !IsRawHidBatteryUnsupported(slot.ProductId))
                    {
                        if (!_policy.CanPollActive(slotBatTarget, nowUtc) && _cachedBattery.TryGetValue(slot.ProductId, out var cachedBat))
                        {
                            batteryPct = cachedBat.Percent;
                            isCharging = cachedBat.IsCharging;
                        }
                        else
                        {
                            _policy.RecordActiveWrite("0xFF60:0xA4");
                            var (supported, pct, chg) = _transport.TryQueryRawHidBattery0xA4(rawHidSibling);
                            if (supported)
                            {
                                batteryPct = pct;
                                isCharging = chg;
                                _cachedBattery[slot.ProductId] = new CachedBatteryReading(pct, chg);
                                _policy.RecordOutcome(slotLifecycle, slotBatTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: chg);
                            }
                            else
                            {
                                // Persist unsupported capability across polls (evicted only when the paired slot disappears)
                                _policy.RecordOutcome(slotLifecycle, slotBatTarget, nowUtc, TelemetryProbeOutcome.CapabilityUnsupported, unsupportedCapability: CapRawHidBattery0xA4);
                            }
                        }
                    }

                    if (!batteryPct.HasValue && meta.Category == DeviceCategory.Keyboard)
                    {
                        detail = "Active 2.4 GHz link via Ultra-Link 8K — stock ZMK firmware omits battery % over 2.4 GHz";
                    }
                }

                if (slot.IsConnected && batteryPct.HasValue)
                {
                    _lastKnownBattery[slot.ProductId] = batteryPct.Value;
                }

                int? finalBattery = batteryPct ?? (_lastKnownBattery.TryGetValue(slot.ProductId, out int cached) ? cached : null);
                var state = !slot.IsConnected
                    ? DeviceConnectionState.Inactive
                    : isCharging
                        ? DeviceConnectionState.Charging
                        : DeviceConnectionState.Connected;

                var variant = HardwareIdentityCatalog.ResolveKeychron(slot.ProductId, meta.Name);

                results.Add(new DeviceInfo
                {
                    Id = $"keychron:{slot.ProductId:x4}:{meta.Name.ToLowerInvariant().Replace(' ', '_')}",
                    Name = meta.Name,
                    Brand = "Keychron",
                    Category = meta.Category,
                    State = state,
                    BatteryPercent = finalBattery,
                    IsCharging = slot.IsConnected && isCharging,
                    ConnectionType = ConnectionType.KeychronUltraLink,
                    ConnectionLabel = "Keychron Ultra-Link 8K",
                    IconKey = DeviceIconResolver.ResolveIconKey(meta.Name, "Keychron", meta.Category, explicitIconKey: variant.IconVariantKey),
                    ColorName = variant.ColorName,
                    HardwareModelCode = variant.ModelCode,
                    StatusDetail = detail,
                    SortPriority = meta.Category == DeviceCategory.Keyboard ? 30 : 25,
                    LastUpdated = nowUtc
                });
            }
        }

        // 2. Any other Keychron Raw HID (0xFF60) devices (e.g., wired USB-C keyboards or older Keychron Link dongles)
        var rawHidEndpoints = hidDevices
            .Where(d => d.UsagePage == 0xFF60 && d.Usage == 0x0061 && !handledReceiverPids.Contains(d.ProductId))
            .GroupBy(d => d.ProductId)
            .Select(g => g.First())
            .ToList();

        foreach (var endpoint in rawHidEndpoints)
        {
            if (ct.IsCancellationRequested) break;
            if (PeripheralOnlyPids.Contains(endpoint.ProductId))
            {
                _policy.RecordNegativeCacheSkip();
                continue;
            }

            bool isLegacyLinkDongle = endpoint.ProductId == UltraLink8kPid
                                      || endpoint.Product.Contains("Ultra-Link", StringComparison.OrdinalIgnoreCase)
                                      || endpoint.Product.Contains("Link", StringComparison.OrdinalIgnoreCase);

            var meta = ResolvePairedModel(endpoint.ProductId, endpoint);
            var connType = isLegacyLinkDongle ? ConnectionType.KeychronUltraLink : ConnectionType.UsbWired;
            string connLabel = isLegacyLinkDongle ? "Keychron Ultra-Link 8K" : "USB-C Wired";
            string devLifecycle = LifecycleKeyForPid(endpoint.ProductId);

            bool online;
            int? batteryPct = null;
            bool isCharging = false;
            string? detail = null;

            if (!isLegacyLinkDongle)
            {
                // Wired USB-C device: OS HID enumeration already proves it is physically online.
                // Never ping 0xA1/0x01 on 0xFF60, and never touch 0xFF60 at all once 0xA4 is known unsupported.
                online = true;
                string wiredBatTarget = $"{devLifecycle}:wired_bat";

                if (IsRawHidBatteryUnsupported(endpoint.ProductId))
                {
                    detail = "Connected — stock firmware omits battery % over USB/2.4 GHz";
                }
                else if (!_policy.CanPollActive(wiredBatTarget, nowUtc) && _cachedBattery.TryGetValue(endpoint.ProductId, out var cachedBat))
                {
                    batteryPct = cachedBat.Percent;
                    isCharging = cachedBat.IsCharging;
                }
                else
                {
                    _policy.RecordActiveWrite("0xFF60:0xA4");
                    var (supported, pct, chg) = _transport.TryQueryRawHidBattery0xA4(endpoint);
                    if (supported)
                    {
                        batteryPct = pct;
                        isCharging = chg;
                        _cachedBattery[endpoint.ProductId] = new CachedBatteryReading(pct, chg);
                        _policy.RecordOutcome(devLifecycle, wiredBatTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: chg);
                    }
                    else
                    {
                        _policy.RecordOutcome(devLifecycle, wiredBatTarget, nowUtc, TelemetryProbeOutcome.CapabilityUnsupported, unsupportedCapability: CapRawHidBattery0xA4);
                        detail = "Connected — stock firmware omits battery % over USB/2.4 GHz";
                    }
                }
            }
            else
            {
                // Legacy wireless dongle without 0xFFC1: rate-limit 0xFF60 probes and never resend unsupported 0xA4.
                string fallbackTarget = $"{devLifecycle}:fallback_link";
                if (!_policy.CanPollActive(fallbackTarget, nowUtc) && _cachedFallback.TryGetValue(endpoint.ProductId, out var cachedFb))
                {
                    online = cachedFb.Online;
                    batteryPct = cachedFb.Percent;
                    isCharging = cachedFb.IsCharging;
                    detail = cachedFb.Detail;
                }
                else
                {
                    bool shouldQuery0xA4 = !IsRawHidBatteryUnsupported(endpoint.ProductId);
                    _policy.RecordActiveWrite("0xFF60:fallback");
                    var (isOnline, batSupported, pct, chg) = _transport.QueryRawHidLinkFallback(endpoint, shouldQuery0xA4);
                    online = isOnline;
                    if (isOnline && shouldQuery0xA4 && !batSupported)
                    {
                        _policy.MarkCapabilityUnsupported(devLifecycle, CapRawHidBattery0xA4);
                    }
                    batteryPct = batSupported ? pct : null;
                    isCharging = batSupported && chg;
                    detail = isOnline && !batteryPct.HasValue
                        ? "Connected — stock firmware omits battery % over USB/2.4 GHz"
                        : null;
                    _cachedFallback[endpoint.ProductId] = new CachedFallbackState(online, batteryPct, isCharging, detail);
                    _policy.RecordOutcome(
                        devLifecycle,
                        fallbackTarget,
                        nowUtc,
                        isOnline ? TelemetryProbeOutcome.Success : TelemetryProbeOutcome.AsleepOrUnreachable,
                        isCharging: isCharging,
                        customSuccessInterval: MinFallbackLinkProbeInterval);
                }
            }

            if (online && batteryPct.HasValue)
            {
                _lastKnownBattery[endpoint.ProductId] = batteryPct.Value;
            }

            int? finalBattery = batteryPct ?? (_lastKnownBattery.TryGetValue(endpoint.ProductId, out int cached) ? cached : null);
            var state = !online
                ? DeviceConnectionState.Inactive
                : isCharging
                    ? DeviceConnectionState.Charging
                    : DeviceConnectionState.Connected;

            var fallbackVariant = HardwareIdentityCatalog.ResolveKeychron(endpoint.ProductId, meta.Name);

            results.Add(new DeviceInfo
            {
                Id = $"keychron:{endpoint.ProductId:x4}:{meta.Name.ToLowerInvariant().Replace(' ', '_')}",
                Name = meta.Name,
                Brand = "Keychron",
                Category = meta.Category,
                State = state,
                BatteryPercent = finalBattery,
                IsCharging = online && isCharging,
                ConnectionType = connType,
                ConnectionLabel = connLabel,
                IconKey = DeviceIconResolver.ResolveIconKey(meta.Name, "Keychron", meta.Category, explicitIconKey: fallbackVariant.IconVariantKey),
                ColorName = fallbackVariant.ColorName,
                HardwareModelCode = fallbackVariant.ModelCode,
                StatusDetail = detail,
                SortPriority = 30,
                LastUpdated = nowUtc
            });
        }

        // Evict caches ONLY after both USB endpoints AND paired Ultra-Link slots have been collected
        // so paired-slot PIDs (e.g., 0x12B0 behind 0xD028) are never falsely wiped on the next tick.
        EvictStaleCaches(activeUsbPids, seenPids);

        return results;
    }

    private void EvictStaleCaches(HashSet<ushort> activeUsbPids, HashSet<ushort> seenPids)
    {
        foreach (var pid in _cachedReceiverSlots.Keys.ToList())
        {
            if (!activeUsbPids.Contains(pid)) _cachedReceiverSlots.TryRemove(pid, out _);
        }
        foreach (var pid in _cachedFallback.Keys.ToList())
        {
            if (!activeUsbPids.Contains(pid)) _cachedFallback.TryRemove(pid, out _);
        }
        foreach (var pid in _lastKnownBattery.Keys.ToList())
        {
            if (!seenPids.Contains(pid)) _lastKnownBattery.TryRemove(pid, out _);
        }
        foreach (var pid in _cachedBattery.Keys.ToList())
        {
            if (!seenPids.Contains(pid)) _cachedBattery.TryRemove(pid, out _);
        }

        var activeLifecycles = new HashSet<string>(seenPids.Select(LifecycleKeyForPid), StringComparer.OrdinalIgnoreCase);
        _policy.EvictMissingLifecycles(activeLifecycles);
    }

    private static List<PairedSlotInfo> QueryUltraLinkPairedSlotsNative(HidDeviceDescriptor ffc1)
    {
        var slots = new List<PairedSlotInfo>();
        IntPtr handle = NativeHid.OpenForReadWrite(ffc1.DevicePath);
        if (handle == NativeHid.InvalidHandle) return slots;

        try
        {
            NativeHid.DrainInput(handle, ffc1.InputReportByteLength, 6);

            byte[] req = new byte[Math.Max(64, (int)ffc1.OutputReportByteLength)];
            req[0] = ReportIdInfoCmd;
            req[1] = CmdRecvState;

            var resp = NativeHid.SetOutputReportAndRead(
                handle,
                req,
                ffc1.InputReportByteLength,
                r => r.Length >= 8 && r[0] == ReportIdInfoResp && r[1] == CmdRecvState,
                timeoutMs: 350);

            if (resp == null) return slots;

            // Format: [0]=0xB6, [1]=0x03, [2]=slot_count, then up to 3 slots of 5 bytes starting at offset 3:
            //         [0..1]=VID (LE), [2..3]=PID (LE), [4]=connected (1=online, 0=inactive)
            const int slotOffset = 3;
            const int slotSize = 5;
            const int maxSlots = 3;

            for (int i = 0; i < maxSlots; i++)
            {
                int off = slotOffset + (i * slotSize);
                if (off + slotSize > resp.Length) break;

                ushort vid = (ushort)(resp[off] | (resp[off + 1] << 8));
                ushort pid = (ushort)(resp[off + 2] | (resp[off + 3] << 8));
                bool connected = resp[off + 4] == 1;

                if (vid == 0 && pid == 0) continue;
                slots.Add(new PairedSlotInfo(vid, pid, connected));
            }
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }

        return slots;
    }

    private static (int? percent, bool isCharging) QueryMouseBatteryOverFfc1Native(HidDeviceDescriptor ffc1)
    {
        IntPtr handle = NativeHid.OpenForReadWrite(ffc1.DevicePath);
        if (handle == NativeHid.InvalidHandle) return (null, false);

        try
        {
            byte[] req = new byte[Math.Max(64, (int)ffc1.OutputReportByteLength)];
            req[0] = ReportIdMouseCmd;
            req[1] = CmdMouseStatus;

            var resp = NativeHid.SetOutputReportAndRead(
                handle,
                req,
                ffc1.InputReportByteLength,
                r => r.Length > 20 && r[0] == ReportIdMouseResp && r[1] == CmdMouseStatus,
                timeoutMs: 350);

            if (resp == null) return (null, false);

            byte raw = resp[20];
            int level = raw & 0x7F;
            bool charging = (raw & 0x80) != 0;
            return level <= 100 ? (level, charging) : (null, false);
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }

    private static (bool supported, int? percent, bool isCharging) TryQueryRawHidBattery0xA4Native(HidDeviceDescriptor rawHid)
    {
        int pktLen = Math.Max(33, (int)rawHid.OutputReportByteLength);
        IntPtr handle = NativeHid.OpenForReadWrite(rawHid.DevicePath);
        if (handle == NativeHid.InvalidHandle) return (false, null, false);

        try
        {
            var resp = SendRecvRawHid(handle, pktLen, new byte[] { 0x00, 0xA4 }, 220);
            if (resp != null && resp[1] == 0xA4 && resp[2] <= 100)
            {
                int pct = resp[2];
                bool charging = resp[5] is 1 or 2;
                return (true, pct, charging);
            }
            return (false, null, false);
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }

    private static (bool online, bool batterySupported, int? percent, bool isCharging) QueryRawHidLinkFallbackNative(
        HidDeviceDescriptor desc,
        bool queryBattery0xA4)
    {
        int pktLen = Math.Max(33, (int)desc.OutputReportByteLength);
        IntPtr handle = NativeHid.OpenForReadWrite(desc.DevicePath);
        if (handle == NativeHid.InvalidHandle) return (false, false, null, false);

        try
        {
            NativeHid.DrainInput(handle, pktLen);

            bool online = false;
            var fwResp = SendRecvRawHid(handle, pktLen, new byte[] { 0x00, 0xA1 }, 220);
            if (fwResp != null && fwResp[1] == 0xA1)
            {
                online = true;
            }
            else
            {
                var viaResp = SendRecvRawHid(handle, pktLen, new byte[] { 0x00, 0x01 }, 220);
                if (viaResp != null && viaResp[1] == 0x01) online = true;
            }

            if (!online) return (false, false, null, false);
            if (!queryBattery0xA4) return (true, false, null, false);

            var batResp = SendRecvRawHid(handle, pktLen, new byte[] { 0x00, 0xA4 }, 200);
            if (batResp != null && batResp[1] == 0xA4 && batResp[2] <= 100)
            {
                return (true, true, batResp[2], batResp[5] is 1 or 2);
            }

            return (true, false, null, false);
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }

    private static byte[]? SendRecvRawHid(IntPtr handle, int pktLen, byte[] cmd, int timeoutMs)
    {
        NativeHid.DrainInput(handle, pktLen, 4);
        byte[] req = new byte[pktLen];
        Array.Copy(cmd, req, Math.Min(cmd.Length, pktLen));
        if (!NativeHid.WriteOverlapped(handle, req, 200)) return null;

        for (int tries = 0; tries < 3; tries++)
        {
            var resp = NativeHid.ReadOverlapped(handle, pktLen, timeoutMs);
            if (resp == null) return null;
            if (cmd.Length >= 2 && resp[1] != cmd[1] && resp[1] != 0xFF)
                continue;
            return resp;
        }
        return null;
    }

    private static KeychronModelMeta ResolvePairedModel(ushort pid, HidDeviceDescriptor desc)
    {
        if (KnownModels.TryGetValue(pid, out var known))
            return known;

        if (pid == UltraLink8kPid)
            return new("Keychron Q11 Ultra 8K", DeviceCategory.Keyboard);

        string name = string.IsNullOrWhiteSpace(desc.Product)
            ? $"Keychron Device ({pid:X4})"
            : desc.Product.StartsWith("Keychron", StringComparison.OrdinalIgnoreCase)
                ? desc.Product
                : $"Keychron {desc.Product}";

        return new(name, DeviceCategory.Keyboard);
    }

    public void Dispose() { }
}
