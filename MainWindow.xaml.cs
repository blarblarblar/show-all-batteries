using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using ShowAllBatteries.Controls;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Forms = System.Windows.Forms;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

namespace ShowAllBatteries;

public partial class MainWindow : Window
{
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int SPI_SETWORKAREA = 0x002F;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly TimeSpan BackgroundMemorySettleDelay = TimeSpan.FromSeconds(2.5);

    // Microsoft Fluent Motion constants (Directionality & Gravity)
    private const double ForwardInOffsetY = 92.0;
    private const double BackwardOutOffsetY = 88.0;
    private static readonly TimeSpan ForwardInDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ForwardInFadeDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan BackwardOutDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan BackwardInDuration = TimeSpan.FromMilliseconds(240);

    private static readonly IEasingFunction DecelerateEase = CreateDecelerateEase();
    private static readonly IEasingFunction AccelerateEase = CreateAccelerateEase();

    private static ImageSource? _cachedWindowIcon;
    private static ImageSource? _cachedTitleBarIcon;

    private void ApplyCachedWindowIcons()
    {
        _cachedWindowIcon ??= LoadFrozenWindowIcon();
        _cachedTitleBarIcon ??= LoadFrozenTitleBarIcon();
        if (_cachedWindowIcon != null) Icon = _cachedWindowIcon;
        if (_cachedTitleBarIcon != null) TitleBarAppIconImage.Source = _cachedTitleBarIcon;
    }

