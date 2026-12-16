using System.Collections.ObjectModel;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Central orchestrator that polls all hardware providers, deduplicates dual-transport devices
/// (e.g. a mouse switched between Logi Bolt and Bluetooth or plugged in via USB-C to charge),
/// stabilizes state/identity across brief wireless sleep cycles and polling contention,
/// updates charging ETAs, hides inactive devices from view so only connected/charging devices
/// appear on screen, and adapts its polling cadence between foreground and background tray states.
/// </summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            Items.Add(items[i]);
        }
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
            System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
    }
}

public sealed class DeviceMonitorService : IDisposable
{
    public static readonly TimeSpan ForegroundPollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan BackgroundPollInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultHardwareChangeDebounce = TimeSpan.FromMilliseconds(700);
    public static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultRecentlyInactiveWindow = TimeSpan.FromDays(7);

    // Keep previously active wireless devices showing as Connected during brief idle/sleep
    // cycles or HID contention before transitioning cleanly to Inactive.
    private static readonly TimeSpan DefaultActiveToInactiveGracePeriod = TimeSpan.FromMinutes(3);

    // Brief grace window when a charging device misses a poll due to HID contention
    // (explicit discharging updates from an awake device still transition immediately).
    private static readonly TimeSpan ChargingContentionGracePeriod = TimeSpan.FromSeconds(20);

    private sealed class DeviceStabilityRecord
    {
        public string? BestName { get; set; }
        public string? BestIconKey { get; set; }
        public string? BestColorName { get; set; }
        public string? BestHardwareModelCode { get; set; }
        public DeviceCategory BestCategory { get; set; } = DeviceCategory.Generic;
        public int? LastBatteryPercent { get; set; }
        public int? LastLeftBatteryPercent { get; set; }
        public bool LastIsLeftCharging { get; set; }
        public int? LastRightBatteryPercent { get; set; }
        public bool LastIsRightCharging { get; set; }
        public int? LastCaseBatteryPercent { get; set; }
        public bool LastIsCaseCharging { get; set; }
        public int? LastKnownBatteryPercent { get; set; }
        public int? LastKnownLeftBatteryPercent { get; set; }
        public int? LastKnownRightBatteryPercent { get; set; }
        public int? LastKnownCaseBatteryPercent { get; set; }
        public int? LastRelativeMaxCapacityPercent { get; set; }
        public int? LastChargeCycleCount { get; set; }
        public int? LastDesignedCycleCount { get; set; }
        public BatteryHealthLevel? LastReportedBatteryHealth { get; set; }
        public DateTime? LastActiveUtc { get; set; }
        public DateTime? LastChargingUtc { get; set; }
        public string? LastStatusDetail { get; set; }
    }

    private readonly object _providerInitLock = new();
    private readonly object _scheduleLock = new();
    private readonly object _aliasLock = new();
    private Dictionary<string, string> _customAliasesByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateLock = new();
    private List<IDeviceProvider>? _providers;
    private readonly Func<List<IDeviceProvider>> _providerFactory;
    private readonly ChargingEtaEstimator _etaEstimator = new();
    private readonly BatteryHistoryService _historyService;
    private readonly DeviceIdentityStore? _identityStore;
    private readonly bool _ownsHistoryService;
    private readonly Dictionary<string, DeviceStabilityRecord> _stabilityByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly System.Threading.Timer _pollTimer;
    private readonly System.Threading.Timer _debouncedRefreshTimer;
    private readonly TimeSpan _activeToInactiveGracePeriod;
    private readonly TimeSpan _hardwareChangeDebounce;
    private readonly TimeSpan _wakeRefreshDelay;
    private readonly TimeSpan _recentlyInactiveWindow;
    private volatile bool _showRecentlyInactiveDevices;
    private List<DeviceInfo> _lastStabilizedDevices = new();
    private DateTime _lastPollUtc = DateTime.MinValue;
    private bool _hasCompletedPoll;
    private bool _started;
    private bool _isForegroundActive = true;
    private bool _isSuspended;
    private bool _wakeRefreshPending;
    private bool _disposed;

    private readonly BatchObservableCollection<DeviceInfo> _devices = new();

    public ObservableCollection<DeviceInfo> Devices => _devices;

    /// <summary>
    /// Full stabilized snapshot from the most recent poll (including inactive devices) for diagnostics.
    /// </summary>
    public IReadOnlyList<DeviceInfo> LastDiscoveredDevices { get; private set; } = Array.Empty<DeviceInfo>();

    public bool ShowRecentlyInactiveDevices => _showRecentlyInactiveDevices;
    public bool HideInactiveDevices => !_showRecentlyInactiveDevices;
    public bool IsForegroundActive => _isForegroundActive;
    public bool IsSystemSuspended => _isSuspended;
    public bool IsWakeRefreshPending => _wakeRefreshPending;
    public bool IsBatchUpdating { get; private set; }
    public TimeSpan CurrentPollInterval => _isForegroundActive ? ForegroundPollInterval : BackgroundPollInterval;
    public BatteryHistoryService History => _historyService;

    public event Action? PollCompleted;
    public event Action? DevicesBatchSynced;

    public DeviceMonitorService()
        : this(providers: null, activeToInactiveGracePeriod: null, hideInactiveDevices: true, historyService: null)
    {
    }

