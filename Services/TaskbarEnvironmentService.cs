using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using ShowAllBatteries.Models;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace ShowAllBatteries.Services;

public enum TaskbarEdge
{
    Bottom,
    Top,
    Left,
    Right
}

public readonly record struct ScreenGeometry(
    Rect MonitorBoundsDip,
    Rect WorkAreaDip,
    double DpiScaleX,
    double DpiScaleY,
    bool IsPrimary,
    string DeviceId = "DISPLAY1",
    Rect PhysicalBoundsPx = default,
    Rect PhysicalWorkAreaPx = default)
{
    public double SafeScaleX => DpiScaleX is > 0.25 and <= 8.0 ? DpiScaleX : 1.0;
    public double SafeScaleY => DpiScaleY is > 0.25 and <= 8.0 ? DpiScaleY : 1.0;

    public string NormalizedDeviceId => AppSettings.NormalizeMonitorId(DeviceId) ?? "DISPLAY1";

    public Rect EffectivePhysicalBoundsPx =>
        !PhysicalBoundsPx.IsEmpty && PhysicalBoundsPx.Width > 0 && PhysicalBoundsPx.Height > 0
            ? PhysicalBoundsPx
            : new Rect(
                Math.Round(MonitorBoundsDip.Left * SafeScaleX),
                Math.Round(MonitorBoundsDip.Top * SafeScaleY),
                Math.Max(1, Math.Round(MonitorBoundsDip.Width * SafeScaleX)),
                Math.Max(1, Math.Round(MonitorBoundsDip.Height * SafeScaleY)));

    public Rect EffectivePhysicalWorkAreaPx =>
        !PhysicalWorkAreaPx.IsEmpty && PhysicalWorkAreaPx.Width > 0 && PhysicalWorkAreaPx.Height > 0
            ? PhysicalWorkAreaPx
            : new Rect(
                Math.Round(WorkAreaDip.Left * SafeScaleX),
                Math.Round(WorkAreaDip.Top * SafeScaleY),
                Math.Max(1, Math.Round(WorkAreaDip.Width * SafeScaleX)),
                Math.Max(1, Math.Round(WorkAreaDip.Height * SafeScaleY)));

    public Point DipToPhysicalPx(Point dip)
    {
        Rect phys = EffectivePhysicalBoundsPx;
        double dxDip = dip.X - MonitorBoundsDip.Left;
        double dyDip = dip.Y - MonitorBoundsDip.Top;
        return new Point(
            Math.Round(phys.Left + (dxDip * SafeScaleX)),
            Math.Round(phys.Top + (dyDip * SafeScaleY)));
    }

    public Point PhysicalPxToDip(Point px)
    {
        Rect phys = EffectivePhysicalBoundsPx;
        double dxPx = px.X - phys.Left;
        double dyPx = px.Y - phys.Top;
        return new Point(
            MonitorBoundsDip.Left + (dxPx / SafeScaleX),
            MonitorBoundsDip.Top + (dyPx / SafeScaleY));
    }
}

public readonly record struct TaskbarEnvironmentSnapshot(
    TaskbarEdge Edge,
    ScreenGeometry Screen,
    bool IsRestrictedTrayHost,
    string? DetectedHostName,
    bool IsNativeTaskbarVisible,
    double TopBarHeightDip,
    Rect? NativeTaskbarRectDip,
    int PromotedTrayIconCount = 0);

public readonly record struct FlyoutPlacement(
    double Left,
    double Top,
    TaskbarEdge AnchorEdge,
    Thickness SlideHostMargin,
    double SlideStartX,
    double SlideStartY,
    double SlideOutX,
    double SlideOutY);

public readonly record struct InlineStripPlacement(
    double Left,
    double Top,
    bool IsInsideMenuBar,
    double EffectiveRightOffsetDip,
    bool IsFloating = false,
    string MonitorId = "DISPLAY1",
    ScreenGeometry TargetScreen = default,
    Point PhysicalPositionPx = default,
    bool WasClampedOrRecovered = false,
    bool SnappedToEdge = false);

public readonly record struct RadialIslandPlacement(
    double Left,
    double Top,
    bool OpensUpward,
    ScreenGeometry TargetScreen,
    Point PhysicalPositionPx);

