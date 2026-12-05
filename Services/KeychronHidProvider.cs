using System.Collections.Concurrent;
using System.Text;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Monitors Keychron wireless keyboards and Ultra-Link 8K receivers (VID 0x3434, e.g., PID 0xD028):
///  - Uses Ultra-Link 8K MI_04 (Usage Page 0xFFC1) Report 0xB5/0x03 -> 0xB6/0x03 for instantaneous
///    paired-device identification (e.g., PID 0x12B0 = Keychron Q11 Ultra 8K) and live Connected/Inactive state
///    without colliding with Keychron Launcher on 0xFF60.
///  - When connected, also checks Keychron's 0xA4 Raw HID battery command (for battery-enabled firmware)
///    and 0xB3/0x06 on MI_04 (for Keychron wireless mice paired to Ultra-Link 8K).
/// </summary>
public sealed class KeychronHidProvider : IDeviceProvider
{
    private const ushort KeychronVid = 0x3434;
    private const ushort UltraLink8kPid = 0xD028;

    private const byte ReportIdInfoCmd = 0xB5;
    private const byte ReportIdInfoResp = 0xB6;
    private const byte CmdRecvState = 0x03;

    private const byte ReportIdMouseCmd = 0xB3;
    private const byte ReportIdMouseResp = 0xB4;
    private const byte CmdMouseStatus = 0x06;

    private sealed record PairedSlotInfo(ushort VendorId, ushort ProductId, bool IsConnected);
    private sealed record KeychronModelMeta(string Name, DeviceCategory Category);

    private static readonly Dictionary<ushort, KeychronModelMeta> KnownModels = new()
    {
        [0x12B0] = new("Keychron Q11 Ultra 8K", DeviceCategory.Keyboard),
        [0xD048] = new("Keychron M5", DeviceCategory.Mouse),
        [0xD049] = new("Keychron M6 8K", DeviceCategory.Mouse),
    };

    private readonly ConcurrentDictionary<ushort, int> _lastKnownBattery = new();
    private readonly ConcurrentDictionary<ushort, bool> _rawHidBatteryUnsupported = new();

    public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DeviceInfo>>(() => PollInternal(cancellationToken), cancellationToken);
    }

    private List<DeviceInfo> PollInternal(CancellationToken ct)
    {
        var results = new List<DeviceInfo>();
        var hidDevices = NativeHid.EnumerateDevices(KeychronVid);

        var activePids = new HashSet<ushort>(hidDevices.Select(d => d.ProductId));
        foreach (var pid in _lastKnownBattery.Keys.ToList())
        {
            if (!activePids.Contains(pid)) _lastKnownBattery.TryRemove(pid, out _);
        }
        foreach (var pid in _rawHidBatteryUnsupported.Keys.ToList())
        {
            if (!activePids.Contains(pid)) _rawHidBatteryUnsupported.TryRemove(pid, out _);
        }

        // 1. Keychron Ultra-Link 8K Receiver(s) via MI_04 (Usage Page 0xFFC1) for instantaneous state detection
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

            var slots = QueryUltraLinkPairedSlots(ffc1);
            if (slots.Count == 0) continue;

            handledReceiverPids.Add(ffc1.ProductId);

            // Matching Raw HID endpoint (0xFF60) on the same receiver, if present (for optional 0xA4 battery query)
            var rawHidSibling = hidDevices.FirstOrDefault(d =>
                d.ProductId == ffc1.ProductId && d.UsagePage == 0xFF60 && d.Usage == 0x0061);

            foreach (var slot in slots)
            {
                if (ct.IsCancellationRequested) break;

                var meta = ResolvePairedModel(slot.ProductId, ffc1);
                int? batteryPct = null;
                bool isCharging = false;
                string? detail = null;

                if (slot.IsConnected)
                {
                    if (meta.Category == DeviceCategory.Mouse)
                    {
                        var (pct, chg) = QueryMouseBatteryOverFfc1(ffc1);
                        batteryPct = pct;
                        isCharging = chg;
                    }
                    else if (rawHidSibling != null && !_rawHidBatteryUnsupported.ContainsKey(slot.ProductId))
                    {
                        var (supported, pct, chg) = TryQueryRawHidBattery0xA4(rawHidSibling);
                        if (supported)
                        {
                            batteryPct = pct;
                            isCharging = chg;
                        }
                        else
                        {
                            // Avoid sending unsupported 0xA4 on every 5-second tick while keeping 0xFF60 untouched for Launcher
                            _rawHidBatteryUnsupported[slot.ProductId] = true;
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
                    LastUpdated = DateTime.UtcNow
                });
            }
        }

        // 2. Any other Keychron Raw HID (0xFF60) devices (e.g. wired USB-C Q11 Ultra or older Keychron Link dongles)
        var rawHidEndpoints = hidDevices
            .Where(d => d.UsagePage == 0xFF60 && d.Usage == 0x0061 && !handledReceiverPids.Contains(d.ProductId))
            .GroupBy(d => d.ProductId)
            .Select(g => g.First())
            .ToList();

        foreach (var endpoint in rawHidEndpoints)
        {
            if (ct.IsCancellationRequested) break;

            bool isUltraLink = endpoint.ProductId == UltraLink8kPid
                               || endpoint.Product.Contains("Ultra-Link", StringComparison.OrdinalIgnoreCase)
                               || endpoint.Product.Contains("Link", StringComparison.OrdinalIgnoreCase);

            var meta = ResolvePairedModel(endpoint.ProductId, endpoint);
            var connType = isUltraLink ? ConnectionType.KeychronUltraLink : ConnectionType.UsbWired;
            string connLabel = isUltraLink ? "Keychron Ultra-Link 8K" : "USB-C Wired";

            var (online, batteryPct, isCharging, detail) = QueryKeychronRawHidFallback(endpoint);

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
                LastUpdated = DateTime.UtcNow
            });
        }

        return results;
    }

    private static List<PairedSlotInfo> QueryUltraLinkPairedSlots(HidDeviceDescriptor ffc1)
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

    private static (int? percent, bool isCharging) QueryMouseBatteryOverFfc1(HidDeviceDescriptor ffc1)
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

    private static (bool supported, int? percent, bool isCharging) TryQueryRawHidBattery0xA4(HidDeviceDescriptor rawHid)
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

    private static (bool online, int? batteryPercent, bool isCharging, string? detail) QueryKeychronRawHidFallback(HidDeviceDescriptor desc)
    {
        int pktLen = Math.Max(33, (int)desc.OutputReportByteLength);
        IntPtr handle = NativeHid.OpenForReadWrite(desc.DevicePath);
        if (handle == NativeHid.InvalidHandle) return (false, null, false, null);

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

            if (!online) return (false, null, false, null);

            var batResp = SendRecvRawHid(handle, pktLen, new byte[] { 0x00, 0xA4 }, 200);
            if (batResp != null && batResp[1] == 0xA4 && batResp[2] <= 100)
            {
                return (true, batResp[2], batResp[5] is 1 or 2, null);
            }

            return (true, null, false, "Connected — stock firmware omits battery % over USB/2.4 GHz");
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