    public DeviceMonitorService(
        IEnumerable<IDeviceProvider>? providers,
        TimeSpan? activeToInactiveGracePeriod = null,
        bool hideInactiveDevices = true,
        BatteryHistoryService? historyService = null,
        TimeSpan? hardwareChangeDebounce = null,
        TimeSpan? wakeRefreshDelay = null,
        TimeSpan? recentlyInactiveWindow = null,
        DeviceIdentityStore? identityStore = null)
    {
        _activeToInactiveGracePeriod = activeToInactiveGracePeriod ?? DefaultActiveToInactiveGracePeriod;
        _hardwareChangeDebounce = hardwareChangeDebounce ?? DefaultHardwareChangeDebounce;
        _wakeRefreshDelay = wakeRefreshDelay ?? DefaultWakeRefreshDelay;
        _recentlyInactiveWindow = recentlyInactiveWindow ?? DefaultRecentlyInactiveWindow;
        _showRecentlyInactiveDevices = !hideInactiveDevices;
        _ownsHistoryService = historyService == null;
        // Persist history automatically for live monitoring; keep simulated test monitors in-memory unless supplied
        _historyService = historyService ?? new BatteryHistoryService(persistToDisk: providers == null);
        _identityStore = identityStore ?? (providers == null ? DeviceIdentityStore.Instance : null);

        if (providers != null)
        {
            _providers = providers.ToList();
            AttachPassiveProviderHooks(_providers);
            _providerFactory = () => _providers;
        }
        else
        {
            // Defer hardware provider construction (including WinRT BLE watcher) off the UI startup path
            _providerFactory = () => new List<IDeviceProvider>
            {
                new LogitechHidppProvider(),
                new RazerHidProvider(),
                new KeychronHidProvider(),
                new BluetoothBatteryProvider()
            };
        }

        _pollTimer = new System.Threading.Timer(OnPollTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
        _debouncedRefreshTimer = new System.Threading.Timer(OnDebouncedRefreshTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    private List<IDeviceProvider> EnsureProvidersInitialized()
    {
        if (_providers != null) return _providers;
        lock (_providerInitLock)
        {
            if (_providers == null)
            {
                var created = _providerFactory();
                AttachPassiveProviderHooks(created);
                _providers = created;
            }
            return _providers;
        }
    }

    private void AttachPassiveProviderHooks(List<IDeviceProvider> providers)
    {
        foreach (var p in providers)
        {
            if (p is BluetoothBatteryProvider bt)
            {
                bt.PassiveBeaconStateChanged += NotifyPassiveTelemetryChanged;
            }
        }
    }

    public void Start(bool startInForeground = true)
    {
        bool runImmediate = false;
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _isForegroundActive = startInForeground;
            _started = true;

            if (!_isSuspended)
            {
                var interval = CurrentPollInterval;
                if (startInForeground)
                {
                    runImmediate = !_wakeRefreshPending;
                    _pollTimer.Change(interval, interval);
                }
                else
                {
                    // Low-impact background startup: delay initial hardware scan slightly so Windows login stays snappy
                    _pollTimer.Change(TimeSpan.FromSeconds(3), interval);
                }
            }
        }

        if (runImmediate)
        {
            _ = Task.Run(RefreshNowAsync);
        }
    }

    public void SetForegroundActive(bool isForeground, bool refreshImmediately = false)
    {
        bool runImmediate = false;
        lock (_scheduleLock)
        {
            if (_disposed) return;
            bool changed = _isForegroundActive != isForeground;
            _isForegroundActive = isForeground;

            if (_started && changed && !_isSuspended)
            {
                var interval = CurrentPollInterval;
                _pollTimer.Change(interval, interval);
            }

            if (refreshImmediately && isForeground && _started && !_isSuspended && !_wakeRefreshPending)
            {
                runImmediate = true;
            }
        }

        if (runImmediate)
        {
            _ = Task.Run(RefreshNowAsync);
        }
    }

    public void NotifyHardwareChanged()
    {
        NativeHid.InvalidateDeviceCache();
        NotifyProvidersWakeOrHotPlug(DateTime.UtcNow);
        ScheduleDebouncedRefresh();
    }

    /// <summary>
    /// Called when a passive OS/BLE event (such as an Apple Continuity charging beacon) reports a
    /// real state transition. Schedules one debounced UI/cache refresh WITHOUT resetting any hardware
    /// provider's Principle 0 rate-limits or sleep backoffs (zero extra RF/HID/GATT polls).
    /// </summary>
    public void NotifyPassiveTelemetryChanged()
    {
        ScheduleDebouncedRefresh();
    }

    private void ScheduleDebouncedRefresh()
    {
        lock (_scheduleLock)
        {
            if (_disposed || _isSuspended) return;

            // Absorb post-wake bursts into the single coalesced wake scan
            if (_wakeRefreshPending) return;

            // Debounce rapid bursts into one rescan using a single reusable dormant timer (zero Task.Run churn)
            _debouncedRefreshTimer.Change(_hardwareChangeDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Called on passive OS PowerModes.Suspend: pauses polling/debounced timers and records the
    /// sleep-gap start boundary in battery history without extra steady-state overhead.
    /// </summary>
    public void NotifySystemSuspend(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _isSuspended = true;
            _wakeRefreshPending = false;
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _debouncedRefreshTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _historyService.RecordSystemSuspend(now);
        NotifyProvidersSystemSuspend();
        _historyService.Flush();
    }

    /// <summary>
    /// Called on passive OS PowerModes.Resume: closes the battery-history sleep gap and schedules
    /// one coalesced hardware rescan (~2 s after wake) that absorbs duplicate Resume and WM_DEVICECHANGE bursts.
    /// </summary>
    public void NotifySystemResume(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        NativeHid.InvalidateDeviceCache();
        _historyService.RecordSystemResume(now);
        NotifyProvidersSystemResume(now);

        lock (_scheduleLock)
        {
            if (_disposed) return;
            _isSuspended = false;

            // Coalesce back-to-back Windows Resume notifications (PBT_APMRESUMEAUTOMATIC + PBT_APMRESUMESUSPEND)
            if (_wakeRefreshPending) return;
            _wakeRefreshPending = true;

            // Push out periodic polling so it cannot collide with the single ~2s post-wake rescan
            if (_started)
            {
                var interval = CurrentPollInterval;
                _pollTimer.Change(interval, interval);
            }

            _debouncedRefreshTimer.Change(_wakeRefreshDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnPollTimerElapsed(object? state)
    {
        lock (_scheduleLock)
        {
            if (_disposed || _isSuspended || _wakeRefreshPending) return;
        }
        _ = RefreshNowAsync();
    }

    private void OnDebouncedRefreshTimerElapsed(object? state)
    {
        bool wasWakeRefresh;
        lock (_scheduleLock)
        {
            if (_disposed || _isSuspended) return;
            wasWakeRefresh = _wakeRefreshPending;
        }
        _ = RunDebouncedRefreshAsync(wasWakeRefresh);
    }

    private async Task RunDebouncedRefreshAsync(bool wasWakeRefresh)
    {
        try
        {
            await RefreshNowAsync();
        }
        finally
        {
            if (wasWakeRefresh)
            {
                lock (_scheduleLock)
                {
                    _wakeRefreshPending = false;
                }
            }
        }
    }

    public Task RefreshNowAsync() => RefreshNowAsync(DateTime.UtcNow);

    /// <summary>
    /// Updates the active custom device aliases (keyed by <see cref="CanonicalDeviceKey"/>) and
    /// immediately applies them to all live devices without altering underlying hardware names.
    /// </summary>
    public void ApplyCustomAliases(IReadOnlyDictionary<string, string>? aliases)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (aliases != null)
        {
            foreach (var kvp in aliases)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key)) continue;
                string? normalized = AppSettings.NormalizeAlias(kvp.Value);
                if (normalized != null)
                {
                    copy[kvp.Key.Trim()] = normalized;
                }
            }
        }

        bool changed;
        lock (_aliasLock)
        {
            changed = _customAliasesByKey.Count != copy.Count;
            if (!changed)
            {
                foreach (var kvp in copy)
                {
                    if (!_customAliasesByKey.TryGetValue(kvp.Key, out string? existing)
                        || !string.Equals(existing, kvp.Value, StringComparison.Ordinal))
                    {
                        changed = true;
                        break;
                    }
                }
            }
            _customAliasesByKey = copy;
        }

        if (!changed && Devices.Count == 0 && LastDiscoveredDevices.Count == 0)
            return;

        void UpdateLiveDevices()
        {
            foreach (var d in LastDiscoveredDevices)
            {
                string? target = ResolveAlias(d);
                if (!string.Equals(d.CustomAlias, target, StringComparison.Ordinal))
                    d.CustomAlias = target;
            }
            foreach (var d in Devices)
            {
                string? target = ResolveAlias(d);
                if (!string.Equals(d.CustomAlias, target, StringComparison.Ordinal))
                    d.CustomAlias = target;
            }
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            UpdateLiveDevices();
        }
        else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            dispatcher.Invoke(UpdateLiveDevices);
        }
    }

    private string? ResolveAlias(DeviceInfo device)
    {
        string key = CanonicalDeviceKey(device);
        lock (_aliasLock)
        {
            return _customAliasesByKey.TryGetValue(key, out string? alias) ? alias : null;
        }
    }

    private void ApplyAliasesToList(List<DeviceInfo> devices)
    {
        lock (_aliasLock)
        {
            if (_customAliasesByKey.Count == 0)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (devices[i].CustomAlias != null)
                        devices[i].CustomAlias = null;
                }
                return;
            }

            for (int i = 0; i < devices.Count; i++)
            {
                var dev = devices[i];
                string key = CanonicalDeviceKey(dev);
                string? target = _customAliasesByKey.TryGetValue(key, out string? alias) ? alias : null;
                if (!string.Equals(dev.CustomAlias, target, StringComparison.Ordinal))
                    dev.CustomAlias = target;
            }
        }
    }

    /// <summary>
    /// Toggles surfacing recently inactive devices (seen within the last 7 days) and immediately
    /// updates the observable <see cref="Devices"/> collection with zero hardware I/O latency.
    /// </summary>
    public void SetShowRecentlyInactiveDevices(bool show, DateTime? utcNow = null)
    {
        List<DeviceInfo> stabilizedSnapshot;
        DateTime effectiveNow;
        bool hasCompletedPoll;

        lock (_stateLock)
        {
            if (_showRecentlyInactiveDevices == show) return;
            _showRecentlyInactiveDevices = show;
            stabilizedSnapshot = _lastStabilizedDevices;
            hasCompletedPoll = _hasCompletedPoll;
            effectiveNow = utcNow ?? (_lastPollUtc != DateTime.MinValue ? _lastPollUtc : DateTime.UtcNow);
        }

        if (!hasCompletedPoll || _disposed) return;

        var visible = BuildVisibleDevices(stabilizedSnapshot, show, effectiveNow);
        ApplyAliasesToList(visible);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            SyncObservableCollection(visible);
        }
        else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            dispatcher.Invoke(() => SyncObservableCollection(visible));
        }
    }

    internal async Task RefreshNowAsync(DateTime nowUtc)
    {
        if (_disposed) return;
        if (!await _pollLock.WaitAsync(0)) return;

        try
        {
            var providers = EnsureProvidersInitialized();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            var tasks = new Task<IReadOnlyList<DeviceInfo>>[providers.Count];
            for (int i = 0; i < providers.Count; i++)
            {
                tasks[i] = SafePollAsync(providers[i], cts.Token);
            }

            var providerResults = await Task.WhenAll(tasks);

            int totalEstimated = 0;
            for (int i = 0; i < providerResults.Length; i++)
                totalEstimated += providerResults[i].Count;

            var allDiscovered = new List<DeviceInfo>(totalEstimated);
            for (int i = 0; i < providerResults.Length; i++)
                allDiscovered.AddRange(providerResults[i]);

            var merged = DeduplicateAndOrder(allDiscovered);
            List<DeviceInfo> stabilized;
            bool showInactive;
            lock (_stateLock)
            {
                stabilized = StabilizeDevicesLocked(merged, nowUtc);
                ApplyAliasesToList(stabilized);
                _lastStabilizedDevices = stabilized;
                _lastPollUtc = nowUtc;
                _hasCompletedPoll = true;
                LastDiscoveredDevices = stabilized;
                showInactive = _showRecentlyInactiveDevices;
            }

            // Record live readings & compute charging/discharge ETAs strictly for active devices
            foreach (var dev in stabilized)
            {
                if (!dev.IsConnectedOrCharging) continue;
                dev.ChargingEtaTooltip = _etaEstimator.GetChargingTooltip(dev);
                var insights = _historyService.RecordReading(dev, nowUtc);
                dev.DischargeEtaText = insights.DischargeEtaText;
                dev.LastSeenUtc = null;
                dev.LastSeenText = null;
            }

            var visible = BuildVisibleDevices(stabilized, showInactive, nowUtc);
            ApplyAliasesToList(visible);

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                SyncObservableCollection(visible);
            }
            else
            {
                dispatcher.Invoke(() => SyncObservableCollection(visible));
            }

            PollCompleted?.Invoke();
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private static async Task<IReadOnlyList<DeviceInfo>> SafePollAsync(IDeviceProvider provider, CancellationToken ct)
    {
        try
        {
            return await provider.PollDevicesAsync(ct);
        }
        catch
        {
            return Array.Empty<DeviceInfo>();
        }
    }

    /// <summary>
    /// Stabilizes device name, icon, category, battery, and Active/Inactive state across brief
    /// wireless idle/sleep cycles and polling contention for all providers.
    /// Must be called under <see cref="_stateLock"/>.
    /// </summary>
    private List<DeviceInfo> StabilizeDevicesLocked(List<DeviceInfo> devices, DateTime nowUtc)
    {
        var seenKeys = new HashSet<string>(devices.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var dev in devices)
        {
            string key = CanonicalDeviceKey(dev);
            seenKeys.Add(key);

            if (!_stabilityByKey.TryGetValue(key, out var rec))
            {
                rec = new DeviceStabilityRecord();
                _stabilityByKey[key] = rec;
            }

            // 1. Preserve resolved identity & icon — never downgrade to generic placeholders
            if (IsGenericPlaceholderName(dev.Name) && !string.IsNullOrWhiteSpace(rec.BestName))
            {
                dev.Name = rec.BestName!;
            }
            else if (!IsGenericPlaceholderName(dev.Name))
            {
                rec.BestName = dev.Name;
            }

            if (dev.Category == DeviceCategory.Generic && rec.BestCategory != DeviceCategory.Generic)
            {
                dev.Category = rec.BestCategory;
            }
            else if (dev.Category != DeviceCategory.Generic)
            {
                rec.BestCategory = dev.Category;
            }

            if (ScoreIconKeySpecificity(dev.IconKey) >= ScoreIconKeySpecificity(rec.BestIconKey) && !IsGenericIconKey(dev.IconKey))
            {
                rec.BestIconKey = dev.IconKey;
            }
            else if (!string.IsNullOrWhiteSpace(rec.BestIconKey))
            {
                dev.IconKey = rec.BestIconKey!;
            }
            else if (dev.IsConnectedOrCharging || _showRecentlyInactiveDevices)
            {
                string resolvedIcon = DeviceIconResolver.ResolveIconKey(dev.Name, dev.Brand, dev.Category);
                dev.IconKey = resolvedIcon;
                if (!IsGenericIconKey(resolvedIcon))
                    rec.BestIconKey = resolvedIcon;
            }

            if (!string.IsNullOrWhiteSpace(dev.ColorName))
                rec.BestColorName = dev.ColorName;
            else if (!string.IsNullOrWhiteSpace(rec.BestColorName))
                dev.ColorName = rec.BestColorName;

            if (!string.IsNullOrWhiteSpace(dev.HardwareModelCode))
                rec.BestHardwareModelCode = dev.HardwareModelCode;
            else if (!string.IsNullOrWhiteSpace(rec.BestHardwareModelCode))
                dev.HardwareModelCode = rec.BestHardwareModelCode;

            // 2. Preserve health metrics if a poll temporarily omits them
            if (dev.RelativeMaxCapacityPercent.HasValue)
                rec.LastRelativeMaxCapacityPercent = dev.RelativeMaxCapacityPercent;
            else if (rec.LastRelativeMaxCapacityPercent.HasValue)
                dev.RelativeMaxCapacityPercent = rec.LastRelativeMaxCapacityPercent;

            if (dev.ChargeCycleCount.HasValue)
                rec.LastChargeCycleCount = dev.ChargeCycleCount;
            else if (rec.LastChargeCycleCount.HasValue)
                dev.ChargeCycleCount = rec.LastChargeCycleCount;

            if (dev.DesignedCycleCount.HasValue)
                rec.LastDesignedCycleCount = dev.DesignedCycleCount;
            else if (rec.LastDesignedCycleCount.HasValue)
                dev.DesignedCycleCount = rec.LastDesignedCycleCount;

            if (dev.ReportedBatteryHealth.HasValue)
                rec.LastReportedBatteryHealth = dev.ReportedBatteryHealth;
            else if (rec.LastReportedBatteryHealth.HasValue)
                dev.ReportedBatteryHealth = rec.LastReportedBatteryHealth;

            // 3. Stabilize Active <-> Inactive transitions with sleep hysteresis
            if (dev.State is DeviceConnectionState.Connected or DeviceConnectionState.Charging)
            {
                rec.LastActiveUtc = nowUtc;
                if (dev.BatteryPercent.HasValue)
                {
                    rec.LastBatteryPercent = dev.BatteryPercent;
                    rec.LastKnownBatteryPercent = dev.BatteryPercent;
                }
                else if (rec.LastBatteryPercent.HasValue)
                {
                    dev.BatteryPercent = rec.LastBatteryPercent;
                }

                if (dev.LeftBatteryPercent.HasValue)
                {
                    rec.LastLeftBatteryPercent = dev.LeftBatteryPercent;
                    rec.LastKnownLeftBatteryPercent = dev.LeftBatteryPercent;
                    rec.LastIsLeftCharging = dev.IsLeftCharging;
                }
                else if (rec.LastLeftBatteryPercent.HasValue)
                {
                    dev.LeftBatteryPercent = rec.LastLeftBatteryPercent;
                    dev.IsLeftCharging = rec.LastIsLeftCharging;
                }

                if (dev.RightBatteryPercent.HasValue)
                {
                    rec.LastRightBatteryPercent = dev.RightBatteryPercent;
                    rec.LastKnownRightBatteryPercent = dev.RightBatteryPercent;
                    rec.LastIsRightCharging = dev.IsRightCharging;
                }
                else if (rec.LastRightBatteryPercent.HasValue)
                {
                    dev.RightBatteryPercent = rec.LastRightBatteryPercent;
                    dev.IsRightCharging = rec.LastIsRightCharging;
                }

                if (dev.CaseBatteryPercent.HasValue)
                {
                    rec.LastCaseBatteryPercent = dev.CaseBatteryPercent;
                    rec.LastKnownCaseBatteryPercent = dev.CaseBatteryPercent;
                    rec.LastIsCaseCharging = dev.IsCaseCharging;
                }
                else if (rec.LastCaseBatteryPercent.HasValue)
                {
                    dev.CaseBatteryPercent = rec.LastCaseBatteryPercent;
                    dev.IsCaseCharging = rec.LastIsCaseCharging;
                }

                if (dev.State == DeviceConnectionState.Charging)
                {
                    rec.LastChargingUtc = nowUtc;
                }
                else
                {
                    // Device explicitly responded as Connected (discharging) — clear charging immediately
                    rec.LastChargingUtc = null;
                }

                if (!string.IsNullOrWhiteSpace(dev.StatusDetail))
                    rec.LastStatusDetail = dev.StatusDetail;
            }
            else if (rec.LastActiveUtc.HasValue)
            {
                TimeSpan sinceActive = nowUtc - rec.LastActiveUtc.Value;
                if (sinceActive < _activeToInactiveGracePeriod)
                {
                    bool holdCharging = rec.LastChargingUtc.HasValue
                                        && (nowUtc - rec.LastChargingUtc.Value) < ChargingContentionGracePeriod;

                    dev.State = holdCharging ? DeviceConnectionState.Charging : DeviceConnectionState.Connected;
                    dev.IsCharging = holdCharging;

                    if (rec.LastBatteryPercent.HasValue)
                        dev.BatteryPercent = rec.LastBatteryPercent;
                    if (rec.LastLeftBatteryPercent.HasValue)
                    {
                        dev.LeftBatteryPercent = rec.LastLeftBatteryPercent;
                        dev.IsLeftCharging = rec.LastIsLeftCharging;
                    }
                    if (rec.LastRightBatteryPercent.HasValue)
                    {
                        dev.RightBatteryPercent = rec.LastRightBatteryPercent;
                        dev.IsRightCharging = rec.LastIsRightCharging;
                    }
                    if (rec.LastCaseBatteryPercent.HasValue)
                    {
                        dev.CaseBatteryPercent = rec.LastCaseBatteryPercent;
                        dev.IsCaseCharging = rec.LastIsCaseCharging;
                    }

                    if (string.IsNullOrWhiteSpace(dev.StatusDetail) && !string.IsNullOrWhiteSpace(rec.LastStatusDetail))
                        dev.StatusDetail = rec.LastStatusDetail;
                }
                else
                {
                    // Grace period expired — settle cleanly into Inactive without stale battery %
                    dev.State = DeviceConnectionState.Inactive;
                    dev.IsCharging = false;
                    dev.BatteryPercent = null;
                    dev.LeftBatteryPercent = null;
                    dev.IsLeftCharging = false;
                    dev.RightBatteryPercent = null;
                    dev.IsRightCharging = false;
                    dev.CaseBatteryPercent = null;
                    dev.IsCaseCharging = false;
                    rec.LastBatteryPercent = null;
                    rec.LastLeftBatteryPercent = null;
                    rec.LastIsLeftCharging = false;
                    rec.LastRightBatteryPercent = null;
                    rec.LastIsRightCharging = false;
                    rec.LastCaseBatteryPercent = null;
                    rec.LastIsCaseCharging = false;
                    rec.LastChargingUtc = null;
                }
            }
            else
            {
                // Device has not been connected — never display a stale cached battery reading
                dev.BatteryPercent = null;
                dev.IsCharging = false;
            }
        }

        // Remove stability records for devices that were physically unplugged or unpaired
        if (_stabilityByKey.Count > seenKeys.Count)
        {
            List<string>? staleKeys = null;
            foreach (var k in _stabilityByKey.Keys)
            {
                if (!seenKeys.Contains(k))
                {
                    staleKeys ??= new List<string>();
                    staleKeys.Add(k);
                }
            }
            if (staleKeys != null)
            {
                foreach (var k in staleKeys)
                    _stabilityByKey.Remove(k);
            }
        }

        return devices
            .OrderBy(d => d.State == DeviceConnectionState.Inactive ? 1 : 0)
            .ThenBy(d => d.SortPriority)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<DeviceInfo> BuildVisibleDevices(
        IReadOnlyList<DeviceInfo> stabilized,
        bool includeRecentlyInactive,
        DateTime nowUtc)
    {
        var active = new List<DeviceInfo>(stabilized.Count);
        for (int i = 0; i < stabilized.Count; i++)
        {
            if (stabilized[i].IsConnectedOrCharging)
            {
                active.Add(stabilized[i]);
            }
        }

        if (!includeRecentlyInactive)
        {
            return active;
        }

        var activeKeys = new HashSet<string>(active.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < active.Count; i++)
        {
            activeKeys.Add(CanonicalDeviceKey(active[i]));
        }

        DateTime cutoffUtc = nowUtc - _recentlyInactiveWindow;
        var inactiveByKey = new Dictionary<string, DeviceInfo>(StringComparer.OrdinalIgnoreCase);

        // Source 1: Inactive entries returned by live hardware providers that were seen within the recent window
        for (int i = 0; i < stabilized.Count; i++)
        {
            var dev = stabilized[i];
            if (!dev.IsInactive) continue;

            string key = CanonicalDeviceKey(dev);
            if (activeKeys.Contains(key) || inactiveByKey.ContainsKey(key)) continue;

            DeviceStabilityRecord? rec;
            lock (_stateLock)
            {
                _stabilityByKey.TryGetValue(key, out rec);
            }

            var histSnap = _historyService.TryGetRecentSnapshot(key, _recentlyInactiveWindow, nowUtc);
            var identity = _identityStore?.TryGet(key, dev.Id);

            DateTime? lastSeenUtc = PickMostRecentValidTimestamp(
                cutoffUtc,
                rec?.LastActiveUtc,
                histSnap?.LastSeenUtc,
                dev.LastSeenUtc,
                identity?.LastSeenUtc);

            if (!lastSeenUtc.HasValue)
            {
                // Ignore ancient paired entries that have never been seen active within the 7-day window
                continue;
            }

            bool preferRecBattery = rec?.LastActiveUtc != null
                && (histSnap == null || rec.LastActiveUtc.Value >= histSnap.LastSeenUtc);

            int? lastPct = preferRecBattery
                ? (rec?.LastKnownBatteryPercent ?? histSnap?.BatteryPercent ?? dev.BatteryPercent)
                : (histSnap?.BatteryPercent ?? rec?.LastKnownBatteryPercent ?? dev.BatteryPercent);
            int? lastLeft = preferRecBattery
                ? (rec?.LastKnownLeftBatteryPercent ?? histSnap?.LeftBatteryPercent ?? dev.LeftBatteryPercent)
                : (histSnap?.LeftBatteryPercent ?? rec?.LastKnownLeftBatteryPercent ?? dev.LeftBatteryPercent);
            int? lastRight = preferRecBattery
                ? (rec?.LastKnownRightBatteryPercent ?? histSnap?.RightBatteryPercent ?? dev.RightBatteryPercent)
                : (histSnap?.RightBatteryPercent ?? rec?.LastKnownRightBatteryPercent ?? dev.RightBatteryPercent);
            int? lastCase = preferRecBattery
                ? (rec?.LastKnownCaseBatteryPercent ?? histSnap?.CaseBatteryPercent ?? dev.CaseBatteryPercent)
                : (histSnap?.CaseBatteryPercent ?? rec?.LastKnownCaseBatteryPercent ?? dev.CaseBatteryPercent);

            string name = !IsGenericPlaceholderName(dev.Name)
                ? dev.Name
                : (!string.IsNullOrWhiteSpace(rec?.BestName) ? rec!.BestName! : histSnap?.Name ?? dev.Name);
            string brand = !string.IsNullOrWhiteSpace(dev.Brand) ? dev.Brand : (histSnap?.Brand ?? string.Empty);
            DeviceCategory category = dev.Category != DeviceCategory.Generic
                ? dev.Category
                : (rec != null && rec.BestCategory != DeviceCategory.Generic ? rec.BestCategory : (histSnap?.Category ?? DeviceCategory.Generic));
            string iconKey = PickBestIconKey(dev.IconKey, rec?.BestIconKey, histSnap?.IconKey, identity?.IconVariantKey, name, brand, category);

            inactiveByKey[key] = new DeviceInfo
            {
                Id = dev.Id,
                Name = name,
                Brand = brand,
                Category = category,
                State = DeviceConnectionState.Inactive,
                BatteryPercent = lastPct,
                IsCharging = false,
                LeftBatteryPercent = lastLeft,
                IsLeftCharging = false,
                RightBatteryPercent = lastRight,
                IsRightCharging = false,
                CaseBatteryPercent = lastCase,
                IsCaseCharging = false,
                ConnectionType = dev.ConnectionType,
                ConnectionLabel = !string.IsNullOrWhiteSpace(dev.ConnectionLabel) ? dev.ConnectionLabel : (histSnap?.ConnectionLabel ?? string.Empty),
                IconKey = iconKey,
                ColorName = dev.ColorName ?? rec?.BestColorName ?? histSnap?.ColorName ?? identity?.ColorName,
                HardwareModelCode = dev.HardwareModelCode ?? rec?.BestHardwareModelCode ?? histSnap?.HardwareModelCode ?? identity?.ModelCode,
                ChargingEtaTooltip = null,
                DischargeEtaText = null,
                StatusDetail = null,
                RelativeMaxCapacityPercent = dev.RelativeMaxCapacityPercent ?? rec?.LastRelativeMaxCapacityPercent ?? histSnap?.RelativeMaxCapacityPercent,
                ChargeCycleCount = dev.ChargeCycleCount ?? rec?.LastChargeCycleCount ?? histSnap?.ChargeCycleCount,
                DesignedCycleCount = dev.DesignedCycleCount ?? rec?.LastDesignedCycleCount ?? histSnap?.DesignedCycleCount,
                ReportedBatteryHealth = dev.ReportedBatteryHealth ?? rec?.LastReportedBatteryHealth,
                SortPriority = dev.SortPriority,
                LastSeenUtc = lastSeenUtc.Value,
                LastSeenText = BatteryHistoryService.FormatLastSeen(lastSeenUtc.Value, nowUtc),
                LastUpdated = lastSeenUtc.Value
            };
        }

        // Source 2: Persisted recent snapshots from BatteryHistoryService (e.g. unplugged dongles or BT devices out of range)
        var recentSnapshots = _historyService.GetRecentDeviceSnapshots(_recentlyInactiveWindow, nowUtc);
        foreach (var (key, snap) in recentSnapshots)
        {
            if (activeKeys.Contains(key) || inactiveByKey.ContainsKey(key)) continue;
            if (string.IsNullOrWhiteSpace(snap.Name)) continue;

            var identity = _identityStore?.TryGet(key, snap.Id);
            string iconKey = PickBestIconKey(snap.IconKey, null, null, identity?.IconVariantKey, snap.Name, snap.Brand, snap.Category);

            inactiveByKey[key] = new DeviceInfo
            {
                Id = !string.IsNullOrWhiteSpace(snap.Id) ? snap.Id : $"recent:{key}",
                Name = snap.Name,
                Brand = snap.Brand,
                Category = snap.Category,
                State = DeviceConnectionState.Inactive,
                BatteryPercent = snap.BatteryPercent,
                IsCharging = false,
                LeftBatteryPercent = snap.LeftBatteryPercent,
                IsLeftCharging = false,
                RightBatteryPercent = snap.RightBatteryPercent,
                IsRightCharging = false,
                CaseBatteryPercent = snap.CaseBatteryPercent,
                IsCaseCharging = false,
                ConnectionType = snap.ConnectionType,
                ConnectionLabel = snap.ConnectionLabel,
                IconKey = iconKey,
                ColorName = snap.ColorName ?? identity?.ColorName,
                HardwareModelCode = snap.HardwareModelCode ?? identity?.ModelCode,
                ChargingEtaTooltip = null,
                DischargeEtaText = null,
                StatusDetail = null,
                RelativeMaxCapacityPercent = snap.RelativeMaxCapacityPercent,
                ChargeCycleCount = snap.ChargeCycleCount,
                DesignedCycleCount = snap.DesignedCycleCount,
                SortPriority = snap.SortPriority,
                LastSeenUtc = snap.LastSeenUtc,
                LastSeenText = BatteryHistoryService.FormatLastSeen(snap.LastSeenUtc, nowUtc),
                LastUpdated = snap.LastSeenUtc
            };
        }

        if (inactiveByKey.Count == 0)
        {
            return active;
        }

        var combined = new List<DeviceInfo>(active.Count + inactiveByKey.Count);
        combined.AddRange(active);
        combined.AddRange(
            inactiveByKey.Values
                .OrderByDescending(d => d.LastSeenUtc ?? DateTime.MinValue)
                .ThenBy(d => d.SortPriority)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase));
        return combined;
    }

    private static DateTime? PickMostRecentValidTimestamp(DateTime cutoffUtc, params DateTime?[] candidates)
    {
        DateTime? best = null;
        foreach (var ts in candidates)
        {
            if (!ts.HasValue || ts.Value == DateTime.MinValue || ts.Value < cutoffUtc) continue;
            if (!best.HasValue || ts.Value > best.Value)
            {
                best = ts.Value;
            }
        }
        return best;
    }

    private static string PickBestIconKey(
        string? primary,
        string? secondary,
        string? tertiary,
        string? identityVariant,
        string name,
        string brand,
        DeviceCategory category)
    {
        string? best = null;
        int bestScore = -1;
        foreach (var candidate in new[] { primary, secondary, tertiary, identityVariant })
        {
            int score = ScoreIconKeySpecificity(candidate);
            if (!string.IsNullOrWhiteSpace(candidate) && score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        if (bestScore > 0 && !string.IsNullOrWhiteSpace(best))
        {
            return best!;
        }

        return DeviceIconResolver.ResolveIconKey(name, brand, category);
    }

    private static bool IsGenericPlaceholderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        string trimmed = name.Trim();
        return trimmed.StartsWith("Logitech Device", StringComparison.OrdinalIgnoreCase)
               || trimmed.Equals("Wireless Device", StringComparison.OrdinalIgnoreCase)
               || trimmed.Equals("Unknown Device", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGenericIconKey(string? iconKey) =>
        string.IsNullOrWhiteSpace(iconKey)
        || iconKey.StartsWith("generic", StringComparison.OrdinalIgnoreCase);

    private static int ScoreIconKeySpecificity(string? iconKey)
    {
        if (IsGenericIconKey(iconKey)) return 0;
        if (iconKey!.StartsWith("logi:", StringComparison.OrdinalIgnoreCase))
        {
            // logi:<depot>:<ext>|<fallback> with non-empty ext has highest specificity
            int pipe = iconKey.IndexOf('|');
            string core = pipe >= 0 ? iconKey[5..pipe] : iconKey[5..];
            int colon = core.IndexOf(':');
            return (colon >= 0 && colon + 1 < core.Length) ? 30 : 20;
        }
        if (iconKey.StartsWith("airpods_max:", StringComparison.OrdinalIgnoreCase))
            return 30;
        return 10;
    }

    private static List<DeviceInfo> DeduplicateAndOrder(List<DeviceInfo> discovered)
    {
        // Deduplicate devices that appear on multiple transports simultaneously
        // (e.g., Razer DeathAdder V4 Pro plugged in wired + dongle plugged in, or MX Master on Bolt + BT)
        var byCanonicalName = new Dictionary<string, DeviceInfo>(discovered.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var dev in discovered)
        {
            string key = CanonicalDeviceKey(dev);
            if (!byCanonicalName.TryGetValue(key, out var existing))
            {
                byCanonicalName[key] = dev;
                continue;
            }

            // Prefer the actively charging or connected transport over an inactive one
            int newScore = ScoreTransport(dev);
            int oldScore = ScoreTransport(existing);
            if (newScore > oldScore)
            {
                // Preserve last known battery & health telemetry if the winning transport doesn't have them
                if (!dev.BatteryPercent.HasValue && existing.BatteryPercent.HasValue)
                    dev.BatteryPercent = existing.BatteryPercent;
                MergeHealthTelemetry(target: dev, source: existing);
                byCanonicalName[key] = dev;
            }
            else
            {
                if (!existing.BatteryPercent.HasValue && dev.BatteryPercent.HasValue)
                    existing.BatteryPercent = dev.BatteryPercent;
                MergeHealthTelemetry(target: existing, source: dev);
            }
        }

        return byCanonicalName.Values
            .OrderBy(d => d.State == DeviceConnectionState.Inactive ? 1 : 0)
            .ThenBy(d => d.SortPriority)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void MergeHealthTelemetry(DeviceInfo target, DeviceInfo source)
    {
        if (ScoreIconKeySpecificity(source.IconKey) > ScoreIconKeySpecificity(target.IconKey))
            target.IconKey = source.IconKey;
        if (string.IsNullOrWhiteSpace(target.ColorName) && !string.IsNullOrWhiteSpace(source.ColorName))
            target.ColorName = source.ColorName;
        if (string.IsNullOrWhiteSpace(target.HardwareModelCode) && !string.IsNullOrWhiteSpace(source.HardwareModelCode))
            target.HardwareModelCode = source.HardwareModelCode;
        if (!target.RelativeMaxCapacityPercent.HasValue && source.RelativeMaxCapacityPercent.HasValue)
            target.RelativeMaxCapacityPercent = source.RelativeMaxCapacityPercent;
        if (!target.ChargeCycleCount.HasValue && source.ChargeCycleCount.HasValue)
            target.ChargeCycleCount = source.ChargeCycleCount;
        if (!target.DesignedCycleCount.HasValue && source.DesignedCycleCount.HasValue)
            target.DesignedCycleCount = source.DesignedCycleCount;
        if (!target.ReportedBatteryHealth.HasValue && source.ReportedBatteryHealth.HasValue)
            target.ReportedBatteryHealth = source.ReportedBatteryHealth;
    }

    internal static string CanonicalDeviceKey(DeviceInfo dev)
    {
        string clean = dev.Name.Trim().ToLowerInvariant();
        if (clean.Contains("deathadder v4 pro")) return "razer_deathadder_v4_pro";
        if (clean.Contains("mx master 4")) return "logi_mx_master_4";
        if (clean.Contains("mx master 3s")) return "logi_mx_master_3s";
        if (clean.Contains("mx anywhere 3s")) return "logi_mx_anywhere_3s";
        if (clean.Contains("q11 ultra")) return "keychron_q11_ultra_8k";
        if (clean.Contains("airpods max")) return "apple_airpods_max";
        return dev.Id;
    }

    private static int ScoreTransport(DeviceInfo d)
    {
        int score = d.State switch
        {
            DeviceConnectionState.Charging => 300,
            DeviceConnectionState.Connected => 200,
            _ => 50
        };
        if (d.BatteryPercent.HasValue) score += 40;
        if (d.ConnectionType is ConnectionType.LogiBolt or ConnectionType.RazerHyperPolling or ConnectionType.KeychronUltraLink)
            score += 10;
        return score;
    }

    private void SyncObservableCollection(List<DeviceInfo> latest)
    {
        bool structuralChange = false;
        IsBatchUpdating = true;
        try
        {
            // Fast initial population: emit a single Reset instead of N incremental Add layout invalidations
            if (_devices.Count == 0 && latest.Count > 1)
            {
                _devices.ReplaceAll(latest);
                structuralChange = true;
            }
            else
            {
            var latestKeys = new HashSet<string>(latest.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < latest.Count; i++)
            {
                latestKeys.Add(CanonicalDeviceKey(latest[i]));
            }

            // 1. Remove devices that are no longer connected/active on this computer
            for (int i = Devices.Count - 1; i >= 0; i--)
            {
                string key = CanonicalDeviceKey(Devices[i]);
                if (!latestKeys.Contains(key))
                {
                    Devices.RemoveAt(i);
                    structuralChange = true;
                }
            }

            // Build O(1) lookup maps for remaining devices
            var existingByKey = new Dictionary<string, DeviceInfo>(Devices.Count, StringComparer.OrdinalIgnoreCase);
            var existingById = new Dictionary<string, DeviceInfo>(Devices.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Devices.Count; i++)
            {
                var d = Devices[i];
                existingByKey.TryAdd(CanonicalDeviceKey(d), d);
                if (!string.IsNullOrEmpty(d.Id))
                    existingById.TryAdd(d.Id, d);
            }

            // 2. Update existing in-place (preserves visual trees & hover tooltips!) or insert new ones
            for (int targetIdx = 0; targetIdx < latest.Count; targetIdx++)
            {
                var incoming = latest[targetIdx];
                string key = CanonicalDeviceKey(incoming);

                if (!existingByKey.TryGetValue(key, out var existing)
                    && (string.IsNullOrEmpty(incoming.Id) || !existingById.TryGetValue(incoming.Id, out existing)))
                {
                    if (targetIdx <= Devices.Count)
                        Devices.Insert(targetIdx, incoming);
                    else
                        Devices.Add(incoming);

                    existingByKey[key] = incoming;
                    if (!string.IsNullOrEmpty(incoming.Id))
                        existingById[incoming.Id] = incoming;
                    structuralChange = true;
                    continue;
                }

                // Keep custom alias synchronized without unnecessarily bumping LastUpdated telemetry timestamp
                if (!string.Equals(existing.CustomAlias, incoming.CustomAlias, StringComparison.Ordinal))
                {
                    existing.CustomAlias = incoming.CustomAlias;
                }

                // Keep observable ordering aligned (active devices first, recently inactive devices after)
                int currentIdx = Devices.IndexOf(existing);
                if (currentIdx >= 0 && currentIdx != targetIdx && targetIdx < Devices.Count)
                {
                    Devices.Move(currentIdx, targetIdx);
                    structuralChange = true;
                }

                // Only update LastUpdated when meaningful state/telemetry changed to avoid idle binding churn
                bool changed = existing.Name != incoming.Name
                               || existing.Brand != incoming.Brand
                               || existing.Category != incoming.Category
                               || existing.State != incoming.State
                               || existing.BatteryPercent != incoming.BatteryPercent
                               || existing.IsCharging != incoming.IsCharging
                               || existing.LeftBatteryPercent != incoming.LeftBatteryPercent
                               || existing.IsLeftCharging != incoming.IsLeftCharging
                               || existing.RightBatteryPercent != incoming.RightBatteryPercent
                               || existing.IsRightCharging != incoming.IsRightCharging
                               || existing.CaseBatteryPercent != incoming.CaseBatteryPercent
                               || existing.IsCaseCharging != incoming.IsCaseCharging
                               || existing.ConnectionType != incoming.ConnectionType
                               || existing.ConnectionLabel != incoming.ConnectionLabel
                               || existing.IconKey != incoming.IconKey
                               || existing.ColorName != incoming.ColorName
                               || existing.HardwareModelCode != incoming.HardwareModelCode
                               || existing.ChargingEtaTooltip != incoming.ChargingEtaTooltip
                               || existing.DischargeEtaText != incoming.DischargeEtaText
                               || existing.StatusDetail != incoming.StatusDetail
                               || existing.LastSeenUtc != incoming.LastSeenUtc
                               || existing.LastSeenText != incoming.LastSeenText
                               || existing.RelativeMaxCapacityPercent != incoming.RelativeMaxCapacityPercent
                               || existing.ChargeCycleCount != incoming.ChargeCycleCount
                               || existing.DesignedCycleCount != incoming.DesignedCycleCount
                               || existing.ReportedBatteryHealth != incoming.ReportedBatteryHealth;

                if (!changed) continue;

                if (existing.State != incoming.State) structuralChange = true;

                existing.Name = incoming.Name;
                existing.Brand = incoming.Brand;
                existing.Category = incoming.Category;
                existing.State = incoming.State;
                existing.BatteryPercent = incoming.BatteryPercent;
                existing.IsCharging = incoming.IsCharging;
                existing.LeftBatteryPercent = incoming.LeftBatteryPercent;
                existing.IsLeftCharging = incoming.IsLeftCharging;
                existing.RightBatteryPercent = incoming.RightBatteryPercent;
                existing.IsRightCharging = incoming.IsRightCharging;
                existing.CaseBatteryPercent = incoming.CaseBatteryPercent;
                existing.IsCaseCharging = incoming.IsCaseCharging;
                existing.ConnectionType = incoming.ConnectionType;
                existing.ConnectionLabel = incoming.ConnectionLabel;
                existing.IconKey = incoming.IconKey;
                existing.ColorName = incoming.ColorName;
                existing.HardwareModelCode = incoming.HardwareModelCode;
                existing.ChargingEtaTooltip = incoming.ChargingEtaTooltip;
                existing.DischargeEtaText = incoming.DischargeEtaText;
                existing.StatusDetail = incoming.StatusDetail;
                existing.LastSeenUtc = incoming.LastSeenUtc;
                existing.LastSeenText = incoming.LastSeenText;
                existing.RelativeMaxCapacityPercent = incoming.RelativeMaxCapacityPercent;
                existing.ChargeCycleCount = incoming.ChargeCycleCount;
                existing.DesignedCycleCount = incoming.DesignedCycleCount;
                existing.ReportedBatteryHealth = incoming.ReportedBatteryHealth;
                existing.LastUpdated = incoming.LastUpdated;
            }
            }
        }
        finally
        {
            IsBatchUpdating = false;
        }

        if (structuralChange)
        {
            DevicesBatchSynced?.Invoke();
        }
    }

    private void NotifyProvidersWakeOrHotPlug(DateTime utcNow)
    {
        var providers = _providers;
        if (providers == null) return;
        foreach (var p in providers)
        {
            if (p is IHardwareTelemetryProvider telemetryProvider)
            {
                try { telemetryProvider.NotifyWakeOrHotPlug(utcNow); } catch { }
            }
        }
    }

    private void NotifyProvidersSystemSuspend()
    {
        var providers = _providers;
        if (providers == null) return;
        foreach (var p in providers)
        {
            if (p is IHardwareTelemetryProvider telemetryProvider)
            {
                try { telemetryProvider.NotifySystemSuspend(); } catch { }
            }
        }
    }

    private void NotifyProvidersSystemResume(DateTime utcNow)
    {
        var providers = _providers;
        if (providers == null) return;
        foreach (var p in providers)
        {
            if (p is IHardwareTelemetryProvider telemetryProvider)
            {
                try { telemetryProvider.NotifySystemResume(utcNow); } catch { }
            }
        }
    }

    public IReadOnlyList<ProviderIoSnapshot> GetHardwareIoTelemetrySnapshots()
    {
        var providers = _providers;
        if (providers == null) return Array.Empty<ProviderIoSnapshot>();
        var list = new List<ProviderIoSnapshot>();
        foreach (var p in providers)
        {
            if (p is IHardwareTelemetryProvider telemetryProvider)
            {
                list.Add(telemetryProvider.GetIoTelemetrySnapshot());
            }
        }
        return list;
    }

    public IReadOnlyList<string> GetAppleBeaconDiagnostics() =>
        _providers?.OfType<BluetoothBatteryProvider>().FirstOrDefault()?.GetObservedAppleBeacons()
        ?? Array.Empty<string>();

    public void Dispose()
    {
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _disposed = true;
            _pollTimer.Dispose();
            _debouncedRefreshTimer.Dispose();
        }
        if (_providers != null)
        {
            foreach (var p in _providers)
            {
                if (p is BluetoothBatteryProvider bt)
                {
                    bt.PassiveBeaconStateChanged -= NotifyPassiveTelemetryChanged;
                }
                try { p.Dispose(); } catch { }
            }
        }
        if (_ownsHistoryService)
        {
            _historyService.Dispose();
        }
        _pollLock.Dispose();
    }
}