/// <summary>
/// Detects the active taskbar / third-party menu-bar edge (Top, Left, Right, Bottom), multi-monitor
/// work-area bounds, and restricted/proxy tray hosts (such as Muelle) where dynamic HICON updates
/// and hover tooltips are suppressed. Pure geometry calculators are exposed statically so both live
/// windows and automated E2E tests share identical clamping and animation rules.
/// </summary>
public sealed class TaskbarEnvironmentService
{
    public const double DefaultBelowMenuBarRightOffsetDip = 14.0;
    public const double MinimumMenuBarHeightForDockDip = 24.0;
    public const double MiniHudEdgeMarginDip = 6.0;
    public const double MiniHudMagneticSnapDip = 12.0;

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    private const uint ABM_GETTASKBARPOS = 0x00000005;
    private const uint ABE_LEFT = 0;
    private const uint ABE_TOP = 1;
    private const uint ABE_RIGHT = 2;
    private const uint ABE_BOTTOM = 3;

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const double FlyoutHorizontalSlideOffset = 44.0;
    private const double FlyoutTopSlideInOffset = -28.0;
    private const double FlyoutTopSlideOutOffset = -24.0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfoEx(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private readonly Func<Point?, TaskbarEnvironmentSnapshot>? _snapshotOverride;
    private readonly Func<IReadOnlyList<ScreenGeometry>>? _screensOverride;
    private TaskbarEnvironmentSnapshot? _cachedPrimarySnapshot;
    private IReadOnlyList<ScreenGeometry>? _cachedScreens;

    public TaskbarEnvironmentService(
        Func<Point?, TaskbarEnvironmentSnapshot>? snapshotOverride = null,
        Func<IReadOnlyList<ScreenGeometry>>? screensOverride = null)
    {
        _snapshotOverride = snapshotOverride;
        _screensOverride = screensOverride;
    }

    public bool HasCustomOverride => _snapshotOverride != null || _screensOverride != null;

    /// <summary>
    /// Captures the current cursor coordinates in raw Win32 physical screen pixels.
    /// </summary>
    public static Point? TryCaptureCursorPhysicalPoint()
    {
        try
        {
            return GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Captures the current cursor coordinates in WPF DIPs (converted using the containing monitor's scale).
    /// Call synchronously inside NotifyIcon mouse click handlers before async Dispatcher hops.
    /// Pass <paramref name="cachedScreens"/> during high-frequency drag handlers to avoid re-enumerating monitors.
    /// </summary>
    public static Point? TryCaptureCursorPointDip(IReadOnlyList<ScreenGeometry>? cachedScreens = null)
    {
        try
        {
            if (!GetCursorPos(out var pt))
                return null;

            var screens = cachedScreens is { Count: > 0 } ? cachedScreens : ProbeAllLiveScreens();
            if (screens.Count > 0)
            {
                var containing = FindScreenForPhysicalPoint(screens, new Point(pt.X, pt.Y));
                return containing.PhysicalPxToDip(new Point(pt.X, pt.Y));
            }

            var (scaleX, scaleY) = GetWpfScaleForPhysicalPoint(pt);
            return new Point(pt.X / scaleX, pt.Y / scaleY);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns all currently connected monitor geometries (cached in steady state; refreshed on WM_DISPLAYCHANGE / SPI_SETWORKAREA).
    /// </summary>
    public IReadOnlyList<ScreenGeometry> GetAllScreens(bool forceRefresh = false)
    {
        if (_screensOverride != null)
        {
            var custom = _screensOverride();
            if (custom != null && custom.Count > 0)
            {
                return custom;
            }
        }

        if (_snapshotOverride != null)
        {
            return new[] { _snapshotOverride(null).Screen };
        }

        if (!forceRefresh && _cachedScreens is { Count: > 0 })
        {
            return _cachedScreens;
        }

        var screens = ProbeAllLiveScreens();
        _cachedScreens = screens;
        return screens;
    }

    /// <summary>
    /// Returns the cached primary taskbar/shell environment snapshot (zero polling in steady state).
    /// Call <see cref="Refresh"/> on display/setting changes or when opening Settings.
    /// </summary>
    public TaskbarEnvironmentSnapshot GetCurrentEnvironment(bool forceRefresh = false)
    {
        if (_snapshotOverride != null)
        {
            return _snapshotOverride(null);
        }

        if (!forceRefresh && _cachedPrimarySnapshot.HasValue)
        {
            return _cachedPrimarySnapshot.Value;
        }

        var screens = _cachedScreens is { Count: > 0 } && !forceRefresh
            ? _cachedScreens
            : ProbeAllLiveScreens();
        _cachedScreens = screens;

        var snapshot = ProbeLiveEnvironment(clickPointDip: null, screens);
        _cachedPrimarySnapshot = snapshot;
        return snapshot;
    }

    /// <summary>
    /// Resolves the taskbar/menu-bar environment for a specific tray/strip interaction point (in WPF DIPs).
    /// </summary>
    public TaskbarEnvironmentSnapshot ResolveForAnchor(Point? anchorPointDip)
    {
        if (_snapshotOverride != null)
        {
            var overridden = _snapshotOverride(anchorPointDip);
            if (anchorPointDip.HasValue && _screensOverride != null)
            {
                var customScreens = _screensOverride();
                if (customScreens is { Count: > 0 })
                {
                    var targetScreen = FindNearestScreenForDipRect(
                        customScreens,
                        new Rect(anchorPointDip.Value.X, anchorPointDip.Value.Y, 1, 1));
                    overridden = overridden with { Screen = targetScreen };
                }
            }
            return overridden;
        }

        var screens = GetAllScreens(forceRefresh: false);
        var snapshot = ProbeLiveEnvironment(anchorPointDip, screens);
        if (!anchorPointDip.HasValue)
        {
            _cachedPrimarySnapshot = snapshot;
        }
        return snapshot;
    }

    public TaskbarEnvironmentSnapshot Refresh()
    {
        _cachedScreens = null;
        if (_screensOverride == null && _snapshotOverride == null)
        {
            _cachedScreens = ProbeAllLiveScreens();
        }
        return GetCurrentEnvironment(forceRefresh: true);
    }

    /// <summary>
    /// Pure taskbar/menu-bar edge resolver combining tray click proximity, WorkArea insets (e.g. Muelle
    /// top AppBar), and native Win32 SHAppBarMessage(ABM_GETTASKBARPOS) data.
    /// </summary>
    public static TaskbarEdge ResolveEdge(
        ScreenGeometry screen,
        Point? clickPointDip,
        bool isNativeTaskbarVisible,
        TaskbarEdge? nativeTaskbarEdge,
        Rect? nativeTaskbarRectDip,
        bool isRestrictedTrayHost = false)
    {
        Rect bounds = screen.MonitorBoundsDip;
        Rect work = screen.WorkAreaDip;

        double topInset = Math.Max(0, work.Top - bounds.Top);
        double bottomInset = Math.Max(0, bounds.Bottom - work.Bottom);
        double leftInset = Math.Max(0, work.Left - bounds.Left);
        double rightInset = Math.Max(0, bounds.Right - work.Right);

        // 1. Click-cursor edge proximity (authoritative for third-party menu bars & multi-monitor bars)
        if (clickPointDip.HasValue)
        {
            Point p = clickPointDip.Value;
            double topBand = Math.Max(topInset + 14.0, 44.0);
            double bottomBand = Math.Max(bottomInset + 14.0, 44.0);
            double leftBand = Math.Max(leftInset + 14.0, 56.0);
            double rightBand = Math.Max(rightInset + 14.0, 56.0);

            double dTop = Math.Max(0, p.Y - bounds.Top);
            double dBottom = Math.Max(0, bounds.Bottom - p.Y);
            double dLeft = Math.Max(0, p.X - bounds.Left);
            double dRight = Math.Max(0, bounds.Right - p.X);

            // Strong check: click falls inside an explicit reserved AppBar inset band
            if (topInset >= 18.0 && p.Y <= work.Top + 14.0) return TaskbarEdge.Top;
            if (bottomInset >= 18.0 && p.Y >= work.Bottom - 14.0) return TaskbarEdge.Bottom;
            if (leftInset >= 18.0 && p.X <= work.Left + 14.0) return TaskbarEdge.Left;
            if (rightInset >= 18.0 && p.X >= work.Right - 14.0) return TaskbarEdge.Right;

            // Corner/edge proximity (handles auto-hide bars and floating top/side menu bars)
            bool nearTop = dTop <= topBand;
            bool nearBottom = dBottom <= bottomBand;
            bool nearLeft = dLeft <= leftBand;
            bool nearRight = dRight <= rightBand;

            if (nearTop && !nearBottom)
            {
                if (nearLeft && dLeft < dTop && leftInset >= 18.0) return TaskbarEdge.Left;
                if (nearRight && dRight < dTop && rightInset >= 18.0) return TaskbarEdge.Right;
                return TaskbarEdge.Top;
            }
            if (nearBottom && !nearTop)
            {
                if (nearLeft && dLeft < dBottom && leftInset >= 18.0) return TaskbarEdge.Left;
                if (nearRight && dRight < dBottom && rightInset >= 18.0) return TaskbarEdge.Right;
                return TaskbarEdge.Bottom;
            }
            if (nearLeft && !nearRight) return TaskbarEdge.Left;
            if (nearRight && !nearLeft) return TaskbarEdge.Right;
        }

        // 2. When native Shell_TrayWnd is hidden, a third-party shell host (e.g. Muelle) is active,
        // or a top AppBar reserves top work area while an auto-hidden bottom taskbar reserves none,
        // trust reserved WorkArea insets before falling back to SHAppBarMessage.
        bool hasExclusiveTopAppBar = topInset >= 18.0 && bottomInset < 18.0
            && (!nativeTaskbarEdge.HasValue || nativeTaskbarEdge.Value == TaskbarEdge.Bottom);
        if (!isNativeTaskbarVisible || isRestrictedTrayHost || hasExclusiveTopAppBar)
        {
            if (topInset >= 18.0) return TaskbarEdge.Top;
            if (leftInset >= 24.0) return TaskbarEdge.Left;
            if (rightInset >= 24.0) return TaskbarEdge.Right;
            if (bottomInset >= 24.0) return TaskbarEdge.Bottom;
        }

        // 3. Native Windows 11 taskbar reported by SHAppBarMessage(ABM_GETTASKBARPOS)
        if (isNativeTaskbarVisible && nativeTaskbarEdge.HasValue)
        {
            if (!nativeTaskbarRectDip.HasValue || nativeTaskbarRectDip.Value.IsEmpty ||
                RectsOverlapOrTouch(bounds, nativeTaskbarRectDip.Value))
            {
                return nativeTaskbarEdge.Value;
            }
        }

        // 4. WorkArea inset fallback (covers non-primary monitors with a top/side AppBar)
        if (topInset >= 18.0) return TaskbarEdge.Top;
        if (leftInset >= 24.0) return TaskbarEdge.Left;
        if (rightInset >= 24.0) return TaskbarEdge.Right;
        if (bottomInset >= 24.0) return TaskbarEdge.Bottom;

        return nativeTaskbarEdge ?? TaskbarEdge.Bottom;
    }

    /// <summary>
    /// Detects restricted/proxy tray hosts (such as Muelle) that cache static tray icons and suppress
    /// dynamic HICON updates &amp; hover tooltips.
    /// </summary>
    public static (bool IsRestricted, string? HostName) DetectRestrictedTrayHost(
        IEnumerable<string> runningProcessNames,
        bool isNativeTaskbarVisible,
        ScreenGeometry primaryScreen)
    {
        foreach (string rawName in runningProcessNames)
        {
            if (string.IsNullOrWhiteSpace(rawName)) continue;
            string name = rawName.Trim();
            if (name.Equals("muelle", StringComparison.OrdinalIgnoreCase))
            {
                return (true, "Muelle");
            }
            if (name.Equals("mydockfinder", StringComparison.OrdinalIgnoreCase)
                || name.Equals("dock_64", StringComparison.OrdinalIgnoreCase))
            {
                return (true, "MyDockFinder");
            }
        }

        // Structural fallback: native Windows taskbar is hidden while a third-party top bar reserves top work area
        double topInset = Math.Max(0, primaryScreen.WorkAreaDip.Top - primaryScreen.MonitorBoundsDip.Top);
        if (!isNativeTaskbarVisible && topInset >= 18.0)
        {
            return (true, "Alternative menu bar");
        }

        return (false, null);
    }

    /// <summary>
    /// Computes the exact WPF window coordinates, SlideHost margin, and slide-in/out offsets
    /// for <see cref="Controls.TrayFlyoutWindow"/> across all 4 taskbar edges.
    /// </summary>
    public static FlyoutPlacement ComputeFlyoutPlacement(
        TaskbarEnvironmentSnapshot env,
        double flyoutWidth,
        double flyoutHeight,
        Point? anchorPointDip = null)
    {
        Rect work = env.Screen.WorkAreaDip;
        double w = Math.Max(120, flyoutWidth);
        double h = Math.Max(100, flyoutHeight);
        double maxLeft = Math.Max(work.Left, work.Right - w);
        double maxTop = Math.Max(work.Top, work.Bottom - h);

        switch (env.Edge)
        {
            case TaskbarEdge.Top:
            {
                double left;
                double top = work.Top;
                if (anchorPointDip.HasValue)
                {
                    // Align neatly beneath the clicked tray icon or inline strip, clamped cleanly inside WorkArea
                    double desired = anchorPointDip.Value.X - (w * 0.5);
                    left = Math.Clamp(desired, work.Left, maxLeft);

                    // If opened from the below-bar Inline Strip or upper-half Floating Mini-HUD,
                    // drop the flyout neatly right beneath the strip so it never covers it.
                    if (anchorPointDip.Value.Y > work.Top + 4.0 && anchorPointDip.Value.Y <= work.Bottom)
                    {
                        top = Math.Clamp(anchorPointDip.Value.Y + 4.0, work.Top, maxTop);
                    }
                }
                else
                {
                    left = maxLeft;
                }

                return new FlyoutPlacement(
                    Left: left,
                    Top: top,
                    AnchorEdge: TaskbarEdge.Top,
                    SlideHostMargin: new Thickness(14, 8, 14, 16),
                    SlideStartX: 0.0,
                    SlideStartY: FlyoutTopSlideInOffset,
                    SlideOutX: 0.0,
                    SlideOutY: FlyoutTopSlideOutOffset);
            }

            case TaskbarEdge.Left:
            {
                double top = anchorPointDip.HasValue
                    ? Math.Clamp(anchorPointDip.Value.Y - (h * 0.5), work.Top, maxTop)
                    : maxTop;

                return new FlyoutPlacement(
                    Left: work.Left,
                    Top: top,
                    AnchorEdge: TaskbarEdge.Left,
                    SlideHostMargin: new Thickness(12, 14, 16, 12),
                    SlideStartX: -FlyoutHorizontalSlideOffset,
                    SlideStartY: 0.0,
                    SlideOutX: -FlyoutHorizontalSlideOffset,
                    SlideOutY: 0.0);
            }

            case TaskbarEdge.Right:
            {
                double top = anchorPointDip.HasValue
                    ? Math.Clamp(anchorPointDip.Value.Y - (h * 0.5), work.Top, maxTop)
                    : maxTop;

                return new FlyoutPlacement(
                    Left: maxLeft,
                    Top: top,
                    AnchorEdge: TaskbarEdge.Right,
                    SlideHostMargin: new Thickness(16, 14, 12, 12),
                    SlideStartX: FlyoutHorizontalSlideOffset,
                    SlideStartY: 0.0,
                    SlideOutX: FlyoutHorizontalSlideOffset,
                    SlideOutY: 0.0);
            }

            default: // Bottom
            {
                // If opened from a Free-Floating Mini-HUD parked inside the lower half of a monitor
                // (well above the bottom taskbar band), pop the flyout cleanly above the Mini-HUD.
                if (anchorPointDip.HasValue && anchorPointDip.Value.Y < work.Bottom - 44.0)
                {
                    double popLeft = Math.Clamp(anchorPointDip.Value.X - (w * 0.5), work.Left, maxLeft);
                    double popTop = Math.Clamp(anchorPointDip.Value.Y - h - 4.0, work.Top, maxTop);
                    return new FlyoutPlacement(
                        Left: popLeft,
                        Top: popTop,
                        AnchorEdge: TaskbarEdge.Bottom,
                        SlideHostMargin: new Thickness(14, 16, 14, 8),
                        SlideStartX: 0.0,
                        SlideStartY: -FlyoutTopSlideInOffset,
                        SlideOutX: 0.0,
                        SlideOutY: -FlyoutTopSlideOutOffset);
                }

                double left = maxLeft;
                if (anchorPointDip.HasValue)
                {
                    // Keep flush right when clicked near the classic right notification area;
                    // otherwise follow the tray icon horizontally (e.g., wide centered bars).
                    if ((work.Right - anchorPointDip.Value.X) > w)
                    {
                        left = Math.Clamp(anchorPointDip.Value.X - (w * 0.5), work.Left, maxLeft);
                    }
                }

                return new FlyoutPlacement(
                    Left: left,
                    Top: maxTop,
                    AnchorEdge: TaskbarEdge.Bottom,
                    SlideHostMargin: new Thickness(16, 14, 12, 12),
                    SlideStartX: FlyoutHorizontalSlideOffset,
                    SlideStartY: 0.0,
                    SlideOutX: FlyoutHorizontalSlideOffset,
                    SlideOutY: 0.0);
            }
        }
    }

    /// <summary>
    /// Computes the clamped WPF placement for the Docked Inline Battery Strip ("BelowMenuBar")
    /// or Free-Floating 2D Mini-HUD ("Floating").
    /// </summary>
    public static InlineStripPlacement ComputeInlineStripPlacement(
        TaskbarEnvironmentSnapshot env,
        string placementMode,
        double stripWidth,
        double stripHeight,
        double? persistedRightOffsetDip) =>
        ComputeMiniHudPlacement(
            env,
            new[] { env.Screen },
            placementMode,
            stripWidth,
            stripHeight,
            persistedRightOffsetDip);

    /// <summary>
    /// Unified placement calculator for both Docked ("BelowMenuBar") and Free-Floating ("Floating") Mini-HUD modes.
    /// Guarantees multi-monitor mixed-DPI accuracy, optional magnetic work-area edge/corner snapping, and automatic
    /// nearest-monitor WorkArea bounds clamping when a monitor is disconnected or display resolution shrinks.
    /// </summary>
    public static InlineStripPlacement ComputeMiniHudPlacement(
        TaskbarEnvironmentSnapshot env,
        IReadOnlyList<ScreenGeometry>? allScreens,
        string placementMode,
        double stripWidth,
        double stripHeight,
        double? persistedRightOffsetDip,
        string? persistedMonitorId = null,
        double? persistedFloatingLeftDip = null,
        double? persistedFloatingTopDip = null,
        bool applyMagneticSnap = false)
    {
        double w = Math.Max(48.0, stripWidth);
        double h = Math.Max(18.0, stripHeight);
        bool isFloating = string.Equals(placementMode, AppSettings.StripPlacementFloating, StringComparison.OrdinalIgnoreCase);

        if (!isFloating)
        {
            Rect work = env.Screen.WorkAreaDip;
            double desiredRightOffset = persistedRightOffsetDip ?? DefaultBelowMenuBarRightOffsetDip;
            double minLeft = work.Left + 8.0;
            double maxLeft = Math.Max(minLeft, work.Right - w - 8.0);
            if (maxLeft < work.Left)
            {
                minLeft = work.Left;
                maxLeft = work.Left;
            }
            double left = Math.Clamp(work.Right - w - desiredRightOffset, minLeft, maxLeft);
            double desiredTop = work.Top + (env.Edge == TaskbarEdge.Top ? 6.0 : 8.0);
            double maxTop = Math.Max(work.Top, work.Bottom - h - 4.0);
            double top = Math.Clamp(desiredTop, work.Top, maxTop);
            double effectiveRightOffset = Math.Max(8.0, work.Right - w - left);
            Point physDocked = env.Screen.DipToPhysicalPx(new Point(left, top));
            bool dockedClamped = persistedRightOffsetDip.HasValue
                && Math.Abs(effectiveRightOffset - desiredRightOffset) > 0.5;

            return new InlineStripPlacement(
                Left: left,
                Top: top,
                IsInsideMenuBar: false,
                EffectiveRightOffsetDip: effectiveRightOffset,
                IsFloating: false,
                MonitorId: env.Screen.NormalizedDeviceId,
                TargetScreen: env.Screen,
                PhysicalPositionPx: physDocked,
                WasClampedOrRecovered: dockedClamped,
                SnappedToEdge: false);
        }

        IReadOnlyList<ScreenGeometry> screens = allScreens is { Count: > 0 }
            ? allScreens
            : new[] { env.Screen };

        string? normalizedTargetId = AppSettings.NormalizeMonitorId(persistedMonitorId);
        ScreenGeometry? matchedMonitor = null;
        if (normalizedTargetId != null)
        {
            for (int i = 0; i < screens.Count; i++)
            {
                if (string.Equals(screens[i].NormalizedDeviceId, normalizedTargetId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedMonitor = screens[i];
                    break;
                }
            }
        }

        // Initial Free-Floating placement (or after Reset Position): start cleanly near top-right of target/active monitor
        if (!persistedFloatingLeftDip.HasValue || !persistedFloatingTopDip.HasValue
            || !double.IsFinite(persistedFloatingLeftDip.Value) || !double.IsFinite(persistedFloatingTopDip.Value))
        {
            ScreenGeometry defaultScreen = matchedMonitor ?? env.Screen;
            if (defaultScreen.WorkAreaDip.Width <= 0)
            {
                defaultScreen = screens[0];
            }

            Rect work = defaultScreen.WorkAreaDip;
            var (minL, maxL, minT, maxT) = ComputeClampedWorkBounds(work, w, h, MiniHudEdgeMarginDip);
            double initLeft = Math.Clamp(work.Right - w - DefaultBelowMenuBarRightOffsetDip, minL, maxL);
            double initTop = Math.Clamp(work.Top + (env.Edge == TaskbarEdge.Top ? 6.0 : 10.0), minT, maxT);
            Point physInit = defaultScreen.DipToPhysicalPx(new Point(initLeft, initTop));

            return new InlineStripPlacement(
                Left: initLeft,
                Top: initTop,
                IsInsideMenuBar: false,
                EffectiveRightOffsetDip: Math.Max(MiniHudEdgeMarginDip, work.Right - w - initLeft),
                IsFloating: true,
                MonitorId: defaultScreen.NormalizedDeviceId,
                TargetScreen: defaultScreen,
                PhysicalPositionPx: physInit,
                WasClampedOrRecovered: normalizedTargetId != null && !matchedMonitor.HasValue,
                SnappedToEdge: false);
        }

        double rawLeft = persistedFloatingLeftDip.Value;
        double rawTop = persistedFloatingTopDip.Value;
        bool monitorDisconnectedRecovery = normalizedTargetId != null && !matchedMonitor.HasValue;

        ScreenGeometry targetScreen = matchedMonitor
            ?? FindNearestScreenForDipRect(screens, new Rect(rawLeft, rawTop, w, h));

        Rect targetWork = targetScreen.WorkAreaDip;
        var (minLeftFloat, maxLeftFloat, minTopFloat, maxTopFloat) =
            ComputeClampedWorkBounds(targetWork, w, h, MiniHudEdgeMarginDip);

        double clampedLeft = Math.Clamp(rawLeft, minLeftFloat, maxLeftFloat);
        double clampedTop = Math.Clamp(rawTop, minTopFloat, maxTopFloat);
        bool wasClamped = Math.Abs(clampedLeft - rawLeft) > 0.5 || Math.Abs(clampedTop - rawTop) > 0.5;
        bool snapped = false;

        if (applyMagneticSnap)
        {
            if (Math.Abs(clampedLeft - minLeftFloat) <= MiniHudMagneticSnapDip)
            {
                clampedLeft = minLeftFloat;
                snapped = true;
            }
            else if (Math.Abs(maxLeftFloat - clampedLeft) <= MiniHudMagneticSnapDip)
            {
                clampedLeft = maxLeftFloat;
                snapped = true;
            }

            if (Math.Abs(clampedTop - minTopFloat) <= MiniHudMagneticSnapDip)
            {
                clampedTop = minTopFloat;
                snapped = true;
            }
            else if (Math.Abs(maxTopFloat - clampedTop) <= MiniHudMagneticSnapDip)
            {
                clampedTop = maxTopFloat;
                snapped = true;
            }
        }

        Point physPos = targetScreen.DipToPhysicalPx(new Point(clampedLeft, clampedTop));
        return new InlineStripPlacement(
            Left: clampedLeft,
            Top: clampedTop,
            IsInsideMenuBar: false,
            EffectiveRightOffsetDip: Math.Max(MiniHudEdgeMarginDip, targetWork.Right - w - clampedLeft),
            IsFloating: true,
            MonitorId: targetScreen.NormalizedDeviceId,
            TargetScreen: targetScreen,
            PhysicalPositionPx: physPos,
            WasClampedOrRecovered: monitorDisconnectedRecovery || wasClamped,
            SnappedToEdge: snapped);
    }

    /// <summary>
    /// Computes the clamped multi-monitor placement for the expanded Concentric Activity-Ring Island
    /// anchored directly below (or above, when near the bottom edge) the resting 26px Mini Pill.
    /// </summary>
    public static RadialIslandPlacement ComputeRadialIslandPlacement(
        InlineStripPlacement pillPlacement,
        double pillWidthDip,
        double pillHeightDip,
        double islandWidthDip,
        double islandHeightDip)
    {
        ScreenGeometry screen = pillPlacement.TargetScreen;
        if (screen.WorkAreaDip.Width <= 0 || screen.WorkAreaDip.Height <= 0)
        {
            Rect primaryWork = SystemParameters.WorkArea;
            Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            screen = new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true, DeviceId: "DISPLAY1");
        }

        Rect work = screen.WorkAreaDip;
        double pw = Math.Max(48.0, pillWidthDip);
        double ph = Math.Max(18.0, pillHeightDip);
        double iw = Math.Max(160.0, islandWidthDip);
        double ih = Math.Max(70.0, islandHeightDip);

        var (minLeft, maxLeft, minTop, maxTop) = ComputeClampedWorkBounds(work, iw, ih, MiniHudEdgeMarginDip);

        double distToRight = work.Right - (pillPlacement.Left + pw);
        double distToLeft = pillPlacement.Left - work.Left;
        double desiredLeft;
        if (distToRight <= 56.0 && distToRight <= distToLeft)
        {
            desiredLeft = (pillPlacement.Left + pw) - iw;
        }
        else if (distToLeft <= 56.0)
        {
            desiredLeft = pillPlacement.Left;
        }
        else
        {
            desiredLeft = (pillPlacement.Left + (pw * 0.5)) - (iw * 0.5);
        }

        double left = Math.Clamp(desiredLeft, minLeft, maxLeft);

        const double gapDip = 5.0;
        double spaceBelow = work.Bottom - (pillPlacement.Top + ph + gapDip);
        double spaceAbove = (pillPlacement.Top - gapDip) - work.Top;
        bool opensUpward = spaceBelow < ih && spaceAbove > spaceBelow;

        double desiredTop = opensUpward
            ? (pillPlacement.Top - ih - gapDip)
            : (pillPlacement.Top + ph + gapDip);
        double top = Math.Clamp(desiredTop, minTop, maxTop);

        Point physPos = screen.DipToPhysicalPx(new Point(left, top));
        return new RadialIslandPlacement(left, top, opensUpward, screen, physPos);
    }

    public static ScreenGeometry FindScreenForPhysicalPoint(IReadOnlyList<ScreenGeometry> screens, Point physicalPt)
    {
        if (screens.Count == 0)
        {
            Rect primaryWork = SystemParameters.WorkArea;
            Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            return new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true);
        }

        ScreenGeometry best = screens[0];
        double bestDistSq = double.MaxValue;
        for (int i = 0; i < screens.Count; i++)
        {
            Rect bounds = screens[i].EffectivePhysicalBoundsPx;
            if (physicalPt.X >= bounds.Left && physicalPt.X < bounds.Right
                && physicalPt.Y >= bounds.Top && physicalPt.Y < bounds.Bottom)
            {
                return screens[i];
            }

            double dSq = SquaredDistanceToRect(physicalPt, bounds);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = screens[i];
            }
        }

        return best;
    }

    public static ScreenGeometry FindNearestScreenForDipRect(IReadOnlyList<ScreenGeometry> screens, Rect desiredDipRect)
    {
        if (screens.Count == 0)
        {
            Rect primaryWork = SystemParameters.WorkArea;
            Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            return new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true);
        }

        Point center = new(
            desiredDipRect.Left + (Math.Max(1.0, desiredDipRect.Width) * 0.5),
            desiredDipRect.Top + (Math.Max(1.0, desiredDipRect.Height) * 0.5));

        ScreenGeometry best = screens[0];
        double bestDistSq = double.MaxValue;
        for (int i = 0; i < screens.Count; i++)
        {
            Rect work = screens[i].WorkAreaDip;
            if (center.X >= work.Left && center.X <= work.Right
                && center.Y >= work.Top && center.Y <= work.Bottom)
            {
                return screens[i];
            }

            double dSq = SquaredDistanceToRect(center, work);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = screens[i];
            }
        }

        return best;
    }

    private static (double MinLeft, double MaxLeft, double MinTop, double MaxTop) ComputeClampedWorkBounds(
        Rect work,
        double width,
        double height,
        double margin)
    {
        double minLeft = work.Left + margin;
        double maxLeft = work.Right - width - margin;
        if (maxLeft < minLeft)
        {
            minLeft = work.Left;
            maxLeft = Math.Max(work.Left, work.Right - width);
        }

        double minTop = work.Top + margin;
        double maxTop = work.Bottom - height - margin;
        if (maxTop < minTop)
        {
            minTop = work.Top;
            maxTop = Math.Max(work.Top, work.Bottom - height);
        }

        return (minLeft, maxLeft, minTop, maxTop);
    }

    private static double SquaredDistanceToRect(Point pt, Rect rect)
    {
        double dx = pt.X < rect.Left ? (rect.Left - pt.X) : (pt.X > rect.Right ? (pt.X - rect.Right) : 0.0);
        double dy = pt.Y < rect.Top ? (rect.Top - pt.Y) : (pt.Y > rect.Bottom ? (pt.Y - rect.Bottom) : 0.0);
        return (dx * dx) + (dy * dy);
    }

    private static TaskbarEnvironmentSnapshot ProbeLiveEnvironment(
        Point? clickPointDip,
        IReadOnlyList<ScreenGeometry>? preloadedScreens = null)
    {
        var screens = preloadedScreens is { Count: > 0 } ? preloadedScreens : ProbeAllLiveScreens();
        ScreenGeometry screen = GetScreenGeometryForPoint(clickPointDip, screens);
        ScreenGeometry primary = screen.IsPrimary ? screen : GetScreenGeometryForPoint(null, screens);

        IntPtr trayHwnd = FindWindowW("Shell_TrayWnd", null);
        bool isNativeVisible = trayHwnd != IntPtr.Zero && IsWindowVisible(trayHwnd);

        TaskbarEdge? nativeEdge = null;
        Rect? nativeRectDip = null;
        try
        {
            var abd = new APPBARDATA
            {
                cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
                hWnd = trayHwnd
            };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref abd) != IntPtr.Zero)
            {
                nativeEdge = abd.uEdge switch
                {
                    ABE_LEFT => TaskbarEdge.Left,
                    ABE_TOP => TaskbarEdge.Top,
                    ABE_RIGHT => TaskbarEdge.Right,
                    _ => TaskbarEdge.Bottom
                };

                if (abd.rc.Right > abd.rc.Left && abd.rc.Bottom > abd.rc.Top)
                {
                    var (sx, sy) = GetWpfScaleForPhysicalPoint(new POINT
                    {
                        X = (abd.rc.Left + abd.rc.Right) / 2,
                        Y = (abd.rc.Top + abd.rc.Bottom) / 2
                    });
                    nativeRectDip = new Rect(
                        abd.rc.Left / sx,
                        abd.rc.Top / sy,
                        (abd.rc.Right - abd.rc.Left) / sx,
                        (abd.rc.Bottom - abd.rc.Top) / sy);
                }
            }
        }
        catch
        {
            // Ignore shell query errors and rely on WorkArea + cursor fallback
        }

        var procNames = SnapshotRunningProcessNames();
        var (isRestricted, hostName) = DetectRestrictedTrayHost(procNames, isNativeVisible, primary);

        TaskbarEdge edge = ResolveEdge(screen, clickPointDip, isNativeVisible, nativeEdge, nativeRectDip, isRestricted);
        double topBarHeight = Math.Max(0, screen.WorkAreaDip.Top - screen.MonitorBoundsDip.Top);
        if (topBarHeight < 1.0 && edge == TaskbarEdge.Top && nativeRectDip.HasValue)
        {
            topBarHeight = nativeRectDip.Value.Height;
        }

        return new TaskbarEnvironmentSnapshot(
            Edge: edge,
            Screen: screen,
            IsRestrictedTrayHost: isRestricted,
            DetectedHostName: hostName,
            IsNativeTaskbarVisible: isNativeVisible,
            TopBarHeightDip: topBarHeight,
            NativeTaskbarRectDip: nativeRectDip,
            PromotedTrayIconCount: 0);
    }

