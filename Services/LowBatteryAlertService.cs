using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

public enum LowBatteryAlertSeverity
{
    Gentle,
    Critical,
    FullCharge
}

public sealed record LowBatteryAlert(
    DeviceInfo Device,
    int BatteryPercent,
    LowBatteryAlertSeverity Severity,
    DateTime TimestampUtc,
    int? ThresholdPercent = null,
    int? CooldownMinutes = null);

/// <summary>
/// Evaluates connected devices and emits throttled battery notices:
///  - Gentle low-battery warning (default &lt; 25%, every 60 min).
///  - Stronger critical low-battery warning (default &lt; 10%, every 15 min) with immediate escalation.
///  - Full-charge / target-charge notice (default &gt;= 100%, once per charging session, no startup spam).
///  - Supports fullscreen / Do Not Disturb suppression without losing pending notices.
/// </summary>
public sealed class LowBatteryAlertService
{
    public const int GentleThresholdPercent = AppSettings.DefaultGentleThresholdPercent;
    public const int CriticalThresholdPercent = AppSettings.DefaultCriticalThresholdPercent;
    public const int RecoveryResetMarginPercent = 3;

    public static readonly TimeSpan GentleCooldown = TimeSpan.FromMinutes(AppSettings.DefaultGentleCooldownMinutes);
    public static readonly TimeSpan CriticalCooldown = TimeSpan.FromMinutes(AppSettings.DefaultCriticalCooldownMinutes);

    private sealed class DeviceAlertState
    {
        public LowBatteryAlertSeverity LastSeverity { get; set; }
        public DateTime LastNotifiedUtc { get; set; }
    }

    private sealed class ChargeSessionState
    {
        public bool WasEverObserved { get; set; }
        public bool ArmedForFullCharge { get; set; }
        public bool NotifiedThisSession { get; set; }
    }

    private readonly Dictionary<string, DeviceAlertState> _lowStateByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChargeSessionState> _chargeStateByKey = new(StringComparer.OrdinalIgnoreCase);

    public bool LowBatteryNoticesEnabled { get; private set; } = true;
    public int ActiveGentleThresholdPercent { get; private set; } = GentleThresholdPercent;
    public int ActiveCriticalThresholdPercent { get; private set; } = CriticalThresholdPercent;
    public TimeSpan ActiveGentleCooldown { get; private set; } = GentleCooldown;
    public TimeSpan ActiveCriticalCooldown { get; private set; } = CriticalCooldown;
    public bool FullChargeNoticesEnabled { get; private set; } = true;
    public int ActiveFullChargeTargetPercent { get; private set; } = AppSettings.DefaultFullChargeTargetPercent;

    public void ApplySettings(AppSettings settings)
    {
        var normalized = settings.Clone().Normalize();
        LowBatteryNoticesEnabled = normalized.LowBatteryNoticesEnabled;
        ActiveGentleThresholdPercent = normalized.GentleThresholdPercent;
        ActiveCriticalThresholdPercent = normalized.CriticalThresholdPercent;
        ActiveGentleCooldown = TimeSpan.FromMinutes(normalized.GentleCooldownMinutes);
        ActiveCriticalCooldown = TimeSpan.FromMinutes(normalized.CriticalCooldownMinutes);
        FullChargeNoticesEnabled = normalized.FullChargeNoticesEnabled;
        ActiveFullChargeTargetPercent = normalized.FullChargeTargetPercent;
    }

    public IReadOnlyList<LowBatteryAlert> Evaluate(
        IEnumerable<DeviceInfo> devices,
        DateTime? utcNow = null,
        bool suppressDueToFullscreenOrDnd = false)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        var alerts = new List<LowBatteryAlert>();

        int gentleThreshold = ActiveGentleThresholdPercent;
        int criticalThreshold = ActiveCriticalThresholdPercent;
        int recoveryReset = Math.Min(100, gentleThreshold + RecoveryResetMarginPercent);
        int fullChargeTarget = ActiveFullChargeTargetPercent;

        foreach (var device in devices)
        {
            // Never generate notices for devices that do not expose a battery percentage (e.g. Keychron Q11 over 2.4 GHz)
            if (!device.HasBatteryReading || !device.BatteryPercent.HasValue)
                continue;

            int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);

            // Never generate notices for disconnected / inactive devices; re-arm full-charge tracking for next plug-in
            if (device.State == DeviceConnectionState.Inactive)
            {
                if (_chargeStateByKey.Count > 0)
                {
                    string inactiveKey = DeviceMonitorService.CanonicalDeviceKey(device);
                    if (_chargeStateByKey.TryGetValue(inactiveKey, out var inactiveCharge))
                    {
                        inactiveCharge.ArmedForFullCharge = true;
                        inactiveCharge.NotifiedThisSession = false;
                    }
                }
                continue;
            }