    private static ImageSource? LoadFrozenWindowIcon()
    {
        try
        {
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(
                new Uri("pack://application:,,,/ShowAllBatteries;component/Assets/app_icon.ico", UriKind.Absolute),
                System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            if (frame.CanFreeze) frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? LoadFrozenTitleBarIcon()
    {
        try
        {
            var bi = new System.Windows.Media.Imaging.BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri("pack://application:,,,/ShowAllBatteries;component/Assets/app_icon.png", UriKind.Absolute);
            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 48;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static IEasingFunction CreateDecelerateEase()
    {
        var ease = new PowerEase { Power = 3.2, EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static IEasingFunction CreateAccelerateEase()
    {
        var ease = new PowerEase { Power = 2.4, EasingMode = EasingMode.EaseIn };
        ease.Freeze();
        return ease;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private readonly DeviceMonitorService _monitor;
    private readonly SettingsService _settingsService;
    private readonly StartupRegistrationService _startupService;
    private readonly UserNotificationStateService _notificationStateService;
    private readonly CompanionAlertService _companionAlertService;
    private readonly TaskbarEnvironmentService _taskbarEnvironment;
    private readonly LowBatteryAlertService _alertService = new();
    private readonly LowBatteryNoticeManager _noticeManager;
    private readonly bool _ownsMonitor;
    private readonly bool _autoStartMonitor;
    private readonly bool _persistSettings;
    private readonly bool _enableCompanionBannerProbing;
    private readonly ObservableCollection<DeviceInfo> _previewDevices = new();
    private readonly BatchObservableCollection<DeviceInfo> _activeDashboardDevices = new();
    private readonly BatchObservableCollection<DeviceInfo> _inactiveDashboardDevices = new();
    private readonly HashSet<string> _companionProbedDeviceKeys = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings _settings;
    private DeviceDetailView? _deviceDetailView;
    private SettingsView? _settingsView;
    private TrayFlyoutWindow? _trayFlyout;
    private InlineBatteryStripWindow? _inlineStrip;
    private DeviceInfo? _selectedDevice;
    private DeviceInfo? _bannerDevice;
    private IReadOnlyList<CompanionAppAlertSource> _bannerUnmutedSources = Array.Empty<CompanionAppAlertSource>();
    private bool _isSettingsOpen;
    private bool _applyingFromSettingsView;
    private bool _isNavPaneExpanded = true;
    private bool _syncingHeaderToggles;
    private int _navTransitionGeneration;

    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _inlineStripMenuItem;
    private Forms.ToolStripMenuItem? _lowNoticesMenuItem;
    private Forms.ToolStripMenuItem? _fullChargeNoticesMenuItem;
    private bool _syncingTrayMenu;
    private IntPtr _trayIconHandle;
    private TrayIconState _lastTrayIconState = TrayIconState.StaticDefault;
    private string? _lastTrayTooltipText;

    private bool _monitoringStarted;
    private bool _startMinimized;
    private bool _uiInitialized;
    private bool _deferInlineStripUntilFirstPoll;
    private bool _trayMenuPopulated;
    private bool _suppressBatchSyncOnce;
    private DateTime? _lastPollCompletedAt;
    private bool _wasInBackground;
    private bool _reallyExiting;
    private bool _resourcesCleanedUp;
    private bool _powerModeHooked;
    private bool _wpfHandledWheel;
    private long _wpfHandledWheelTicks;
    private HwndSource? _hwndSource;
    private BackgroundWin32MessageSink? _backgroundMessageSink;
    private System.Threading.Timer? _backgroundSettleTimer;

    public DeviceMonitorService Monitor => _monitor;
    internal LowBatteryAlertService AlertService => _alertService;
    internal LowBatteryNoticeManager NoticeManager => _noticeManager;
    internal bool IsPowerModeHooked => _powerModeHooked;
    public DeviceInfo? SelectedDevice => _selectedDevice;
    public DeviceDetailView? DetailView => _deviceDetailView;
    public SettingsView? SettingsPanelView => _settingsView;
    public TrayFlyoutWindow? TrayFlyout => _trayFlyout;
    public InlineBatteryStripWindow? InlineStrip => _inlineStrip;
    public TaskbarEnvironmentService TaskbarEnvironment => _taskbarEnvironment;
    internal TrayIconState LastTrayIconState => _lastTrayIconState;
    public AppSettings CurrentSettings => _settings;
    public bool IsSettingsOpen => _isSettingsOpen;
    public bool IsCompanionBannerVisible => CompanionAlertBanner.Visibility == Visibility.Visible;
    public ItemsControl DevicesListControl => DevicesItemsControl;
    internal ItemsControl NavDevicesListControl => NavDevicesItemsControl;
    public ItemsControl InactiveDevicesListControl => InactiveDevicesItemsControl;
    public bool IsRecentlyInactiveSectionVisible => RecentlyInactiveSection.Visibility == Visibility.Visible;
    public bool IsShowInactiveToggleChecked => ShowInactiveToggle.IsChecked == true;

    public MainWindow()
        : this(monitor: null, autoStartMonitor: true, createTrayIcon: true)
    {
    }

    public MainWindow(
        DeviceMonitorService? monitor,
        bool autoStartMonitor = true,
        bool createTrayIcon = true,
        bool? enableLowBatteryNotices = null,
        AppSettings? initialSettings = null,
        SettingsService? settingsService = null,
        UserNotificationStateService? notificationStateService = null,
        CompanionAlertService? companionAlertService = null,
        TaskbarEnvironmentService? taskbarEnvironment = null,
        bool startMinimized = false)
    {
        _startMinimized = startMinimized;

        _monitor = monitor ?? new DeviceMonitorService();
        _settingsService = settingsService ?? new SettingsService();
        _startupService = new StartupRegistrationService();
        _notificationStateService = notificationStateService ?? new UserNotificationStateService();
        _companionAlertService = companionAlertService ?? new CompanionAlertService();
        _taskbarEnvironment = taskbarEnvironment ?? new TaskbarEnvironmentService();
        _ownsMonitor = monitor == null;
        _autoStartMonitor = autoStartMonitor;
        _persistSettings = createTrayIcon || settingsService != null;
        _enableCompanionBannerProbing = createTrayIcon || companionAlertService != null;

        _settings = initialSettings != null
            ? initialSettings.Clone().Normalize()
            : (createTrayIcon || settingsService != null ? _settingsService.Load() : AppSettings.CreateDefaults());

        if (enableLowBatteryNotices.HasValue)
        {
            _settings.LowBatteryNoticesEnabled = enableLowBatteryNotices.Value;
        }

        _noticeManager = new LowBatteryNoticeManager(
            OnNoticeInspectDevice,
            OnNoticeSnoozeProlongedNudge,
            OnNoticeMuteProlongedNudgeDevice)
        {
            IsEnabled = enableLowBatteryNotices ?? createTrayIcon
        };

        if (!startMinimized)
        {
            InitializeComponent();
            _uiInitialized = true;
            ApplyCachedWindowIcons();
            DevicesItemsControl.ItemsSource = _monitor.Devices;
            NavDevicesItemsControl.ItemsSource = _monitor.Devices;
        }

        ApplySettings(_settings, persist: false, deferInlineStrip: true);
        if (_uiInitialized)
        {
            SyncDashboardSections();
        }

        _monitor.Devices.CollectionChanged += OnDevicesCollectionChanged;
        _monitor.DevicesBatchSynced += OnDevicesBatchSynced;
        _monitor.PollCompleted += OnPollCompleted;

        ThemeManager.ThemeChanged += OnThemeChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _powerModeHooked = true;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        IsVisibleChanged += OnWindowVisibilityOrStateChanged;
        StateChanged += OnWindowStateChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        PreviewMouseWheel += OnWindowPreviewMouseWheel;
        MouseDown += OnWindowMouseDown;

        if (createTrayIcon)
        {
            _backgroundSettleTimer = new System.Threading.Timer(OnBackgroundMemorySettleElapsed, null, Timeout.Infinite, Timeout.Infinite);
            InitializeTrayIcon();
            if (startMinimized)
            {
                EnsureBackgroundMessageSink();
            }
        }
    }

    public void StartMonitoring(bool startInForeground = true)
    {
        if (_monitoringStarted) return;
        _monitoringStarted = true;
        _wasInBackground = !startInForeground;
        _monitor.Start(startInForeground);
    }

    private void EnsureUiInitialized()
    {
        if (_uiInitialized) return;
        _uiInitialized = true;

        InitializeComponent();
        ApplyCachedWindowIcons();
        DevicesItemsControl.ItemsSource = _monitor.Devices;
        NavDevicesItemsControl.ItemsSource = _monitor.Devices;

        _syncingHeaderToggles = true;
        try
        {
            ShowInactiveToggle.IsChecked = _settings.ShowRecentlyInactiveDevices;
        }
        finally
        {
            _syncingHeaderToggles = false;
        }

        if (_lastPollCompletedAt.HasValue)
        {
            LastUpdatedText.Text = $"Updated {_lastPollCompletedAt.Value:h:mm:ss tt}";
        }

        SyncDashboardSections();
        UpdateSummaryUi();
        RefreshCompanionBanner(onlyCheckNewDevices: false);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        DisposeBackgroundMessageSink();
        EnsureUiInitialized();
        ApplyWindowBackdrop();

        // Hook WM_DEVICECHANGE (instant USB/BT hardware refresh) & WM_SETTINGCHANGE (live Windows theme sync)
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private sealed class BackgroundWin32MessageSink : Forms.NativeWindow, IDisposable
    {
        private readonly MainWindow _owner;

        public BackgroundWin32MessageSink(MainWindow owner)
        {
            _owner = owner;
            CreateHandle(new Forms.CreateParams
            {
                Caption = "ShowAllBatteriesMsgSink",
                X = 0,
                Y = 0,
                Width = 0,
                Height = 0,
                Style = 0,
                ExStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                Parent = IntPtr.Zero
            });
        }

        protected override void WndProc(ref Forms.Message m)
        {
            bool handled = false;
            _owner.WndProc(m.HWnd, m.Msg, m.WParam, m.LParam, ref handled);
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }

    private void EnsureBackgroundMessageSink()
    {
        if (_backgroundMessageSink != null || _hwndSource != null) return;
        try
        {
            _backgroundMessageSink = new BackgroundWin32MessageSink(this);
        }
        catch
        {
            _backgroundMessageSink = null;
        }
    }

    private void DisposeBackgroundMessageSink()
    {
        if (_backgroundMessageSink == null) return;
        try
        {
            _backgroundMessageSink.Dispose();
        }
        catch { }
        _backgroundMessageSink = null;
    }

    private void ScheduleBackgroundMemorySettle()
    {
        if (_resourcesCleanedUp || _backgroundSettleTimer == null) return;
        try
        {
            _backgroundSettleTimer.Change(BackgroundMemorySettleDelay, Timeout.InfiniteTimeSpan);
        }
        catch { }
    }

    private void CancelBackgroundMemorySettle()
    {
        if (_backgroundSettleTimer == null) return;
        try
        {
            _backgroundSettleTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch { }
    }

    private void OnBackgroundMemorySettleElapsed(object? state)
    {
        if (_resourcesCleanedUp || !_wasInBackground) return;
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch
        {
            // Best-effort working-set trim of cold startup/shader-compiler pages
        }
    }

    private bool _lastBackdropAcrylic = true;

    private void ApplyWindowBackdrop()
    {
        bool acrylicActive = ThemeManager.ApplyWindowBackdrop(
            this,
            enableAcrylic: true,
            roundCorners: true,
            hideNativeCaptionButtons: true);
        if (acrylicActive != _lastBackdropAcrylic)
        {
            _lastBackdropAcrylic = acrylicActive;
            RootBackdropGrid.SetResourceReference(
                System.Windows.Controls.Panel.BackgroundProperty,
                acrylicActive ? "AppBackdropTintBrush" : "AppBackdropSolidBrush");
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        void RefreshThemeVisuals()
        {
            if (_uiInitialized)
            {
                ApplyWindowBackdrop();
            }
            DeviceCardControl.RefreshSharedThemeResources();
            NavDeviceItemControl.RefreshSharedThemeResources();
            if (_uiInitialized && IsLoaded)
            {
                RefreshThemeDependentControls(this);
            }
            _deviceDetailView?.RefreshThemeVisuals();
            _trayFlyout?.ApplyThemeBackdrop();
            _inlineStrip?.RefreshTheme();
            _noticeManager.ApplyThemeToActiveNotices();
            UpdateDynamicTrayIcon();
        }

        if (Dispatcher.CheckAccess())
            RefreshThemeVisuals();
        else
            Dispatcher.BeginInvoke(RefreshThemeVisuals);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateWindowChromeForState();
        if (_autoStartMonitor)
        {
            StartMonitoring(startInForeground: IsVisible && WindowState != WindowState.Minimized);
        }
    }

    private void OnWindowVisibilityOrStateChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateForegroundMonitoringState();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateWindowChromeForState();
        UpdateForegroundMonitoringState();
    }

    private void UpdateWindowChromeForState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeContainer.Margin = maximized ? new Thickness(7) : new Thickness(0);
        MaximizeIconPath.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIconPath.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void PaneToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _isNavPaneExpanded = !_isNavPaneExpanded;
        NavPaneColumn.Width = new GridLength(_isNavPaneExpanded ? 224 : 56);

        Visibility labelVis = _isNavPaneExpanded ? Visibility.Visible : Visibility.Collapsed;
        NavAllDevicesLabel.Visibility = labelVis;
        NavDevicesSectionHeader.Visibility = labelVis;
        NavDevicesScrollViewer.Visibility = labelVis;
        NavSettingsLabel.Visibility = labelVis;
    }

    private void UpdateForegroundMonitoringState()
    {
        bool isForeground = IsVisible && WindowState != WindowState.Minimized;
        bool wasInBackground = _wasInBackground;
        bool returningFromBackground = isForeground && wasInBackground;
        bool enteringBackground = !isForeground && !wasInBackground;
        _wasInBackground = !isForeground;

        if (isForeground)
        {
            CancelBackgroundMemorySettle();
        }
        else if (enteringBackground)
        {
            ScheduleBackgroundMemorySettle();
        }

        _monitor.SetForegroundActive(isForeground, refreshImmediately: returningFromBackground);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_resourcesCleanedUp) return;

        if (e.Mode == PowerModes.Suspend)
        {
            _monitor.NotifySystemSuspend();
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _monitor.NotifySystemResume();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEWHEEL)
        {
            bool handledByWpf = _wpfHandledWheel
                && (System.Diagnostics.Stopwatch.GetTimestamp() - _wpfHandledWheelTicks) < System.Diagnostics.Stopwatch.Frequency / 200;
            _wpfHandledWheel = false;

            if (!handledByWpf && _uiInitialized && IsVisible && hwnd != IntPtr.Zero)
            {
                short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                if (wheelDelta != 0)
                {
                    Point? clientDip = null;
                    try
                    {
                        long lp = lParam.ToInt64();
                        int screenX = unchecked((short)(lp & 0xFFFF));
                        int screenY = unchecked((short)((lp >> 16) & 0xFFFF));
                        clientDip = PointFromScreen(new Point(screenX, screenY));
                    }
                    catch
                    {
                        // Visual may not be connected; fall back to active content ScrollViewer
                    }

                    if (TryScrollViewerByWheelDelta(ResolveActiveScrollViewer(clientDip), wheelDelta))
                    {
                        handled = true;
                    }
                }
            }
            return IntPtr.Zero;
        }

        if (msg == WM_DEVICECHANGE)
        {
            _monitor.NotifyHardwareChanged();
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            Dispatcher.BeginInvoke(HandleShellGeometryChanged);
        }
        else if (msg == WM_SETTINGCHANGE)
        {
            if (lParam != IntPtr.Zero)
            {
                string? area = Marshal.PtrToStringUni(lParam);
                if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                {
                    Dispatcher.BeginInvoke(ThemeManager.NotifySystemThemeChanged);
                }
            }
            if (wParam.ToInt64() == SPI_SETWORKAREA)
            {
                Dispatcher.BeginInvoke(HandleShellGeometryChanged);
            }
        }
        return IntPtr.Zero;
    }

    internal void HandleShellGeometryChanged()
    {
        if (_resourcesCleanedUp) return;
        var env = _taskbarEnvironment.Refresh();
        _inlineStrip?.RepositionStrip();
        UpdateDynamicTrayIcon();
        if (_isSettingsOpen)
        {
            _settingsView?.LoadSettings(_settings, env);
        }
    }

    private void OnDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_monitor.IsBatchUpdating) return;
        HandleDevicesStructureChanged();
    }

    private void OnDevicesBatchSynced()
    {
        if (_suppressBatchSyncOnce) return;
        HandleDevicesStructureChanged();
    }

    private void HandleDevicesStructureChanged()
    {
        if (!_uiInitialized)
        {
            _inlineStrip?.RefreshDevices();
            return;
        }

        // If the currently inspected live device became inactive (when hidden) or was unplugged/unpaired, return to All Devices cleanly
        if (_selectedDevice != null && PreviewToggle.IsChecked != true && !_monitor.Devices.Contains(_selectedDevice))
        {
            NavigateBackToAllDevices();
        }
        SyncDashboardSections();
        UpdateSummaryUi();
        _inlineStrip?.RefreshDevices();
        RefreshCompanionBanner(onlyCheckNewDevices: true);
    }

    private void OnPollCompleted()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        void UpdateUi()
        {
            _lastPollCompletedAt = DateTime.Now;
            if (_uiInitialized)
            {
                UpdateSummaryUi();
                if (_selectedDevice != null)
                {
                    _deviceDetailView?.RefreshHistory();
                }
                LastUpdatedText.Text = $"Updated {_lastPollCompletedAt.Value:h:mm:ss tt}";
            }
            UpdateTrayTooltip();
            UpdateDynamicTrayIcon();
            _trayFlyout?.UpdateSummary();
            if (_deferInlineStripUntilFirstPoll)
            {
                _deferInlineStripUntilFirstPoll = false;
                SyncInlineBatteryStrip();
                if (_wasInBackground)
                {
                    ScheduleBackgroundMemorySettle();
                }
            }
            else
            {
                _inlineStrip?.RefreshDevices();
            }

            if (_noticeManager.IsEnabled)
            {
                // Dismiss stale notices as soon as hardware state resolves
                if (_noticeManager.HasActiveNotices)
                {
                    int gentleThreshold = _alertService.ActiveGentleThresholdPercent;
                    int fullTarget = _alertService.ActiveFullChargeTargetPercent;
                    foreach (var d in _monitor.Devices)
                    {
                        if (d.IsChargingState || d.IsInactive || !d.HasBatteryReading || d.BatteryPercent >= gentleThreshold)
                        {
                            _noticeManager.DismissLowBatteryForDevice(d);
                        }

                        if (!d.IsChargingState || d.IsInactive || !d.HasBatteryReading || d.BatteryPercent < fullTarget)
                        {
                            _noticeManager.DismissForDevice(d, LowBatteryAlertSeverity.FullCharge);
                            _noticeManager.DismissForDevice(d, LowBatteryAlertSeverity.ProlongedFullCharge);
                        }
                    }
                }

                // Respect fullscreen games, videos, presentations, and Windows Focus Assist / DND
                bool suppressedByDnd = _settings.SuppressAlertsInFullscreen
                    && _notificationStateService.ShouldSuppressNotifications();

                var alerts = _alertService.Evaluate(_monitor.Devices, suppressDueToFullscreenOrDnd: suppressedByDnd);
                foreach (var alert in alerts)
                {
                    bool playSound = alert.Severity == LowBatteryAlertSeverity.Critical && _settings.PlayCriticalAlertSound;
                    _noticeManager.ShowNotice(alert, playSound: playSound);
                }
            }
        }

        if (Dispatcher.CheckAccess())
            UpdateUi();
        else
            Dispatcher.BeginInvoke(UpdateUi);
    }

    public void ApplySettings(AppSettings updatedSettings, bool persist = true, bool deferInlineStrip = false)
    {
        var normalized = updatedSettings.Clone().Normalize();
        string? previousThemeMode = _settings?.ThemeMode;
        bool thresholdsChanged = _settings == null
            || _settings.GentleThresholdPercent != normalized.GentleThresholdPercent
            || _settings.CriticalThresholdPercent != normalized.CriticalThresholdPercent;
        bool showInactiveChanged = _settings == null
            || _settings.ShowRecentlyInactiveDevices != normalized.ShowRecentlyInactiveDevices;

        _settings = normalized;
        _alertService.ApplySettings(_settings);
        _monitor.ApplyCustomAliases(_settings.CustomDeviceAliases);
        DeviceInfo.ConfigureThresholds(_settings.GentleThresholdPercent, _settings.CriticalThresholdPercent);

        if (_uiInitialized)
        {
            _syncingHeaderToggles = true;
            try
            {
                ShowInactiveToggle.IsChecked = _settings.ShowRecentlyInactiveDevices;
            }
            finally
            {
                _syncingHeaderToggles = false;
            }
        }

        if (showInactiveChanged)
        {
            if (_uiInitialized && _settings.ShowRecentlyInactiveDevices && PreviewToggle.IsChecked != true
                && !ReferenceEquals(DevicesItemsControl.ItemsSource, _activeDashboardDevices))
            {
                // Pre-switch DevicesItemsControl off raw _monitor.Devices before hydrating inactive snapshots so it
                // never instantiates and immediately discards inactive card containers prior to SyncDashboardSections().
                var currentActive = new List<DeviceInfo>(_monitor.Devices.Count);
                for (int i = 0; i < _monitor.Devices.Count; i++)
                {
                    if (!_monitor.Devices[i].IsInactive)
                        currentActive.Add(_monitor.Devices[i]);
                }
                SyncCollectionInPlace(_activeDashboardDevices, currentActive);
                DevicesItemsControl.ItemsSource = _activeDashboardDevices;
            }

            _suppressBatchSyncOnce = true;
            try
            {
                _monitor.SetShowRecentlyInactiveDevices(_settings.ShowRecentlyInactiveDevices);
            }
            finally
            {
                _suppressBatchSyncOnce = false;
            }
        }
        else
        {
            _monitor.SetShowRecentlyInactiveDevices(_settings.ShowRecentlyInactiveDevices);
        }

        if (_isSettingsOpen && _settingsView != null && !_applyingFromSettingsView)
        {
            _settingsView.LoadSettings(_settings, _taskbarEnvironment.GetCurrentEnvironment());
        }

        if (persist && !string.Equals(previousThemeMode, _settings.ThemeMode, StringComparison.OrdinalIgnoreCase))
        {
            ThemeManager.SetPreference(ThemeManager.ParsePreference(_settings.ThemeMode));
        }

        if (!_settings.LowBatteryNoticesEnabled)
        {
            _noticeManager.DismissBySeverity(LowBatteryAlertSeverity.Gentle);
            _noticeManager.DismissBySeverity(LowBatteryAlertSeverity.Critical);
        }

        if (!_settings.FullChargeNoticesEnabled)
        {
            _noticeManager.DismissBySeverity(LowBatteryAlertSeverity.FullCharge);
        }

        if (!_settings.ProlongedChargeNudgeEnabled)
        {
            _noticeManager.DismissBySeverity(LowBatteryAlertSeverity.ProlongedFullCharge);
        }
        else if (_noticeManager.HasActiveNotices && _settings.ProlongedChargeExcludedDeviceKeys.Count > 0)
        {
            foreach (string excludedKey in _settings.ProlongedChargeExcludedDeviceKeys)
            {
                _noticeManager.DismissForDeviceKey(excludedKey, LowBatteryAlertSeverity.ProlongedFullCharge);
            }
        }

        _deviceDetailView?.SyncProlongedNudgeSettings(_settings);

        _noticeManager.RefreshDeviceNames();
        SyncTrayMenuChecks();
        if (!showInactiveChanged)
        {
            UpdateTrayTooltip();
        }
        UpdateDynamicTrayIcon();
        if (deferInlineStrip && _settings.InlineBatteryStripEnabled)
        {
            if (_startMinimized)
            {
                // Low Startup Impact: avoid allocating a WPF Acrylic GPU window during silent --startup boot;
                // materialize the strip automatically once the first background hardware poll completes.
                _deferInlineStripUntilFirstPoll = true;
            }
            else
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, SyncInlineBatteryStrip);
            }
        }
        else if (_settings.InlineBatteryStripEnabled || _inlineStrip != null)
        {
            _deferInlineStripUntilFirstPoll = false;
            SyncInlineBatteryStrip();
        }
        RefreshCompanionBannerTitle();

        if (showInactiveChanged)
        {
            if (_uiInitialized)
            {
                if (PreviewToggle.IsChecked == true)
                {
                    PopulatePreviewDevices();
                }
                SyncDashboardSections();
                UpdateSummaryUi();
            }
            UpdateTrayTooltip();
            _trayFlyout?.UpdateSummary();
            _inlineStrip?.RefreshDevices();
        }

        if (thresholdsChanged)
        {
            RefreshDeviceThresholdVisuals();
        }

        if (persist && _persistSettings)
        {
            _settingsService.SaveAsync(_settings);
        }
    }

    private void RefreshDeviceThresholdVisuals()
    {
        foreach (var d in _monitor.Devices)
        {
            d.NotifyThresholdStateChanged();
        }
        foreach (var d in _previewDevices)
        {
            d.NotifyThresholdStateChanged();
        }

        if (IsLoaded)
        {
            RefreshThemeDependentControls(this);
        }
        if (_trayFlyout != null && _trayFlyout.IsLoaded)
        {
            RefreshThemeDependentControls(_trayFlyout);
        }
        _inlineStrip?.RefreshDevices();
    }

    private static void RefreshThemeDependentControls(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is DeviceCardControl card)
            {
                card.RefreshThemeBrushes();
            }
            else if (current is NavDeviceItemControl navItem)
            {
                navItem.RefreshThemeBrushes();
                continue;
            }
            if (current is BatteryMeterControl meter)
            {
                meter.RefreshVisual();
                continue;
            }
            if (current is ConnectionBadgeControl badge)
            {
                badge.RefreshVisual();
                continue;
            }
            if (current is BatteryHistoryChartControl chart)
            {
                chart.RefreshTheme();
                continue;
            }

            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }
    }

    private void OnNoticeInspectDevice(DeviceInfo device)
    {
        RestoreFromTray();
        if (PreviewToggle.IsChecked == true && _monitor.Devices.Contains(device))
        {
            PreviewToggle.IsChecked = false;
        }
        OpenDeviceDetail(device);
    }

    private void OnNoticeSnoozeProlongedNudge(DeviceInfo device, TimeSpan snoozeDuration)
    {
        _alertService.SnoozeProlongedChargeNudge(device, snoozeDuration);
    }

    private void OnNoticeMuteProlongedNudgeDevice(DeviceInfo device)
    {
        SetDeviceProlongedNudgeMuted(device, muted: true);
    }

    public LowBatteryNoticeWindow? ShowSampleNotice(LowBatteryAlert alert, bool playSound = false) =>
        _noticeManager.ShowNotice(alert, playSound: playSound, ignoreEnabledFlag: true);

    public void CloseAllNotices() => _noticeManager.CloseAll();

    private void DeviceCard_Clicked(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement ?? e.Source as FrameworkElement ?? sender as FrameworkElement)?.DataContext is DeviceInfo device)
        {
            OpenDeviceDetail(device);
        }
    }

