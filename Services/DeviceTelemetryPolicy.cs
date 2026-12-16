using System.Collections.Concurrent;

namespace ShowAllBatteries.Services;

/// <summary>
/// Outcome of an active hardware telemetry attempt, used by <see cref="DeviceTelemetryPolicy"/>
/// to schedule the next poll window without hammering busy endpoints or waking sleeping peripherals.
/// </summary>
public enum TelemetryProbeOutcome
{
    /// <summary>Device responded cleanly with fresh telemetry (normal discharge/charge cadence).</summary>
    Success,

    /// <summary>Shared endpoint was busy or collided with a companion app (bounded short backoff: 15s -> 30s -> 60s).</summary>
    BusyContention,

    /// <summary>Wireless peripheral is asleep or unreachable (bounded sleep backoff: 60s -> 120s -> 240s -> 300s cap).</summary>
    AsleepOrUnreachable,

    /// <summary>Optional capability is unsupported by this firmware/device (negatively cached for attach lifetime).</summary>
    CapabilityUnsupported
}

/// <summary>
/// Immutable snapshot of a hardware provider's I/O counters for diagnostics (<c>--diag</c>) and tests.
/// </summary>
public sealed record ProviderIoSnapshot(
    string ProviderName,
    long ActiveWrites,
    long PassiveReads,
    long CooldownSkips,
    long NegativeCacheSkips,
    long ContentionYields,
    long SleepBackoffs,
    long Timeouts,
    IReadOnlyDictionary<string, long> WritesByEndpoint)
{
    public string FormatDiagnosticLine()
    {
        string endpoints = WritesByEndpoint.Count == 0
            ? "none"
            : string.Join(", ", WritesByEndpoint.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"));
        return $"{ProviderName}: activeWrites={ActiveWrites} (endpoints: {endpoints}), passiveReads={PassiveReads}, cooldownSkips={CooldownSkips}, negCacheSkips={NegativeCacheSkips}, contentionYields={ContentionYields}, sleepBackoffs={SleepBackoffs}, timeouts={Timeouts}";
    }
}

/// <summary>
/// Optional interface implemented by real hardware providers to expose runtime I/O telemetry
/// for <c>--diag</c> and to reset bounded sleep/contention backoffs cleanly on OS wake or hot-plug.
/// </summary>
public interface IHardwareTelemetryProvider
{
    ProviderIoSnapshot GetIoTelemetrySnapshot();
    void NotifyWakeOrHotPlug(DateTime utcNow);
    void NotifySystemSuspend() { }
    void NotifySystemResume(DateTime utcNow) => NotifyWakeOrHotPlug(utcNow);
}

/// <summary>
/// Shared "Principle 0" hardware stewardship policy owned centrally across all device providers:
/// "Don't harm the battery (or the device) to learn about the battery."
///
/// Centralizes:
///  - Decoupled active telemetry cadences (3 min discharging, 60 s charging, 15 s receiver-local).
///  - Bounded contention backoff (15 s -> 30 s -> 60 s cap) so busy endpoints are never blasted yet recover cleanly.
///  - Bounded sleep backoff (60 s -> 120 s -> 240 s -> 300 s cap) so sleeping peripherals are never nagged yet never wedge.
///  - Instant backoff reset on OS wake / hot-plug (still guarded by a 10 s anti-spam floor).
///  - Attach-scoped negative capability caching keyed by physical lifecycle so unsupported commands are never re-sent.
///  - Lock-free atomic I/O telemetry counters surfaced in <c>--diag</c>.
/// </summary>
public sealed class DeviceTelemetryPolicy
{
    public static readonly TimeSpan DefaultDischargingInterval = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan DefaultChargingInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultReceiverLocalInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultAntiSpamFloor = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan[] ContentionBackoffSteps =
    {
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60)
    };

    private static readonly TimeSpan[] SleepBackoffSteps =
    {
        TimeSpan.FromSeconds(60),
        TimeSpan.FromSeconds(120),
        TimeSpan.FromSeconds(240),
        TimeSpan.FromSeconds(300)
    };

    private sealed class TargetScheduleState
    {
        public required string LifecycleKey { get; init; }
        public DateTime LastAttemptUtc { get; set; } = DateTime.MinValue;
        public DateTime NextAllowedUtc { get; set; } = DateTime.MinValue;
        public int ConsecutiveContention { get; set; }
        public int ConsecutiveSleep { get; set; }
        public bool IsBackedOff => ConsecutiveContention > 0 || ConsecutiveSleep > 0;
    }

    private readonly string _providerName;
    private readonly TimeSpan _dischargingInterval;
    private readonly TimeSpan _chargingInterval;
    private readonly TimeSpan _antiSpamFloor;

    private readonly ConcurrentDictionary<string, TargetScheduleState> _schedules = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _unsupportedCapabilitiesByLifecycle = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _writesByEndpoint = new(StringComparer.OrdinalIgnoreCase);

    private long _activeWrites;
    private long _passiveReads;
    private long _cooldownSkips;
    private long _negativeCacheSkips;
    private long _contentionYields;
    private long _sleepBackoffs;
    private long _timeouts;

    public DeviceTelemetryPolicy(
        string providerName,
        TimeSpan? dischargingInterval = null,
        TimeSpan? chargingInterval = null,
        TimeSpan? antiSpamFloor = null)
    {
        _providerName = providerName;
        _dischargingInterval = dischargingInterval ?? DefaultDischargingInterval;
        _chargingInterval = chargingInterval ?? DefaultChargingInterval;
        _antiSpamFloor = antiSpamFloor ?? DefaultAntiSpamFloor;
    }

    /// <summary>
    /// Returns true if an active hardware probe is allowed for <paramref name="targetKey"/> at <paramref name="utcNow"/>.
    /// When false, increments <c>CooldownSkips</c> so callers can serve cached telemetry with zero hardware I/O.
    /// </summary>
    public bool CanPollActive(string targetKey, DateTime utcNow, bool forceBypassCooldown = false)
    {
        if (!_schedules.TryGetValue(targetKey, out var state))
            return true;

        if (forceBypassCooldown)
        {
            if (state.LastAttemptUtc != DateTime.MinValue && (utcNow - state.LastAttemptUtc) < _antiSpamFloor)
            {
                Interlocked.Increment(ref _cooldownSkips);
                return false;
            }
            return true;
        }

        if (utcNow < state.NextAllowedUtc)
        {
            Interlocked.Increment(ref _cooldownSkips);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Records the result of an active probe and computes the next allowed poll timestamp.
    /// </summary>
    public void RecordOutcome(
        string lifecycleKey,
        string targetKey,
        DateTime utcNow,
        TelemetryProbeOutcome outcome,
        bool isCharging = false,
        TimeSpan? customSuccessInterval = null,
        string? unsupportedCapability = null)
    {
        var state = _schedules.GetOrAdd(targetKey, _ => new TargetScheduleState { LifecycleKey = lifecycleKey });
        state.LastAttemptUtc = utcNow;

        switch (outcome)
        {
            case TelemetryProbeOutcome.Success:
                state.ConsecutiveContention = 0;
                state.ConsecutiveSleep = 0;
                var interval = customSuccessInterval ?? (isCharging ? _chargingInterval : _dischargingInterval);
                state.NextAllowedUtc = utcNow + interval;
                break;

            case TelemetryProbeOutcome.BusyContention:
            {
                int idx = Math.Min(state.ConsecutiveContention, ContentionBackoffSteps.Length - 1);
                state.ConsecutiveContention++;
                state.NextAllowedUtc = utcNow + ContentionBackoffSteps[idx];
                Interlocked.Increment(ref _contentionYields);
                break;
            }

            case TelemetryProbeOutcome.AsleepOrUnreachable:
            {
                int idx = Math.Min(state.ConsecutiveSleep, SleepBackoffSteps.Length - 1);
                state.ConsecutiveSleep++;
                state.ConsecutiveContention = 0;
                state.NextAllowedUtc = utcNow + SleepBackoffSteps[idx];
                Interlocked.Increment(ref _sleepBackoffs);
                break;
            }

            case TelemetryProbeOutcome.CapabilityUnsupported:
                state.ConsecutiveContention = 0;
                state.ConsecutiveSleep = 0;
                state.NextAllowedUtc = DateTime.MaxValue;
                if (!string.IsNullOrEmpty(unsupportedCapability))
                {
                    MarkCapabilityUnsupported(lifecycleKey, unsupportedCapability);
                }
                break;
        }
    }

    /// <summary>
    /// Checks whether <paramref name="capability"/> was negatively cached for <paramref name="lifecycleKey"/>.
    /// Increments <c>NegativeCacheSkips</c> when suppressed.
    /// </summary>
    public bool IsCapabilityUnsupported(string lifecycleKey, string capability)
    {
        if (_unsupportedCapabilitiesByLifecycle.TryGetValue(lifecycleKey, out var caps)
            && caps.ContainsKey(capability))
        {
            Interlocked.Increment(ref _negativeCacheSkips);
            return true;
        }
        return false;
    }

    public void MarkCapabilityUnsupported(string lifecycleKey, string capability)
    {
        var caps = _unsupportedCapabilitiesByLifecycle.GetOrAdd(
            lifecycleKey,
            _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase));
        caps[capability] = 1;
    }

    public void RecordNegativeCacheSkip() => Interlocked.Increment(ref _negativeCacheSkips);

    public void RecordActiveWrite(string endpointTag, int count = 1)
    {
        if (count <= 0) return;
        Interlocked.Add(ref _activeWrites, count);
        _writesByEndpoint.AddOrUpdate(endpointTag, count, (_, prev) => prev + count);
    }

    public void RecordPassiveRead(int count = 1)
    {
        if (count > 0) Interlocked.Add(ref _passiveReads, count);
    }

    public void RecordTimeout() => Interlocked.Increment(ref _timeouts);

    /// <summary>
    /// Returns true if <paramref name="targetKey"/> is currently in bounded wireless sleep backoff.
    /// </summary>
    public bool IsTargetInSleepBackoff(string targetKey) =>
        _schedules.TryGetValue(targetKey, out var state) && state.ConsecutiveSleep > 0;

    /// <summary>
    /// Clears sleep/contention backoff for a single target when a zero-RF receiver-local link register
    /// (such as Logi Bolt <c>0xB5 0x50+slot</c> bit 6) authoritatively confirms the peripheral just woke up.
    /// </summary>
    public void ClearTargetBackoff(string targetKey, DateTime utcNow, bool respectAntiSpamFloor = false)
    {
        if (!_schedules.TryGetValue(targetKey, out var state))
            return;

        state.ConsecutiveContention = 0;
        state.ConsecutiveSleep = 0;
        if (respectAntiSpamFloor && state.LastAttemptUtc != DateTime.MinValue)
        {
            var floorTime = state.LastAttemptUtc + _antiSpamFloor;
            state.NextAllowedUtc = floorTime > utcNow ? floorTime : utcNow;
        }
        else
        {
            state.NextAllowedUtc = utcNow;
        }
    }

    /// <summary>
    /// Resets bounded sleep & contention backoffs on OS wake or USB/Bluetooth hot-plug so devices
    /// recover immediately on real hardware events while still honoring the anti-spam floor.
    /// Does NOT clear negative capability caches (those clear only on physical unplug/eviction).
    /// </summary>
    public void ResetBackoffs(DateTime utcNow)
    {
        foreach (var state in _schedules.Values)
        {
            if (state.IsBackedOff)
            {
                state.ConsecutiveContention = 0;
                state.ConsecutiveSleep = 0;
                var floorTime = state.LastAttemptUtc == DateTime.MinValue
                    ? utcNow
                    : state.LastAttemptUtc + _antiSpamFloor;
                state.NextAllowedUtc = floorTime > utcNow ? floorTime : utcNow;
            }
        }
    }

    /// <summary>
    /// Evicts schedule states and negative capability caches strictly for physical lifecycles
    /// that are no longer present in <paramref name="activeLifecycleKeys"/>.
    /// </summary>
    public void EvictMissingLifecycles(ISet<string> activeLifecycleKeys)
    {
        foreach (var kvp in _schedules.ToArray())
        {
            if (!activeLifecycleKeys.Contains(kvp.Value.LifecycleKey))
            {
                _schedules.TryRemove(kvp.Key, out _);
            }
        }

        foreach (var lifecycleKey in _unsupportedCapabilitiesByLifecycle.Keys.ToArray())
        {
            if (!activeLifecycleKeys.Contains(lifecycleKey))
            {
                _unsupportedCapabilitiesByLifecycle.TryRemove(lifecycleKey, out _);
            }
        }
    }

    public ProviderIoSnapshot GetSnapshot()
    {
        var endpoints = new Dictionary<string, long>(_writesByEndpoint.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in _writesByEndpoint)
        {
            endpoints[kvp.Key] = kvp.Value;
        }

        return new ProviderIoSnapshot(
            _providerName,
            Interlocked.Read(ref _activeWrites),
            Interlocked.Read(ref _passiveReads),
            Interlocked.Read(ref _cooldownSkips),
            Interlocked.Read(ref _negativeCacheSkips),
            Interlocked.Read(ref _contentionYields),
            Interlocked.Read(ref _sleepBackoffs),
            Interlocked.Read(ref _timeouts),
            endpoints);
    }
}
