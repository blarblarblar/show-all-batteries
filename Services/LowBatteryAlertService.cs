using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

public enum LowBatteryAlertSeverity
{
    Gentle,
    Critical,
    FullCharge,
    ProlongedFullCharge
}

public sealed record LowBatteryAlert(
    DeviceInfo Device,
    int BatteryPercent,
    LowBatteryAlertSeverity Severity,
    DateTime TimestampUtc,
    int? ThresholdPercent = null,
    int? CooldownMinutes = null,
    int? DwellMinutes = null);

/// <summary>
/// Evaluates connected devices and emits throttled battery notices:
///  - Gentle low-battery warning (default &lt; 25%, every 60 min).
///  - Stronger critical low-battery warning (default &lt; 10%, every 15 min) with immediate escalation.
///  - Full-charge / target-charge notice (default &gt;= 100%, once per charging session, no startup spam).
///  - Prolonged full-charge longevity nudge (default &gt;= target for 90+ continuous min, once per session unless snoozed).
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
        public DateTime? TargetReachedSinceUtc { get; set; }
        public bool ProlongedNudgeSentThisSession { get; set; }
        public DateTime? ProlongedSnoozedUntilUtc { get; set; }
        public int LastSeenGeneration { get; set; }

        public void ResetProlongedDwell()
        {
            TargetReachedSinceUtc = null;
            ProlongedNudgeSentThisSession = false;
            ProlongedSnoozedUntilUtc = null;
        }
    }

    private readonly Dictionary<string, DeviceAlertState> _lowStateByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChargeSessionState> _chargeStateByKey = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _prolongedExcludedKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _evaluateGeneration;

    public bool LowBatteryNoticesEnabled { get; private set; } = true;
    public int ActiveGentleThresholdPercent { get; private set; } = GentleThresholdPercent;
    public int ActiveCriticalThresholdPercent { get; private set; } = CriticalThresholdPercent;
    public TimeSpan ActiveGentleCooldown { get; private set; } = GentleCooldown;
    public TimeSpan ActiveCriticalCooldown { get; private set; } = CriticalCooldown;
    public bool FullChargeNoticesEnabled { get; private set; } = true;
    public int ActiveFullChargeTargetPercent { get; private set; } = AppSettings.DefaultFullChargeTargetPercent;
    public bool ProlongedChargeNudgeEnabled { get; private set; } = true;
    public TimeSpan ActiveProlongedChargeDwell { get; private set; } = TimeSpan.FromMinutes(AppSettings.DefaultProlongedChargeDwellMinutes);

    public bool IsDeviceExcludedFromProlongedNudge(string canonicalDeviceKey) =>
        !string.IsNullOrWhiteSpace(canonicalDeviceKey) && _prolongedExcludedKeys.Contains(canonicalDeviceKey.Trim());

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
        ProlongedChargeNudgeEnabled = normalized.ProlongedChargeNudgeEnabled;
        ActiveProlongedChargeDwell = TimeSpan.FromMinutes(normalized.ProlongedChargeDwellMinutes);
        _prolongedExcludedKeys = new HashSet<string>(normalized.ProlongedChargeExcludedDeviceKeys, StringComparer.OrdinalIgnoreCase);
    }

    public void SnoozeProlongedChargeNudge(DeviceInfo device, TimeSpan snoozeDuration, DateTime? utcNow = null) =>
        SnoozeProlongedChargeNudge(DeviceMonitorService.CanonicalDeviceKey(device), snoozeDuration, utcNow);

    public void SnoozeProlongedChargeNudge(string canonicalDeviceKey, TimeSpan snoozeDuration, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey))
            return;

        DateTime now = utcNow ?? DateTime.UtcNow;
        TimeSpan clampedDuration = snoozeDuration < TimeSpan.FromMinutes(1)
            ? TimeSpan.FromMinutes(1)
            : snoozeDuration;

        string key = canonicalDeviceKey.Trim();
        if (!_chargeStateByKey.TryGetValue(key, out var chargeState))
        {
            chargeState = new ChargeSessionState
            {
                WasEverObserved = true,
                ArmedForFullCharge = false,
                NotifiedThisSession = true,
                TargetReachedSinceUtc = now,
                LastSeenGeneration = _evaluateGeneration
            };
            _chargeStateByKey[key] = chargeState;
        }

        chargeState.TargetReachedSinceUtc ??= now;
        chargeState.ProlongedNudgeSentThisSession = false;
        chargeState.ProlongedSnoozedUntilUtc = now + clampedDuration;
    }

    public IReadOnlyList<LowBatteryAlert> Evaluate(
        IEnumerable<DeviceInfo> devices,
        DateTime? utcNow = null,
        bool suppressDueToFullscreenOrDnd = false)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        int gen = unchecked(++_evaluateGeneration);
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

            // Never generate notices for disconnected / inactive devices; re-arm full-charge & reset dwell for next plug-in
            if (device.State == DeviceConnectionState.Inactive)
            {
                if (_chargeStateByKey.Count > 0)
                {
                    string inactiveKey = DeviceMonitorService.CanonicalDeviceKey(device);
                    if (_chargeStateByKey.TryGetValue(inactiveKey, out var inactiveCharge))
                    {
                        inactiveCharge.LastSeenGeneration = gen;
                        inactiveCharge.ArmedForFullCharge = true;
                        inactiveCharge.NotifiedThisSession = false;
                        inactiveCharge.ResetProlongedDwell();
                    }
                }
                continue;
            }

            // Charging path: reset low-battery cooldown and evaluate full-charge / prolonged longevity nudge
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
                chargeState.LastSeenGeneration = gen;

                if (pct < fullChargeTarget)
                {
                    chargeState.WasEverObserved = true;
                    chargeState.ArmedForFullCharge = true;
                    chargeState.ResetProlongedDwell();
                    if (pct <= fullChargeTarget - RecoveryResetMarginPercent)
                    {
                        chargeState.NotifiedThisSession = false;
                    }
                }
                else // pct >= fullChargeTarget while charging
                {
                    bool emittedFullChargeThisTick = false;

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
                            emittedFullChargeThisTick = true;
                            alerts.Add(new LowBatteryAlert(
                                device,
                                pct,
                                LowBatteryAlertSeverity.FullCharge,
                                now,
                                ThresholdPercent: fullChargeTarget,
                                CooldownMinutes: null));
                        }
                    }

                    // Track continuous dwell at >= target for prolonged full-charge longevity nudge
                    chargeState.TargetReachedSinceUtc ??= now;

                    if (ProlongedChargeNudgeEnabled
                        && !emittedFullChargeThisTick
                        && !suppressDueToFullscreenOrDnd
                        && !chargeState.ProlongedNudgeSentThisSession
                        && !_prolongedExcludedKeys.Contains(key))
                    {
                        TimeSpan dwellElapsed = now - chargeState.TargetReachedSinceUtc.Value;
                        bool readyToNudge = chargeState.ProlongedSnoozedUntilUtc.HasValue
                            ? now >= chargeState.ProlongedSnoozedUntilUtc.Value
                            : dwellElapsed >= ActiveProlongedChargeDwell;

                        if (readyToNudge)
                        {
                            chargeState.ProlongedNudgeSentThisSession = true;
                            chargeState.ProlongedSnoozedUntilUtc = null;
                            int dwellMinutes = Math.Max(
                                (int)Math.Round(ActiveProlongedChargeDwell.TotalMinutes),
                                (int)Math.Floor(dwellElapsed.TotalMinutes));
                            alerts.Add(new LowBatteryAlert(
                                device,
                                pct,
                                LowBatteryAlertSeverity.ProlongedFullCharge,
                                now,
                                ThresholdPercent: fullChargeTarget,
                                CooldownMinutes: null,
                                DwellMinutes: dwellMinutes));
                        }
                    }
                }

                continue;
            }

            // Discharging connected device: re-arm full-charge tracking & reset dwell immediately
            if (_chargeStateByKey.Count > 0 || FullChargeNoticesEnabled || ProlongedChargeNudgeEnabled)
            {
                string chargeKey = DeviceMonitorService.CanonicalDeviceKey(device);
                if (!_chargeStateByKey.TryGetValue(chargeKey, out var dischargeState))
                {
                    dischargeState = new ChargeSessionState();
                    _chargeStateByKey[chargeKey] = dischargeState;
                }
                dischargeState.LastSeenGeneration = gen;
                dischargeState.WasEverObserved = true;
                dischargeState.ArmedForFullCharge = true;
                dischargeState.NotifiedThisSession = false;
                dischargeState.ResetProlongedDwell();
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

        // Reset dwell & charge session state for any device that disconnected and disappeared from the active list
        if (_chargeStateByKey.Count > 0)
        {
            foreach (var state in _chargeStateByKey.Values)
            {
                if (state.LastSeenGeneration != gen)
                {
                    state.ArmedForFullCharge = true;
                    state.NotifiedThisSession = false;
                    state.ResetProlongedDwell();
                }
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