    private void NavDeviceItem_Clicked(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement ?? e.Source as FrameworkElement ?? sender as FrameworkElement)?.DataContext is DeviceInfo device)
        {
            if (ReferenceEquals(_selectedDevice, device)) return;
            OpenDeviceDetail(device);
        }
    }

    private void NavAllDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedDevice != null || _isSettingsOpen)
        {
            NavigateBackToAllDevices();
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateBackToAllDevices();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSettingsOpen)
        {
            NavigateBackToAllDevices();
        }
        else
        {
            OpenSettings();
        }
    }

    private void OnWindowPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || !_uiInitialized) return;

        var sv = ResolveActiveScrollViewer(e.GetPosition(this));
        if (TryScrollViewerByWheelDelta(sv, e.Delta))
        {
            e.Handled = true;
            _wpfHandledWheel = true;
            _wpfHandledWheelTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    private ScrollViewer? ResolveActiveScrollViewer(Point? clientPointDip)
    {
        if (!_uiInitialized) return null;

        if (clientPointDip.HasValue
            && _isNavPaneExpanded
            && NavDevicesScrollViewer.IsVisible
            && NavDevicesScrollViewer.ScrollableHeight > 0
            && NavDevicesScrollViewer.ActualWidth > 0
            && NavDevicesScrollViewer.ActualHeight > 0)
        {
            try
            {
                Point navPt = TranslatePoint(clientPointDip.Value, NavDevicesScrollViewer);
                if (navPt.X >= 0 && navPt.Y >= 0
                    && navPt.X <= NavDevicesScrollViewer.ActualWidth
                    && navPt.Y <= NavDevicesScrollViewer.ActualHeight)
                {
                    return NavDevicesScrollViewer;
                }
            }
            catch
            {
                // Ignore if nav rail is not yet in layout
            }
        }

        if (_isSettingsOpen && _settingsView != null)
            return _settingsView.ContentScrollViewer;

        if (_selectedDevice != null && _deviceDetailView != null)
            return _deviceDetailView.ContentScrollViewer;

        return AllDevicesScrollViewer;
    }

    internal static bool TryScrollViewerByWheelDelta(ScrollViewer? scrollViewer, int wheelDelta)
    {
        if (scrollViewer == null || wheelDelta == 0 || scrollViewer.ScrollableHeight <= 0)
            return false;

        int lines = SystemParameters.WheelScrollLines;
        double stepPerNotch = lines > 0
            ? lines * 16.0
            : Math.Max(48.0, scrollViewer.ViewportHeight * 0.85);
        double deltaOffset = -(wheelDelta / 120.0) * stepPerNotch;
        double target = Math.Clamp(scrollViewer.VerticalOffset + deltaOffset, 0.0, scrollViewer.ScrollableHeight);
        scrollViewer.ScrollToVerticalOffset(target);
        return true;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_deviceDetailView != null && _deviceDetailView.IsEditingAlias && e.Key == Key.Escape)
        {
            _deviceDetailView.CancelAliasEdit();
            e.Handled = true;
            return;
        }

        if (_selectedDevice != null || _isSettingsOpen)
        {
            bool isAltLeft = e.Key == Key.System && e.SystemKey == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            if (e.Key == Key.Escape || e.Key == Key.BrowserBack || isAltLeft)
            {
                _deviceDetailView?.CancelAliasEdit();
                NavigateBackToAllDevices();
                e.Handled = true;
                return;
            }
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox
            or System.Windows.Controls.Primitives.RangeBase
            or System.Windows.Controls.RadioButton)
        {
            return;
        }

        if (e.Key is Key.PageDown or Key.PageUp or Key.Down or Key.Up or Key.Home or Key.End)
        {
            var sv = ResolveActiveScrollViewer(clientPointDip: null);
            if (sv != null && sv.ScrollableHeight > 0)
            {
                switch (e.Key)
                {
                    case Key.PageDown: sv.PageDown(); break;
                    case Key.PageUp: sv.PageUp(); break;
                    case Key.Down: sv.LineDown(); break;
                    case Key.Up: sv.LineUp(); break;
                    case Key.Home: sv.ScrollToTop(); break;
                    case Key.End: sv.ScrollToBottom(); break;
                }
                e.Handled = true;
            }
        }
    }

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((_selectedDevice != null || _isSettingsOpen) && e.ChangedButton == MouseButton.XButton1)
        {
            NavigateBackToAllDevices();
            e.Handled = true;
        }
    }

    private bool ShouldAnimateNavigation() =>
        ShowInTaskbar && IsLoaded && IsVisible && Left > -10000 && Top > -10000;

    private void UpdateNavigationIndicators()
    {
        bool isDashboard = _selectedDevice == null && !_isSettingsOpen;
        TitleBarBackButton.IsEnabled = !isDashboard;

        NavAllDevicesPill.Visibility = isDashboard ? Visibility.Visible : Visibility.Collapsed;
        NavAllDevicesSelectedBg.Visibility = isDashboard ? Visibility.Visible : Visibility.Collapsed;

        NavSettingsPill.Visibility = _isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;
        NavSettingsSelectedBg.Visibility = _isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;

        // Highlight the matching device shortcut in the left NavigationView rail
        UpdateNavDeviceSelection();
    }

    private void UpdateNavDeviceSelection()
    {
        if (!IsLoaded) return;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(NavDevicesItemsControl);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur is NavDeviceItemControl item)
            {
                item.SetSelected(_selectedDevice != null && ReferenceEquals(item.DataContext, _selectedDevice));
                continue;
            }
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
            {
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
            }
        }
    }

    private static void PlayForwardInMotion(UIElement target, TranslateTransform transform)
    {
        target.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);

        target.Opacity = 0;
        transform.Y = ForwardInOffsetY;

        var slideIn = new DoubleAnimation(ForwardInOffsetY, 0, ForwardInDuration)
        {
            EasingFunction = DecelerateEase
        };
        var fadeIn = new DoubleAnimation(0, 1, ForwardInFadeDuration)
        {
            EasingFunction = DecelerateEase
        };

        transform.BeginAnimation(TranslateTransform.YProperty, slideIn);
        target.BeginAnimation(OpacityProperty, fadeIn);
    }

    private static void SnapMotionToRest(UIElement target, TranslateTransform transform)
    {
        target.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        target.Opacity = 1.0;
        transform.Y = 0.0;
    }

    public void OpenDeviceDetail(DeviceInfo device)
    {
        EnsureUiInitialized();
        _navTransitionGeneration++;

        if (_deviceDetailView == null)
        {
            _deviceDetailView = new DeviceDetailView();
            _deviceDetailView.AttachHistoryService(_monitor.History);
            _deviceDetailView.AttachCompanionAlertService(_companionAlertService);
            _deviceDetailView.BackRequested += (_, _) => NavigateBackToAllDevices();
            _deviceDetailView.CompanionAlertsChanged += (_, _) => RefreshCompanionBanner(onlyCheckNewDevices: false);
            _deviceDetailView.AliasChangeRequested += OnDeviceAliasChangeRequested;
            _deviceDetailView.ProlongedNudgeMuteChangeRequested += OnDeviceProlongedNudgeMuteChangeRequested;
            DeviceDetailHost.Content = _deviceDetailView;
        }

        _isSettingsOpen = false;
        SettingsHost.Visibility = Visibility.Collapsed;

        _selectedDevice = device;
        bool sameContext = ReferenceEquals(_deviceDetailView.DataContext, device);
        _deviceDetailView.DataContext = device;
        _deviceDetailView.SyncProlongedNudgeSettings(_settings);
        _deviceDetailView.ScrollToTop();
        if (sameContext)
        {
            _deviceDetailView.RefreshHistory();
            _deviceDetailView.RefreshCompanionAlerts(forceReload: true);
        }

        // Collapse dashboard synchronously so background card pulse animations pause immediately (Gate 4 GPU hygiene)
        DashboardContainer.Visibility = Visibility.Collapsed;
        DeviceDetailHost.Visibility = Visibility.Visible;
        UpdateNavigationIndicators();

        if (ShouldAnimateNavigation())
        {
            PlayForwardInMotion(DeviceDetailHost, DetailSlideTransform);
        }
        else
        {
            SnapMotionToRest(DeviceDetailHost, DetailSlideTransform);
        }
    }

    public void OpenSettings()
    {
        EnsureUiInitialized();
        _navTransitionGeneration++;

        if (_settingsView == null)
        {
            _settingsView = new SettingsView(_startupService, updated =>
            {
                _applyingFromSettingsView = true;
                try
                {
                    ApplySettings(updated, persist: true);
                }
                finally
                {
                    _applyingFromSettingsView = false;
                }
            });
            SettingsHost.Content = _settingsView;
        }

        _selectedDevice = null;
        if (_deviceDetailView != null)
        {
            _deviceDetailView.DataContext = null;
        }
        DeviceDetailHost.Visibility = Visibility.Collapsed;

        _isSettingsOpen = true;
        _settingsView.LoadSettings(_settings, _taskbarEnvironment.Refresh());

        DashboardContainer.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Visible;
        UpdateNavigationIndicators();

        if (ShouldAnimateNavigation())
        {
            PlayForwardInMotion(SettingsHost, SettingsSlideTransform);
        }
        else
        {
            SnapMotionToRest(SettingsHost, SettingsSlideTransform);
        }
    }

    public void NavigateBackToAllDevices()
    {
        int generation = ++_navTransitionGeneration;

        bool wasDetailVisible = DeviceDetailHost.Visibility == Visibility.Visible;
        bool wasSettingsVisible = SettingsHost.Visibility == Visibility.Visible;

        _selectedDevice = null;
        _isSettingsOpen = false;
        UpdateNavigationIndicators();

        if (!ShouldAnimateNavigation() || (!wasDetailVisible && !wasSettingsVisible))
        {
            if (_deviceDetailView != null)
            {
                _deviceDetailView.DataContext = null;
            }
            SnapMotionToRest(DeviceDetailHost, DetailSlideTransform);
            SnapMotionToRest(SettingsHost, SettingsSlideTransform);
            SnapMotionToRest(DashboardContainer, DashboardSlideTransform);

            DeviceDetailHost.Visibility = Visibility.Collapsed;
            SettingsHost.Visibility = Visibility.Collapsed;
            DashboardContainer.Visibility = Visibility.Visible;
            return;
        }

        // Microsoft Fluent "Backward-out" motion (accelerates downward following gravity over 150ms),
        // followed by gentle "Backward-in" reveal of the All Devices dashboard.
        UIElement outgoingHost = wasDetailVisible ? DeviceDetailHost : SettingsHost;
        TranslateTransform outgoingTransform = wasDetailVisible ? DetailSlideTransform : SettingsSlideTransform;

        if (wasDetailVisible && _deviceDetailView != null)
        {
            // Stop charging halo immediately while keeping visual snapshot intact for the 150ms slide-down
            _deviceDetailView.StopAnimationsForExit();
        }

        outgoingHost.BeginAnimation(OpacityProperty, null);
        outgoingTransform.BeginAnimation(TranslateTransform.YProperty, null);

        var slideOut = new DoubleAnimation(0, BackwardOutOffsetY, BackwardOutDuration)
        {
            EasingFunction = AccelerateEase
        };
        var fadeOut = new DoubleAnimation(outgoingHost.Opacity, 0, BackwardOutDuration)
        {
            EasingFunction = AccelerateEase
        };

        fadeOut.Completed += (_, _) =>
        {
            if (_navTransitionGeneration != generation) return;

            outgoingHost.Visibility = Visibility.Collapsed;
            SnapMotionToRest(outgoingHost, outgoingTransform);

            if (wasDetailVisible && _deviceDetailView != null)
            {
                _deviceDetailView.DataContext = null;
            }

            DashboardContainer.Visibility = Visibility.Visible;
            DashboardContainer.Opacity = 0;
            DashboardSlideTransform.Y = -14;

            var dashFade = new DoubleAnimation(0, 1, BackwardInDuration)
            {
                EasingFunction = DecelerateEase
            };
            var dashSettle = new DoubleAnimation(-14, 0, BackwardInDuration)
            {
                EasingFunction = DecelerateEase
            };
            DashboardContainer.BeginAnimation(OpacityProperty, dashFade);
            DashboardSlideTransform.BeginAnimation(TranslateTransform.YProperty, dashSettle);
        };

        outgoingTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
        outgoingHost.BeginAnimation(OpacityProperty, fadeOut);
    }

    public void SetDeviceAlias(DeviceInfo device, string? rawAlias)
    {
        string? normalized = AppSettings.NormalizeAlias(rawAlias);
        if (normalized != null && string.Equals(normalized, device.HardwareName.Trim(), StringComparison.Ordinal))
        {
            normalized = null;
        }

        bool isPreview = PreviewToggle.IsChecked == true
            || device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase);

        if (isPreview)
        {
            // Scope Preview Mode renames strictly to in-memory preview devices (never pollute settings.json)
            device.CustomAlias = normalized;
            return;
        }

        string canonicalKey = DeviceMonitorService.CanonicalDeviceKey(device);
        var updated = _settings.Clone();
        updated.SetDeviceAlias(canonicalKey, normalized);
        ApplySettings(updated, persist: true);
    }

    private void OnDeviceAliasChangeRequested(object? sender, DeviceAliasChangedEventArgs e)
    {
        SetDeviceAlias(e.Device, e.NewAlias);
    }

    public void SetDeviceProlongedNudgeMuted(DeviceInfo device, bool muted)
    {
        bool isPreview = (_uiInitialized && PreviewToggle.IsChecked == true)
            || device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase);

        if (isPreview)
        {
            return;
        }

        string canonicalKey = DeviceMonitorService.CanonicalDeviceKey(device);
        var updated = _settings.Clone();
        if (updated.SetProlongedChargeNudgeExcluded(canonicalKey, muted))
        {
            ApplySettings(updated, persist: true);
        }
        else if (muted)
        {
            _noticeManager.DismissForDeviceKey(canonicalKey, LowBatteryAlertSeverity.ProlongedFullCharge);
        }
    }

    private void OnDeviceProlongedNudgeMuteChangeRequested(object? sender, DeviceProlongedNudgeMuteChangedEventArgs e)
    {
        SetDeviceProlongedNudgeMuted(e.Device, e.IsMuted);
    }

    public bool OpenDeviceDetailByIndex(int index)
    {
        var source = PreviewToggle.IsChecked == true ? _previewDevices : _monitor.Devices;
        if (index < 0 || index >= source.Count) return false;
        OpenDeviceDetail(source[index]);
        return true;
    }

    private void SyncDashboardSections()
    {
        var source = PreviewToggle.IsChecked == true ? _previewDevices : _monitor.Devices;

        bool hasInactive = false;
        for (int i = 0; i < source.Count; i++)
        {
            if (source[i].IsInactive)
            {
                hasInactive = true;
                break;
            }
        }

        // Fast path: when no inactive devices are present (the default state), bind DevicesItemsControl
        // directly to source with zero secondary collection mirroring or extra layout churn.
        if (!hasInactive)
        {
            if (!ReferenceEquals(DevicesItemsControl.ItemsSource, source))
            {
                DevicesItemsControl.ItemsSource = source;
            }
            if (_inactiveDashboardDevices.Count > 0)
            {
                _inactiveDashboardDevices.Clear();
            }
            if (_activeDashboardDevices.Count > 0)
            {
                _activeDashboardDevices.Clear();
            }
            DevicesItemsControl.Visibility = source.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RecentlyInactiveSection.Visibility = Visibility.Collapsed;
            RecentlyInactiveCountText.Text = "0";
            return;
        }

        // Split path: keep active and muted recently-inactive devices visually separated
        if (!ReferenceEquals(DevicesItemsControl.ItemsSource, _activeDashboardDevices))
        {
            DevicesItemsControl.ItemsSource = _activeDashboardDevices;
        }
        if (!ReferenceEquals(InactiveDevicesItemsControl.ItemsSource, _inactiveDashboardDevices))
        {
            InactiveDevicesItemsControl.ItemsSource = _inactiveDashboardDevices;
        }

        // Zero-allocation fast check when split sections already match source order
        int activeIdx = 0;
        int inactiveIdx = 0;
        bool alreadySynced = true;
        for (int i = 0; i < source.Count; i++)
        {
            var d = source[i];
            if (d.IsInactive)
            {
                if (inactiveIdx >= _inactiveDashboardDevices.Count || !ReferenceEquals(_inactiveDashboardDevices[inactiveIdx], d))
                {
                    alreadySynced = false;
                    break;
                }
                inactiveIdx++;
            }
            else
            {
                if (activeIdx >= _activeDashboardDevices.Count || !ReferenceEquals(_activeDashboardDevices[activeIdx], d))
                {
                    alreadySynced = false;
                    break;
                }
                activeIdx++;
            }
        }
        if (alreadySynced && activeIdx == _activeDashboardDevices.Count && inactiveIdx == _inactiveDashboardDevices.Count)
        {
            return;
        }

        var active = new List<DeviceInfo>(source.Count);
        var inactive = new List<DeviceInfo>();

        for (int i = 0; i < source.Count; i++)
        {
            var d = source[i];
            if (d.IsInactive)
                inactive.Add(d);
            else
                active.Add(d);
        }

        SyncCollectionInPlace(_activeDashboardDevices, active);
        SyncCollectionInPlace(_inactiveDashboardDevices, inactive);

        DevicesItemsControl.Visibility = _activeDashboardDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentlyInactiveSection.Visibility = _inactiveDashboardDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentlyInactiveCountText.Text = _inactiveDashboardDevices.Count.ToString();
    }

    private static void SyncCollectionInPlace(BatchObservableCollection<DeviceInfo> target, List<DeviceInfo> desired)
    {
        if (target.Count == 0)
        {
            if (desired.Count > 1)
            {
                target.ReplaceAll(desired);
            }
            else if (desired.Count == 1)
            {
                target.Add(desired[0]);
            }
            return;
        }

        if (desired.Count == 0)
        {
            target.Clear();
            return;
        }

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (int idx = 0; idx < desired.Count; idx++)
        {
            var item = desired[idx];
            if (idx < target.Count && ReferenceEquals(target[idx], item))
                continue;

            int currentIdx = target.IndexOf(item);
            if (currentIdx < 0)
            {
                if (idx <= target.Count)
                    target.Insert(idx, item);
                else
                    target.Add(item);
            }
            else if (currentIdx != idx)
            {
                target.Move(currentIdx, idx);
            }
        }
    }

    private void UpdateSummaryUi()
    {
        var source = PreviewToggle.IsChecked == true ? _previewDevices : _monitor.Devices;
        int total = source.Count;
        int active = source.Count(d => d.IsConnectedOrCharging);
        int inactive = total - active;
        int charging = source.Count(d => d.IsChargingState);

        EmptyStatePanel.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (PreviewToggle.IsChecked == true)
        {
            SubtitleText.Text = _settings.ShowRecentlyInactiveDevices
                ? "Preview Mode — demonstrating Connected, Charging (hover for ETA), and Recently Inactive states"
                : "Preview Mode — demonstrating Connected & Charging states (toggle Show Inactive to preview muted inactive cards)";
            return;
        }

        if (total == 0)
        {
            SubtitleText.Text = "No wireless devices connected";
        }
        else if (active == 0)
        {
            string inactiveNoun = inactive == 1 ? "device" : "devices";
            SubtitleText.Text = $"{inactive} recently inactive {inactiveNoun} • No active devices connected";
        }
        else
        {
            string noun = active == 1 ? "device" : "devices";
            string chgPart = charging > 0 ? $" • {charging} charging" : string.Empty;
            string inactivePart = inactive > 0 ? $" • {inactive} recently inactive" : string.Empty;
            SubtitleText.Text = $"{active} {noun} connected{chgPart}{inactivePart}";
        }
    }

    private void ShowInactiveToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingHeaderToggles) return;
        var updated = _settings.Clone();
        updated.ShowRecentlyInactiveDevices = ShowInactiveToggle.IsChecked == true;
        ApplySettings(updated, persist: true);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        RefreshButton.Content = "Scanning...";
        try
        {
            await _monitor.RefreshNowAsync();
        }
        finally
        {
            RefreshButton.Content = "Refresh";
            RefreshButton.IsEnabled = true;
        }
    }

    private void PreviewToggle_Changed(object sender, RoutedEventArgs e)
    {
        NavigateBackToAllDevices();
        if (PreviewToggle.IsChecked == true)
        {
            PopulatePreviewDevices();
            NavDevicesItemsControl.ItemsSource = _previewDevices;
            CompanionAlertBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            NavDevicesItemsControl.ItemsSource = _monitor.Devices;
            RefreshCompanionBanner(onlyCheckNewDevices: false);
        }
        SyncDashboardSections();
        UpdateSummaryUi();
    }

    public void RefreshCompanionBanner(bool onlyCheckNewDevices = false)
    {
        if (!_uiInitialized) return;
        if (!_enableCompanionBannerProbing || PreviewToggle.IsChecked == true)
        {
            CompanionAlertBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (onlyCheckNewDevices)
        {
            bool hasNewDevice = false;
            foreach (var d in _monitor.Devices)
            {
                if (!d.IsConnectedOrCharging) continue;
                string key = DeviceMonitorService.CanonicalDeviceKey(d);
                if (_companionProbedDeviceKeys.Add(key))
                {
                    hasNewDevice = true;
                }
            }

            bool bannerDeviceStillPresent = _bannerDevice != null
                && _bannerDevice.IsConnectedOrCharging
                && _monitor.Devices.Contains(_bannerDevice);
            if (!hasNewDevice && (_bannerDevice == null || bannerDeviceStillPresent))
            {
                return;
            }
        }

        var dismissed = new HashSet<string>(_settings.DismissedCompanionBannerDeviceKeys, StringComparer.OrdinalIgnoreCase);

        foreach (var device in _monitor.Devices)
        {
            if (!device.IsConnectedOrCharging) continue;
            string key = DeviceMonitorService.CanonicalDeviceKey(device);
            _companionProbedDeviceKeys.Add(key);
            if (dismissed.Contains(key)) continue;

            var sources = _companionAlertService.DetectForDevice(device);
            var unmuted = sources.Where(s => !s.IsMuted).ToList();
            if (unmuted.Count == 0) continue;

            _bannerDevice = device;
            _bannerUnmutedSources = unmuted;

            string appNames = unmuted.Count == 1
                ? unmuted[0].DisplayName
                : string.Join(" & ", unmuted.Select(s => s.DisplayName));

            CompanionBannerTitleText.Text = $"{device.DisplayName} detected — {appNames} may show duplicate battery alerts";
            CompanionBannerSubtitleText.Text = "Disable notifications from other apps so only Show All Batteries notifies you for low battery and charging.";
            CompanionBannerMuteButton.Content = unmuted.Count == 1
                ? $"Mute {unmuted[0].DisplayName}"
                : $"Mute All ({unmuted.Count})";

            CompanionAlertBanner.Visibility = Visibility.Visible;
            return;
        }

        _bannerDevice = null;
        _bannerUnmutedSources = Array.Empty<CompanionAppAlertSource>();
        CompanionAlertBanner.Visibility = Visibility.Collapsed;
    }

    private void RefreshCompanionBannerTitle()
    {
        if (!_uiInitialized || _bannerDevice == null || _bannerUnmutedSources.Count == 0 || CompanionAlertBanner.Visibility != Visibility.Visible)
            return;

        string appNames = _bannerUnmutedSources.Count == 1
            ? _bannerUnmutedSources[0].DisplayName
            : string.Join(" & ", _bannerUnmutedSources.Select(s => s.DisplayName));
        CompanionBannerTitleText.Text = $"{_bannerDevice.DisplayName} detected — {appNames} may show duplicate battery alerts";
    }

    private void CompanionBannerMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bannerDevice == null) return;

        foreach (var src in _bannerUnmutedSources)
        {
            _companionAlertService.SetSourceMuted(src, muted: true, out _);
        }

        MarkCompanionBannerHandled(_bannerDevice);
        if (_selectedDevice != null && ReferenceEquals(_selectedDevice, _bannerDevice))
        {
            _deviceDetailView?.RefreshCompanionAlerts(forceReload: true);
        }
        RefreshCompanionBanner(onlyCheckNewDevices: false);
    }

    private void CompanionBannerManageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bannerDevice != null)
        {
            OpenDeviceDetail(_bannerDevice);
            _deviceDetailView?.ScrollToCompanionAlerts();
        }
    }

    private void CompanionBannerDismissButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bannerDevice != null)
        {
            MarkCompanionBannerHandled(_bannerDevice);
        }
        RefreshCompanionBanner(onlyCheckNewDevices: false);
    }

    private void MarkCompanionBannerHandled(DeviceInfo device)
    {
        string key = DeviceMonitorService.CanonicalDeviceKey(device);
        if (!_settings.DismissedCompanionBannerDeviceKeys.Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            var updated = _settings.Clone();
            updated.DismissedCompanionBannerDeviceKeys.Add(key);
            ApplySettings(updated, persist: true);
        }
    }

    private void PopulatePreviewDevices()
    {
        _previewDevices.Clear();
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:mx4",
            Name = "MX Master 4",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 75,
            IsCharging = false,
            ConnectionType = ConnectionType.LogiBolt,
            ConnectionLabel = "Logi Bolt Receiver",
            DischargeEtaText = "~5.7 days left",
            IconKey = "mx_master_4",
            ColorName = "Black",
            HardwareModelCode = "910-007560",
            RelativeMaxCapacityPercent = 96,
            ChargeCycleCount = 42,
            DesignedCycleCount = 500
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:mx3",
            Name = "MX Master 3",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 58,
            IsCharging = true,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            ChargingEtaTooltip = "~42 min until fully charged",
            IconKey = "mx_master_3",
            RelativeMaxCapacityPercent = 74,
            ChargeCycleCount = 318,
            DesignedCycleCount = 500
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:dav4",
            Name = "Razer DeathAdder V4 Pro",
            Brand = "Razer",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 64,
            IsCharging = true,
            ConnectionType = ConnectionType.RazerHyperPolling,
            ConnectionLabel = "Razer HyperPolling Dongle",
            ChargingEtaTooltip = "~34 min until fully charged",
            IconKey = "deathadder_v4_pro",
            ColorName = "Black",
            HardwareModelCode = "PID 00BF",
            RelativeMaxCapacityPercent = 91,
            ChargeCycleCount = 87
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:q11",
            Name = "Keychron Q11 Ultra 8K",
            Brand = "Keychron",
            Category = DeviceCategory.Keyboard,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 42,
            IsCharging = true,
            ConnectionType = ConnectionType.KeychronUltraLink,
            ConnectionLabel = "Keychron Ultra-Link 8K",
            ChargingEtaTooltip = "~55 min until fully charged",
            IconKey = "keychron_q11_ultra",
            ColorName = "Carbon Black",
            HardwareModelCode = "PID 12B0"
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:apm",
            Name = "AirPods Max",
            Brand = "Apple",
            Category = DeviceCategory.Headphones,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 82,
            IsCharging = true,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            ChargingEtaTooltip = "~18 min until fully charged",
            IconKey = "airpods_max:space_gray",
            ColorName = "Space Gray",
            HardwareModelCode = "MGYH3AM (A2096)",
            RelativeMaxCapacityPercent = 86,
            ChargeCycleCount = 215
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:app3",
            Name = "AirPods Pro 3",
            Brand = "Apple",
            Category = DeviceCategory.Headphones,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 85,
            IsCharging = false,
            LeftBatteryPercent = 90,
            IsLeftCharging = false,
            RightBatteryPercent = 85,
            IsRightCharging = false,
            CaseBatteryPercent = 70,
            IsCaseCharging = true,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            DischargeEtaText = "~4 hr 45 min left",
            IconKey = "airpods_pro_3",
            ColorName = "White",
            HardwareModelCode = "PID 2027"
        });

        if (_settings.ShowRecentlyInactiveDevices)
        {
            DateTime nowUtc = DateTime.UtcNow;
            DateTime seen3HrsAgo = nowUtc.AddHours(-3);
            DateTime seen2DaysAgo = nowUtc.AddDays(-2);

            _previewDevices.Add(new DeviceInfo
            {
                Id = "preview:mx3mac",
                Name = "MX Master 3 Mac",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Inactive,
                BatteryPercent = 30,
                IsCharging = false,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "mx_master_3_mac",
                RelativeMaxCapacityPercent = 52,
                ChargeCycleCount = 612,
                DesignedCycleCount = 500,
                LastSeenUtc = seen3HrsAgo,
                LastSeenText = BatteryHistoryService.FormatLastSeen(seen3HrsAgo, nowUtc),
                LastUpdated = seen3HrsAgo
            });
            _previewDevices.Add(new DeviceInfo
            {
                Id = "preview:app3_travel",
                Name = "Travel AirPods Pro 3",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Inactive,
                BatteryPercent = 65,
                IsCharging = false,
                LeftBatteryPercent = 65,
                IsLeftCharging = false,
                RightBatteryPercent = 70,
                IsRightCharging = false,
                CaseBatteryPercent = 40,
                IsCaseCharging = false,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_pro_3",
                ColorName = "White",
                HardwareModelCode = "PID 2027",
                LastSeenUtc = seen2DaysAgo,
                LastSeenText = BatteryHistoryService.FormatLastSeen(seen2DaysAgo, nowUtc),
                LastUpdated = seen2DaysAgo
            });
        }
    }

    private void InitializeTrayIcon()
    {
        var env = _taskbarEnvironment.GetCurrentEnvironment();
        var initialStyle = TrayIconRenderer.ResolveEffectiveStyle(
            TrayIconRenderer.ParseStyle(_settings.TrayIconStyle),
            env.IsRestrictedTrayHost);
        bool isLightTaskbar = ThemeManager.IsSystemTaskbarLightTheme;
        var initialState = new TrayIconState(
            DynamicEnabled: false,
            FillBucket: null,
            Tier: TrayIconAlertTier.Default,
            AnyCharging: false,
            Style: initialStyle,
            IsLightTaskbar: isLightTaskbar);
        var (icon, hIcon) = TrayIconRenderer.CreateStaticAppIcon(initialStyle, isLightTaskbar);
        _trayIconHandle = hIcon;
        _lastTrayIconState = initialState;
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Show All Batteries",
            Visible = true
        };

        if (env.IsRestrictedTrayHost && !_startMinimized)
        {
            NotifyIconSnapshotSync.SyncOwnIconSnapshotAsync(TrayIconRenderer.RenderPngBytes(initialState));
        }

        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, e) =>
        {
            EnsureTrayMenuPopulated(menu);
            // WinForms sets e.Cancel = true when Opening fires on an initially-empty ContextMenuStrip;
            // explicitly clear Cancel so the very first right-click opens immediately.
            e.Cancel = false;
        };

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseClick += OnTrayIconMouseClick;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _trayFlyout?.HideFlyout();
            RestoreFromTray();
        });
    }

    private void EnsureTrayMenuPopulated(Forms.ContextMenuStrip menu)
    {
        if (_trayMenuPopulated)
        {
            SyncTrayMenuChecks();
            return;
        }

        _trayMenuPopulated = true;
        menu.Items.Add("Show Devices", null, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _trayFlyout?.HideFlyout();
            RestoreFromTray();
        }));
        menu.Items.Add("Refresh Now", null, (_, _) => _ = _monitor.RefreshNowAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());

        _inlineStripMenuItem = new Forms.ToolStripMenuItem("Mini-HUD Battery Strip")
        {
            Checked = _settings.InlineBatteryStripEnabled,
            CheckOnClick = true
        };
        _inlineStripMenuItem.CheckedChanged += (_, _) =>
        {
            if (_syncingTrayMenu) return;
            var updated = _settings.Clone();
            updated.InlineBatteryStripEnabled = _inlineStripMenuItem.Checked;
            Dispatcher.BeginInvoke(() =>
            {
                ApplySettings(updated, persist: true);
                if (_isSettingsOpen) _settingsView?.LoadSettings(_settings, _taskbarEnvironment.GetCurrentEnvironment());
            });
        };
        menu.Items.Add(_inlineStripMenuItem);

        _lowNoticesMenuItem = new Forms.ToolStripMenuItem("Low Battery Notices")
        {
            Checked = _settings.LowBatteryNoticesEnabled,
            CheckOnClick = true
        };
        _lowNoticesMenuItem.CheckedChanged += (_, _) =>
        {
            if (_syncingTrayMenu) return;
            var updated = _settings.Clone();
            updated.LowBatteryNoticesEnabled = _lowNoticesMenuItem.Checked;
            Dispatcher.BeginInvoke(() =>
            {
                ApplySettings(updated, persist: true);
                if (_isSettingsOpen) _settingsView?.LoadSettings(_settings, _taskbarEnvironment.GetCurrentEnvironment());
            });
        };
        menu.Items.Add(_lowNoticesMenuItem);

        _fullChargeNoticesMenuItem = new Forms.ToolStripMenuItem("Full Charge Notices")
        {
            Checked = _settings.FullChargeNoticesEnabled,
            CheckOnClick = true
        };
        _fullChargeNoticesMenuItem.CheckedChanged += (_, _) =>
        {
            if (_syncingTrayMenu) return;
            var updated = _settings.Clone();
            updated.FullChargeNoticesEnabled = _fullChargeNoticesMenuItem.Checked;
            Dispatcher.BeginInvoke(() =>
            {
                ApplySettings(updated, persist: true);
                if (_isSettingsOpen) _settingsView?.LoadSettings(_settings, _taskbarEnvironment.GetCurrentEnvironment());
            });
        };
        menu.Items.Add(_fullChargeNoticesMenuItem);

        menu.Items.Add("Settings...", null, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _trayFlyout?.HideFlyout();
            RestoreFromTray();
            OpenSettings();
        }));

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.BeginInvoke(ExitApplication));
    }

    private void SyncTrayMenuChecks()
    {
        if (_inlineStripMenuItem == null && _lowNoticesMenuItem == null && _fullChargeNoticesMenuItem == null) return;
        _syncingTrayMenu = true;
        try
        {
            if (_inlineStripMenuItem != null)
            {
                _inlineStripMenuItem.Checked = _settings.InlineBatteryStripEnabled;
            }
            if (_lowNoticesMenuItem != null)
            {
                _lowNoticesMenuItem.Checked = _settings.LowBatteryNoticesEnabled;
            }
            if (_fullChargeNoticesMenuItem != null)
            {
                _fullChargeNoticesMenuItem.Checked = _settings.FullChargeNoticesEnabled;
            }
        }
        finally
        {
            _syncingTrayMenu = false;
        }
    }

    private void OnTrayIconMouseClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left) return;
        Point? clickPointDip = TaskbarEnvironmentService.TryCaptureCursorPointDip();
        Dispatcher.BeginInvoke(() => ToggleTrayFlyout(clickPointDip));
    }

    public void ToggleTrayFlyout(Point? anchorPointDip = null, TaskbarEdge? preferredEdge = null)
    {
        if (_trayFlyout != null && _trayFlyout.IsVisible)
        {
            _trayFlyout.HideFlyout(animate: true);
            return;
        }

        // If user clicked the tray icon while flyout was open, Deactivated just hid it moments ago
        if (_trayFlyout != null && _trayFlyout.WasRecentlyDeactivated)
        {
            return;
        }

        EnsureTrayFlyoutCreated();
        _trayFlyout!.ShowNearTray(anchorPointDip, preferredEdge);
    }

    private void EnsureTrayFlyoutCreated()
    {
        if (_trayFlyout != null) return;

        _trayFlyout = new TrayFlyoutWindow(
            _monitor.Devices,
            onSelectDevice: OnNoticeInspectDevice,
            onOpenDashboard: RestoreFromTray,
            onOpenSettings: () =>
            {
                RestoreFromTray();
                OpenSettings();
            },
            onRefresh: () => _monitor.RefreshNowAsync(),
            onExit: ExitApplication,
            taskbarEnvironment: _taskbarEnvironment);
    }

    private void SyncInlineBatteryStrip()
    {
        if (_resourcesCleanedUp) return;

        if (!_settings.InlineBatteryStripEnabled)
        {
            if (_inlineStrip != null)
            {
                _inlineStrip.Detach();
                try { _inlineStrip.Close(); } catch { }
                _inlineStrip = null;
            }
            return;
        }

        if (_inlineStrip == null)
        {
            _inlineStrip = new InlineBatteryStripWindow(
                _monitor.Devices,
                _taskbarEnvironment,
                _notificationStateService,
                onDeviceChipClicked: OnInlineStripDeviceClicked,
                onStripBackgroundClicked: OnInlineStripBackgroundClicked,
                onOpenDashboard: RestoreFromTray,
                onOpenSettings: () =>
                {
                    RestoreFromTray();
                    OpenSettings();
                },
                onRefresh: () => _monitor.RefreshNowAsync(),
                onHideStrip: () =>
                {
                    var updated = _settings.Clone();
                    updated.InlineBatteryStripEnabled = false;
                    ApplySettings(updated, persist: true);
                },
                onMutateSettings: mutator =>
                {
                    var updated = _settings.Clone();
                    mutator(updated);
                    ApplySettings(updated, persist: true);
                });
        }

        _inlineStrip.Configure(_settings);
    }

    private void OnInlineStripDeviceClicked(DeviceInfo device)
    {
        _trayFlyout?.HideFlyout();
        OnNoticeInspectDevice(device);
    }

    private void OnInlineStripBackgroundClicked(Point anchorPointDip, InlineStripPlacement placement)
    {
        if (string.Equals(_settings.InlineStripClickAction, AppSettings.StripClickOpenDashboard, StringComparison.OrdinalIgnoreCase))
        {
            _trayFlyout?.HideFlyout();
            RestoreFromTray();
            return;
        }

        TaskbarEdge preferredEdge = TaskbarEdge.Top;
        if (placement.IsFloating)
        {
            Rect work = placement.TargetScreen.WorkAreaDip;
            if (work.Height > 0 && anchorPointDip.Y <= placement.Top + 1.0)
            {
                // Lower-half floating Mini-HUD -> pop flyout cleanly above the strip
                preferredEdge = TaskbarEdge.Bottom;
            }
        }

        ToggleTrayFlyout(anchorPointDip, preferredEdge: preferredEdge);
    }

    internal string CurrentTrayTooltip => FormatTrayTooltip(_monitor.Devices);
    internal string BuildTrayTooltipText() => FormatTrayTooltip(_monitor.Devices);
    internal static string BuildTrayTooltipText(IEnumerable<DeviceInfo> devices) => FormatTrayTooltip(devices);

    internal static string FormatTrayTooltip(IEnumerable<DeviceInfo> devices)
    {
        var summary = devices
            .Where(d => d.IsConnectedOrCharging && d.HasBatteryReading)
            .Take(3)
            .Select(d => $"{ShortDisplayName(d)}: {d.BatteryPercent}%{(d.IsChargingState ? "⚡" : "")}");

        string tip = string.Join(" | ", summary);
        if (string.IsNullOrWhiteSpace(tip)) tip = "Show All Batteries";
        return tip.Length > 63 ? tip[..63] : tip;
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null) return;
        string tip = FormatTrayTooltip(_monitor.Devices);
        if (string.Equals(tip, _lastTrayTooltipText, StringComparison.Ordinal))
            return;
        _lastTrayTooltipText = tip;
        _trayIcon.Text = tip;
    }

    private void UpdateDynamicTrayIcon()
    {
        if (_trayIcon == null) return;

        var env = _taskbarEnvironment.GetCurrentEnvironment();
        var nextState = TrayIconRenderer.ComputeState(
            _monitor.Devices,
            _settings,
            isRestrictedTrayHost: env.IsRestrictedTrayHost);
        if (nextState == _lastTrayIconState)
        {
            return;
        }

        var (newIcon, newHandle) = TrayIconRenderer.RenderIcon(nextState);
        var oldIcon = _trayIcon.Icon;
        IntPtr oldHandle = _trayIconHandle;

        _trayIcon.Icon = newIcon;
        _trayIconHandle = newHandle;
        _lastTrayIconState = nextState;

        if (env.IsRestrictedTrayHost)
        {
            NotifyIconSnapshotSync.SyncOwnIconSnapshotAsync(TrayIconRenderer.RenderPngBytes(nextState));
        }

        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero)
        {
            DestroyIcon(oldHandle);
        }
    }

    private static string ShortDisplayName(DeviceInfo device)
    {
        if (device.HasCustomAlias)
        {
            string alias = device.CustomAlias!;
            return alias.Length > 14 ? $"{alias[..13]}…" : alias;
        }
        return ShortName(device.Name);
    }

    private static string ShortName(string name)
    {
        if (name.Contains("MX Master 4", StringComparison.OrdinalIgnoreCase)) return "MX4";
        if (name.Contains("MX Master 3", StringComparison.OrdinalIgnoreCase) && name.Contains("Mac", StringComparison.OrdinalIgnoreCase)) return "MX3M";
        if (name.Contains("MX Master 3", StringComparison.OrdinalIgnoreCase)) return "MX3";
        if (name.Contains("MX Master", StringComparison.OrdinalIgnoreCase)) return "MX";
        if (name.Contains("DeathAdder", StringComparison.OrdinalIgnoreCase)) return "DAv4";
        if (name.Contains("Keychron", StringComparison.OrdinalIgnoreCase) || name.Contains("Q11", StringComparison.OrdinalIgnoreCase)) return "Q11";
        if (name.Contains("AirPods Max", StringComparison.OrdinalIgnoreCase)) return "AirPodsMax";
        if (name.Contains("AirPods Pro", StringComparison.OrdinalIgnoreCase)) return "AirPodsPro";
        return name.Length > 10 ? name[..10] : name;
    }

    public void RestoreFromTray()
    {
        EnsureUiInitialized();
        _trayFlyout?.HideFlyout();
        if (_deferInlineStripUntilFirstPoll)
        {
            _deferInlineStripUntilFirstPoll = false;
            SyncInlineBatteryStrip();
        }
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        UpdateForegroundMonitoringState();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_reallyExiting)
        {
            e.Cancel = true;
            Hide();
            UpdateForegroundMonitoringState();
            return;
        }

        CleanupResources();
    }

    private void CleanupResources()
    {
        if (_resourcesCleanedUp) return;
        _resourcesCleanedUp = true;

        ThemeManager.ThemeChanged -= OnThemeChanged;
        if (_powerModeHooked)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _powerModeHooked = false;
        }
        if (_backgroundSettleTimer != null)
        {
            try { _backgroundSettleTimer.Dispose(); } catch { }
            _backgroundSettleTimer = null;
        }
        DisposeBackgroundMessageSink();
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        _noticeManager.CloseAll();
        _monitor.Devices.CollectionChanged -= OnDevicesCollectionChanged;
        _monitor.DevicesBatchSynced -= OnDevicesBatchSynced;
        _monitor.PollCompleted -= OnPollCompleted;

        if (_trayFlyout != null)
        {
            _trayFlyout.Detach();
            try { _trayFlyout.Close(); } catch { }
            _trayFlyout = null;
        }

        if (_inlineStrip != null)
        {
            _inlineStrip.Detach();
            try { _inlineStrip.Close(); } catch { }
            _inlineStrip = null;
        }

        if (_ownsMonitor)
        {
            _monitor.Dispose();
        }

        _settingsService.Flush();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Icon?.Dispose();
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_trayIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_trayIconHandle);
            _trayIconHandle = IntPtr.Zero;
        }
    }

    public void SetPreviewMode(bool enabled)
    {
        EnsureUiInitialized();
        PreviewToggle.IsChecked = enabled;
    }

    public void SetShowRecentlyInactiveDevices(bool enabled)
    {
        EnsureUiInitialized();
        ShowInactiveToggle.IsChecked = enabled;
    }

    public void ForceExit() => ExitApplication();

    public void CloseForTest()
    {
        _reallyExiting = true;
        Close();
        CleanupResources();
        // Flush deferred WPF/DWM window teardown messages before returning so subsequent test windows start clean
        var frame = new System.Windows.Threading.DispatcherFrame();
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new System.Windows.Threading.DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private void ExitApplication()
    {
        _reallyExiting = true;
        CleanupResources();
        if (IsLoaded)
        {
            Close();
        }
        System.Windows.Application.Current?.Shutdown(0);
    }
}