    private static IReadOnlyList<string> SnapshotRunningProcessNames()
    {
        var names = new List<string>(8);
        IntPtr snap = IntPtr.Zero;
        try
        {
            snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == INVALID_HANDLE_VALUE)
                return names;

            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    string exe = entry.szExeFile;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        // Fast prefix filter: only allocate strings for known alternative shell hosts
                        if (exe.Equals("muelle.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            names.Add("muelle");
                        }
                        else if (exe.Equals("mydockfinder.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            names.Add("mydockfinder");
                        }
                        else if (exe.Equals("dock_64.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            names.Add("dock_64");
                        }
                    }
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        catch
        {
            // Ignore process snapshot errors
        }
        finally
        {
            if (snap != IntPtr.Zero && snap != INVALID_HANDLE_VALUE)
            {
                CloseHandle(snap);
            }
        }
        return names;
    }

    private static IReadOnlyList<ScreenGeometry> ProbeAllLiveScreens()
    {
        var list = new List<ScreenGeometry>(4);
        try
        {
            var (primaryScaleX, primaryScaleY) = GetPrimaryWpfScale();
            var rawMonitors = new List<(IntPtr Handle, MONITORINFOEXW Info, double ScaleX, double ScaleY)>(4);

            EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
                {
                    var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
                    if (hMon != IntPtr.Zero && GetMonitorInfoEx(hMon, ref mi))
                    {
                        var (sx, sy) = GetMonitorScaleOrFallback(hMon, primaryScaleX, primaryScaleY);
                        if ((mi.dwFlags & MONITORINFOF_PRIMARY) != 0)
                        {
                            primaryScaleX = sx;
                            primaryScaleY = sy;
                        }
                        rawMonitors.Add((hMon, mi, sx, sy));
                    }
                    return true;
                },
                IntPtr.Zero);

            for (int i = 0; i < rawMonitors.Count; i++)
            {
                var item = rawMonitors[i];
                bool isPrimary = (item.Info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                string devId = AppSettings.NormalizeMonitorId(item.Info.szDevice) ?? $"DISPLAY{i + 1}";
                list.Add(BuildMonitorScreenGeometry(
                    item.Info.rcMonitor,
                    item.Info.rcWork,
                    item.ScaleX,
                    item.ScaleY,
                    isPrimary,
                    devId,
                    primaryScaleX,
                    primaryScaleY));
            }
        }
        catch
        {
            // Fall through to primary screen fallback if enumeration fails
        }

        if (list.Count == 0)
        {
            Rect primaryWork = SystemParameters.WorkArea;
            Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            list.Add(new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true, DeviceId: "DISPLAY1"));
        }

        return list;
    }

    internal static ScreenGeometry BuildMonitorScreenGeometry(
        int monLeftPx,
        int monTopPx,
        int monRightPx,
        int monBottomPx,
        int workLeftPx,
        int workTopPx,
        int workRightPx,
        int workBottomPx,
        double scaleX,
        double scaleY,
        bool isPrimary,
        string deviceId,
        double primaryScaleX,
        double primaryScaleY)
    {
        double sx = scaleX is > 0.25 and <= 8.0 ? scaleX : 1.0;
        double sy = scaleY is > 0.25 and <= 8.0 ? scaleY : 1.0;
        double psx = primaryScaleX is > 0.25 and <= 8.0 ? primaryScaleX : sx;
        double psy = primaryScaleY is > 0.25 and <= 8.0 ? primaryScaleY : sy;

        int physW = Math.Max(1, monRightPx - monLeftPx);
        int physH = Math.Max(1, monBottomPx - monTopPx);
        int physWorkW = Math.Max(1, workRightPx - workLeftPx);
        int physWorkH = Math.Max(1, workBottomPx - workTopPx);

        double widthDip = physW / sx;
        double heightDip = physH / sy;

        double leftDip = monLeftPx >= 0
            ? (monLeftPx / psx)
            : (monRightPx <= 0 ? ((monRightPx / psx) - widthDip) : (monLeftPx / sx));
        double topDip = monTopPx >= 0
            ? (monTopPx / psy)
            : (monBottomPx <= 0 ? ((monBottomPx / psy) - heightDip) : (monTopPx / sy));

        double workLeftDip = leftDip + ((workLeftPx - monLeftPx) / sx);
        double workTopDip = topDip + ((workTopPx - monTopPx) / sy);
        double workWidthDip = physWorkW / sx;
        double workHeightDip = physWorkH / sy;

        return new ScreenGeometry(
            MonitorBoundsDip: new Rect(leftDip, topDip, widthDip, heightDip),
            WorkAreaDip: new Rect(workLeftDip, workTopDip, workWidthDip, workHeightDip),
            DpiScaleX: sx,
            DpiScaleY: sy,
            IsPrimary: isPrimary,
            DeviceId: AppSettings.NormalizeMonitorId(deviceId) ?? "DISPLAY1",
            PhysicalBoundsPx: new Rect(monLeftPx, monTopPx, physW, physH),
            PhysicalWorkAreaPx: new Rect(workLeftPx, workTopPx, physWorkW, physWorkH));
    }

    private static ScreenGeometry BuildMonitorScreenGeometry(
        RECT rcMonitor,
        RECT rcWork,
        double scaleX,
        double scaleY,
        bool isPrimary,
        string deviceId,
        double primaryScaleX,
        double primaryScaleY) =>
        BuildMonitorScreenGeometry(
            rcMonitor.Left,
            rcMonitor.Top,
            rcMonitor.Right,
            rcMonitor.Bottom,
            rcWork.Left,
            rcWork.Top,
            rcWork.Right,
            rcWork.Bottom,
            scaleX,
            scaleY,
            isPrimary,
            deviceId,
            primaryScaleX,
            primaryScaleY);

    private static ScreenGeometry GetScreenGeometryForPoint(
        Point? pointDip,
        IReadOnlyList<ScreenGeometry>? preloadedScreens = null)
    {
        try
        {
            var screens = preloadedScreens is { Count: > 0 } ? preloadedScreens : ProbeAllLiveScreens();
            if (screens.Count > 0)
            {
                if (!pointDip.HasValue)
                {
                    for (int i = 0; i < screens.Count; i++)
                    {
                        if (screens[i].IsPrimary) return screens[i];
                    }
                    return screens[0];
                }

                return FindNearestScreenForDipRect(screens, new Rect(pointDip.Value.X, pointDip.Value.Y, 1, 1));
            }
        }
        catch
        {
            // Fall through to WPF SystemParameters primary geometry
        }

        Rect primaryWork = SystemParameters.WorkArea;
        Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        return new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true, DeviceId: "DISPLAY1");
    }

