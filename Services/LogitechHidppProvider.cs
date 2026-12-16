using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Queries Logitech wireless devices over HID++ 2.0 via Logi Bolt (0xC548),
/// Unifying (0xC52B/0xC532), Lightspeed receivers, and direct USB connections.
/// Reads receiver-side pairing tables (0xB5 via Short->Long reports) and caches
/// resolved device metadata, feature indices, and battery state under <see cref="DeviceTelemetryPolicy"/>
/// (3 min discharging / 60 s charging cooldowns + bounded sleep/contention backoff) so background
/// monitoring never wakes sleeping mice or competes with Logi Options+.
/// </summary>
public sealed class LogitechHidppProvider : IDeviceProvider, IHardwareTelemetryProvider
{
    private const ushort LogitechVid = 0x046D;
    private const ushort BoltPid = 0xC548;
    private const byte SwId = 0x0A;

    private static readonly HashSet<ushort> UnifyingPids = new() { 0xC52B, 0xC532 };
    private static readonly HashSet<ushort> LightspeedPids = new() { 0xC539, 0xC53F, 0xC541, 0xC545, 0xC547, 0xC54D };

    internal sealed record SlotRfProbeResult(
        TelemetryProbeOutcome Outcome,
        bool IsOnline,
        int? BatteryPercent,
        bool IsCharging,
        bool IsFull,
        int RfWrites);

    internal interface ILogitechTestTransport
    {
        List<HidDeviceDescriptor> EnumerateLogitechDevices();
        ReceiverPairingInfo? ReadReceiverPairing(HidDeviceDescriptor iface, byte slot, ConnectionType connType);
        SlotRfProbeResult ProbeSlotRf(HidDeviceDescriptor iface, byte slot, CachedSlotDevice? cached);
        SlotRfProbeResult ProbeDirectRf(HidDeviceDescriptor iface, CachedDirectDevice? cached);
    }

    internal sealed class CachedSlotDevice
    {
        public required string ReceiverPath { get; init; }
        public byte Slot { get; init; }
        public string Name { get; set; } = "Logitech Device";
        public bool HasResolvedName { get; set; }
        public DeviceCategory Category { get; set; } = DeviceCategory.Mouse;
        public bool HasResolvedCategory { get; set; }
        public string? DeviceSignature { get; set; }
        public ushort? DevicePid { get; set; }
        public byte? ExtendedModel { get; set; }
        public bool HasQueriedIdentity { get; set; }
        public ConnectionType ConnectionType { get; init; }
        public string ConnectionLabel { get; init; } = "Logi Bolt Receiver";
        public byte? DeviceNameFeatureIdx { get; set; }
        public byte? UnifiedBatteryFeatureIdx { get; set; }
        public byte? LegacyBatteryFeatureIdx { get; set; }
        public bool LastOnline { get; set; }
        public bool? LastReceiverLinkOnline { get; set; }
        public int? LastBatteryPercent { get; set; }
        public bool LastIsCharging { get; set; }
        public bool LastIsFull { get; set; }
        public DateTime LastNameCheckUtc { get; set; } = DateTime.MinValue;
        public DateTime LastLinkCheckUtc { get; set; } = DateTime.MinValue;
    }

    internal sealed class CachedDirectDevice
    {
        public required string DevicePath { get; init; }
        public string Name { get; set; } = "Logitech Device";
        public bool HasResolvedName { get; set; }
        public DeviceCategory Category { get; set; } = DeviceCategory.Mouse;
        public bool HasResolvedCategory { get; set; }
        public ushort? DevicePid { get; set; }
        public byte? ExtendedModel { get; set; }
        public bool HasQueriedIdentity { get; set; }
        public byte? UnifiedBatteryFeatureIdx { get; set; }
        public byte? LegacyBatteryFeatureIdx { get; set; }
        public bool LastOnline { get; set; }
        public int? LastBatteryPercent { get; set; }
        public bool LastIsCharging { get; set; }
        public bool LastIsFull { get; set; }
    }

    internal sealed record ReceiverPairingInfo(
        string? Name,
        DeviceCategory? Category,
        string? Signature,
        ushort? Pid,
        bool IsSlotOccupied,
        bool? IsLinkOnline = null);

    private static readonly TimeSpan ReceiverLinkCheckInterval = DeviceTelemetryPolicy.DefaultReceiverLocalInterval;
    private static readonly TimeSpan ReceiverNameRecheckInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan EmptySlotRecheckInterval = TimeSpan.FromSeconds(60);

    private readonly ILogitechTestTransport? _testTransport;
    private readonly Func<DateTime> _utcNow;
    private readonly DeviceTelemetryPolicy _policy;

    // Remembers paired devices per active receiver path so powered-off/sleeping devices preserve
    // their exact name, icon, category, and last battery, and are removed when the receiver is unplugged.
    private readonly ConcurrentDictionary<string, CachedSlotDevice> _knownSlotDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CachedDirectDevice> _knownDirectDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _emptySlotLastCheckedUtc = new(StringComparer.OrdinalIgnoreCase);

    public LogitechHidppProvider()
        : this(null, null)
    {
    }

    internal LogitechHidppProvider(ILogitechTestTransport? testTransport, Func<DateTime>? utcNow = null)
    {
        _testTransport = testTransport;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _policy = new DeviceTelemetryPolicy("LogitechHidppProvider");
    }

    public ProviderIoSnapshot GetIoTelemetrySnapshot() => _policy.GetSnapshot();

    public void NotifyWakeOrHotPlug(DateTime utcNow)
    {
        _emptySlotLastCheckedUtc.Clear();
        _policy.ResetBackoffs(utcNow);
    }