            // Charging path: reset low-battery cooldown and evaluate full-charge / target-charge notice
            if (device.IsChargingState)
            {
                string key = DeviceMonitorService.CanonicalDeviceKey(device);
                if (_lowStateByKey.Count > 0)
                {
                    _lowStateByKey.Remove(key);
                }

                if (!_chargeStateByKey.TryGetValue(key, out var chargeState))
                {
                    chargeState = new ChargeSessionState();
                    _chargeStateByKey[key] = chargeState;
                }

                if (pct < fullChargeTarget)
                {
                    chargeState.WasEverObserved = true;
                    chargeState.ArmedForFullCharge = true;
                    if (pct <= fullChargeTarget - RecoveryResetMarginPercent)
                    {
                        chargeState.NotifiedThisSession = false;
                    }
                }
                else // pct >= fullChargeTarget while charging
                {
                    if (!chargeState.WasEverObserved)
                    {
                        // Device was already sitting plugged in at >= target when monitoring began: avoid startup spam
                        chargeState.WasEverObserved = true;
                        chargeState.ArmedForFullCharge = false;
                        chargeState.NotifiedThisSession = true;
                    }
                    else if (FullChargeNoticesEnabled && chargeState.ArmedForFullCharge && !chargeState.NotifiedThisSession)
                    {
                        if (!suppressDueToFullscreenOrDnd)
                        {
                            chargeState.NotifiedThisSession = true;
                            chargeState.ArmedForFullCharge = false;
                            alerts.Add(new LowBatteryAlert(
                                device,
                                pct,
                                LowBatteryAlertSeverity.FullCharge,
                                now,
                                ThresholdPercent: fullChargeTarget,
                                CooldownMinutes: null));
                        }
                    }
                }

                continue;
            }

            // Discharging connected device: re-arm full-charge tracking so the next plug-in will notify
            if (_chargeStateByKey.Count > 0 || FullChargeNoticesEnabled)
            {
                string chargeKey = DeviceMonitorService.CanonicalDeviceKey(device);
                if (!_chargeStateByKey.TryGetValue(chargeKey, out var dischargeState))
                {
                    dischargeState = new ChargeSessionState();
                    _chargeStateByKey[chargeKey] = dischargeState;
                }
                dischargeState.WasEverObserved = true;
                dischargeState.ArmedForFullCharge = true;
                dischargeState.NotifiedThisSession = false;
            }

            // Fast path: healthy battery with no prior alert state avoids extra work
            if (pct >= gentleThreshold)
            {
                if (pct >= recoveryReset && _lowStateByKey.Count > 0)
                {
                    _lowStateByKey.Remove(DeviceMonitorService.CanonicalDeviceKey(device));
                }
                continue;
            }

            if (!LowBatteryNoticesEnabled || suppressDueToFullscreenOrDnd)
            {
                continue;
            }

            string lowKey = DeviceMonitorService.CanonicalDeviceKey(device);

            var severity = pct < criticalThreshold
                ? LowBatteryAlertSeverity.Critical
                : LowBatteryAlertSeverity.Gentle;

            if (ShouldNotifyLow(lowKey, severity, now))
            {
                _lowStateByKey[lowKey] = new DeviceAlertState
                {
                    LastSeverity = severity,
                    LastNotifiedUtc = now
                };
                alerts.Add(new LowBatteryAlert(
                    device,
                    pct,
                    severity,
                    now,
                    ThresholdPercent: severity == LowBatteryAlertSeverity.Critical ? criticalThreshold : gentleThreshold,
                    CooldownMinutes: severity == LowBatteryAlertSeverity.Critical
                        ? (int)Math.Round(ActiveCriticalCooldown.TotalMinutes)
                        : (int)Math.Round(ActiveGentleCooldown.TotalMinutes)));
            }
        }

        return alerts;
    }

    private bool ShouldNotifyLow(string key, LowBatteryAlertSeverity targetSeverity, DateTime nowUtc)
    {
        if (!_lowStateByKey.TryGetValue(key, out var existing))
            return true;

        // Escalate immediately when a device crosses from Gentle down into Critical
        if (targetSeverity == LowBatteryAlertSeverity.Critical && existing.LastSeverity == LowBatteryAlertSeverity.Gentle)
            return true;

        TimeSpan elapsed = nowUtc - existing.LastNotifiedUtc;
        TimeSpan requiredCooldown = targetSeverity == LowBatteryAlertSeverity.Critical
            ? ActiveCriticalCooldown
            : ActiveGentleCooldown;

        return elapsed >= requiredCooldown;
    }

    public void Reset()
    {
        _lowStateByKey.Clear();
        _chargeStateByKey.Clear();
    }
}