    private static (double ScaleX, double ScaleY) GetPrimaryWpfScale()
    {
        try
        {
            var primary = Forms.Screen.PrimaryScreen;
            double wpfW = SystemParameters.PrimaryScreenWidth;
            double wpfH = SystemParameters.PrimaryScreenHeight;
            if (primary != null && wpfW > 0 && wpfH > 0)
            {
                double sx = primary.Bounds.Width / wpfW;
                double sy = primary.Bounds.Height / wpfH;
                if (sx is >= 0.5 and <= 6.0 && sy is >= 0.5 and <= 6.0)
                {
                    return (sx, sy);
                }
            }
        }
        catch { }

        return (1.0, 1.0);
    }

    private static (double ScaleX, double ScaleY) GetWpfScaleForPhysicalPoint(POINT pt)
    {
        var (primaryScaleX, primaryScaleY) = GetPrimaryWpfScale();
        try
        {
            IntPtr hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hMonitor != IntPtr.Zero)
            {
                return GetMonitorScaleOrFallback(hMonitor, primaryScaleX, primaryScaleY);
            }
        }
        catch { }

        return (primaryScaleX, primaryScaleY);
    }

    private static (double ScaleX, double ScaleY) GetMonitorScaleOrFallback(IntPtr hMonitor, double fallbackX, double fallbackY)
    {
        // Under .NET 10 WPF Per-Monitor-V2 DPI awareness, GetDpiForMonitor returns each monitor's exact effective scale.
        try
        {
            if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX >= 72 && dpiY >= 72)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch { }

        return (fallbackX, fallbackY);
    }

    private static bool RectsOverlapOrTouch(Rect a, Rect b)
    {
        return a.Left <= b.Right + 4 && a.Right >= b.Left - 4
            && a.Top <= b.Bottom + 4 && a.Bottom >= b.Top - 4;
    }
}