    public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DeviceInfo>>(() => PollInternal(cancellationToken), cancellationToken);
    }

    private List<DeviceInfo> PollInternal(CancellationToken ct)
    {
        var results = new List<DeviceInfo>();
        DateTime nowUtc = _utcNow();
        var hidDevices = _testTransport != null
            ? _testTransport.EnumerateLogitechDevices()
            : NativeHid.EnumerateDevices(LogitechVid);
        _policy.RecordPassiveRead();

        // HID++ 2.0 Long Report (UsagePage 0xFF00, Usage 0x0002, 20-byte report)
        var longInterfaces = hidDevices
            .Where(d => d.UsagePage == 0xFF00 && (d.Usage == 0x0002 || d.OutputReportByteLength == 20))
            .GroupBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        // HID++ 1.0 Short Report (UsagePage 0xFF00, Usage 0x0001, 7-byte report) — needed for receiver 0xB5 pairing table
        var shortInterfaces = hidDevices
            .Where(d => d.UsagePage == 0xFF00 && (d.Usage == 0x0001 || d.OutputReportByteLength == 7))
            .GroupBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var activeReceiverPaths = new HashSet<string>(
            longInterfaces.Select(d => d.DevicePath),
            StringComparer.OrdinalIgnoreCase);

        // Remove cached slot/direct devices whose receiver/device was physically unplugged
        foreach (var key in _knownSlotDevices.Keys.ToList())
        {
            if (_knownSlotDevices.TryGetValue(key, out var cached) && !activeReceiverPaths.Contains(cached.ReceiverPath))
            {
                _knownSlotDevices.TryRemove(key, out _);
            }
        }
        foreach (var key in _knownDirectDevices.Keys.ToList())
        {
            if (!activeReceiverPaths.Contains(key))
            {
                _knownDirectDevices.TryRemove(key, out _);
            }
        }
        foreach (var key in _emptySlotLastCheckedUtc.Keys.ToList())
        {
            int hashIdx = key.LastIndexOf("#slot", StringComparison.OrdinalIgnoreCase);
            string recvPath = hashIdx > 0 ? key[..hashIdx] : key;
            if (!activeReceiverPaths.Contains(recvPath))
            {
                _emptySlotLastCheckedUtc.TryRemove(key, out _);
            }
        }

        var activeLifecycles = new HashSet<string>(activeReceiverPaths.Select(p => $"logi:{p}"), StringComparer.OrdinalIgnoreCase);
        _policy.EvictMissingLifecycles(activeLifecycles);

        foreach (var iface in longInterfaces)
        {
            if (ct.IsCancellationRequested) break;

            bool isReceiver = iface.ProductId == BoltPid
                              || UnifyingPids.Contains(iface.ProductId)
                              || LightspeedPids.Contains(iface.ProductId)
                              || iface.Product.Contains("Receiver", StringComparison.OrdinalIgnoreCase);

            var connType = iface.ProductId == BoltPid
                ? ConnectionType.LogiBolt
                : UnifyingPids.Contains(iface.ProductId)
                    ? ConnectionType.LogiUnifying
                    : isReceiver
                        ? ConnectionType.WirelessReceiver
                        : ConnectionType.UsbWired;

            var connLabel = connType switch
            {
                ConnectionType.LogiBolt => "Logi Bolt Receiver",
                ConnectionType.LogiUnifying => "Logi Unifying Receiver",
                ConnectionType.WirelessReceiver => "Logi Wireless Receiver",
                _ => "USB-C Wired"
            };

            int maxSlots = iface.ProductId == BoltPid || UnifyingPids.Contains(iface.ProductId) ? 6 : 2;

            if (_testTransport != null)
            {
                if (isReceiver)
                {
                    for (byte slot = 1; slot <= maxSlots; slot++)
                    {
                        if (ct.IsCancellationRequested) break;
                        var dev = QuerySlotSimulated(iface, slot, connType, connLabel, nowUtc);
                        if (dev != null) results.Add(dev);
                    }
                }
                else
                {
                    var dev = QueryDirectDeviceSimulated(iface, connType, connLabel, nowUtc);
                    if (dev != null) results.Add(dev);
                }
                continue;
            }

            var matchingShort = isReceiver ? FindMatchingShortInterface(iface, shortInterfaces) : null;
            if (!DoesEndpointNeedHidIo(iface.DevicePath, isReceiver, connType, maxSlots, matchingShort != null, nowUtc))
            {
                CollectCachedEndpointDevices(iface.DevicePath, isReceiver, maxSlots, connType, connLabel, nowUtc, results);
                continue;
            }

            IntPtr longHandle = NativeHid.OpenForReadWrite(iface.DevicePath);
            if (longHandle == NativeHid.InvalidHandle)
            {
                CollectCachedEndpointDevices(iface.DevicePath, isReceiver, maxSlots, connType, connLabel, nowUtc, results);
                continue;
            }

            IntPtr shortHandle = matchingShort != null
                ? NativeHid.OpenForReadWrite(matchingShort.DevicePath)
                : NativeHid.InvalidHandle;

            try
            {
                NativeHid.DrainInput(longHandle, 20);
                if (shortHandle != NativeHid.InvalidHandle)
                    NativeHid.DrainInput(shortHandle, 7);

                if (isReceiver)
                {
                    for (byte slot = 1; slot <= maxSlots; slot++)
                    {
                        if (ct.IsCancellationRequested) break;
                        var dev = QuerySlot(longHandle, shortHandle, iface.DevicePath, slot, connType, connLabel, nowUtc);
                        if (dev != null) results.Add(dev);
                    }
                }
                else
                {
                    var dev = QueryDirectDevice(longHandle, iface, connType, connLabel, nowUtc);
                    if (dev != null) results.Add(dev);
                }
            }
            finally
            {
                NativeHid.CloseHandle(longHandle);
                if (shortHandle != NativeHid.InvalidHandle)
                    NativeHid.CloseHandle(shortHandle);
            }
        }

        return DeduplicateSameIdDevices(results);
    }

    private bool ShouldReadReceiverPairing(
        string slotKey,
        CachedSlotDevice? cached,
        ConnectionType connType,
        bool hasShortChannel,
        DateTime nowUtc)
    {
        if (!hasShortChannel || connType is not (ConnectionType.LogiBolt or ConnectionType.LogiUnifying))
            return false;

        if (cached == null)
        {
            if (_emptySlotLastCheckedUtc.TryGetValue(slotKey, out var lastEmptyCheck)
                && (nowUtc - lastEmptyCheck) < EmptySlotRecheckInterval)
            {
                return false;
            }
            return true;
        }

        if (!cached.HasResolvedName)
            return true;

        // On Logi Bolt, 0xB5 (0x50 + slot) is a 1-packet zero-RF receiver-local read that reports live
        // encrypted link presence (bit 6: 0 = online, 1 = offline) so waking mice recover within 15s
        // without waiting out a 5-minute wireless sleep backoff.
        if (connType == ConnectionType.LogiBolt && (nowUtc - cached.LastLinkCheckUtc) >= ReceiverLinkCheckInterval)
            return true;

        return (nowUtc - cached.LastNameCheckUtc) >= ReceiverNameRecheckInterval;
    }

    private bool DoesEndpointNeedHidIo(
        string devicePath,
        bool isReceiver,
        ConnectionType connType,
        int maxSlots,
        bool hasShortChannel,
        DateTime nowUtc)
    {
        if (!isReceiver)
        {
            return _policy.CanPollActive($"{devicePath}:direct", nowUtc);
        }

        for (byte slot = 1; slot <= maxSlots; slot++)
        {
            string slotKey = $"{devicePath}#slot{slot}";
            _knownSlotDevices.TryGetValue(slotKey, out var cached);

            if (ShouldReadReceiverPairing(slotKey, cached, connType, hasShortChannel, nowUtc))
                return true;

            if (cached == null && _emptySlotLastCheckedUtc.ContainsKey(slotKey))
                continue;

            if (cached?.LastReceiverLinkOnline == false)
                continue;

            if (_policy.CanPollActive($"{slotKey}:rf", nowUtc))
                return true;
        }

        return false;
    }

    private void CollectCachedEndpointDevices(
        string devicePath,
        bool isReceiver,
        int maxSlots,
        ConnectionType connType,
        string connLabel,
        DateTime nowUtc,
        List<DeviceInfo> results)
    {
        if (!isReceiver)
        {
            if (_knownDirectDevices.TryGetValue(devicePath, out var direct) && direct.LastBatteryPercent.HasValue)
            {
                results.Add(BuildDirectDeviceInfo(direct, connType, connLabel, isOnline: direct.LastOnline, nowUtc));
            }
            return;
        }

        for (byte slot = 1; slot <= maxSlots; slot++)
        {
            string slotKey = $"{devicePath}#slot{slot}";
            if (!_knownSlotDevices.TryGetValue(slotKey, out var cached))
                continue;

            if (cached.LastReceiverLinkOnline != false)
            {
                // Touch CanPollActive so CooldownSkips accounting stays accurate even when receiver handle I/O is bypassed
                _ = _policy.CanPollActive($"{slotKey}:rf", nowUtc);
            }

            bool isOnline = cached.LastReceiverLinkOnline ?? cached.LastOnline;
            cached.LastOnline = isOnline;
            results.Add(BuildSlotDeviceInfo(cached, isOnline: isOnline, nowUtc));
        }
    }

    private static List<DeviceInfo> DeduplicateSameIdDevices(List<DeviceInfo> discovered)
    {
        if (discovered.Count <= 1) return discovered;

        // If the same physical mouse (same serial signature -> same DeviceInfo.Id) is paired to two slots
        // on the same Logi Bolt receiver (e.g. Slot 1 active + Slot 2 stale re-pairing), merge to the active slot.
        var byId = new Dictionary<string, DeviceInfo>(discovered.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var dev in discovered)
        {
            if (!byId.TryGetValue(dev.Id, out var existing))
            {
                byId[dev.Id] = dev;
                continue;
            }

            int newScore = (dev.State == DeviceConnectionState.Charging ? 300 : dev.State == DeviceConnectionState.Connected ? 200 : 50)
                           + (dev.BatteryPercent.HasValue ? 40 : 0)
                           - dev.SortPriority;
            int oldScore = (existing.State == DeviceConnectionState.Charging ? 300 : existing.State == DeviceConnectionState.Connected ? 200 : 50)
                           + (existing.BatteryPercent.HasValue ? 40 : 0)
                           - existing.SortPriority;

            if (newScore > oldScore)
            {
                if (!dev.BatteryPercent.HasValue && existing.BatteryPercent.HasValue)
                    dev.BatteryPercent = existing.BatteryPercent;
                byId[dev.Id] = dev;
            }
            else if (!existing.BatteryPercent.HasValue && dev.BatteryPercent.HasValue)
            {
                existing.BatteryPercent = dev.BatteryPercent;
            }
        }

        return byId.Count == discovered.Count ? discovered : byId.Values.ToList();
    }

    private DeviceInfo? QuerySlotSimulated(
        HidDeviceDescriptor iface,
        byte slot,
        ConnectionType connType,
        string connLabel,
        DateTime nowUtc)
    {
        string slotKey = $"{iface.DevicePath}#slot{slot}";
        string lifecycleKey = $"logi:{iface.DevicePath}";
        string rfTarget = $"{slotKey}:rf";
        _knownSlotDevices.TryGetValue(slotKey, out var cached);

        bool needPairingRead = ShouldReadReceiverPairing(slotKey, cached, connType, hasShortChannel: true, nowUtc);

        if (needPairingRead)
        {
            var pairing = _testTransport!.ReadReceiverPairing(iface, slot, connType);
            if (pairing != null)
            {
                if (!pairing.IsSlotOccupied)
                {
                    _knownSlotDevices.TryRemove(slotKey, out _);
                    _emptySlotLastCheckedUtc[slotKey] = nowUtc;
                    return null;
                }

                _emptySlotLastCheckedUtc.TryRemove(slotKey, out _);
                bool wasOffline = cached != null && !cached.LastOnline;
                cached = ApplyPairingMetadata(cached, slotKey, iface.DevicePath, slot, connType, connLabel, pairing, nowUtc);

                if (pairing.IsLinkOnline == true && (wasOffline || _policy.IsTargetInSleepBackoff(rfTarget)))
                {
                    _policy.ClearTargetBackoff(rfTarget, nowUtc);
                }
            }
        }
        else if (cached == null && _emptySlotLastCheckedUtc.ContainsKey(slotKey))
        {
            return null;
        }

        // Zero-RF sleep gate: when Bolt receiver confirms slot radio link is down/asleep, skip wireless RF probing completely
        if (cached?.LastReceiverLinkOnline == false)
        {
            cached.LastOnline = false;
            return BuildSlotDeviceInfo(cached, isOnline: false, nowUtc);
        }

        if (!_policy.CanPollActive(rfTarget, nowUtc))
        {
            if (cached == null) return null;
            bool effectiveOnline = cached.LastReceiverLinkOnline ?? cached.LastOnline;
            cached.LastOnline = effectiveOnline;
            return BuildSlotDeviceInfo(cached, isOnline: effectiveOnline, nowUtc);
        }

        var probe = _testTransport!.ProbeSlotRf(iface, slot, cached);
        if (probe.RfWrites > 0)
            _policy.RecordActiveWrite("logi:hidpp_rf", probe.RfWrites);

        if (probe.Outcome == TelemetryProbeOutcome.BusyContention)
        {
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
            if (cached == null) return null;
            bool stayOnline = cached.LastReceiverLinkOnline ?? cached.LastOnline;
            cached.LastOnline = stayOnline;
            return BuildSlotDeviceInfo(cached, isOnline: stayOnline, nowUtc);
        }

        if (!probe.IsOnline || probe.Outcome == TelemetryProbeOutcome.AsleepOrUnreachable)
        {
            // If the receiver's own link register confirms the mouse IS encrypted & connected right now,
            // an RF timeout is HID++ bus/companion contention — never drop the active mouse to Inactive!
            if (cached?.LastReceiverLinkOnline == true)
            {
                _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
                cached.LastOnline = true;
                return BuildSlotDeviceInfo(cached, isOnline: true, nowUtc);
            }

            _policy.RecordTimeout();
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
            if (cached != null)
            {
                cached.LastOnline = false;
                return BuildSlotDeviceInfo(cached, isOnline: false, nowUtc);
            }
            return null;
        }

        cached ??= _knownSlotDevices.GetOrAdd(slotKey, _ => new CachedSlotDevice
        {
            ReceiverPath = iface.DevicePath,
            Slot = slot,
            Name = $"Logitech Device #{slot}",
            ConnectionType = connType,
            ConnectionLabel = connLabel
        });

        cached.LastOnline = true;
        if (probe.BatteryPercent.HasValue)
        {
            cached.LastBatteryPercent = probe.BatteryPercent;
            cached.LastIsCharging = probe.IsCharging;
            cached.LastIsFull = probe.IsFull;
        }
        _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: cached.LastIsCharging);

        return BuildSlotDeviceInfo(cached, isOnline: true, nowUtc);
    }

    private DeviceInfo? QueryDirectDeviceSimulated(
        HidDeviceDescriptor iface,
        ConnectionType connType,
        string connLabel,
        DateTime nowUtc)
    {
        string lifecycleKey = $"logi:{iface.DevicePath}";
        string rfTarget = $"{iface.DevicePath}:direct";
        _knownDirectDevices.TryGetValue(iface.DevicePath, out var cached);

        if (!_policy.CanPollActive(rfTarget, nowUtc))
        {
            return cached != null && cached.LastBatteryPercent.HasValue
                ? BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: cached.LastOnline, nowUtc)
                : null;
        }

        var probe = _testTransport!.ProbeDirectRf(iface, cached);
        if (probe.RfWrites > 0)
            _policy.RecordActiveWrite("logi:hidpp_direct", probe.RfWrites);

        if (!probe.IsOnline || probe.Outcome == TelemetryProbeOutcome.AsleepOrUnreachable)
        {
            _policy.RecordTimeout();
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
            if (cached != null)
            {
                cached.LastOnline = false;
                return BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: false, nowUtc);
            }
            return null;
        }

        cached ??= _knownDirectDevices.GetOrAdd(iface.DevicePath, _ => new CachedDirectDevice
        {
            DevicePath = iface.DevicePath,
            Name = IsValidDeviceName(iface.Product) ? iface.Product.Trim() : "Logitech Device",
            HasResolvedName = IsValidDeviceName(iface.Product),
            Category = GuessCategory(iface.Product),
            DevicePid = iface.ProductId != 0 ? iface.ProductId : null
        });

        cached.LastOnline = true;
        if (probe.BatteryPercent.HasValue)
        {
            cached.LastBatteryPercent = probe.BatteryPercent;
            cached.LastIsCharging = probe.IsCharging;
            cached.LastIsFull = probe.IsFull;
        }
        _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: cached.LastIsCharging);

        return cached.LastBatteryPercent.HasValue
            ? BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: true, nowUtc)
            : null;
    }

    private CachedSlotDevice ApplyPairingMetadata(
        CachedSlotDevice? cached,
        string slotKey,
        string receiverPath,
        byte slot,
        ConnectionType connType,
        string connLabel,
        ReceiverPairingInfo pairing,
        DateTime nowUtc)
    {
        // If the slot was re-paired to a different physical device, reset cached feature indices
        if (cached != null
            && !string.IsNullOrEmpty(pairing.Signature)
            && !string.IsNullOrEmpty(cached.DeviceSignature)
            && !string.Equals(cached.DeviceSignature, pairing.Signature, StringComparison.OrdinalIgnoreCase))
        {
            cached.HasResolvedName = false;
            cached.HasResolvedCategory = false;
            cached.HasQueriedIdentity = false;
            cached.DevicePid = null;
            cached.ExtendedModel = null;
            cached.DeviceNameFeatureIdx = null;
            cached.UnifiedBatteryFeatureIdx = null;
            cached.LegacyBatteryFeatureIdx = null;
            cached.LastBatteryPercent = null;
            cached.LastIsCharging = false;
            cached.LastIsFull = false;
            cached.LastReceiverLinkOnline = null;
        }

        cached ??= new CachedSlotDevice
        {
            ReceiverPath = receiverPath,
            Slot = slot,
            ConnectionType = connType,
            ConnectionLabel = connLabel
        };

        if (!string.IsNullOrEmpty(pairing.Signature))
            cached.DeviceSignature = pairing.Signature;

        if (pairing.Pid.HasValue && pairing.Pid.Value != 0)
            cached.DevicePid = pairing.Pid.Value;

        if (IsValidDeviceName(pairing.Name))
        {
            cached.Name = pairing.Name!;
            cached.HasResolvedName = true;
            cached.LastNameCheckUtc = nowUtc;
        }
        else if (!cached.HasResolvedName && cached.DevicePid.HasValue)
        {
            var catalogVariant = HardwareIdentityCatalog.ResolveLogitech(cached.DevicePid, cached.ExtendedModel);
            if (IsValidDeviceName(catalogVariant?.DisplayModelName))
            {
                cached.Name = catalogVariant!.DisplayModelName!;
                cached.HasResolvedName = true;
                cached.LastNameCheckUtc = nowUtc;
            }
        }

        if (pairing.Category.HasValue)
        {
            cached.Category = pairing.Category.Value;
            cached.HasResolvedCategory = true;
        }

        if (pairing.IsLinkOnline.HasValue)
        {
            cached.LastReceiverLinkOnline = pairing.IsLinkOnline.Value;
        }

        cached.LastLinkCheckUtc = nowUtc;
        if (cached.HasResolvedName && cached.LastNameCheckUtc == DateTime.MinValue)
        {
            cached.LastNameCheckUtc = nowUtc;
        }
        _knownSlotDevices[slotKey] = cached;
        return cached;
    }

    private DeviceInfo? QuerySlot(
        IntPtr longHandle,
        IntPtr shortHandle,
        string receiverPath,
        byte slot,
        ConnectionType connType,
        string connLabel,
        DateTime nowUtc)
    {
        string slotKey = $"{receiverPath}#slot{slot}";
        string lifecycleKey = $"logi:{receiverPath}";
        string rfTarget = $"{slotKey}:rf";
        _knownSlotDevices.TryGetValue(slotKey, out var cached);

        // 1. Read receiver-side pairing & live link table (0xB5 via Short->Long) when available.
        //    This talks ONLY to the USB receiver (zero wireless traffic, works even while the mouse is asleep!)
        //    and gives us the exact device name, category, serial signature, and (on Bolt) live RF link presence.
        bool hasShortChannel = shortHandle != NativeHid.InvalidHandle;
        bool needPairingRead = ShouldReadReceiverPairing(slotKey, cached, connType, hasShortChannel, nowUtc);

        if (needPairingRead)
        {
            string? existingResolvedSig = cached is { HasResolvedName: true } ? cached.DeviceSignature : null;
            var pairing = connType == ConnectionType.LogiBolt
                ? TryReadBoltPairingInfo(shortHandle, longHandle, slot, existingResolvedSig)
                : TryReadUnifyingPairingInfo(shortHandle, longHandle, slot);

            if (pairing != null)
            {
                if (!pairing.IsSlotOccupied)
                {
                    // Confirmed empty/unpaired slot on the receiver — zero wireless traffic needed
                    _knownSlotDevices.TryRemove(slotKey, out _);
                    _emptySlotLastCheckedUtc[slotKey] = nowUtc;
                    return null;
                }

                _emptySlotLastCheckedUtc.TryRemove(slotKey, out _);
                bool wasOffline = cached != null && !cached.LastOnline;
                cached = ApplyPairingMetadata(cached, slotKey, receiverPath, slot, connType, connLabel, pairing, nowUtc);

                // Instant wake recovery: when Bolt receiver link status flips to online after wireless sleep,
                // immediately clear any lingering sleep backoff so battery refreshes without a 5-minute delay.
                if (pairing.IsLinkOnline == true && (wasOffline || _policy.IsTargetInSleepBackoff(rfTarget)))
                {
                    _policy.ClearTargetBackoff(rfTarget, nowUtc);
                }
            }
        }
        else if (cached == null && _emptySlotLastCheckedUtc.ContainsKey(slotKey))
        {
            return null;
        }

        // 1b. Zero-RF sleep gate: when Bolt receiver confirms slot link is currently disconnected/asleep (bit 6 = 1),
        //     never send wireless RF pings or stall 240 ms on timeouts.
        if (cached?.LastReceiverLinkOnline == false)
        {
            cached.LastOnline = false;
            return BuildSlotDeviceInfo(cached, isOnline: false, nowUtc);
        }

        // 2. Principle 0 cooldown/backoff gate: serve cached telemetry with ZERO wireless RF packets between intervals.
        if (!_policy.CanPollActive(rfTarget, nowUtc))
        {
            if (cached == null) return null;
            bool effectiveOnline = cached.LastReceiverLinkOnline ?? cached.LastOnline;
            cached.LastOnline = effectiveOnline;
            return BuildSlotDeviceInfo(cached, isOnline: effectiveOnline, nowUtc);
        }

        // 3. Fast-path steady-state poll: if we already know this slot's battery feature index,
        //    query battery directly in ONE HID++ round-trip (avoids 7+ packets & reduces Logi Options+ contention).
        bool isOnline = false;
        int? batteryPct = null;
        bool isCharging = false;
        bool isFull = false;
        bool gotFreshBattery = false;

        if (cached != null && (cached.UnifiedBatteryFeatureIdx.HasValue || cached.LegacyBatteryFeatureIdx.HasValue))
        {
            _policy.RecordActiveWrite("logi:hidpp_battery");
            var fastBat = QueryBatteryWithCachedIndex(longHandle, slot, cached);
            if (fastBat.percent.HasValue)
            {
                isOnline = true;
                batteryPct = fastBat.percent;
                isCharging = fastBat.isCharging;
                isFull = fastBat.isFull;
                gotFreshBattery = true;
            }
        }

        // 4. Otherwise (first poll, no cached battery feature yet, or fast-path missed), send ONE clean HID++ 2.0 ping
        //    (never double-pinging known-sleeping peripherals inside a single poll).
        if (!isOnline)
        {
            _policy.RecordActiveWrite("logi:hidpp_ping");
            int timeoutMs = (cached != null || slot == 1) ? 240 : 100;
            var ping = HidppRequest(longHandle, slot, 0x00, (byte)(0x10 | SwId), 0x00, 0x00, 0x5A, timeoutMs: timeoutMs);
            isOnline = IsHidppPingAlive(ping, slot);

            // For non-Bolt receivers where link status isn't in 0xB5, allow 1 quick drain+retry ONLY if the device
            // was online on the previous check and timed out (guards against transient companion-app crosstalk
            // without ever double-pinging already-sleeping LastOnline == false devices).
            if (!isOnline && ping == null && cached is { LastOnline: true, LastReceiverLinkOnline: null })
            {
                _policy.RecordActiveWrite("logi:hidpp_ping");
                ping = HidppRequest(longHandle, slot, 0x00, (byte)(0x10 | SwId), 0x00, 0x00, 0x5A, timeoutMs: 220);
                isOnline = IsHidppPingAlive(ping, slot);
            }
        }

        // 5. If RF ping missed:
        //    - When Bolt receiver link table confirms the mouse IS encrypted & online right now, treat RF miss
        //      as companion-app / bus contention (keep device Connected with cached battery, retry in 15-60s).
        //    - Otherwise enter bounded sleep backoff (60s -> 300s cap).
        if (!isOnline)
        {
            if (cached?.LastReceiverLinkOnline == true)
            {
                _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
                cached.LastOnline = true;
                return BuildSlotDeviceInfo(cached, isOnline: true, nowUtc);
            }

            _policy.RecordTimeout();
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
            if (cached != null)
            {
                cached.LastOnline = false;
                return BuildSlotDeviceInfo(cached, isOnline: false, nowUtc);
            }
            return null;
        }

        // 6. Device is online! Ensure cache entry exists and resolve metadata only when needed.
        cached ??= _knownSlotDevices.GetOrAdd(slotKey, _ => new CachedSlotDevice
        {
            ReceiverPath = receiverPath,
            Slot = slot,
            Name = $"Logitech Device #{slot}",
            HasResolvedName = false,
            Category = DeviceCategory.Mouse,
            HasResolvedCategory = false,
            ConnectionType = connType,
            ConnectionLabel = connLabel
        });

        // Only query HID++ 0x0005 name if we don't have a real resolved name yet
        if (!cached.HasResolvedName)
        {
            string? queriedName = QueryDeviceName(longHandle, slot, cached);
            if (IsValidDeviceName(queriedName))
            {
                cached.Name = queriedName!;
                cached.HasResolvedName = true;
                cached.LastNameCheckUtc = nowUtc;
            }
            else if (shortHandle != NativeHid.InvalidHandle && connType is ConnectionType.LogiBolt or ConnectionType.LogiUnifying)
            {
                // Fallback to receiver 0xB5 pairing table so we never fall back to "Logitech Device #1"
                var fallbackPair = connType == ConnectionType.LogiBolt
                    ? TryReadBoltPairingInfo(shortHandle, longHandle, slot)
                    : TryReadUnifyingPairingInfo(shortHandle, longHandle, slot);
                if (fallbackPair != null && IsValidDeviceName(fallbackPair.Name))
                {
                    cached.Name = fallbackPair.Name!;
                    cached.HasResolvedName = true;
                    cached.LastNameCheckUtc = nowUtc;
                }
                if (fallbackPair?.Category != null && !cached.HasResolvedCategory)
                {
                    cached.Category = fallbackPair.Category.Value;
                    cached.HasResolvedCategory = true;
                }
            }
        }

        if (!cached.HasResolvedCategory)
        {
            var resolvedCat = QueryDeviceCategory(longHandle, slot, cached);
            if (resolvedCat.HasValue)
            {
                cached.Category = resolvedCat.Value;
                cached.HasResolvedCategory = true;
            }
            else if (cached.HasResolvedName)
            {
                cached.Category = GuessCategory(cached.Name);
                cached.HasResolvedCategory = true;
            }
        }

        if (!cached.HasQueriedIdentity)
        {
            var (hwPid, extModel) = QueryDeviceIdentity(longHandle, slot);
            if (hwPid.HasValue && hwPid.Value != 0) cached.DevicePid = hwPid.Value;
            if (extModel.HasValue) cached.ExtendedModel = extModel.Value;
            if (hwPid.HasValue || extModel.HasValue)
            {
                cached.HasQueriedIdentity = true;
                RememberLogitechIdentity(cached.DevicePid, cached.ExtendedModel, cached.DeviceSignature, cached.Name);
            }
        }

        if (!gotFreshBattery)
        {
            _policy.RecordActiveWrite("logi:hidpp_battery");
            var bat = QueryBattery(longHandle, slot, cached);
            if (bat.percent.HasValue)
            {
                batteryPct = bat.percent;
                isCharging = bat.isCharging;
                isFull = bat.isFull;
                gotFreshBattery = true;
            }
        }

        cached.LastOnline = true;
        if (gotFreshBattery)
        {
            cached.LastBatteryPercent = batteryPct;
            cached.LastIsCharging = isCharging;
            cached.LastIsFull = isFull;
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: cached.LastIsCharging);
        }
        else
        {
            // Ping succeeded but battery read failed transiently (e.g., Logi Options+ contention) — yield gently
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
        }

        return BuildSlotDeviceInfo(cached, isOnline: true, nowUtc);
    }

    private static DeviceInfo BuildSlotDeviceInfo(CachedSlotDevice cached, bool isOnline, DateTime nowUtc)
    {
        bool isCharging = isOnline && cached.LastIsCharging;
        var state = !isOnline
            ? DeviceConnectionState.Inactive
            : isCharging
                ? DeviceConnectionState.Charging
                : DeviceConnectionState.Connected;

        string idSuffix = !string.IsNullOrEmpty(cached.DeviceSignature)
            ? cached.DeviceSignature.ToLowerInvariant()
            : $"slot{cached.Slot}";

        ushort? resolvedPid = cached.DevicePid;
        byte? resolvedExt = cached.ExtendedModel;
        if (!resolvedExt.HasValue && resolvedPid.HasValue)
        {
            var remembered = DeviceIdentityStore.Instance.TryGet(
                !string.IsNullOrEmpty(cached.DeviceSignature) ? $"logi:{cached.DeviceSignature.ToLowerInvariant()}" : null,
                $"logi:pid:{resolvedPid.Value:x4}");
            resolvedExt = remembered?.LogiExtendedModel;
        }

        var variant = HardwareIdentityCatalog.ResolveLogitech(resolvedPid, resolvedExt, cached.Name);

        return new DeviceInfo
        {
            Id = $"logi:{cached.ConnectionType}:{idSuffix}",
            Name = cached.Name,
            Brand = "Logitech",
            Category = cached.Category,
            State = state,
            BatteryPercent = cached.LastBatteryPercent,
            IsCharging = isCharging,
            ConnectionType = cached.ConnectionType,
            ConnectionLabel = cached.ConnectionLabel,
            IconKey = DeviceIconResolver.ResolveIconKey(cached.Name, "Logitech", cached.Category, resolvedPid, resolvedExt),
            ColorName = variant?.ColorName,
            HardwareModelCode = variant?.ModelCode,
            StatusDetail = isOnline && cached.LastIsFull ? "Fully Charged" : null,
            SortPriority = 10 + cached.Slot,
            LastUpdated = nowUtc
        };
    }

    private DeviceInfo? QueryDirectDevice(IntPtr handle, HidDeviceDescriptor desc, ConnectionType connType, string connLabel, DateTime nowUtc)
    {
        string lifecycleKey = $"logi:{desc.DevicePath}";
        string rfTarget = $"{desc.DevicePath}:direct";
        _knownDirectDevices.TryGetValue(desc.DevicePath, out var cached);

        if (!_policy.CanPollActive(rfTarget, nowUtc))
        {
            return cached != null && cached.LastBatteryPercent.HasValue
                ? BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: cached.LastOnline, nowUtc)
                : null;
        }

        _policy.RecordActiveWrite("logi:hidpp_direct");
        var ping = HidppRequest(handle, 0xFF, 0x00, (byte)(0x10 | SwId), 0x00, 0x00, 0x5A, timeoutMs: 220);
        if (IsHidppError(ping))
        {
            _policy.RecordTimeout();
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.AsleepOrUnreachable);
            if (cached != null)
            {
                cached.LastOnline = false;
                return BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: false, nowUtc);
            }
            return null;
        }

        cached ??= _knownDirectDevices.GetOrAdd(desc.DevicePath, _ => new CachedDirectDevice
        {
            DevicePath = desc.DevicePath,
            Name = IsValidDeviceName(desc.Product) ? desc.Product.Trim() : "Logitech Device",
            HasResolvedName = IsValidDeviceName(desc.Product),
            Category = GuessCategory(desc.Product),
            DevicePid = desc.ProductId != 0 ? desc.ProductId : null
        });

        if (!cached.HasResolvedName)
        {
            string? queriedName = QueryDeviceName(handle, 0xFF, null);
            if (IsValidDeviceName(queriedName))
            {
                cached.Name = queriedName!;
                cached.HasResolvedName = true;
            }
        }

        if (!cached.HasResolvedCategory)
        {
            var cat = QueryDeviceCategory(handle, 0xFF, null);
            cached.Category = cat ?? GuessCategory(cached.Name);
            cached.HasResolvedCategory = true;
        }

        if (!cached.HasQueriedIdentity)
        {
            var (hwPid, extModel) = QueryDeviceIdentity(handle, 0xFF);
            if (hwPid.HasValue && hwPid.Value != 0) cached.DevicePid = hwPid.Value;
            if (extModel.HasValue) cached.ExtendedModel = extModel.Value;
            if (hwPid.HasValue || extModel.HasValue)
            {
                cached.HasQueriedIdentity = true;
                RememberLogitechIdentity(cached.DevicePid, cached.ExtendedModel, null, cached.Name);
            }
        }

        var (batteryPct, isCharging, isFull) = QueryBatteryDirect(handle, cached);
        cached.LastOnline = true;
        if (batteryPct.HasValue)
        {
            cached.LastBatteryPercent = batteryPct;
            cached.LastIsCharging = isCharging;
            cached.LastIsFull = isFull;
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.Success, isCharging: cached.LastIsCharging);
        }
        else
        {
            _policy.RecordOutcome(lifecycleKey, rfTarget, nowUtc, TelemetryProbeOutcome.BusyContention);
        }

        if (!cached.LastBatteryPercent.HasValue) return null;

        return BuildDirectDeviceInfo(cached, connType, connLabel, isOnline: true, nowUtc);
    }

    private static DeviceInfo BuildDirectDeviceInfo(
        CachedDirectDevice cached,
        ConnectionType connType,
        string connLabel,
        bool isOnline,
        DateTime nowUtc)
    {
        var directVariant = HardwareIdentityCatalog.ResolveLogitech(cached.DevicePid, cached.ExtendedModel, cached.Name);
        bool isCharging = isOnline && cached.LastIsCharging;

        return new DeviceInfo
        {
            Id = $"logi:usb:{cached.Name.ToLowerInvariant().Replace(' ', '_')}",
            Name = cached.Name,
            Brand = "Logitech",
            Category = cached.Category,
            State = !isOnline
                ? DeviceConnectionState.Inactive
                : isCharging
                    ? DeviceConnectionState.Charging
                    : DeviceConnectionState.Connected,
            BatteryPercent = cached.LastBatteryPercent,
            IsCharging = isCharging,
            ConnectionType = connType,
            ConnectionLabel = connLabel,
            IconKey = DeviceIconResolver.ResolveIconKey(cached.Name, "Logitech", cached.Category, cached.DevicePid, cached.ExtendedModel),
            ColorName = directVariant?.ColorName,
            HardwareModelCode = directVariant?.ModelCode,
            StatusDetail = isOnline && cached.LastIsFull ? "Fully Charged" : null,
            SortPriority = 10,
            LastUpdated = nowUtc
        };
    }

    private static void RememberLogitechIdentity(ushort? pid, byte? extModel, string? signature, string deviceName)
    {
        if (!pid.HasValue) return;
        var variant = HardwareIdentityCatalog.ResolveLogitech(pid, extModel, deviceName);
        string pidKey = $"logi:pid:{pid.Value:x4}";
        string primaryKey = !string.IsNullOrWhiteSpace(signature)
            ? $"logi:{signature.ToLowerInvariant()}"
            : pidKey;

        DeviceIdentityStore.Instance.Remember(
            primaryKey,
            new DeviceIdentityStore.PersistedDeviceIdentity
            {
                VendorId = LogitechVid,
                ProductId = pid,
                LogiExtendedModel = extModel,
                ColorName = variant?.ColorName,
                ModelCode = variant?.ModelCode
            },
            secondaryKey: pidKey);
    }

    private static string? QueryDeviceName(IntPtr handle, byte devIdx, CachedSlotDevice? cache)
    {
        byte featIdx;
        if (cache?.DeviceNameFeatureIdx is byte cachedIdx && cachedIdx > 0)
        {
            featIdx = cachedIdx;
        }
        else
        {
            var feat = HidppRequest(handle, devIdx, 0x00, (byte)(0x00 | SwId), 0x00, 0x05, 0x00);
            if (IsHidppError(feat) || feat![4] == 0) return null;
            featIdx = feat[4];
            if (cache != null) cache.DeviceNameFeatureIdx = featIdx;
        }

        var lenResp = HidppRequest(handle, devIdx, featIdx, (byte)(0x00 | SwId), 0, 0, 0);
        if (IsHidppError(lenResp)) return null;

        int len = Math.Clamp((int)lenResp![4], 0, 64);
        if (len == 0) return null;

        var sb = new StringBuilder(len);
        for (int offset = 0; offset < len; offset += 16)
        {
            var chunk = HidppRequest(handle, devIdx, featIdx, (byte)(0x10 | SwId), (byte)offset, 0, 0);
            if (IsHidppError(chunk)) return null; // Never return a truncated/empty name on partial failure!
            int take = Math.Min(16, len - offset);
            sb.Append(Encoding.ASCII.GetString(chunk!, 4, take));
        }

        string name = sb.ToString().Trim('\0', ' ');
        return IsValidDeviceName(name) ? name : null;
    }

    private static DeviceCategory? QueryDeviceCategory(IntPtr handle, byte devIdx, CachedSlotDevice? cache)
    {
        byte featIdx;
        if (cache?.DeviceNameFeatureIdx is byte cachedIdx && cachedIdx > 0)
        {
            featIdx = cachedIdx;
        }
        else
        {
            var feat = HidppRequest(handle, devIdx, 0x00, (byte)(0x00 | SwId), 0x00, 0x05, 0x00);
            if (IsHidppError(feat) || feat![4] == 0) return null;
            featIdx = feat[4];
            if (cache != null) cache.DeviceNameFeatureIdx = featIdx;
        }

        var typeResp = HidppRequest(handle, devIdx, featIdx, (byte)(0x20 | SwId), 0, 0, 0);
        if (IsHidppError(typeResp)) return null;

        return typeResp![4] switch
        {
            0 => DeviceCategory.Keyboard,
            1 => DeviceCategory.Keyboard, // Remote/Numpad
            2 => DeviceCategory.Keyboard, // Numpad
            3 => DeviceCategory.Mouse,
            4 => DeviceCategory.Mouse,    // Touchpad
            5 => DeviceCategory.Mouse,    // Trackball
            6 => DeviceCategory.Gamepad,
            8 => DeviceCategory.Headphones,
            _ => null
        };
    }

    private static (int? percent, bool isCharging, bool isFull) QueryBatteryWithCachedIndex(IntPtr handle, byte devIdx, CachedSlotDevice cache)
    {
        if (cache.UnifiedBatteryFeatureIdx is byte uIdx && uIdx > 0)
        {
            var resp = HidppRequest(handle, devIdx, uIdx, (byte)(0x10 | SwId), 0, 0, 0, timeoutMs: 220);
            if (!IsHidppError(resp))
            {
                return ParseUnifiedBattery(resp!);
            }
        }

        if (cache.LegacyBatteryFeatureIdx is byte lIdx && lIdx > 0)
        {
            var resp = HidppRequest(handle, devIdx, lIdx, (byte)(0x00 | SwId), 0, 0, 0, timeoutMs: 220);
            if (!IsHidppError(resp))
            {
                return ParseLegacyBattery(resp!);
            }
        }

        return (null, false, false);
    }

    private static (int? percent, bool isCharging, bool isFull) QueryBattery(IntPtr handle, byte devIdx, CachedSlotDevice cache)
    {
        // 1. Unified Battery (Feature 0x1004) - standard on MX Master 4, MX Master 3S, Bolt devices
        var unifiedFeat = HidppRequest(handle, devIdx, 0x00, (byte)(0x00 | SwId), 0x10, 0x04, 0x00);
        if (!IsHidppError(unifiedFeat) && unifiedFeat![4] > 0)
        {
            cache.UnifiedBatteryFeatureIdx = unifiedFeat[4];
            var resp = HidppRequest(handle, devIdx, unifiedFeat[4], (byte)(0x10 | SwId), 0, 0, 0);
            if (!IsHidppError(resp))
            {
                return ParseUnifiedBattery(resp!);
            }
        }

        // 2. Legacy Battery Status (Feature 0x1000)
        var legacyFeat = HidppRequest(handle, devIdx, 0x00, (byte)(0x00 | SwId), 0x10, 0x00, 0x00);
        if (!IsHidppError(legacyFeat) && legacyFeat![4] > 0)
        {
            cache.LegacyBatteryFeatureIdx = legacyFeat[4];
            var resp = HidppRequest(handle, devIdx, legacyFeat[4], (byte)(0x00 | SwId), 0, 0, 0);
            if (!IsHidppError(resp))
            {
                return ParseLegacyBattery(resp!);
            }
        }

        return (null, false, false);
    }

    private static (int? percent, bool isCharging, bool isFull) QueryBatteryDirect(IntPtr handle, CachedDirectDevice cache)
    {
        if (cache.UnifiedBatteryFeatureIdx is byte uIdx && uIdx > 0)
        {
            var resp = HidppRequest(handle, 0xFF, uIdx, (byte)(0x10 | SwId), 0, 0, 0);
            if (!IsHidppError(resp)) return ParseUnifiedBattery(resp!);
        }

        var unifiedFeat = HidppRequest(handle, 0xFF, 0x00, (byte)(0x00 | SwId), 0x10, 0x04, 0x00);
        if (!IsHidppError(unifiedFeat) && unifiedFeat![4] > 0)
        {
            cache.UnifiedBatteryFeatureIdx = unifiedFeat[4];
            var resp = HidppRequest(handle, 0xFF, unifiedFeat[4], (byte)(0x10 | SwId), 0, 0, 0);
            if (!IsHidppError(resp)) return ParseUnifiedBattery(resp!);
        }

        var legacyFeat = HidppRequest(handle, 0xFF, 0x00, (byte)(0x00 | SwId), 0x10, 0x00, 0x00);
        if (!IsHidppError(legacyFeat) && legacyFeat![4] > 0)
        {
            cache.LegacyBatteryFeatureIdx = legacyFeat[4];
            var resp = HidppRequest(handle, 0xFF, legacyFeat[4], (byte)(0x00 | SwId), 0, 0, 0);
            if (!IsHidppError(resp)) return ParseLegacyBattery(resp!);
        }

        return (null, false, false);
    }

    private static (int? percent, bool isCharging, bool isFull) ParseUnifiedBattery(byte[] resp)
    {
        int pct = Math.Clamp((int)resp[4], 0, 100);
        byte status = resp[6];
        // 0x00=Discharging, 0x01=Charging, 0x02=ChargingFinal, 0x03=ChargeComplete, 0x04=SlowCharge
        bool charging = status is 0x01 or 0x02 or 0x03 or 0x04;
        bool full = status == 0x03;
        return (pct, charging, full);
    }

    private static (int? percent, bool isCharging, bool isFull) ParseLegacyBattery(byte[] resp)
    {
        int pct = Math.Clamp((int)resp[4], 0, 100);
        byte status = resp[6];
        bool charging = status is 0x01 or 0x02 or 0x03 or 0x04;
        return (pct, charging, status == 0x03);
    }

    /// <summary>
    /// Reads Logi Bolt receiver register 0xB5 via Short (0x10) request -> Long (0x11) reply:
    ///   - Sub-register 0x50 + slot: pairing info (device kind, bit 6 link-down flag, WPID, 4-byte serial)
    ///   - Sub-register 0x60 + slot (part 0x01..): exact paired device name (skipped once resolved for the same serial!)
    /// </summary>
    private static ReceiverPairingInfo? TryReadBoltPairingInfo(
        IntPtr shortHandle,
        IntPtr longHandle,
        byte slot,
        string? existingResolvedSignature = null)
    {
        byte pairSubReg = (byte)(0x50 + slot);
        var (infoResp, infoErr) = QueryReceiverLongRegister(shortHandle, longHandle, 0xB5, pairSubReg, 0x00);

        if (infoErr == 0x08) // Invalid parameter -> slot is empty/unpaired
            return new ReceiverPairingInfo(null, null, null, null, IsSlotOccupied: false, IsLinkOnline: false);

        if (infoResp == null)
            return null; // Transient I/O issue — do not assume unpaired

        // Bolt 0xB5 (0x50 + slot) byte 5:
        //   bits 0..3 = device_type (1=keyboard, 2=mouse, 3=numpad, 4=presenter, 8=trackball, 9=touchpad)
        //   bit 6 (0x40) = LINK_NOT_ESTABLISHED (0 = encrypted radio link active, 1 = link disconnected/asleep)
        byte kindCode = (byte)(infoResp[5] & 0x0F);
        bool isLinkOnline = (infoResp[5] & 0x40) == 0;
        DeviceCategory? category = kindCode switch
        {
            0x01 or 0x03 => DeviceCategory.Keyboard,
            0x02 or 0x04 or 0x08 or 0x09 => DeviceCategory.Mouse,
            _ => null
        };

        ushort wpid = (ushort)(infoResp[6] | (infoResp[7] << 8));
        string signature = $"{wpid:X4}:{infoResp[8]:X2}{infoResp[9]:X2}{infoResp[10]:X2}{infoResp[11]:X2}";

        // Skip multi-packet 0x60 + slot ASCII name reads when we already resolved the name for this exact serial
        if (!string.IsNullOrEmpty(existingResolvedSignature)
            && string.Equals(existingResolvedSignature, signature, StringComparison.OrdinalIgnoreCase))
        {
            return new ReceiverPairingInfo(null, category, signature, wpid != 0 ? wpid : null, IsSlotOccupied: true, IsLinkOnline: isLinkOnline);
        }

        // Read paired device name from sub-register 0x60 + slot (part 1, and part 2 if longer than 13 bytes)
        byte nameSubReg = (byte)(0x60 + slot);
        string? name = null;
        var (namePart1, _) = QueryReceiverLongRegister(shortHandle, longHandle, 0xB5, nameSubReg, 0x01);
        if (namePart1 != null && namePart1[5] == 0x01)
        {
            int totalLen = Math.Clamp((int)namePart1[6], 0, 50);
            if (totalLen > 0)
            {
                var sb = new StringBuilder(totalLen);
                int firstTake = Math.Min(13, totalLen);
                sb.Append(Encoding.ASCII.GetString(namePart1, 7, firstTake));

                for (byte part = 2; sb.Length < totalLen && part <= 4; part++)
                {
                    var (nextPart, _) = QueryReceiverLongRegister(shortHandle, longHandle, 0xB5, nameSubReg, part);
                    if (nextPart == null || nextPart[5] != part) break;
                    int take = Math.Min(14, totalLen - sb.Length);
                    sb.Append(Encoding.ASCII.GetString(nextPart, 6, take));
                }

                string parsed = sb.ToString().Trim('\0', ' ');
                if (IsValidDeviceName(parsed))
                {
                    name = parsed;
                    category ??= GuessCategory(parsed);
                }
            }
        }

        return new ReceiverPairingInfo(name, category, signature, wpid != 0 ? wpid : null, IsSlotOccupied: true, IsLinkOnline: isLinkOnline);
    }

    /// <summary>
    /// Reads Logi Unifying receiver register 0xB5 via Short (0x10) request -> Long (0x11) reply.
    /// </summary>
    private static ReceiverPairingInfo? TryReadUnifyingPairingInfo(IntPtr shortHandle, IntPtr longHandle, byte slot)
    {
        byte nameSubReg = (byte)(0x40 + slot - 1);
        var (nameResp, err) = QueryReceiverLongRegister(shortHandle, longHandle, 0xB5, nameSubReg, 0x00);

        if (err == 0x08)
            return new ReceiverPairingInfo(null, null, null, null, IsSlotOccupied: false);

        if (nameResp == null)
            return null;

        int len = Math.Clamp((int)nameResp[5], 0, 14);
        string? name = len > 0 ? Encoding.ASCII.GetString(nameResp, 6, len).Trim('\0', ' ') : null;
        if (!IsValidDeviceName(name)) name = null;

        DeviceCategory? category = name != null ? GuessCategory(name) : null;
        return new ReceiverPairingInfo(name, category, null, null, IsSlotOccupied: true);
    }

    /// <summary>
    /// Reads HID++ 2.0 Feature 0x0003 (DeviceInfo) once to get exact hardware PID &amp; extendedModel color variant.
    /// </summary>
    private static (ushort? pid, byte? extModel) QueryDeviceIdentity(IntPtr handle, byte devIdx)
    {
        var feat = HidppRequest(handle, devIdx, 0x00, (byte)(0x00 | SwId), 0x00, 0x03, 0x00, timeoutMs: 200);
        if (IsHidppError(feat) || feat![4] == 0) return (null, null);

        var info = HidppRequest(handle, devIdx, feat[4], (byte)(0x00 | SwId), 0, 0, 0, timeoutMs: 200);
        if (IsHidppError(info) || info!.Length < 18) return (null, null);

        ushort pid = (ushort)((info[11] << 8) | info[12]);
        byte extModel = info[17];
        return (pid != 0 ? pid : null, extModel);
    }

    private static (byte[]? longResp, byte? errorCode) QueryReceiverLongRegister(
        IntPtr shortHandle,
        IntPtr longHandle,
        byte register,
        byte p0,
        byte p1)
    {
        NativeHid.DrainInput(shortHandle, 7, 4);
        NativeHid.DrainInput(longHandle, 20, 4);

        byte[] req = new byte[7];
        req[0] = 0x10; // Short report
        req[1] = 0xFF; // Receiver itself
        req[2] = 0x83; // GET_LONG_REGISTER
        req[3] = register;
        req[4] = p0;
        req[5] = p1;

        if (!NativeHid.WriteOverlapped(shortHandle, req, 150))
            return (null, null);

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 110)
        {
            var resp = NativeHid.ReadOverlapped(longHandle, 20, 45);
            if (resp != null)
            {
                if (resp[0] == 0x11 && resp[1] == 0xFF && resp[2] == 0x83 && resp[3] == register && resp[4] == p0)
                    return (resp, null);
            }
            else
            {
                // Check short channel for receiver 0x8F error (e.g. 0x08 = invalid parameter / empty slot)
                var err = NativeHid.ReadOverlapped(shortHandle, 7, 25);
                if (err != null && err[0] == 0x10 && err[1] == 0xFF && err[2] == 0x8F && err[3] == 0x83 && err[4] == register)
                    return (null, err[5]);
                break;
            }
        }

        return (null, null);
    }

    private static byte[]? HidppRequest(
        IntPtr handle,
        byte devIdx,
        byte featIdx,
        byte funcAndSw,
        byte p0,
        byte p1,
        byte p2,
        int timeoutMs = 250)
    {
        // Non-blocking flush of any diverted wheel/gesture/companion-app packets queued in hid.dll's
        // 32-report ring buffer so our incoming response can never be dropped by a full buffer.
        NativeHid.DrainInput(handle, 20, 16);

        byte[] req = new byte[20];
        req[0] = 0x11;
        req[1] = devIdx;
        req[2] = featIdx;
        req[3] = funcAndSw;
        req[4] = p0;
        req[5] = p1;
        req[6] = p2;

        if (!NativeHid.WriteOverlapped(handle, req, 200)) return null;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            int remaining = Math.Max(40, timeoutMs - (int)sw.ElapsedMilliseconds);
            var resp = NativeHid.ReadOverlapped(handle, 20, remaining);
            if (resp == null) return null;

            if ((resp[0] == 0x11 || resp[0] == 0x10) && resp[1] == devIdx)
            {
                // Exact match on feature index + function/software ID prevents Logi Options+ crosstalk
                if (resp[2] == featIdx && resp[3] == funcAndSw)
                    return resp;

                // Match HID++ 2.0 (0xFF) or HID++ 1.0 (0x8F) error only if it belongs to OUR request
                if ((resp[2] == 0xFF || resp[2] == 0x8F) && resp[3] == featIdx && resp[4] == funcAndSw)
                    return resp;
            }
        }
        return null;
    }

    private static bool IsHidppError(byte[]? resp) =>
        resp == null || resp.Length < 5 || resp[2] == 0xFF || resp[2] == 0x8F;

    /// <summary>
    /// Returns true if a HID++ 2.0 ping response proves the wireless peripheral itself is awake over radio.
    /// A 20-byte HID++ 2.0 protocol error (<c>0x11 &lt;slot&gt; 0xFF</c>, e.g. ERR_BUSY) originates from the
    /// peripheral itself (unlike receiver-generated 7-byte <c>0x10 &lt;slot&gt; 0x8F</c> radio-unreachable errors).
    /// </summary>
    private static bool IsHidppPingAlive(byte[]? resp, byte devIdx) =>
        !IsHidppError(resp)
        || (resp is { Length: >= 5 } && resp[0] == 0x11 && resp[1] == devIdx && resp[2] == 0xFF);

    private static bool IsValidDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name.Trim();
        if (trimmed.Length < 2) return false;
        if (trimmed.StartsWith("Logitech Device", StringComparison.OrdinalIgnoreCase)) return false;
        return trimmed.Any(char.IsLetterOrDigit);
    }

    private static HidDeviceDescriptor? FindMatchingShortInterface(HidDeviceDescriptor longIface, List<HidDeviceDescriptor> shortInterfaces)
    {
        string targetKey = NormalizeReceiverGroupKey(longIface.DevicePath);
        var exact = shortInterfaces.FirstOrDefault(s =>
            NormalizeReceiverGroupKey(s.DevicePath).Equals(targetKey, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        return shortInterfaces.FirstOrDefault(s => s.ProductId == longIface.ProductId);
    }

    private static string NormalizeReceiverGroupKey(string devicePath)
    {
        // Pairs \\?\hid#vid_046d&pid_c548&mi_02&col01#a&30f65d33&0&0000#{...}
        // with  \\?\hid#vid_046d&pid_c548&mi_02&col02#a&30f65d33&0&0001#{...}
        string[] parts = devicePath.Split('#');
        if (parts.Length < 3) return devicePath.ToLowerInvariant();

        string hwId = Regex.Replace(parts[1], @"&col\d+", "", RegexOptions.IgnoreCase);
        string inst = Regex.Replace(parts[2], @"&\d{4}$", "", RegexOptions.IgnoreCase);
        return $"{hwId}#{inst}".ToLowerInvariant();
    }

    private static DeviceCategory GuessCategory(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("key") || lower.Contains("craft") || lower.Contains("ergo k") || lower.Contains("g915") || lower.Contains("g715"))
            return DeviceCategory.Keyboard;
        if (lower.Contains("headset") || lower.Contains("zone") || lower.Contains("pro x") || lower.Contains("g733"))
            return DeviceCategory.Headphones;
        return DeviceCategory.Mouse;
    }

    public void Dispose() { }
}
