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
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Razor-thin, zero-animation, non-focus-stealing inline battery percentage strip engineered for
/// top menu bars (such as Muelle) and standard Windows desktops. Displays active connected-device
/// silhouettes + live tabular percentages, supports horizontal drag repositioning with persisted
/// bounds-clamped offsets, fullscreen auto-hide, and click-to-flyout / dashboard actions.
/// </summary>
public partial class InlineBatteryStripWindow : Window
{
    private const int MaxDisplayedDevices = 6;
    private const double DragThresholdDip = 4.0;
    private const double StripHeightDip = 24.0;

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUNDSMALL = 3;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW_ACRYLIC = 3;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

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

    // Pre-frozen palettes for Light & Dark menu bars (zero per-render brush allocations)
    private static readonly SolidColorBrush LightInsideBg = Freeze(new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightInsideBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightInsideBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightBelowBg = Freeze(new SolidColorBrush(Color.FromArgb(0xEB, 0xFC, 0xFD, 0xFE)));
    private static readonly SolidColorBrush LightBelowBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush LightBelowBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00)));
    private static readonly SolidColorBrush LightInk = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x1F)));
    private static readonly SolidColorBrush LightMutedInk = Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0x60, 0x71)));
    private static readonly SolidColorBrush LightChargingInk = Freeze(new SolidColorBrush(Color.FromRgb(0x0B, 0x87, 0x62)));
    private static readonly SolidColorBrush LightLowInk = Freeze(new SolidColorBrush(Color.FromRgb(0xC2, 0x6A, 0x00)));
    private static readonly SolidColorBrush LightCriticalInk = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));

    private static readonly SolidColorBrush DarkInsideBg = Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkInsideBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkInsideBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkBelowBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x21, 0x2A)));
    private static readonly SolidColorBrush DarkBelowBgHover = Freeze(new SolidColorBrush(Color.FromArgb(0xF4, 0x28, 0x2C, 0x38)));
    private static readonly SolidColorBrush DarkBelowBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush DarkInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFC)));
    private static readonly SolidColorBrush DarkMutedInk = Freeze(new SolidColorBrush(Color.FromRgb(0xA0, 0xAA, 0xBF)));
    private static readonly SolidColorBrush DarkChargingInk = Freeze(new SolidColorBrush(Color.FromRgb(0x5E, 0xEA, 0xD4)));
    private static readonly SolidColorBrush DarkLowInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23)));
    private static readonly SolidColorBrush DarkCriticalInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));

    // Pre-frozen 16x16 vector category geometries (single-stroke crisp at 12px)
    private static readonly Geometry MouseGlyph = FreezeGeometry("M4.2,2.0 A3.8,3.8 0 0 1 11.8,2.0 L11.8,10.2 A3.8,3.8 0 0 1 4.2,10.2 Z M8,4.2 L8,6.6");
    private static readonly Geometry KeyboardGlyph = FreezeGeometry("M1.6,4.0 L14.4,4.0 L14.4,12.0 L1.6,12.0 Z M4.0,6.8 L5.4,6.8 M7.3,6.8 L8.7,6.8 M10.6,6.8 L12.0,6.8 M4.8,9.6 L11.2,9.6");
    private static readonly Geometry HeadphonesGlyph = FreezeGeometry("M2.6,9.4 L2.6,8.0 A5.4,5.4 0 0 1 13.4,8.0 L13.4,9.4 M1.8,9.0 L4.4,9.0 L4.4,13.4 L1.8,13.4 Z M11.6,9.0 L14.2,9.0 L14.2,13.4 L11.6,13.4 Z");
    private static readonly Geometry GamepadGlyph = FreezeGeometry("M3.4,5.0 L12.6,5.0 A2.2,2.2 0 0 1 14.6,7.6 L13.8,11.6 A1.6,1.6 0 0 1 11.0,12.1 L9.8,10.6 L6.2,10.6 L5.0,12.1 A1.6,1.6 0 0 1 2.2,11.6 L1.4,7.6 A2.2,2.2 0 0 1 3.4,5.0 Z M4.6,7.8 L6.6,7.8 M5.6,6.8 L5.6,8.8");
    private static readonly Geometry BatteryGlyph = FreezeGeometry("M1.6,4.4 L12.6,4.4 L12.6,11.6 L1.6,11.6 Z M13.8,6.4 L14.8,6.4 L14.8,9.6 L13.8,9.6 Z");

    private static readonly System.Windows.Media.FontFamily TabularFont = new("Segoe UI Variable Text, Segoe UI");

    private sealed class ChipSlot
    {
        public required StackPanel Root { get; init; }
        public required Path IconPath { get; init; }
        public required TextBlock PercentText { get; init; }
        public DeviceCategory LastCategory { get; set; }
    }

    private readonly ObservableCollection<DeviceInfo> _devices;
    private readonly TaskbarEnvironmentService _taskbarEnvironment;
    private readonly UserNotificationStateService _notificationStateService;
    private readonly Action<Point> _onStripClicked;
    private readonly Action _onOpenDashboard;
    private readonly Action _onOpenSettings;
    private readonly Func<Task> _onRefresh;
    private readonly Action _onHideStrip;
    private readonly Action<double?> _onRightOffsetCommitted;
    private readonly List<ChipSlot> _chipSlots = new(MaxDisplayedDevices);

    private StackPanel? _emptyChip;
    private Path? _emptyChipIcon;
    private TextBlock? _emptyChipText;
    private TextBlock? _overflowText;

    private string _placementMode = AppSettings.StripPlacementInsideMenuBar;
    private bool _autoHideInFullscreen = true;
    private double? _persistedRightOffsetDip;
    private bool _isHiddenByFullscreen;
    private bool _isHovered;
    private bool _isDragging;
    private bool _dragMoved;
    private double _dragStartScreenX;
    private double _dragStartWindowLeft;
    private bool _isInsideMenuBar = true;
    private InlineStripPlacement _lastPlacement;
    private string _lastRenderSignature = string.Empty;
    private int _renderedDeviceCount;
    private bool _isDetached;

    private IntPtr _foregroundEventHook;
    private WinEventDelegate? _foregroundEventProc;

    public int RenderedDeviceCount => _renderedDeviceCount;
    public bool IsHiddenByFullscreen => _isHiddenByFullscreen;
    public bool IsInsideMenuBar => _isInsideMenuBar;
    public InlineStripPlacement LastPlacement => _lastPlacement;

    public InlineBatteryStripWindow(
        ObservableCollection<DeviceInfo> devices,
        TaskbarEnvironmentService taskbarEnvironment,
        UserNotificationStateService notificationStateService,
        Action<Point> onStripClicked,
        Action onOpenDashboard,
        Action onOpenSettings,
        Func<Task> onRefresh,
        Action onHideStrip,
        Action<double?> onRightOffsetCommitted)
    {
        InitializeComponent();

        _devices = devices;
        _taskbarEnvironment = taskbarEnvironment;
        _notificationStateService = notificationStateService;
        _onStripClicked = onStripClicked;
        _onOpenDashboard = onOpenDashboard;
        _onOpenSettings = onOpenSettings;
        _onRefresh = onRefresh;
        _onHideStrip = onHideStrip;
        _onRightOffsetCommitted = onRightOffsetCommitted;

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
        _placementMode = settings.InlineStripPlacement;
        _autoHideInFullscreen = settings.InlineStripAutoHideInFullscreen;
        _persistedRightOffsetDip = settings.InlineStripRightOffsetDip;

        RefreshDevices(forceRebuild: true);
        RepositionStrip();
        EvaluateFullscreenVisibility();
    }

    public void RefreshTheme()
    {
        ApplyChromePalette();
        RefreshDevices(forceRebuild: true);
    }

    public void RefreshDevices(bool forceRebuild = false)
    {
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        bool isLightBar = ThemeManager.IsSystemTaskbarLightTheme;
        var active = new List<DeviceInfo>(_devices.Count);
        var sig = new StringBuilder(128);
        sig.Append(isLightBar ? 'L' : 'D').Append('|');

        for (int i = 0; i < _devices.Count; i++)
        {
            var d = _devices[i];
            if (!d.IsConnectedOrCharging || !d.HasBatteryReading || !d.BatteryPercent.HasValue)
                continue;

            active.Add(d);
            if (active.Count <= MaxDisplayedDevices)
            {
                sig.Append(d.Id).Append(':')
                   .Append((int)d.Category).Append(':')
                   .Append(d.BatteryPercent.Value).Append(':')
                   .Append(d.IsChargingState ? 'C' : d.IsCriticalBattery ? 'X' : d.IsLowBattery ? 'W' : 'N')
                   .Append(';');
            }
        }
        sig.Append('#').Append(active.Count);

        string nextSig = sig.ToString();
        if (!forceRebuild && string.Equals(nextSig, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = nextSig;
        _renderedDeviceCount = active.Count;

        Brush defaultInk = isLightBar ? LightInk : DarkInk;
        Brush mutedInk = isLightBar ? LightMutedInk : DarkMutedInk;
        Brush chargingInk = isLightBar ? LightChargingInk : DarkChargingInk;
        Brush lowInk = isLightBar ? LightLowInk : DarkLowInk;
        Brush criticalInk = isLightBar ? LightCriticalInk : DarkCriticalInk;

        if (active.Count == 0)
        {
            for (int i = 0; i < _chipSlots.Count; i++)
            {
                _chipSlots[i].Root.Visibility = Visibility.Collapsed;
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
            if (slot.LastCategory != d.Category)
            {
                slot.IconPath.Data = GetCategoryGeometry(d.Category);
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

            string pctText = d.IsChargingState ? $"{d.BatteryPercent!.Value}%⚡" : $"{d.BatteryPercent!.Value}%";
            if (!string.Equals(slot.PercentText.Text, pctText, StringComparison.Ordinal))
            {
                slot.PercentText.Text = pctText;
            }

            string tip = BuildDeviceTooltip(d);
            if (!string.Equals(slot.Root.ToolTip as string, tip, StringComparison.Ordinal))
            {
                slot.Root.ToolTip = tip;
            }

            if (slot.Root.Visibility != Visibility.Visible)
            {
                slot.Root.Visibility = Visibility.Visible;
            }
        }

        for (int i = count; i < _chipSlots.Count; i++)
        {
            if (_chipSlots[i].Root.Visibility != Visibility.Collapsed)
            {
                _chipSlots[i].Root.Visibility = Visibility.Collapsed;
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
                    Margin = new Thickness(7, 0, 0, 0)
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
            Margin = new Thickness(4, 0, 0, 0)
        };
        _emptyChip = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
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
                MinWidth = 26,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3.5, 0, 0, 0)
            };
            var root = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = slotIdx == 0 ? new Thickness(0) : new Thickness(8, 0, 0, 0)
            };
            root.Children.Add(viewbox);
            root.Children.Add(percentText);

            var slot = new ChipSlot
            {
                Root = root,
                IconPath = iconPath,
                PercentText = percentText,
                LastCategory = DeviceCategory.Generic
            };
            _chipSlots.Add(slot);

            if (_overflowText != null)
            {
                int overflowIdx = ItemsPanel.Children.IndexOf(_overflowText);
                if (overflowIdx >= 0)
                {
                    ItemsPanel.Children.Insert(overflowIdx, root);
                    continue;
                }
            }
            ItemsPanel.Children.Add(root);
        }

        return _chipSlots[index];
    }

    public void RepositionStrip()
    {
        if (_isDetached) return;

        var env = _taskbarEnvironment.GetCurrentEnvironment();
        double w = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 120);
        double h = ActualHeight > 0 ? ActualHeight : StripHeightDip;

        var placement = TaskbarEnvironmentService.ComputeInlineStripPlacement(
            env,
            _placementMode,
            w,
            h,
            _persistedRightOffsetDip);

        _lastPlacement = placement;
        bool insideChanged = _isInsideMenuBar != placement.IsInsideMenuBar;
        _isInsideMenuBar = placement.IsInsideMenuBar;

        if (!_isDragging)
        {
            Left = placement.Left;
            Top = placement.Top;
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

        if (_isInsideMenuBar)
        {
            ReassertTopmostZOrder();
        }
    }

    public void Detach()
    {
        if (_isDetached) return;
        _isDetached = true;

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
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        Dispatcher.BeginInvoke(EvaluateFullscreenVisibility);
    }

    private void ReassertTopmostZOrder()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsVisible) return;

        try
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch
        {
            // Best-effort Z-order assertion
        }
    }

    private void ApplyChromePalette()
    {
        bool isLightBar = ThemeManager.IsSystemTaskbarLightTheme;
        if (_isInsideMenuBar)
        {
            StripChrome.Background = isLightBar
                ? (_isHovered ? LightInsideBgHover : LightInsideBg)
                : (_isHovered ? DarkInsideBgHover : DarkInsideBg);
            StripChrome.BorderBrush = isLightBar ? LightInsideBorder : DarkInsideBorder;
        }
        else
        {
            StripChrome.Background = isLightBar
                ? (_isHovered ? LightBelowBgHover : LightBelowBg)
                : (_isHovered ? DarkBelowBgHover : DarkBelowBg);
            StripChrome.BorderBrush = isLightBar ? LightBelowBorder : DarkBelowBorder;
        }

        ApplyDwmBackdrop(isLightBar);
    }

    private void ApplyDwmBackdrop(bool isLightBar)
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

            int darkMode = isLightBar ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = DWMWCP_ROUNDSMALL;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            if (ThemeManager.SupportsWindows11Acrylic)
            {
                int backdrop = (!_isInsideMenuBar && ThemeManager.IsTransparencyEnabled)
                    ? DWMSBT_TRANSIENTWINDOW_ACRYLIC
                    : DWMSBT_NONE;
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
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        ApplyChromePalette();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _dragMoved = false;
        _dragStartWindowLeft = Left;

        var cursor = TaskbarEnvironmentService.TryCaptureCursorPointDip();
        _dragStartScreenX = cursor?.X ?? (Left + e.GetPosition(this).X);

        CaptureMouse();
        e.Handled = true;
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;

        var cursor = TaskbarEnvironmentService.TryCaptureCursorPointDip();
        double currentScreenX = cursor?.X ?? (Left + e.GetPosition(this).X);
        double dx = currentScreenX - _dragStartScreenX;

        if (!_dragMoved && Math.Abs(dx) >= DragThresholdDip)
        {
            _dragMoved = true;
        }

        if (_dragMoved)
        {
            var env = _taskbarEnvironment.GetCurrentEnvironment();
            Rect bounds = _isInsideMenuBar ? env.Screen.MonitorBoundsDip : env.Screen.WorkAreaDip;
            double w = ActualWidth > 0 ? ActualWidth : 120;
            double minLeft = bounds.Left + 8.0;
            double maxLeft = Math.Max(minLeft, bounds.Right - w - 8.0);
            Left = Math.Clamp(_dragStartWindowLeft + dx, minLeft, maxLeft);
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        e.Handled = true;

        if (_dragMoved)
        {
            var env = _taskbarEnvironment.GetCurrentEnvironment();
            Rect bounds = _isInsideMenuBar ? env.Screen.MonitorBoundsDip : env.Screen.WorkAreaDip;
            double w = ActualWidth > 0 ? ActualWidth : 120;
            double rightOffset = Math.Max(8.0, Math.Round(bounds.Right - w - Left));
            _persistedRightOffsetDip = rightOffset;
            _onRightOffsetCommitted(rightOffset);
        }
        else
        {
            // Clean click -> pass strip anchor midpoint so TrayFlyoutWindow drops neatly beneath it
            double anchorX = Left + (ActualWidth > 0 ? ActualWidth / 2.0 : 60.0);
            double anchorY = Top + (ActualHeight > 0 ? ActualHeight : StripHeightDip);
            _onStripClicked(new Point(anchorX, anchorY));
        }
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new ContextMenu();

        var openDash = new MenuItem { Header = "Open Dashboard" };
        openDash.Click += (_, _) => _onOpenDashboard();
        menu.Items.Add(openDash);

        var refresh = new MenuItem { Header = "Refresh Now" };
        refresh.Click += (_, _) => _ = _onRefresh();
        menu.Items.Add(refresh);

        menu.Items.Add(new Separator());

        var resetPos = new MenuItem
        {
            Header = "Reset Strip Position",
            IsEnabled = _persistedRightOffsetDip.HasValue
        };
        resetPos.Click += (_, _) =>
        {
            _persistedRightOffsetDip = null;
            _onRightOffsetCommitted(null);
            RepositionStrip();
        };
        menu.Items.Add(resetPos);

        var settingsItem = new MenuItem { Header = "Settings..." };
        settingsItem.Click += (_, _) => _onOpenSettings();
        menu.Items.Add(settingsItem);

        var hideItem = new MenuItem { Header = "Hide Inline Strip" };
        hideItem.Click += (_, _) => _onHideStrip();
        menu.Items.Add(hideItem);

        menu.PlacementTarget = StripChrome;
        menu.IsOpen = true;
    }

    private static Geometry GetCategoryGeometry(DeviceCategory category) => category switch
    {
        DeviceCategory.Mouse => MouseGlyph,
        DeviceCategory.Keyboard => KeyboardGlyph,
        DeviceCategory.Headphones => HeadphonesGlyph,
        DeviceCategory.Gamepad => GamepadGlyph,
        _ => BatteryGlyph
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
            Width = 16,
            Height = 16
        };

        var viewbox = new Viewbox
        {
            Width = 12.5,
            Height = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Child = path
        };

        return (viewbox, path);
    }

    private static string BuildDeviceTooltip(DeviceInfo d)
    {
        string header = $"{d.DisplayName} — {d.BatteryDisplayText}{(d.IsChargingState ? " (Charging)" : "")}";
        string? detail = d.EffectiveBatteryTooltip;
        return string.IsNullOrWhiteSpace(detail) ? header : $"{header}\n{detail}";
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
