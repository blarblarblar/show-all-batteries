using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Razor-thin, zero-animation, non-focus-stealing Compact Always-on-Top Mini-HUD &amp; Inline Battery Strip
/// engineered for both top menu bars (such as Muelle) and multi-monitor Windows 11 desktops.
/// Supports Docked ("BelowMenuBar") horizontal offset placement and Free-Floating ("Floating") 2D multi-monitor
/// positioning with magnetic work-area edge/corner snapping, mixed-DPI resize hygiene, disconnected-monitor
/// bounds clamping, Lock Position, per-device chip click-to-Detail navigation, and passive fullscreen auto-hide.
/// </summary>
public partial class InlineBatteryStripWindow : Window
{
    private const int MaxDisplayedDevices = 6;
    private const double DragThresholdDip = 4.0;
    private const double StripHeightDip = 26.0;

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    // Pre-frozen palettes for Light & Dark translucent Fluent pill (zero per-render brush allocations;
    // uses lightweight DWM glass composition instead of continuous Acrylic re-blur behind an always-on-top HUD)
    private static readonly SolidColorBrush LightPillBg = Freeze(new SolidColorBrush(Color.FromArgb(0xEB, 0xFC, 0xFD, 0xFE)));
    private static readonly SolidColorBrush LightPillBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush LightPillSolidBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF8, 0xF5, 0xF7, 0xFA)));
    private static readonly SolidColorBrush LightPillBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x2A, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightChipHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightInk = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x1F)));
    private static readonly SolidColorBrush LightMutedInk = Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0x60, 0x71)));
    private static readonly SolidColorBrush LightChargingInk = Freeze(new SolidColorBrush(Color.FromRgb(0x0B, 0x87, 0x62)));
    private static readonly SolidColorBrush LightLowInk = Freeze(new SolidColorBrush(Color.FromRgb(0xC2, 0x6A, 0x00)));
    private static readonly SolidColorBrush LightCriticalInk = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));

    private static readonly SolidColorBrush DarkPillBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE8, 0x1D, 0x20, 0x28)));
    private static readonly SolidColorBrush DarkPillBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0xF4, 0x26, 0x2A, 0x35)));
    private static readonly SolidColorBrush DarkPillSolidBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF8, 0x1E, 0x21, 0x2A)));
    private static readonly SolidColorBrush DarkPillBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkChipHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFC)));
    private static readonly SolidColorBrush DarkMutedInk = Freeze(new SolidColorBrush(Color.FromRgb(0xA0, 0xAA, 0xBF)));
    private static readonly SolidColorBrush DarkChargingInk = Freeze(new SolidColorBrush(Color.FromRgb(0x5E, 0xEA, 0xD4)));
    private static readonly SolidColorBrush DarkLowInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23)));
    private static readonly SolidColorBrush DarkCriticalInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));

    // Pre-frozen vector category geometries (16-unit vertical coordinate space, vertically centered at Y=8.0
    // with uniform stroke weight so Mouse, Headphones, Keyboard, Gamepad & Battery align crisply at 12.5 DIP)
    private static readonly Geometry MouseGlyph = FreezeGeometry("M1.6,6.0 A3.4,3.4 0 0 1 8.4,6.0 L8.4,10.0 A3.4,3.4 0 0 1 1.6,10.0 Z M5.0,4.8 L5.0,6.8");
    private static readonly Geometry KeyboardGlyph = FreezeGeometry("M1.4,3.8 L14.6,3.8 L14.6,12.2 L1.4,12.2 Z M3.8,6.6 L5.2,6.6 M7.3,6.6 L8.7,6.6 M10.8,6.6 L12.2,6.6 M4.6,9.6 L11.4,9.6");
    private static readonly Geometry HeadphonesGlyph = FreezeGeometry("M2.6,9.4 L2.6,8.0 A5.4,5.4 0 0 1 13.4,8.0 L13.4,9.4 M1.8,9.0 L4.4,9.0 L4.4,13.4 L1.8,13.4 Z M11.6,9.0 L14.2,9.0 L14.2,13.4 L11.6,13.4 Z");
    private static readonly Geometry GamepadGlyph = FreezeGeometry("M3.4,4.2 L12.6,4.2 A2.2,2.2 0 0 1 14.6,7.0 L13.8,11.2 A1.6,1.6 0 0 1 11.0,11.8 L9.8,10.2 L6.2,10.2 L5.0,11.8 A1.6,1.6 0 0 1 2.2,11.2 L1.4,7.0 A2.2,2.2 0 0 1 3.4,4.2 Z M4.6,7.2 L6.6,7.2 M5.6,6.2 L5.6,8.2");
    private static readonly Geometry BatteryGlyph = FreezeGeometry("M1.4,3.8 L12.4,3.8 L12.4,12.2 L1.4,12.2 Z M13.8,6.2 L14.6,6.2 L14.6,9.8 L13.8,9.8 Z");

    private static readonly System.Windows.Media.FontFamily TabularFont = new("Segoe UI Variable Text, Segoe UI");

    private sealed class ChipSlot
    {
        public required Border HitBox { get; init; }
        public required StackPanel Content { get; init; }
        public required Path IconPath { get; init; }
        public required TextBlock PercentText { get; init; }
        public DeviceCategory LastCategory { get; set; }
        public DeviceInfo? BoundDevice { get; set; }
        public bool IsHovered { get; set; }
    }

    private readonly ObservableCollection<DeviceInfo> _devices;
    private readonly TaskbarEnvironmentService _taskbarEnvironment;
    private readonly UserNotificationStateService _notificationStateService;
    private readonly Action<DeviceInfo> _onDeviceChipClicked;
    private readonly Action<Point, InlineStripPlacement> _onStripBackgroundClicked;
    private readonly Action _onOpenDashboard;
    private readonly Action _onOpenSettings;
    private readonly Func<Task> _onRefresh;
    private readonly Action _onHideStrip;
    private readonly Action<Action<AppSettings>> _onMutateSettings;
    private readonly List<ChipSlot> _chipSlots = new(MaxDisplayedDevices);

    private StackPanel? _emptyChip;
    private Path? _emptyChipIcon;
    private TextBlock? _emptyChipText;
    private TextBlock? _overflowText;

    private string _placementMode = AppSettings.StripPlacementBelowMenuBar;
    private string _clickAction = AppSettings.StripClickInspectDevice;
    private bool _expandOnHover = true;
    private bool _lockPosition;
    private bool _autoHideInFullscreen = true;
    private double? _persistedRightOffsetDip;
    private string? _persistedMonitorId;
    private double? _persistedFloatingLeftDip;
    private double? _persistedFloatingTopDip;

    private MiniHudRadialIslandWindow? _radialIsland;
    private System.Windows.Threading.DispatcherTimer? _hoverOpenTimer;
    private System.Windows.Threading.DispatcherTimer? _hoverCloseTimer;
    private bool _isPointerInsideIsland;
    private bool _isContextMenuOpen;

    private bool _isHiddenByFullscreen;
    private bool _isHovered;
    private bool _isPointerPressed;
    private bool _dragMoved;
    private DeviceInfo? _pressedDevice;
    private Point _dragStartCursorPx;
    private Point _dragStartCursorDip;
    private double _dragStartWindowLeftDip;
    private double _dragStartWindowTopDip;
    private double _dragGrabRatioX = 0.5;
    private double _dragGrabRatioY = 0.5;

    private bool _isInsideMenuBar;
    private bool _isCommittingDrag;
    private InlineStripPlacement _lastPlacement;
    private string _lastRenderSignature = string.Empty;
    private int _renderedDeviceCount;
    private bool _isDetached;

    private IntPtr _foregroundEventHook;
    private WinEventDelegate? _foregroundEventProc;
    private int _fullscreenEvalQueued;

    public int RenderedDeviceCount => _renderedDeviceCount;
    public bool IsHiddenByFullscreen => _isHiddenByFullscreen;
    public bool IsInsideMenuBar => _isInsideMenuBar;
    public bool IsFloatingMode => string.Equals(_placementMode, AppSettings.StripPlacementFloating, StringComparison.OrdinalIgnoreCase);
    public bool IsExpandOnHoverEnabled => _expandOnHover;
    public bool IsPositionLocked => _lockPosition;
    public string ActiveMonitorId => string.IsNullOrWhiteSpace(_lastPlacement.MonitorId) ? "DISPLAY1" : _lastPlacement.MonitorId;
    public InlineStripPlacement LastPlacement => _lastPlacement;
    public MiniHudRadialIslandWindow? RadialIsland => _radialIsland;
    public bool IsRadialIslandVisible => _radialIsland is { IsVisible: true };

    public InlineBatteryStripWindow(
        ObservableCollection<DeviceInfo> devices,
        TaskbarEnvironmentService taskbarEnvironment,
        UserNotificationStateService notificationStateService,
        Action<DeviceInfo> onDeviceChipClicked,
        Action<Point, InlineStripPlacement> onStripBackgroundClicked,
        Action onOpenDashboard,
        Action onOpenSettings,
        Func<Task> onRefresh,
        Action onHideStrip,
        Action<Action<AppSettings>> onMutateSettings)
    {
        InitializeComponent();

        _devices = devices;
        _taskbarEnvironment = taskbarEnvironment;
        _notificationStateService = notificationStateService;
        _onDeviceChipClicked = onDeviceChipClicked;
        _onStripBackgroundClicked = onStripBackgroundClicked;
        _onOpenDashboard = onOpenDashboard;
        _onOpenSettings = onOpenSettings;
        _onRefresh = onRefresh;
        _onHideStrip = onHideStrip;
        _onMutateSettings = onMutateSettings;

        _devices.CollectionChanged += OnDevicesChanged;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5
                || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5)
            {
                RepositionStrip();
            }
        };
    }

    public void Configure(AppSettings settings)
    {
        bool wasFloating = IsFloatingMode;
        string nextMode = string.Equals(settings.InlineStripPlacement, AppSettings.StripPlacementFloating, StringComparison.OrdinalIgnoreCase)
            ? AppSettings.StripPlacementFloating
            : AppSettings.StripPlacementBelowMenuBar;
        bool visualConfigChanged = !string.Equals(_placementMode, nextMode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_clickAction, settings.InlineStripClickAction, StringComparison.OrdinalIgnoreCase)
            || _expandOnHover != settings.InlineStripExpandOnHover;

        _placementMode = nextMode;
        _clickAction = settings.InlineStripClickAction;
        _expandOnHover = settings.InlineStripExpandOnHover;
        _lockPosition = settings.InlineStripLockPosition;
        _autoHideInFullscreen = settings.InlineStripAutoHideInFullscreen;
        _persistedRightOffsetDip = settings.InlineStripRightOffsetDip;
        _persistedMonitorId = settings.MiniHudMonitorId;
        _persistedFloatingLeftDip = settings.MiniHudFloatingLeftDip;
        _persistedFloatingTopDip = settings.MiniHudFloatingTopDip;

        if (_expandOnHover && IsRadialIslandVisible && !_isHovered && !_isPointerInsideIsland)
        {
            HideRadialIsland();
        }

        UpdateChromeAffordances();
        if (wasFloating != IsFloatingMode)
        {
            ApplyChromePalette();
        }

        if (_isCommittingDrag)
        {
            return;
        }

        RefreshDevices(forceRebuild: visualConfigChanged);
        RepositionStrip();
        EvaluateFullscreenVisibility();
    }

    public void RefreshTheme()
    {
        ApplyChromePalette();
        RefreshDevices(forceRebuild: true);
        _radialIsland?.RefreshTheme();
    }

    public MiniHudRadialIslandWindow ShowRadialIsland()
    {
        CancelHoverTimers();
        EnsureRadialIslandCreated();
        _radialIsland!.ShowAnchoredToPill(
            _lastPlacement,
            GetEffectiveStripWidthDip(),
            GetEffectiveStripHeightDip(),
            IsFloatingMode);
        return _radialIsland;
    }

    public void HideRadialIsland()
    {
        CancelHoverTimers();
        _isPointerInsideIsland = false;
        _radialIsland?.HideIsland();
    }

    public void ToggleRadialIsland()
    {
        if (IsRadialIslandVisible)
            HideRadialIsland();
        else
            ShowRadialIsland();
    }

    private void EnsureRadialIslandCreated()
    {
        if (_radialIsland != null) return;

        _radialIsland = new MiniHudRadialIslandWindow(
            _devices,
            _taskbarEnvironment,
            onSelectDevice: dev =>
            {
                _isPointerInsideIsland = false;
                _onDeviceChipClicked(dev);
            },
            onRefresh: _onRefresh);

        _radialIsland.PointerEnteredIsland += () =>
        {
            _isPointerInsideIsland = true;
            _hoverCloseTimer?.Stop();
        };
        _radialIsland.PointerLeftIsland += () =>
        {
            _isPointerInsideIsland = false;
            if (_expandOnHover && !_isHovered)
            {
                ScheduleHoverClose();
            }
        };
    }

    private void ScheduleHoverOpen()
    {
        _hoverCloseTimer?.Stop();
        if (IsRadialIslandVisible || _isDetached || _isContextMenuOpen || (_isPointerPressed && _dragMoved))
            return;

        if (_hoverOpenTimer == null)
        {
            _hoverOpenTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(85),
                System.Windows.Threading.DispatcherPriority.Normal,
                (_, _) =>
                {
                    _hoverOpenTimer?.Stop();
                    if (!_isDetached && _expandOnHover && _isHovered && !_isContextMenuOpen && !(_isPointerPressed && _dragMoved))
                    {
                        ShowRadialIsland();
                    }
                },
                Dispatcher);
        }
        _hoverOpenTimer.Stop();
        _hoverOpenTimer.Start();
    }

    private void ScheduleHoverClose()
    {
        _hoverOpenTimer?.Stop();
        if (!IsRadialIslandVisible)
            return;

        if (_hoverCloseTimer == null)
        {
            _hoverCloseTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(180),
                System.Windows.Threading.DispatcherPriority.Normal,
                (_, _) =>
                {
                    _hoverCloseTimer?.Stop();
                    if (!_isHovered && !_isPointerInsideIsland)
                    {
                        _radialIsland?.HideIsland();
                    }
                },
                Dispatcher);
        }
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void CancelHoverTimers()
    {
        _hoverOpenTimer?.Stop();
        _hoverCloseTimer?.Stop();
    }

    public void RefreshDevices(bool forceRebuild = false)
    {
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        bool isLight = UseLightStripPalette();
        // Group common device categories together deterministically (Mice -> Keyboards -> Headphones -> Gamepads -> Generic)
        var active = MiniHudRingTelemetryEngine.OrderActiveDevicesByCategory(_devices);
        var sig = new StringBuilder(192);
        sig.Append(isLight ? 'L' : 'D').Append('|')
           .Append(_clickAction).Append('|')
           .Append(_expandOnHover ? 'H' : 'C').Append('|');

        for (int i = 0; i < active.Count; i++)
        {
            var d = active[i];
            if (i < MaxDisplayedDevices)
            {
                sig.Append(d.Id).Append(':')
                   .Append((int)d.Category).Append(':')
                   .Append(d.BatteryPercent!.Value).Append(':')
                   .Append(d.IsChargingState ? 'C' : d.IsCriticalBattery ? 'X' : d.IsLowBattery ? 'W' : 'N').Append(':')
                   .Append(d.DisplayName).Append(':')
                   .Append(d.SubBatteryCompactSummary).Append(':')
                   .Append(d.EffectiveBatteryTooltip)
                   .Append(';');
            }
        }
        sig.Append('#').Append(active.Count);

        string nextSig = sig.ToString();
        if (!forceRebuild && string.Equals(nextSig, _lastRenderSignature, StringComparison.Ordinal))
        {
            // Keep BoundDevice references fresh even when rendered values are identical
            int boundCount = Math.Min(active.Count, _chipSlots.Count);
            for (int i = 0; i < boundCount; i++)
            {
                _chipSlots[i].BoundDevice = active[i];
            }
            return;
        }
        _lastRenderSignature = nextSig;
        _renderedDeviceCount = active.Count;

        Brush defaultInk = isLight ? LightInk : DarkInk;
        Brush mutedInk = isLight ? LightMutedInk : DarkMutedInk;
        Brush chargingInk = isLight ? LightChargingInk : DarkChargingInk;
        Brush lowInk = isLight ? LightLowInk : DarkLowInk;
        Brush criticalInk = isLight ? LightCriticalInk : DarkCriticalInk;

        if (active.Count == 0)
        {
            for (int i = 0; i < _chipSlots.Count; i++)
            {
                _chipSlots[i].BoundDevice = null;
                _chipSlots[i].HitBox.Visibility = Visibility.Collapsed;
            }
            if (_overflowText != null)
            {
                _overflowText.Visibility = Visibility.Collapsed;
            }

            EnsureEmptyChipCreated(mutedInk);
            _emptyChipIcon!.Stroke = mutedInk;
            _emptyChipText!.Foreground = mutedInk;
            _emptyChip!.Visibility = Visibility.Visible;
            return;
        }

        if (_emptyChip != null)
        {
            _emptyChip.Visibility = Visibility.Collapsed;
        }

        int count = Math.Min(active.Count, MaxDisplayedDevices);
        for (int i = 0; i < count; i++)
        {
            var d = active[i];
            Brush itemBrush = d.IsChargingState
                ? chargingInk
                : d.IsCriticalBattery
                    ? criticalInk
                    : d.IsLowBattery
                        ? lowInk
                        : defaultInk;

            var slot = EnsureChipSlot(i);
            slot.BoundDevice = d;

            if (slot.LastCategory != d.Category)
            {
                slot.IconPath.Data = GetCategoryGeometry(d.Category);
                slot.IconPath.Width = GetCategoryBoxWidth(d.Category);
                slot.LastCategory = d.Category;
            }
            if (!ReferenceEquals(slot.IconPath.Stroke, itemBrush))
            {
                slot.IconPath.Stroke = itemBrush;
            }
            if (!ReferenceEquals(slot.PercentText.Foreground, itemBrush))
            {
                slot.PercentText.Foreground = itemBrush;
            }

            string pctText = FormatChipBatteryText(d);
            double targetMinWidth = d.IsChargingState ? 38.0 : 25.0;
            if (Math.Abs(slot.PercentText.MinWidth - targetMinWidth) > 0.1)
            {
                slot.PercentText.MinWidth = targetMinWidth;
            }
            if (!string.Equals(slot.PercentText.Text, pctText, StringComparison.Ordinal))
            {
                slot.PercentText.Text = pctText;
            }

            // Suppress per-chip WPF tooltips when Expand-on-Hover is enabled so they never fight the expanding Island
            string? tip = _expandOnHover ? null : BuildDeviceTooltip(d);
            if (!string.Equals(slot.HitBox.ToolTip as string, tip, StringComparison.Ordinal))
            {
                slot.HitBox.ToolTip = tip;
            }

            if (slot.IsHovered)
            {
                slot.HitBox.Background = isLight ? LightChipHoverBg : DarkChipHoverBg;
            }

            if (slot.HitBox.Visibility != Visibility.Visible)
            {
                slot.HitBox.Visibility = Visibility.Visible;
            }
        }

        for (int i = count; i < _chipSlots.Count; i++)
        {
            _chipSlots[i].BoundDevice = null;
            if (_chipSlots[i].HitBox.Visibility != Visibility.Collapsed)
            {
                _chipSlots[i].HitBox.Visibility = Visibility.Collapsed;
            }
        }

        if (active.Count > MaxDisplayedDevices)
        {
            if (_overflowText == null)
            {
                _overflowText = new TextBlock
                {
                    FontFamily = TabularFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 0, 2, 0.75)
                };
                ItemsPanel.Children.Add(_overflowText);
            }
            _overflowText.Foreground = mutedInk;
            _overflowText.Text = $"+{active.Count - MaxDisplayedDevices}";
            _overflowText.ToolTip = $"{active.Count} active wireless devices connected";
            _overflowText.Visibility = Visibility.Visible;
        }
        else if (_overflowText != null)
        {
            _overflowText.Visibility = Visibility.Collapsed;
        }

        if (_radialIsland is { IsVisible: true })
        {
            _radialIsland.RefreshIsland(forceRebuild: false);
        }
    }

    public DeviceInfo? GetRenderedChipDevice(int slotIndex) =>
        slotIndex >= 0 && slotIndex < _chipSlots.Count && _chipSlots[slotIndex].HitBox.Visibility == Visibility.Visible
            ? _chipSlots[slotIndex].BoundDevice
            : null;

    public string? GetRenderedChipText(int slotIndex) =>
        slotIndex >= 0 && slotIndex < _chipSlots.Count && _chipSlots[slotIndex].HitBox.Visibility == Visibility.Visible
            ? _chipSlots[slotIndex].PercentText.Text
            : null;

    public string? GetRenderedChipTooltip(int slotIndex) =>
        slotIndex >= 0 && slotIndex < _chipSlots.Count && _chipSlots[slotIndex].HitBox.Visibility == Visibility.Visible
            ? ((_chipSlots[slotIndex].HitBox.ToolTip as string)
                ?? (_chipSlots[slotIndex].BoundDevice != null ? BuildDeviceTooltip(_chipSlots[slotIndex].BoundDevice!) : null))
            : null;

    /// <summary>
    /// Dispatches a direct click on the specified device chip slot (callable by live mouse handler and E2E tests).
    /// </summary>
    public bool ClickDeviceChip(int slotIndex)
    {
        var dev = GetRenderedChipDevice(slotIndex);
        if (dev == null) return false;
        DispatchClick(dev);
        return true;
    }

    /// <summary>
    /// Dispatches a click on the strip background / overflow area (callable by live mouse handler and E2E tests).
    /// </summary>
    public void ClickStripBackground()
    {
        DispatchClick(clickedDevice: null);
    }

    /// <summary>
    /// Programmatically performs a drag gesture by <paramref name="deltaXDip"/> / <paramref name="deltaYDip"/>,
    /// enforcing Lock Position, DragThresholdDip, 1D Docked vs. 2D Free-Floating multi-monitor rules, magnetic
    /// edge snapping, and persisting the committed coordinates. Returns false if dragging is locked or sub-threshold.
    /// </summary>
    public bool TryDragByDip(double deltaXDip, double deltaYDip)
    {
        if (_isDetached || _lockPosition)
            return false;

        double distance = IsFloatingMode
            ? Math.Sqrt((deltaXDip * deltaXDip) + (deltaYDip * deltaYDip))
            : Math.Abs(deltaXDip);
        if (distance < DragThresholdDip)
            return false;

        HideRadialIsland();

        var env = _taskbarEnvironment.GetCurrentEnvironment();
        var screens = _taskbarEnvironment.GetAllScreens();
        double w = GetEffectiveStripWidthDip();
        double h = GetEffectiveStripHeightDip();

        if (!IsFloatingMode)
        {
            Rect bounds = env.Screen.WorkAreaDip;
            double minLeft = bounds.Left + 8.0;
            double maxLeft = Math.Max(minLeft, bounds.Right - w - 8.0);
            double clampedLeft = Math.Clamp(_lastPlacement.Left + deltaXDip, minLeft, maxLeft);
            double rightOffset = Math.Max(8.0, Math.Round(bounds.Right - w - clampedLeft));
            _persistedRightOffsetDip = rightOffset;

            var nextDocked = TaskbarEnvironmentService.ComputeMiniHudPlacement(
                env,
                screens,
                _placementMode,
                w,
                h,
                rightOffset);
            _lastPlacement = nextDocked;
            ApplyPlacementToWindow(nextDocked);
            CommitDragSettings(s => s.InlineStripRightOffsetDip = rightOffset);
            return true;
        }

        double rawTargetLeft = _lastPlacement.Left + deltaXDip;
        double rawTargetTop = _lastPlacement.Top + deltaYDip;
        ScreenGeometry targetScreen = TaskbarEnvironmentService.FindNearestScreenForDipRect(
            screens,
            new Rect(rawTargetLeft, rawTargetTop, w, h));

        var placement = TaskbarEnvironmentService.ComputeMiniHudPlacement(
            env,
            screens,
            AppSettings.StripPlacementFloating,
            w,
            h,
            _persistedRightOffsetDip,
            persistedMonitorId: targetScreen.NormalizedDeviceId,
            persistedFloatingLeftDip: rawTargetLeft,
            persistedFloatingTopDip: rawTargetTop,
            applyMagneticSnap: true);

        _lastPlacement = placement;
        _persistedMonitorId = placement.MonitorId;
        _persistedFloatingLeftDip = Math.Round(placement.Left, 1);
        _persistedFloatingTopDip = Math.Round(placement.Top, 1);
        ApplyPlacementToWindow(placement);

        string committedMon = placement.MonitorId;
        double committedLeft = Math.Round(placement.Left, 1);
        double committedTop = Math.Round(placement.Top, 1);
        CommitDragSettings(s =>
        {
            s.MiniHudMonitorId = committedMon;
            s.MiniHudFloatingLeftDip = committedLeft;
            s.MiniHudFloatingTopDip = committedTop;
        });
        return true;
    }

    private void CommitDragSettings(Action<AppSettings> mutator)
    {
        _isCommittingDrag = true;
        try
        {
            _onMutateSettings(mutator);
        }
        finally
        {
            _isCommittingDrag = false;
        }
    }

    public void RepositionStrip()
    {
        if (_isDetached) return;

        var env = _taskbarEnvironment.GetCurrentEnvironment();
        var screens = _taskbarEnvironment.GetAllScreens();
        double w = GetEffectiveStripWidthDip();
        double h = GetEffectiveStripHeightDip();

        var placement = TaskbarEnvironmentService.ComputeMiniHudPlacement(
            env,
            screens,
            _placementMode,
            w,
            h,
            _persistedRightOffsetDip,
            _persistedMonitorId,
            _persistedFloatingLeftDip,
            _persistedFloatingTopDip,
            applyMagneticSnap: false);

        _lastPlacement = placement;
        bool insideChanged = _isInsideMenuBar != placement.IsInsideMenuBar;
        _isInsideMenuBar = placement.IsInsideMenuBar;

        if (!_isPointerPressed || !_dragMoved)
        {
            ApplyPlacementToWindow(placement);
            _radialIsland?.UpdatePillAnchor(placement, w, h, IsFloatingMode);
        }

        if (insideChanged || StripChrome.Background == null)
        {
            ApplyChromePalette();
        }
    }

    /// <summary>
    /// Evaluates fullscreen auto-hide state immediately (event-driven; also directly callable in E2E tests).
    /// </summary>
    public void EvaluateFullscreenVisibility()
    {
        if (_isDetached) return;

        bool shouldHide = _autoHideInFullscreen && _notificationStateService.IsFullscreenActive();
        _isHiddenByFullscreen = shouldHide;

        if (shouldHide)
        {
            HideRadialIsland();
            if (IsVisible)
            {
                Hide();
            }
            return;
        }

        if (!IsVisible)
        {
            Show();
            RepositionStrip();
        }
    }

    /// <summary>
    /// Forces a clean Per-Monitor-V2 layout &amp; SizeToContent pass across mixed-DPI transitions
    /// so fractional 125%/150%/175% DPI scales never cause 1px resize stalls or border clipping.
    /// </summary>
    public void SynchronizeDpiLayout()
    {
        if (_isDetached) return;

        ItemsPanel.InvalidateMeasure();
        StripChrome.InvalidateMeasure();
        InvalidateMeasure();

        if (IsLoaded)
        {
            if (SizeToContent != SizeToContent.WidthAndHeight)
            {
                SizeToContent = SizeToContent.WidthAndHeight;
            }
            UpdateLayout();
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        SynchronizeDpiLayout();
        if (!_isPointerPressed || !_dragMoved)
        {
            RepositionStrip();
        }
    }

    public void Detach()
    {
        if (_isDetached) return;
        _isDetached = true;

        CancelHoverTimers();
        if (_radialIsland != null)
        {
            _radialIsland.Detach();
            try { _radialIsland.Close(); } catch { }
            _radialIsland = null;
        }

        _devices.CollectionChanged -= OnDevicesChanged;
        if (_foregroundEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundEventHook);
            _foregroundEventHook = IntPtr.Zero;
            _foregroundEventProc = null;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Detach();
        base.OnClosed(e);
    }

    public ContextMenu BuildQuickContextMenu(DeviceInfo? targetDevice = null)
    {
        var menu = new ContextMenu();
        if (TryFindResource("MiniHudContextMenuStyle") is Style menuStyle)
        {
            menu.Style = menuStyle;
        }
        var itemStyle = TryFindResource("MiniHudMenuItemStyle") as Style;
        var sepStyle = TryFindResource("MiniHudMenuSeparatorStyle") as Style;

        MenuItem MakeItem(string header, string tag, Action onClick, bool checkable = false, bool isChecked = false, bool isEnabled = true)
        {
            var mi = new MenuItem
            {
                Header = header,
                Tag = tag,
                IsCheckable = checkable,
                IsChecked = isChecked,
                IsEnabled = isEnabled
            };
            if (itemStyle != null)
            {
                mi.Style = itemStyle;
            }
            mi.Click += (_, _) => onClick();
            return mi;
        }

        Separator MakeSeparator()
        {
            var sep = new Separator();
            if (sepStyle != null)
            {
                sep.Style = sepStyle;
            }
            return sep;
        }

        if (targetDevice != null)
        {
            menu.Items.Add(MakeItem(
                $"Inspect {targetDevice.DisplayName}",
                "InspectDevice",
                () => _onDeviceChipClicked(targetDevice)));
            menu.Items.Add(MakeSeparator());
        }

        bool expandHoverNow = _expandOnHover;
        menu.Items.Add(MakeItem(
            "Expand on Hover",
            "ExpandOnHover",
            () => _onMutateSettings(s => s.InlineStripExpandOnHover = !expandHoverNow),
            checkable: true,
            isChecked: expandHoverNow));

        bool lockedNow = _lockPosition;
        menu.Items.Add(MakeItem(
            "Lock Position",
            "LockPosition",
            () => _onMutateSettings(s => s.InlineStripLockPosition = !lockedNow),
            checkable: true,
            isChecked: lockedNow));

        menu.Items.Add(MakeItem(
            "Mode: Dock Below Bar",
            "ModeDocked",
            () =>
            {
                if (IsFloatingMode)
                {
                    _onMutateSettings(s => s.InlineStripPlacement = AppSettings.StripPlacementBelowMenuBar);
                }
            },
            checkable: true,
            isChecked: !IsFloatingMode));

        menu.Items.Add(MakeItem(
            "Mode: Free-Floating Mini-HUD",
            "ModeFloating",
            () =>
            {
                if (!IsFloatingMode)
                {
                    _onMutateSettings(s => s.InlineStripPlacement = AppSettings.StripPlacementFloating);
                }
            },
            checkable: true,
            isChecked: IsFloatingMode));

        bool canReset = IsFloatingMode
            ? (_persistedFloatingLeftDip.HasValue || _persistedFloatingTopDip.HasValue || !string.IsNullOrWhiteSpace(_persistedMonitorId))
            : _persistedRightOffsetDip.HasValue;

        menu.Items.Add(MakeItem(
            "Reset Position",
            "ResetPosition",
            () =>
            {
                if (IsFloatingMode)
                {
                    _persistedMonitorId = null;
                    _persistedFloatingLeftDip = null;
                    _persistedFloatingTopDip = null;
                    _onMutateSettings(s =>
                    {
                        s.MiniHudMonitorId = null;
                        s.MiniHudFloatingLeftDip = null;
                        s.MiniHudFloatingTopDip = null;
                    });
                }
                else
                {
                    _persistedRightOffsetDip = null;
                    _onMutateSettings(s => s.InlineStripRightOffsetDip = null);
                }
                RepositionStrip();
            },
            isEnabled: canReset));

        menu.Items.Add(MakeSeparator());

        menu.Items.Add(MakeItem("Open Dashboard", "OpenDashboard", () => _onOpenDashboard()));
        menu.Items.Add(MakeItem("Refresh Now", "RefreshNow", () => _ = _onRefresh()));
        menu.Items.Add(MakeItem("Settings...", "OpenSettings", () => _onOpenSettings()));

        menu.Items.Add(MakeSeparator());
        menu.Items.Add(MakeItem("Hide Mini-HUD Strip", "HideStrip", () => _onHideStrip()));

        return menu;
    }

    private void EnsureEmptyChipCreated(Brush mutedInk)
    {
        if (_emptyChip != null) return;

        var (viewbox, iconPath) = CreateCategoryGlyph(DeviceCategory.Generic, mutedInk);
        _emptyChipIcon = iconPath;
        _emptyChipText = new TextBlock
        {
            Text = "--",
            FontFamily = TabularFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = mutedInk,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0.75)
        };
        _emptyChip = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 3, 0)
        };
        _emptyChip.Children.Add(viewbox);
        _emptyChip.Children.Add(_emptyChipText);
        ItemsPanel.Children.Insert(0, _emptyChip);
    }

    private ChipSlot EnsureChipSlot(int index)
    {
        while (_chipSlots.Count <= index)
        {
            int slotIdx = _chipSlots.Count;
            var (viewbox, iconPath) = CreateCategoryGlyph(DeviceCategory.Generic, DarkInk);
            var percentText = new TextBlock
            {
                FontFamily = TabularFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                MinWidth = 25,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0.75)
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(percentText, FontNumeralAlignment.Tabular);
            var content = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(viewbox);
            content.Children.Add(percentText);

            var hitBox = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 2, 4, 2),
                Margin = slotIdx == 0 ? new Thickness(0) : new Thickness(4, 0, 0, 0),
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Child = content
            };

            var slot = new ChipSlot
            {
                HitBox = hitBox,
                Content = content,
                IconPath = iconPath,
                PercentText = percentText,
                LastCategory = DeviceCategory.Generic
            };
            hitBox.Tag = slot;
            hitBox.MouseEnter += (_, _) =>
            {
                slot.IsHovered = true;
                slot.HitBox.Background = UseLightStripPalette() ? LightChipHoverBg : DarkChipHoverBg;
            };
            hitBox.MouseLeave += (_, _) =>
            {
                slot.IsHovered = false;
                slot.HitBox.Background = Brushes.Transparent;
            };

            _chipSlots.Add(slot);

            if (_overflowText != null)
            {
                int overflowIdx = ItemsPanel.Children.IndexOf(_overflowText);
                if (overflowIdx >= 0)
                {
                    ItemsPanel.Children.Insert(overflowIdx, hitBox);
                    continue;
                }
            }
            ItemsPanel.Children.Add(hitBox);
        }

        return _chipSlots[index];
    }

    private double GetEffectiveStripWidthDip() =>
        ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 120.0);

    private double GetEffectiveStripHeightDip() =>
        ActualHeight > 0 ? ActualHeight : StripHeightDip;

    private void ApplyPlacementToWindow(InlineStripPlacement placement)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && !_taskbarEnvironment.HasCustomOverride
            && (Math.Abs(placement.PhysicalPositionPx.X) > 0.01 || Math.Abs(placement.PhysicalPositionPx.Y) > 0.01
                || (Math.Abs(placement.Left) < 0.01 && Math.Abs(placement.Top) < 0.01)))
        {
            // Move atomically in physical screen pixels so crossing mixed-DPI monitor boundaries
            // never splits X/Y across two different monitor DPI scales.
            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                (int)Math.Round(placement.PhysicalPositionPx.X),
                (int)Math.Round(placement.PhysicalPositionPx.Y),
                0,
                0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            return;
        }

        Left = placement.Left;
        Top = placement.Top;
    }

    private void UpdateChromeAffordances()
    {
        StripChrome.Cursor = Cursors.Hand;
        if (_expandOnHover)
        {
            StripChrome.ToolTip = null;
            return;
        }

        string dragHint = _lockPosition
            ? "Position locked"
            : (IsFloatingMode ? "Drag freely across monitors" : "Drag horizontally to reposition");

        StripChrome.ToolTip = $"Click to expand Activity-Ring Island · {dragHint} · Right-click for Mini-HUD options";
    }

    private bool UseLightStripPalette() =>
        ThemeManager.Preference switch
        {
            AppThemePreference.Light => true,
            AppThemePreference.Dark => false,
            _ => IsFloatingMode ? ThemeManager.IsLightTheme : ThemeManager.IsSystemTaskbarLightTheme
        };

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & WS_SYSMENU) != 0)
            {
                SetWindowLong(hwnd, GWL_STYLE, style & ~WS_SYSMENU);
            }

            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        ApplyChromePalette();
        RepositionStrip();
        HookForegroundEvents();
    }

    private void HookForegroundEvents()
    {
        if (_foregroundEventHook != IntPtr.Zero || _isDetached) return;

        try
        {
            _foregroundEventProc = OnSystemForegroundChanged;
            _foregroundEventHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _foregroundEventProc,
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        catch
        {
            _foregroundEventHook = IntPtr.Zero;
            _foregroundEventProc = null;
        }
    }

    private void OnSystemForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_isDetached || (!_autoHideInFullscreen && !_isHiddenByFullscreen && !IsRadialIslandVisible))
            return;
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        // Coalesce bursts of EVENT_SYSTEM_FOREGROUND notifications during window switches into a single check
        if (Interlocked.Exchange(ref _fullscreenEvalQueued, 1) != 0)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _fullscreenEvalQueued, 0);
            if (!_expandOnHover && IsRadialIslandVisible)
            {
                HideRadialIsland();
            }
            EvaluateFullscreenVisibility();
        });
    }

    private void ApplyChromePalette()
    {
        bool isLight = UseLightStripPalette();
        bool useTranslucent = ThemeManager.IsTransparencyEnabled;
        if (isLight)
        {
            StripChrome.Background = useTranslucent
                ? (_isHovered ? LightPillBgHover : LightPillBg)
                : LightPillSolidBg;
            StripChrome.BorderBrush = LightPillBorder;
        }
        else
        {
            StripChrome.Background = useTranslucent
                ? (_isHovered ? DarkPillBgHover : DarkPillBg)
                : DarkPillSolidBg;
            StripChrome.BorderBrush = DarkPillBorder;
        }

        for (int i = 0; i < _chipSlots.Count; i++)
        {
            if (_chipSlots[i].IsHovered)
            {
                _chipSlots[i].HitBox.Background = isLight ? LightChipHoverBg : DarkChipHoverBg;
            }
        }

        ApplyDwmBackdrop(isLight);
    }

    private void ApplyDwmBackdrop(bool isLight)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var hwndSource = HwndSource.FromHwnd(hwnd);
            if (hwndSource?.CompositionTarget != null)
            {
                hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
            }

            int darkMode = isLight ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            // Always use DWMSBT_NONE on a persistent always-on-top strip so DWM does not run heavy
            // multi-pass Gaussian Acrylic blur on every background video/scroll frame (keeps tick latency ~1 ms).
            if (ThemeManager.SupportsWindows11Acrylic)
            {
                int backdrop = DWMSBT_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
        }
        catch
        {
            // Graceful fallback on older Windows builds
        }
    }

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (Dispatcher.CheckAccess())
            RefreshDevices();
        else
            Dispatcher.BeginInvoke(() => RefreshDevices());
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        ApplyChromePalette();
        if (_expandOnHover)
        {
            ScheduleHoverOpen();
        }
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        ApplyChromePalette();
        if (_expandOnHover)
        {
            ScheduleHoverClose();
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isPointerPressed = true;
        _dragMoved = false;
        _pressedDevice = FindChipDeviceFromElement(e.OriginalSource as DependencyObject);

        _dragStartWindowLeftDip = _lastPlacement.Left;
        _dragStartWindowTopDip = _lastPlacement.Top;

        Point localPos = e.GetPosition(this);
        double wDip = GetEffectiveStripWidthDip();
        double hDip = GetEffectiveStripHeightDip();
        _dragGrabRatioX = Math.Clamp(localPos.X / Math.Max(1.0, wDip), 0.0, 1.0);
        _dragGrabRatioY = Math.Clamp(localPos.Y / Math.Max(1.0, hDip), 0.0, 1.0);

        var cursorDip = TaskbarEnvironmentService.TryCaptureCursorPointDip(_taskbarEnvironment.GetAllScreens());
        _dragStartCursorDip = cursorDip ?? new Point(_dragStartWindowLeftDip + localPos.X, _dragStartWindowTopDip + localPos.Y);

        var cursorPx = TaskbarEnvironmentService.TryCaptureCursorPhysicalPoint();
        _dragStartCursorPx = cursorPx ?? _dragStartCursorDip;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && !_taskbarEnvironment.HasCustomOverride && cursorPx.HasValue && GetWindowRect(hwnd, out var wr))
        {
            double wPx = Math.Max(1.0, wr.Right - wr.Left);
            double hPx = Math.Max(1.0, wr.Bottom - wr.Top);
            _dragGrabRatioX = Math.Clamp((cursorPx.Value.X - wr.Left) / wPx, 0.0, 1.0);
            _dragGrabRatioY = Math.Clamp((cursorPx.Value.Y - wr.Top) / hPx, 0.0, 1.0);
        }

        CaptureMouse();
        e.Handled = true;
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPointerPressed || _lockPosition)
            return;

        double wDip = GetEffectiveStripWidthDip();
        double hDip = GetEffectiveStripHeightDip();

        if (!IsFloatingMode)
        {
            var cursorDip = TaskbarEnvironmentService.TryCaptureCursorPointDip(_taskbarEnvironment.GetAllScreens());
            double currentX = cursorDip?.X ?? (Left + e.GetPosition(this).X);
            double dx = currentX - _dragStartCursorDip.X;

            if (!_dragMoved && Math.Abs(dx) >= DragThresholdDip)
            {
                _dragMoved = true;
                HideRadialIsland();
            }

            if (_dragMoved)
            {
                var env = _taskbarEnvironment.GetCurrentEnvironment();
                Rect bounds = env.Screen.WorkAreaDip;
                double minLeft = bounds.Left + 8.0;
                double maxLeft = Math.Max(minLeft, bounds.Right - wDip - 8.0);
                double clampedLeft = Math.Clamp(_dragStartWindowLeftDip + dx, minLeft, maxLeft);
                double rightOffset = Math.Max(8.0, bounds.Right - wDip - clampedLeft);

                var docked = TaskbarEnvironmentService.ComputeMiniHudPlacement(
                    env,
                    _taskbarEnvironment.GetAllScreens(),
                    AppSettings.StripPlacementBelowMenuBar,
                    wDip,
                    hDip,
                    rightOffset);
                _lastPlacement = docked;
                ApplyPlacementToWindow(docked);
            }
            return;
        }

        // Free-Floating 2D cross-monitor drag with mixed-DPI proportional cursor pinning & magnetic edge snapping
        var screens = _taskbarEnvironment.GetAllScreens();
        var envNow = _taskbarEnvironment.GetCurrentEnvironment();
        var liveCursorPx = TaskbarEnvironmentService.TryCaptureCursorPhysicalPoint();

        ScreenGeometry targetScreen;
        Point cursorDipOnTarget;
        double moveDistDip;

        if (liveCursorPx.HasValue && !_taskbarEnvironment.HasCustomOverride)
        {
            targetScreen = TaskbarEnvironmentService.FindScreenForPhysicalPoint(screens, liveCursorPx.Value);
            cursorDipOnTarget = targetScreen.PhysicalPxToDip(liveCursorPx.Value);
            double dxDip = (liveCursorPx.Value.X - _dragStartCursorPx.X) / targetScreen.SafeScaleX;
            double dyDip = (liveCursorPx.Value.Y - _dragStartCursorPx.Y) / targetScreen.SafeScaleY;
            moveDistDip = Math.Sqrt((dxDip * dxDip) + (dyDip * dyDip));
        }
        else
        {
            Point local = e.GetPosition(this);
            cursorDipOnTarget = new Point(Left + local.X, Top + local.Y);
            targetScreen = TaskbarEnvironmentService.FindNearestScreenForDipRect(
                screens,
                new Rect(cursorDipOnTarget.X, cursorDipOnTarget.Y, 1, 1));
            double dxDip = cursorDipOnTarget.X - _dragStartCursorDip.X;
            double dyDip = cursorDipOnTarget.Y - _dragStartCursorDip.Y;
            moveDistDip = Math.Sqrt((dxDip * dxDip) + (dyDip * dyDip));
        }

        if (!_dragMoved && moveDistDip >= DragThresholdDip)
        {
            _dragMoved = true;
            HideRadialIsland();
        }

        if (_dragMoved)
        {
            double desiredLeftDip = cursorDipOnTarget.X - (_dragGrabRatioX * wDip);
            double desiredTopDip = cursorDipOnTarget.Y - (_dragGrabRatioY * hDip);

            var floating = TaskbarEnvironmentService.ComputeMiniHudPlacement(
                envNow,
                screens,
                AppSettings.StripPlacementFloating,
                wDip,
                hDip,
                _persistedRightOffsetDip,
                persistedMonitorId: targetScreen.NormalizedDeviceId,
                persistedFloatingLeftDip: desiredLeftDip,
                persistedFloatingTopDip: desiredTopDip,
                applyMagneticSnap: true);

            _lastPlacement = floating;
            ApplyPlacementToWindow(floating);
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerPressed) return;
        _isPointerPressed = false;
        var clickedDevice = _pressedDevice;
        _pressedDevice = null;
        ReleaseMouseCapture();
        e.Handled = true;

        if (_dragMoved && !_lockPosition)
        {
            _dragMoved = false;
            if (!IsFloatingMode)
            {
                var env = _taskbarEnvironment.GetCurrentEnvironment();
                Rect bounds = env.Screen.WorkAreaDip;
                double w = GetEffectiveStripWidthDip();
                double rightOffset = Math.Max(8.0, Math.Round(bounds.Right - w - _lastPlacement.Left));
                _persistedRightOffsetDip = rightOffset;
                CommitDragSettings(s => s.InlineStripRightOffsetDip = rightOffset);
            }
            else
            {
                string monId = _lastPlacement.MonitorId;
                double leftDip = Math.Round(_lastPlacement.Left, 1);
                double topDip = Math.Round(_lastPlacement.Top, 1);
                _persistedMonitorId = monId;
                _persistedFloatingLeftDip = leftDip;
                _persistedFloatingTopDip = topDip;
                CommitDragSettings(s =>
                {
                    s.MiniHudMonitorId = monId;
                    s.MiniHudFloatingLeftDip = leftDip;
                    s.MiniHudFloatingTopDip = topDip;
                });
            }
            return;
        }

        _dragMoved = false;
        DispatchClick(clickedDevice);
    }

    private void DispatchClick(DeviceInfo? clickedDevice)
    {
        // Flow 1: When Expand-on-Hover is OFF, clicking the resting 26px Mini Pill toggles the
        // Concentric Activity-Ring Island open/closed (matching Muelle's Island toggle behavior).
        if (!_expandOnHover)
        {
            ToggleRadialIsland();
            return;
        }

        // When Expand-on-Hover is ON, clicking a specific device chip directly inspects that device
        // (including for users upgraded from v2.0.x whose settings.json still holds legacy "ToggleFlyout").
        if (clickedDevice != null
            && !string.Equals(_clickAction, AppSettings.StripClickOpenDashboard, StringComparison.OrdinalIgnoreCase))
        {
            HideRadialIsland();
            _onDeviceChipClicked(clickedDevice);
            return;
        }

        ToggleRadialIsland();
    }

    private Point ComputeFlyoutAnchorPoint()
    {
        double w = GetEffectiveStripWidthDip();
        double h = GetEffectiveStripHeightDip();
        double anchorX = _lastPlacement.Left + (w * 0.5);

        if (IsFloatingMode)
        {
            Rect work = _lastPlacement.TargetScreen.WorkAreaDip;
            if (work.Height > 0 && (_lastPlacement.Top + (h * 0.5)) > (work.Top + (work.Height * 0.5)))
            {
                // Strip is in the lower half of this monitor -> anchor at top of strip so flyout opens upward
                return new Point(anchorX, _lastPlacement.Top);
            }
        }

        return new Point(anchorX, _lastPlacement.Top + h);
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HideRadialIsland();
        DeviceInfo? chipDevice = FindChipDeviceFromElement(e.OriginalSource as DependencyObject);
        var menu = BuildQuickContextMenu(chipDevice);
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) => _isContextMenuOpen = false;
        menu.PlacementTarget = StripChrome;
        menu.IsOpen = true;
    }

    private static DeviceInfo? FindChipDeviceFromElement(DependencyObject? element)
    {
        DependencyObject? cur = element;
        while (cur != null)
        {
            if (cur is Border border && border.Tag is ChipSlot slot && slot.BoundDevice != null)
            {
                return slot.BoundDevice;
            }
            cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static string FormatChipBatteryText(DeviceInfo d) =>
        // Keep every resting 26px Mini Pill chip strictly single-value and compact so multiple
        // multi-component devices (L/R/Case) never stretch or overflow the resting pill border.
        d.IsChargingState ? $"{d.BatteryPercent!.Value}%⚡" : $"{d.BatteryPercent!.Value}%";

    private static Geometry GetCategoryGeometry(DeviceCategory category) => category switch
    {
        DeviceCategory.Mouse => MouseGlyph,
        DeviceCategory.Keyboard => KeyboardGlyph,
        DeviceCategory.Headphones => HeadphonesGlyph,
        DeviceCategory.Gamepad => GamepadGlyph,
        _ => BatteryGlyph
    };

    private static double GetCategoryBoxWidth(DeviceCategory category) => category switch
    {
        DeviceCategory.Mouse => 10.0,
        _ => 16.0
    };

    private static (Viewbox Viewbox, Path IconPath) CreateCategoryGlyph(DeviceCategory category, Brush strokeBrush)
    {
        var path = new Path
        {
            Data = GetCategoryGeometry(category),
            Stroke = strokeBrush,
            StrokeThickness = 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            Width = GetCategoryBoxWidth(category),
            Height = 16
        };

        var viewbox = new Viewbox
        {
            Height = 12.5,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Child = path
        };

        return (viewbox, path);
    }

    private string BuildDeviceTooltip(DeviceInfo d)
    {
        string header = $"{d.DisplayName} — {d.BatteryDisplayText}{(d.IsChargingState ? " (Charging)" : "")}";
        string? detail = d.EffectiveBatteryTooltip;
        string actionHint = string.Equals(_clickAction, AppSettings.StripClickInspectDevice, StringComparison.OrdinalIgnoreCase)
            ? "Click to open device details"
            : string.Empty;

        if (!string.IsNullOrWhiteSpace(detail) && !string.IsNullOrWhiteSpace(actionHint))
            return $"{header}\n{detail}\n{actionHint}";
        if (!string.IsNullOrWhiteSpace(detail))
            return $"{header}\n{detail}";
        return !string.IsNullOrWhiteSpace(actionHint) ? $"{header}\n{actionHint}" : header;
    }

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Geometry FreezeGeometry(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }
}
