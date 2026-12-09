using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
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
    bool IsPrimary);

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
    double EffectiveRightOffsetDip);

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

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

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private readonly Func<Point?, TaskbarEnvironmentSnapshot>? _snapshotOverride;
    private TaskbarEnvironmentSnapshot? _cachedPrimarySnapshot;

    public TaskbarEnvironmentService(Func<Point?, TaskbarEnvironmentSnapshot>? snapshotOverride = null)
    {
        _snapshotOverride = snapshotOverride;
    }

    /// <summary>
    /// Captures the current cursor coordinates in WPF DIPs (converted using the containing monitor's scale).
    /// Call synchronously inside NotifyIcon mouse click handlers before async Dispatcher hops.
    /// </summary>
    public static Point? TryCaptureCursorPointDip()
    {
        try
        {
            if (!GetCursorPos(out var pt))
                return null;

            var (scaleX, scaleY) = GetWpfScaleForPhysicalPoint(pt);
            return new Point(pt.X / scaleX, pt.Y / scaleY);
        }
        catch
        {
            return null;
        }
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

        var snapshot = ProbeLiveEnvironment(clickPointDip: null);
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
            return _snapshotOverride(anchorPointDip);
        }

        var snapshot = ProbeLiveEnvironment(anchorPointDip);
        if (!anchorPointDip.HasValue)
        {
            _cachedPrimarySnapshot = snapshot;
        }
        return snapshot;
    }

    public TaskbarEnvironmentSnapshot Refresh() => GetCurrentEnvironment(forceRefresh: true);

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

                    // If opened from the below-bar Inline Battery Strip (inside WorkArea below the top bar),
                    // drop the flyout neatly right beneath the strip so it never covers it.
                    if (anchorPointDip.Value.Y > work.Top + 4.0 && anchorPointDip.Value.Y < work.Top + 96.0)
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
    /// Computes the clamped WPF placement for the glanceable Inline Battery Percentage Strip.
    /// Always docks cleanly inside <see cref="ScreenGeometry.WorkAreaDip"/> directly below the top
    /// menu bar / work-area edge so third-party menu bars (Muelle Notch/Bubble/AI/Media islands &amp;
    /// topmost Z-order refreshes) can never overlap or hide it at any resolution.
    /// </summary>
    public static InlineStripPlacement ComputeInlineStripPlacement(
        TaskbarEnvironmentSnapshot env,
        string placementMode,
        double stripWidth,
        double stripHeight,
        double? persistedRightOffsetDip)
    {
        double w = Math.Max(48.0, stripWidth);
        Rect work = env.Screen.WorkAreaDip;
        double desiredRightOffset = persistedRightOffsetDip ?? DefaultBelowMenuBarRightOffsetDip;
        double minLeft = work.Left + 8.0;
        double maxLeft = Math.Max(minLeft, work.Right - w - 8.0);
        double left = Math.Clamp(work.Right - w - desiredRightOffset, minLeft, maxLeft);
        double top = work.Top + (env.Edge == TaskbarEdge.Top ? 6.0 : 8.0);
        double effectiveRightOffset = Math.Max(8.0, work.Right - w - left);

        return new InlineStripPlacement(left, top, IsInsideMenuBar: false, effectiveRightOffset);
    }

    private static TaskbarEnvironmentSnapshot ProbeLiveEnvironment(Point? clickPointDip)
    {
        ScreenGeometry screen = GetScreenGeometryForPoint(clickPointDip);
        ScreenGeometry primary = screen.IsPrimary ? screen : GetScreenGeometryForPoint(null);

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

    private static ScreenGeometry GetScreenGeometryForPoint(Point? pointDip)
    {
        try
        {
            var (primaryScaleX, primaryScaleY) = GetPrimaryWpfScale();
            POINT probePt;
            if (pointDip.HasValue)
            {
                probePt = new POINT
                {
                    X = (int)Math.Round(pointDip.Value.X * primaryScaleX),
                    Y = (int)Math.Round(pointDip.Value.Y * primaryScaleY)
                };
            }
            else
            {
                probePt = new POINT { X = 0, Y = 0 };
            }

            IntPtr hMonitor = MonitorFromPoint(probePt, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (hMonitor != IntPtr.Zero && GetMonitorInfo(hMonitor, ref mi))
            {
                var (scaleX, scaleY) = GetMonitorScaleOrFallback(hMonitor, primaryScaleX, primaryScaleY);
                var boundsDip = new Rect(
                    mi.rcMonitor.Left / scaleX,
                    mi.rcMonitor.Top / scaleY,
                    Math.Max(1, (mi.rcMonitor.Right - mi.rcMonitor.Left) / scaleX),
                    Math.Max(1, (mi.rcMonitor.Bottom - mi.rcMonitor.Top) / scaleY));
                var workDip = new Rect(
                    mi.rcWork.Left / scaleX,
                    mi.rcWork.Top / scaleY,
                    Math.Max(1, (mi.rcWork.Right - mi.rcWork.Left) / scaleX),
                    Math.Max(1, (mi.rcWork.Bottom - mi.rcWork.Top) / scaleY));

                return new ScreenGeometry(
                    MonitorBoundsDip: boundsDip,
                    WorkAreaDip: workDip,
                    DpiScaleX: scaleX,
                    DpiScaleY: scaleY,
                    IsPrimary: (mi.dwFlags & MONITORINFOF_PRIMARY) != 0);
            }
        }
        catch
        {
            // Fall through to WPF SystemParameters primary geometry
        }

        Rect primaryWork = SystemParameters.WorkArea;
        Rect primaryBounds = new(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        return new ScreenGeometry(primaryBounds, primaryWork, 1.0, 1.0, IsPrimary: true);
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
        // On System-DPI-aware WPF apps, WPF maps all screen coords by primary scale unless Per-Monitor-V2 is enabled.
        // If GetDpiForMonitor agrees with the physical/WPF ratio, use it; otherwise respect WPF's active scale.
        try
        {
            if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX >= 96 && dpiY >= 96)
            {
                double sx = dpiX / 96.0;
                double sy = dpiY / 96.0;
                // Only diverge from fallback when the process itself is seeing true physical pixels (fallback > 1.01 or dpi == 96)
                if (Math.Abs(fallbackX - 1.0) > 0.01 || Math.Abs(sx - 1.0) < 0.01)
                {
                    return (sx, sy);
                }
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
