using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

public enum LowBatteryAlertSeverity
{
    Gentle,
    Critical
}

public sealed record LowBatteryAlert(
    DeviceInfo Device,
    int BatteryPercent,
    LowBatteryAlertSeverity Severity,
    DateTime TimestampUtc);

/// <summary>
/// Evaluates connected devices and emits throttled low-battery notices:
///  - Gentle warning once per hour when a connected device is under 25% battery.
///  - Stronger critical warning once per 15 minutes when a connected device is under 10% battery.
///  - Never notifies for disconnected/inactive devices, charging devices, or devices that do not report battery %.
/// </summary>
public sealed class LowBatteryAlertService
{
    public const int GentleThresholdPercent = 25;
    public const int CriticalThresholdPercent = 10;
    public const int RecoveryResetPercent = 28;

    public static readonly TimeSpan GentleCooldown = TimeSpan.FromHours(1);
    public static readonly TimeSpan CriticalCooldown = TimeSpan.FromMinutes(15);

    private sealed class DeviceAlertState
    {
        public LowBatteryAlertSeverity LastSeverity { get; set; }
        public DateTime LastNotifiedUtc { get; set; }
    }

    private readonly Dictionary<string, DeviceAlertState> _stateByKey = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<LowBatteryAlert> Evaluate(IEnumerable<DeviceInfo> devices, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        var alerts = new List<LowBatteryAlert>();

        foreach (var device in devices)
        {
            // Never generate notices for devices that do not expose a battery percentage (e.g. Keychron Q11 over 2.4 GHz)
            if (!device.HasBatteryReading || !device.BatteryPercent.HasValue)
                continue;

            // Never generate notices for disconnected / inactive devices
            if (device.State == DeviceConnectionState.Inactive)
                continue;

            // If actively charging, do not warn and reset cooldown so future discharge cycles warn promptly
            if (device.IsChargingState)
            {
                if (_stateByKey.Count > 0)
                    _stateByKey.Remove(DeviceMonitorService.CanonicalDeviceKey(device));
                continue;
            }

            int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);

            // Fast path: healthy battery with no prior alert state avoids key allocation completely
            if (pct >= GentleThresholdPercent)
            {
                if (pct >= RecoveryResetPercent && _stateByKey.Count > 0)
                    _stateByKey.Remove(DeviceMonitorService.CanonicalDeviceKey(device));
                continue;
            }

            string key = DeviceMonitorService.CanonicalDeviceKey(device);

            var severity = pct < CriticalThresholdPercent
                ? LowBatteryAlertSeverity.Critical
                : LowBatteryAlertSeverity.Gentle;

            if (ShouldNotify(key, severity, now))
            {
                _stateByKey[key] = new DeviceAlertState
                {
                    LastSeverity = severity,
                    LastNotifiedUtc = now
                };
                alerts.Add(new LowBatteryAlert(device, pct, severity, now));
            }
        }

        return alerts;
    }

    private bool ShouldNotify(string key, LowBatteryAlertSeverity targetSeverity, DateTime nowUtc)
    {
        if (!_stateByKey.TryGetValue(key, out var existing))
            return true;

        // Escalate immediately when a device crosses from Gentle (<25%) down into Critical (<10%)
        if (targetSeverity == LowBatteryAlertSeverity.Critical && existing.LastSeverity == LowBatteryAlertSeverity.Gentle)
            return true;

        TimeSpan elapsed = nowUtc - existing.LastNotifiedUtc;
        TimeSpan requiredCooldown = targetSeverity == LowBatteryAlertSeverity.Critical
            ? CriticalCooldown
            : GentleCooldown;

        return elapsed >= requiredCooldown;
    }

    public void Reset() => _stateByKey.Clear();
}
