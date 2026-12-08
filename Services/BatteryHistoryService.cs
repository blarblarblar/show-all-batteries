using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Records rolling 30-day battery snapshots per canonical device key, persists them
/// lazily/debounced to %LocalAppData%\ShowAllBatteries\battery_history.json, and computes
/// observed discharge ETA, average drain rate, last-charged timestamp, and charge cadence.
/// </summary>
public sealed class BatteryHistoryService : IDisposable
{
    public static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(30);
    private static readonly TimeSpan HeartbeatSampleInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SaveDebounceInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinSleepGapDuration = TimeSpan.FromSeconds(30);
    private const int MaxSamplesPerDevice = 2600;
    private const int MaxSleepGaps = 500;

    private sealed class PersistedHistoryFile
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("devices")]
        public Dictionary<string, List<BatterySample>> Devices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("sleepGaps")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SystemSleepGap>? SleepGaps { get; set; }

        [JsonPropertyName("snapshots")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, RecentDeviceSnapshot>? Snapshots { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string? _filePath;
    private readonly bool _persistEnabled;
    private readonly Dictionary<string, List<BatterySample>> _samplesByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RecentDeviceSnapshot> _snapshotsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BatteryInsights> _insightsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SystemSleepGap> _sleepGaps = new();
    private DateTime? _activeSuspendUtc;
    private bool _loaded;
    private bool _dirty;
    private DateTime _lastSaveUtc = DateTime.MinValue;
    private bool _disposed;

    public string? HistoryFilePath => _filePath;

    public BatteryHistoryService(bool persistToDisk = true, string? customFilePath = null)
    {
        _persistEnabled = persistToDisk;
        if (persistToDisk)
        {
            _filePath = !string.IsNullOrWhiteSpace(customFilePath)
                ? customFilePath
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ShowAllBatteries",
                    "battery_history.json");
        }
    }

    /// <summary>
    /// Records a live device reading if battery %, charging state, or heartbeat interval changed.
    /// Returns the up-to-date computed insights for the device.
    /// </summary>
    public BatteryInsights RecordReading(DeviceInfo device, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        string key = DeviceMonitorService.CanonicalDeviceKey(device);

        lock (_lock)
        {
            EnsureLoadedLocked(now);

            if (device.IsInactive)
            {
                return GetOrComputeInsightsLocked(key, device, now);
            }

            // Record lightweight last-known metadata & battery snapshot for any active device
            // (including devices without % telemetry or with L/R/Case sub-batteries)
            if (UpdateRecentSnapshotLocked(key, device, now))
            {
                _dirty = true;
            }

            if (!device.HasBatteryReading || !device.BatteryPercent.HasValue)
            {
                if (_dirty && _persistEnabled && (now - _lastSaveUtc) >= SaveDebounceInterval)
                {
                    SaveLocked(now);
                }
                return GetOrComputeInsightsLocked(key, device, now);
            }

            int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);
            bool isCharging = device.IsChargingState;

            if (!_samplesByKey.TryGetValue(key, out var list))
            {
                list = new List<BatterySample>(64);
                _samplesByKey[key] = list;
            }

            bool shouldAppend = false;
            if (list.Count == 0)
            {
                shouldAppend = true;
            }
            else
            {
                var last = list[^1];
                if (now >= last.TimestampUtc)
                {
                    if (last.Percent != pct || last.IsCharging != isCharging)
                    {
                        shouldAppend = true;
                    }
                    else if ((now - last.TimestampUtc) >= HeartbeatSampleInterval)
                    {
                        shouldAppend = true;
                    }
                    else if (_sleepGaps.Count > 0 && last.TimestampUtc < _sleepGaps[^1].ResumeUtc)
                    {
                        // Anchor a fresh post-wake sample immediately after PC sleep so discharge tracking restarts cleanly
                        shouldAppend = true;
                    }
                }
            }

            if (shouldAppend)
            {
                list.Add(new BatterySample(now, pct, isCharging));
                PruneListLocked(list, now);
                _dirty = true;
                _insightsCache.Remove(key);
            }

            var insights = GetOrComputeInsightsLocked(key, device, now);

            if (_dirty && _persistEnabled && (now - _lastSaveUtc) >= SaveDebounceInterval)
            {
                SaveLocked(now);
            }

            return insights;
        }
    }

    /// <summary>
    /// Returns recorded samples for a device within the requested time range.
    /// </summary>
    public IReadOnlyList<BatterySample> GetSamples(DeviceInfo device, BatteryHistoryRange range, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        if (device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase))
        {
            return GeneratePreviewSamples(device, range, now);
        }

        string key = DeviceMonitorService.CanonicalDeviceKey(device);
        DateTime cutoff = now - GetRangeDuration(range);

        lock (_lock)
        {
            EnsureLoadedLocked(now);
            if (!_samplesByKey.TryGetValue(key, out var list) || list.Count == 0)
            {
                return Array.Empty<BatterySample>();
            }

            // Include up to 1 anchor sample immediately preceding the cutoff so the line starts cleanly at the left edge
            int firstInRange = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].TimestampUtc >= cutoff)
                {
                    firstInRange = i;
                    break;
                }
            }

            if (firstInRange == -1)
            {
                // All samples are older than cutoff; return last known sample if within retention
                return Array.Empty<BatterySample>();
            }

            int startIdx = firstInRange > 0 ? firstInRange - 1 : firstInRange;
            var slice = new List<BatterySample>(list.Count - startIdx);
            for (int i = startIdx; i < list.Count; i++)
            {
                slice.Add(list[i]);
            }
            return slice;
        }
    }

    public BatteryInsights GetInsights(DeviceInfo device, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        if (device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase))
        {
            var previewSamples = GeneratePreviewSamples(device, BatteryHistoryRange.Days30, now);
            return ComputeInsights(previewSamples, device.BatteryPercent, device.IsChargingState, now);
        }

        string key = DeviceMonitorService.CanonicalDeviceKey(device);
        lock (_lock)
        {
            EnsureLoadedLocked(now);
            return GetOrComputeInsightsLocked(key, device, now);
        }
    }

    /// <summary>
    /// Marks the start of a PC sleep/suspend cycle so multi-hour sleep gaps can be recorded on resume.
    /// </summary>
    public void RecordSystemSuspend(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_lock)
        {
            EnsureLoadedLocked(now);
            // Keep the earliest suspend timestamp if Suspend fires more than once before Resume
            _activeSuspendUtc ??= now;
        }
    }

    /// <summary>
    /// Closes an active PC sleep/suspend cycle and records a persisted sleep-gap marker.
    /// Idempotent when Windows fires back-to-back Resume events (PBT_APMRESUMEAUTOMATIC + PBT_APMRESUMESUSPEND).
    /// </summary>
    public void RecordSystemResume(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_lock)
        {
            EnsureLoadedLocked(now);
            if (!_activeSuspendUtc.HasValue)
            {
                return;
            }

            DateTime suspendUtc = _activeSuspendUtc.Value;
            _activeSuspendUtc = null;

            if (now <= suspendUtc || (now - suspendUtc) < MinSleepGapDuration)
            {
                return;
            }

            AddSleepGapLocked(new SystemSleepGap(suspendUtc, now), now);
            _dirty = true;
            _insightsCache.Clear();
        }
    }

    /// <summary>
    /// Returns chronologically sorted PC sleep gaps within retention.
    /// </summary>
    public IReadOnlyList<SystemSleepGap> GetSleepGaps(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_lock)
        {
            EnsureLoadedLocked(now);
            return _sleepGaps.Count == 0 ? Array.Empty<SystemSleepGap>() : _sleepGaps.ToArray();
        }
    }

    /// <summary>
    /// Returns the most recent persisted snapshot for a canonical device key if observed within <paramref name="maxAge"/>.
    /// Falls back to synthesizing a snapshot from recorded samples for legacy v1 history files.
    /// </summary>
    public RecentDeviceSnapshot? TryGetRecentSnapshot(string canonicalKey, TimeSpan maxAge, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(canonicalKey)) return null;
        DateTime now = utcNow ?? DateTime.UtcNow;
        DateTime cutoff = now - maxAge;

        lock (_lock)
        {
            EnsureLoadedLocked(now);
            if (_snapshotsByKey.TryGetValue(canonicalKey, out var snap) && snap.LastSeenUtc >= cutoff)
            {
                return snap.Clone();
            }

            if (_samplesByKey.TryGetValue(canonicalKey, out var samples) && samples.Count > 0)
            {
                var last = samples[^1];
                if (last.TimestampUtc >= cutoff)
                {
                    return TrySynthesizeLegacySnapshot(canonicalKey, last);
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Returns all persisted recently-seen device snapshots within <paramref name="maxAge"/> (e.g. 7 days),
    /// including legacy v1 sample-only entries for known canonical keys.
    /// </summary>
    public IReadOnlyDictionary<string, RecentDeviceSnapshot> GetRecentDeviceSnapshots(TimeSpan maxAge, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        DateTime cutoff = now - maxAge;

        lock (_lock)
        {
            EnsureLoadedLocked(now);
            var results = new Dictionary<string, RecentDeviceSnapshot>(StringComparer.OrdinalIgnoreCase);

            foreach (var (key, snap) in _snapshotsByKey)
            {
                if (snap.LastSeenUtc >= cutoff)
                {
                    results[key] = snap.Clone();
                }
            }

            foreach (var (key, samples) in _samplesByKey)
            {
                if (results.ContainsKey(key) || samples.Count == 0) continue;
                var last = samples[^1];
                if (last.TimestampUtc < cutoff) continue;

                var synthesized = TrySynthesizeLegacySnapshot(key, last);
                if (synthesized != null)
                {
                    results[key] = synthesized;
                }
            }

            return results;
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (_dirty && _persistEnabled)
            {
                SaveLocked(DateTime.UtcNow);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Flush();
    }

    public static TimeSpan GetRangeDuration(BatteryHistoryRange range) => range switch
    {
        BatteryHistoryRange.Hours24 => TimeSpan.FromHours(24),
        BatteryHistoryRange.Days7 => TimeSpan.FromDays(7),
        _ => TimeSpan.FromDays(30)
    };

    private BatteryInsights GetOrComputeInsightsLocked(string key, DeviceInfo device, DateTime nowUtc)
    {
        if (_insightsCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        IReadOnlyList<BatterySample> list = _samplesByKey.TryGetValue(key, out var found)
            ? found
            : Array.Empty<BatterySample>();

        var computed = ComputeInsights(list, device.BatteryPercent, device.IsChargingState, nowUtc, _sleepGaps);
        _insightsCache[key] = computed;
        return computed;
    }

    private void EnsureLoadedLocked(DateTime nowUtc)
    {
        if (_loaded) return;
        _loaded = true;

        if (!_persistEnabled || string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<PersistedHistoryFile>(json, JsonOptions);
            if (parsed == null) return;

            if (parsed.Devices != null)
            {
                foreach (var (key, samples) in parsed.Devices)
                {
                    if (samples == null || samples.Count == 0) continue;
                    samples.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
                    PruneListLocked(samples, nowUtc);
                    if (samples.Count > 0)
                    {
                        _samplesByKey[key] = samples;
                    }
                }
            }

            if (parsed.SleepGaps != null && parsed.SleepGaps.Count > 0)
            {
                foreach (var gap in parsed.SleepGaps)
                {
                    if (gap.ResumeUtc > gap.SuspendUtc && (gap.ResumeUtc - gap.SuspendUtc) >= MinSleepGapDuration)
                    {
                        _sleepGaps.Add(gap);
                    }
                }
                NormalizeAndPruneSleepGapsLocked(nowUtc);
            }

            if (parsed.Snapshots != null && parsed.Snapshots.Count > 0)
            {
                DateTime snapshotCutoff = nowUtc - RetentionWindow;
                foreach (var (key, snap) in parsed.Snapshots)
                {
                    if (snap == null || string.IsNullOrWhiteSpace(snap.Name)) continue;
                    if (snap.LastSeenUtc < snapshotCutoff) continue;
                    _snapshotsByKey[key] = snap;
                }
            }
        }
        catch
        {
            // Ignore malformed history file gracefully
        }
    }

    private void SaveLocked(DateTime nowUtc)
    {
        if (!_persistEnabled || string.IsNullOrWhiteSpace(_filePath)) return;

        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = new PersistedHistoryFile
            {
                Version = 1,
                Devices = _samplesByKey,
                SleepGaps = _sleepGaps.Count > 0 ? _sleepGaps : null,
                Snapshots = _snapshotsByKey.Count > 0 ? _snapshotsByKey : null
            };

            string json = JsonSerializer.Serialize(payload, JsonOptions);
            string tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);

            _dirty = false;
            _lastSaveUtc = nowUtc;
        }
        catch
        {
            // Best-effort persistence; never disrupt live monitoring
        }
    }

    private bool UpdateRecentSnapshotLocked(string key, DeviceInfo device, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(device.Name)) return false;

        int? pct = device.BatteryPercent.HasValue ? Math.Clamp(device.BatteryPercent.Value, 0, 100) : null;
        int? left = device.LeftBatteryPercent.HasValue ? Math.Clamp(device.LeftBatteryPercent.Value, 0, 100) : null;
        int? right = device.RightBatteryPercent.HasValue ? Math.Clamp(device.RightBatteryPercent.Value, 0, 100) : null;
        int? casePct = device.CaseBatteryPercent.HasValue ? Math.Clamp(device.CaseBatteryPercent.Value, 0, 100) : null;

        if (!_snapshotsByKey.TryGetValue(key, out var existing))
        {
            _snapshotsByKey[key] = new RecentDeviceSnapshot
            {
                Id = device.Id,
                Name = device.Name,
                Brand = device.Brand,
                Category = device.Category,
                ConnectionType = device.ConnectionType,
                ConnectionLabel = device.ConnectionLabel,
                IconKey = device.IconKey,
                ColorName = device.ColorName,
                HardwareModelCode = device.HardwareModelCode,
                BatteryPercent = pct,
                LeftBatteryPercent = left,
                RightBatteryPercent = right,
                CaseBatteryPercent = casePct,
                RelativeMaxCapacityPercent = device.RelativeMaxCapacityPercent,
                ChargeCycleCount = device.ChargeCycleCount,
                DesignedCycleCount = device.DesignedCycleCount,
                SortPriority = device.SortPriority,
                LastSeenUtc = nowUtc
            };
            return true;
        }

        bool changed = existing.Id != device.Id
            || existing.Name != device.Name
            || existing.Brand != device.Brand
            || existing.Category != device.Category
            || existing.ConnectionType != device.ConnectionType
            || existing.ConnectionLabel != device.ConnectionLabel
            || existing.IconKey != device.IconKey
            || existing.ColorName != (device.ColorName ?? existing.ColorName)
            || existing.HardwareModelCode != (device.HardwareModelCode ?? existing.HardwareModelCode)
            || existing.BatteryPercent != (pct ?? existing.BatteryPercent)
            || existing.LeftBatteryPercent != (left ?? existing.LeftBatteryPercent)
            || existing.RightBatteryPercent != (right ?? existing.RightBatteryPercent)
            || existing.CaseBatteryPercent != (casePct ?? existing.CaseBatteryPercent)
            || existing.RelativeMaxCapacityPercent != (device.RelativeMaxCapacityPercent ?? existing.RelativeMaxCapacityPercent)
            || existing.ChargeCycleCount != (device.ChargeCycleCount ?? existing.ChargeCycleCount)
            || existing.DesignedCycleCount != (device.DesignedCycleCount ?? existing.DesignedCycleCount)
            || existing.SortPriority != device.SortPriority;

        bool heartbeatElapsed = nowUtc > existing.LastSeenUtc
            && (nowUtc - existing.LastSeenUtc) >= HeartbeatSampleInterval;

        existing.Id = device.Id;
        existing.Name = device.Name;
        existing.Brand = device.Brand;
        existing.Category = device.Category;
        existing.ConnectionType = device.ConnectionType;
        existing.ConnectionLabel = device.ConnectionLabel;
        existing.IconKey = device.IconKey;
        if (!string.IsNullOrWhiteSpace(device.ColorName)) existing.ColorName = device.ColorName;
        if (!string.IsNullOrWhiteSpace(device.HardwareModelCode)) existing.HardwareModelCode = device.HardwareModelCode;
        if (pct.HasValue) existing.BatteryPercent = pct;
        if (left.HasValue) existing.LeftBatteryPercent = left;
        if (right.HasValue) existing.RightBatteryPercent = right;
        if (casePct.HasValue) existing.CaseBatteryPercent = casePct;
        if (device.RelativeMaxCapacityPercent.HasValue) existing.RelativeMaxCapacityPercent = device.RelativeMaxCapacityPercent;
        if (device.ChargeCycleCount.HasValue) existing.ChargeCycleCount = device.ChargeCycleCount;
        if (device.DesignedCycleCount.HasValue) existing.DesignedCycleCount = device.DesignedCycleCount;
        existing.SortPriority = device.SortPriority;
        if (nowUtc >= existing.LastSeenUtc) existing.LastSeenUtc = nowUtc;

        return changed || heartbeatElapsed;
    }

    private static RecentDeviceSnapshot? TrySynthesizeLegacySnapshot(string canonicalKey, BatterySample lastSample)
    {
        if (canonicalKey.Equals("logi_mx_master_4", StringComparison.OrdinalIgnoreCase))
        {
            return new RecentDeviceSnapshot
            {
                Id = "recent:logi_mx_master_4",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4",
                BatteryPercent = lastSample.Percent,
                SortPriority = 10,
                LastSeenUtc = lastSample.TimestampUtc
            };
        }
        if (canonicalKey.Equals("razer_deathadder_v4_pro", StringComparison.OrdinalIgnoreCase))
        {
            return new RecentDeviceSnapshot
            {
                Id = "recent:razer_deathadder_v4_pro",
                Name = "Razer DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                ConnectionType = ConnectionType.RazerHyperPolling,
                ConnectionLabel = "Razer HyperPolling Dongle",
                IconKey = "deathadder_v4_pro",
                BatteryPercent = lastSample.Percent,
                SortPriority = 20,
                LastSeenUtc = lastSample.TimestampUtc
            };
        }
        if (canonicalKey.Equals("keychron_q11_ultra_8k", StringComparison.OrdinalIgnoreCase))
        {
            return new RecentDeviceSnapshot
            {
                Id = "recent:keychron_q11_ultra_8k",
                Name = "Keychron Q11 Ultra 8K",
                Brand = "Keychron",
                Category = DeviceCategory.Keyboard,
                ConnectionType = ConnectionType.KeychronUltraLink,
                ConnectionLabel = "Keychron Ultra-Link 8K",
                IconKey = "keychron_q11_ultra",
                BatteryPercent = lastSample.Percent,
                SortPriority = 30,
                LastSeenUtc = lastSample.TimestampUtc
            };
        }
        if (canonicalKey.Equals("apple_airpods_max", StringComparison.OrdinalIgnoreCase))
        {
            return new RecentDeviceSnapshot
            {
                Id = "recent:apple_airpods_max",
                Name = "AirPods Max",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_max",
                BatteryPercent = lastSample.Percent,
                SortPriority = 40,
                LastSeenUtc = lastSample.TimestampUtc
            };
        }

        return null;
    }

    public static string FormatLastSeen(DateTime lastSeenUtc, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        TimeSpan elapsed = now - lastSeenUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        if (elapsed.TotalMinutes < 1) return "Last seen just now";
        if (elapsed.TotalMinutes < 60)
        {
            int mins = Math.Max(1, (int)elapsed.TotalMinutes);
            return $"Last seen {mins} min ago";
        }
        if (elapsed.TotalHours < 24)
        {
            int hrs = Math.Max(1, (int)Math.Round(elapsed.TotalHours));
            if (hrs >= 24) return "Last seen 1 day ago";
            return hrs == 1 ? "Last seen 1 hr ago" : $"Last seen {hrs} hrs ago";
        }

        int days = Math.Max(1, (int)Math.Round(elapsed.TotalDays));
        return days == 1 ? "Last seen 1 day ago" : $"Last seen {days} days ago";
    }

    private static void PruneListLocked(List<BatterySample> list, DateTime nowUtc)
    {
        DateTime cutoff = nowUtc - RetentionWindow;
        int removeCount = 0;
        while (removeCount < list.Count && list[removeCount].TimestampUtc < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            list.RemoveRange(0, removeCount);
        }

        if (list.Count > MaxSamplesPerDevice)
        {
            int excess = list.Count - MaxSamplesPerDevice;
            list.RemoveRange(0, excess);
        }
    }

    private void AddSleepGapLocked(SystemSleepGap gap, DateTime nowUtc)
    {
        if (_sleepGaps.Count > 0 && gap.SuspendUtc <= _sleepGaps[^1].ResumeUtc)
        {
            var last = _sleepGaps[^1];
            DateTime mergedStart = gap.SuspendUtc < last.SuspendUtc ? gap.SuspendUtc : last.SuspendUtc;
            DateTime mergedEnd = gap.ResumeUtc > last.ResumeUtc ? gap.ResumeUtc : last.ResumeUtc;
            _sleepGaps[^1] = new SystemSleepGap(mergedStart, mergedEnd);
        }
        else
        {
            _sleepGaps.Add(gap);
        }

        NormalizeAndPruneSleepGapsLocked(nowUtc);
    }

    private void NormalizeAndPruneSleepGapsLocked(DateTime nowUtc)
    {
        if (_sleepGaps.Count == 0) return;

        if (_sleepGaps.Count > 1)
        {
            _sleepGaps.Sort((a, b) => a.SuspendUtc.CompareTo(b.SuspendUtc));

            // Merge any overlapping gaps so two-pointer scanning stays strictly monotonic
            int writeIdx = 0;
            for (int readIdx = 1; readIdx < _sleepGaps.Count; readIdx++)
            {
                var cur = _sleepGaps[writeIdx];
                var next = _sleepGaps[readIdx];
                if (next.SuspendUtc <= cur.ResumeUtc)
                {
                    DateTime mergedEnd = next.ResumeUtc > cur.ResumeUtc ? next.ResumeUtc : cur.ResumeUtc;
                    _sleepGaps[writeIdx] = new SystemSleepGap(cur.SuspendUtc, mergedEnd);
                }
                else
                {
                    writeIdx++;
                    _sleepGaps[writeIdx] = next;
                }
            }
            int mergedCount = writeIdx + 1;
            if (mergedCount < _sleepGaps.Count)
            {
                _sleepGaps.RemoveRange(mergedCount, _sleepGaps.Count - mergedCount);
            }
        }

        DateTime cutoff = nowUtc - RetentionWindow;
        int removeCount = 0;
        while (removeCount < _sleepGaps.Count && _sleepGaps[removeCount].ResumeUtc < cutoff)
        {
            removeCount++;
        }
        if (removeCount > 0)
        {
            _sleepGaps.RemoveRange(0, removeCount);
        }

        if (_sleepGaps.Count > MaxSleepGaps)
        {
            _sleepGaps.RemoveRange(0, _sleepGaps.Count - MaxSleepGaps);
        }
    }

    /// <summary>
    /// Computes discharge ETA, observed drain rate, last charged time, and average charge cadence
    /// from a chronologically sorted sequence of battery samples, cleanly splitting active discharge
    /// segments across any recorded PC sleep gaps.
    /// </summary>
    public static BatteryInsights ComputeInsights(
        IReadOnlyList<BatterySample> samples,
        int? currentPercent,
        bool isCurrentlyCharging,
        DateTime nowUtc,
        IReadOnlyList<SystemSleepGap>? sleepGaps = null)
    {
        if (samples.Count == 0)
        {
            return new BatteryInsights();
        }

        // 1. Find Last Charged timestamp and distinct charge sessions (for average days between charges)
        DateTime? lastChargedUtc = null;
        var chargeSessionStarts = new List<DateTime>();
        bool inChargeSession = false;

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            bool jumpedUpSignificantly = i > 0 && !s.IsCharging && (s.Percent - samples[i - 1].Percent) >= 8;

            if (s.IsCharging || jumpedUpSignificantly)
            {
                lastChargedUtc = s.TimestampUtc;
                if (!inChargeSession)
                {
                    // Merge charge sessions that are within 4 hours of each other (e.g. brief unplug/replug)
                    if (chargeSessionStarts.Count == 0 || (s.TimestampUtc - chargeSessionStarts[^1]).TotalHours >= 4.0)
                    {
                        chargeSessionStarts.Add(s.TimestampUtc);
                    }
                    inChargeSession = true;
                }
            }
            else if (inChargeSession)
            {
                // Require at least a small drop or 30 min off charger to end a charging session
                if (lastChargedUtc.HasValue && (s.TimestampUtc - lastChargedUtc.Value).TotalMinutes >= 30)
                {
                    inChargeSession = false;
                }
            }
        }

        double? avgHoursBetweenCharges = null;
        if (chargeSessionStarts.Count >= 2)
        {
            double totalGapHours = 0;
            int gaps = 0;
            for (int i = 1; i < chargeSessionStarts.Count; i++)
            {
                double gapH = (chargeSessionStarts[i] - chargeSessionStarts[i - 1]).TotalHours;
                if (gapH >= 4.0)
                {
                    totalGapHours += gapH;
                    gaps++;
                }
            }
            if (gaps > 0)
            {
                avgHoursBetweenCharges = totalGapHours / gaps;
            }
        }

        // 2. Extract contiguous active discharging segments within the last 14 days to estimate real-world drain rate.
        //    Any recorded PC sleep gap between consecutive samples splits the segment cleanly in O(N + G) with zero allocations.
        DateTime drainWindowStart = nowUtc - TimeSpan.FromDays(14);
        var segmentRates = new List<(double RatePctPerHour, double Weight)>();

        int segStartIdx = -1;
        int gapIdx = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.TimestampUtc < drainWindowStart) continue;

            bool crossedSleepGap = false;
            if (sleepGaps != null && sleepGaps.Count > 0 && segStartIdx >= 0 && i > 0)
            {
                DateTime prevT = samples[i - 1].TimestampUtc;
                DateTime currT = s.TimestampUtc;
                while (gapIdx < sleepGaps.Count && sleepGaps[gapIdx].ResumeUtc <= prevT)
                {
                    gapIdx++;
                }
                if (gapIdx < sleepGaps.Count && sleepGaps[gapIdx].SuspendUtc < currT && sleepGaps[gapIdx].ResumeUtc > prevT)
                {
                    crossedSleepGap = true;
                }
            }

            if (s.IsCharging)
            {
                if (segStartIdx >= 0 && i - 1 > segStartIdx)
                {
                    TryAddDischargeSegment(samples[segStartIdx], samples[i - 1], nowUtc, segmentRates);
                }
                segStartIdx = -1;
            }
            else if (segStartIdx >= 0 && i > 0 && (crossedSleepGap || s.Percent > samples[i - 1].Percent + 3))
            {
                if (i - 1 > segStartIdx)
                {
                    TryAddDischargeSegment(samples[segStartIdx], samples[i - 1], nowUtc, segmentRates);
                }
                // Start the fresh post-wake (or post-off-PC-charge) discharging segment right at this sample
                segStartIdx = i;
            }
            else if (segStartIdx < 0)
            {
                segStartIdx = i;
            }
        }

        if (segStartIdx >= 0 && samples.Count - 1 > segStartIdx)
        {
            TryAddDischargeSegment(samples[segStartIdx], samples[^1], nowUtc, segmentRates);
        }

        double? drainPctPerHour = null;
        if (segmentRates.Count > 0)
        {
            double weightedSum = 0;
            double totalWeight = 0;
            foreach (var (rate, weight) in segmentRates)
            {
                weightedSum += rate * weight;
                totalWeight += weight;
            }
            if (totalWeight > 0)
            {
                drainPctPerHour = weightedSum / totalWeight;
            }
        }

        // 3. Compute Discharge ETA text (only while discharging with a known battery level)
        string? dischargeEtaText = null;
        if (!isCurrentlyCharging && currentPercent.HasValue && currentPercent.Value > 0 && drainPctPerHour.HasValue && drainPctPerHour.Value > 0)
        {
            double hoursRemaining = currentPercent.Value / drainPctPerHour.Value;
            dischargeEtaText = FormatRemainingDuration(hoursRemaining);
        }

        // 4. Format human-readable Drain Rate, Last Charged, and Charge Cadence strings
        bool flatAtFull = !isCurrentlyCharging && currentPercent == 100 && samples.Count > 0 && samples.All(s => s.Percent == 100);
        string drainRateText = flatAtFull ? "No drain observed" : "Collecting data";
        string drainRateSubtitle = flatAtFull
            ? "Battery has stayed at 100% (idle or charge complete)"
            : "Needs at least 2% discharge over 15+ min";
        if (drainPctPerHour.HasValue)
        {
            double perDay = drainPctPerHour.Value * 24.0;
            if (perDay < 30.0)
            {
                drainRateText = $"~{perDay:0.#}% / day";
                drainRateSubtitle = $"Observed ~{drainPctPerHour.Value:0.##}% per hour average drain";
            }
            else
            {
                drainRateText = $"~{drainPctPerHour.Value:0.#}% / hr";
                drainRateSubtitle = $"Full 100% cycle lasts ~{FormatShortSpan(100.0 / drainPctPerHour.Value)}";
            }
        }

        string lastChargedText = isCurrentlyCharging ? "Charging now" : "Not recorded";
        string lastChargedSubtitle = isCurrentlyCharging
            ? "Active charging session in progress"
            : "Will update once a charge cycle is seen";

        if (!isCurrentlyCharging && lastChargedUtc.HasValue)
        {
            lastChargedText = FormatRelativeTimeAgo(nowUtc - lastChargedUtc.Value);
            lastChargedSubtitle = lastChargedUtc.Value.ToLocalTime().ToString("MMM d, h:mm tt");
        }

        string cadenceText = avgHoursBetweenCharges.HasValue
            ? $"Every {FormatShortSpan(avgHoursBetweenCharges.Value)}"
            : "Needs 2+ charges";

        return new BatteryInsights
        {
            DischargeEtaText = dischargeEtaText,
            DrainPercentPerHour = drainPctPerHour,
            DrainRateDisplayText = drainRateText,
            DrainRateSubtitle = drainRateSubtitle,
            LastChargedUtc = lastChargedUtc,
            LastChargedDisplayText = lastChargedText,
            LastChargedSubtitle = lastChargedSubtitle,
            AverageHoursBetweenCharges = avgHoursBetweenCharges,
            ChargeCadenceDisplayText = cadenceText,
            SampleCount = samples.Count
        };
    }

    private static void TryAddDischargeSegment(
        BatterySample start,
        BatterySample end,
        DateTime nowUtc,
        List<(double RatePctPerHour, double Weight)> results)
    {
        double elapsedHours = (end.TimestampUtc - start.TimestampUtc).TotalHours;
        int drop = start.Percent - end.Percent;

        // Require meaningful elapsed time (>= 15 min) and drop (>= 2%) to avoid quantization noise
        if (elapsedHours < 0.25 || drop < 2)
            return;

        double rate = drop / elapsedHours;
        // Sanity bounds: 0.03%/hr (~138 days) up to 65%/hr (~1.5 hours)
        if (rate < 0.03 || rate > 65.0)
            return;

        // Favor longer and more recent discharge segments
        double ageDays = Math.Max(0, (nowUtc - end.TimestampUtc).TotalDays);
        double recencyWeight = Math.Exp(-ageDays / 4.0);
        double confidenceWeight = Math.Min(3.0, drop / 5.0);
        results.Add((rate, recencyWeight * confidenceWeight));
    }

    public static string FormatRemainingDuration(double hours)
    {
        if (hours < 1.0)
        {
            int mins = Math.Max(1, (int)Math.Round(hours * 60.0));
            return $"~{mins} min left";
        }

        if (hours < 10.0)
        {
            int wholeHrs = (int)Math.Floor(hours);
            int remMins = (int)Math.Round((hours - wholeHrs) * 60.0);
            if (remMins == 60)
            {
                wholeHrs++;
                remMins = 0;
            }
            return remMins > 0 ? $"~{wholeHrs} hr {remMins} min left" : $"~{wholeHrs} hrs left";
        }

        if (hours < 48.0)
        {
            int roundedHrs = (int)Math.Round(hours);
            return $"~{roundedHrs} hrs left";
        }

        double days = hours / 24.0;
        if (days < 10.0)
        {
            return $"~{days:0.#} days left";
        }

        return $"~{(int)Math.Round(days)} days left";
    }

    private static string FormatShortSpan(double hours)
    {
        if (hours < 1.0) return $"{Math.Max(1, (int)Math.Round(hours * 60.0))} min";
        if (hours < 48.0) return $"{hours:0.#} hrs";
        double days = hours / 24.0;
        return days < 10.0 ? $"{days:0.#} days" : $"{(int)Math.Round(days)} days";
    }

    private static string FormatRelativeTimeAgo(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes < 2) return "Just now";
        if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes} min ago";
        if (elapsed.TotalHours < 24)
        {
            int h = (int)Math.Round(elapsed.TotalHours);
            return h == 1 ? "1 hr ago" : $"{h} hrs ago";
        }
        int d = (int)Math.Round(elapsed.TotalDays);
        return d == 1 ? "Yesterday" : $"{d} days ago";
    }

    /// <summary>
    /// Generates realistic deterministic sample history for Preview Mode devices so users can
    /// explore 24H / 7D / 30D trend curves and discharge ETAs without live history accumulated yet.
    /// </summary>
    public static IReadOnlyList<BatterySample> GeneratePreviewSamples(DeviceInfo device, BatteryHistoryRange range, DateTime nowUtc)
    {
        double drainPerHour = device.Category switch
        {
            DeviceCategory.Headphones => 3.2,
            DeviceCategory.Keyboard => 0.45,
            _ => 0.55
        };

        int targetEndPct = device.BatteryPercent ?? 65;
        bool endCharging = device.IsChargingState;

        TimeSpan totalSpan = GetRangeDuration(range);
        int points = range switch
        {
            BatteryHistoryRange.Hours24 => 36,
            BatteryHistoryRange.Days7 => 56,
            _ => 72
        };

        // Simulate backward from nowUtc so the rightmost sample matches the live preview card exactly
        var reversed = new List<BatterySample>(points + 1);
        double pct = targetEndPct;
        bool charging = endCharging;
        double stepHours = totalSpan.TotalHours / points;

        reversed.Add(new BatterySample(nowUtc, (int)Math.Round(pct), charging));

        for (int i = 1; i <= points; i++)
        {
            DateTime t = nowUtc - TimeSpan.FromHours(stepHours * i);
            if (charging)
            {
                // Going backward through a charge session decreases % until ~18-24%
                pct -= Math.Max(8.0, stepHours * 38.0);
                if (pct <= 20.0)
                {
                    pct = 18.0 + ((i * 7) % 8);
                    charging = false;
                }
            }
            else
            {
                // Going backward through discharge increases % until hitting 100%, then enters prior charge ramp
                pct += drainPerHour * stepHours;
                if (pct >= 99.0)
                {
                    pct = 100.0;
                    charging = true;
                }
            }

            pct = Math.Clamp(pct, 12.0, 100.0);
            reversed.Add(new BatterySample(t, (int)Math.Round(pct), charging));
        }

        reversed.Reverse();
        return reversed;
    }
}
