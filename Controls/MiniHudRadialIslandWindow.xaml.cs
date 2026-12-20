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
using ShowAllBatteries.Converters;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Image = System.Windows.Controls.Image;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Muelle-Island-inspired non-activating Concentric Activity-Ring HUD panel that expands on hover (or click)
/// from the resting 26px Mini Pill. Renders each active peripheral directly on a clean frosted glass canvas
/// (illuminating a selection pill strictly on tile hover), surrounded by extensible concentric Activity Rings
/// (Inner: Battery %, Outer: Projected Days Left, plus plug-in 3rd+ telemetry rings) inside an equal-spacing
/// auto-wrapping Bento Grid.
/// </summary>
public partial class MiniHudRadialIslandWindow : Window
{
    public const double TileFixedWidthDip = 182.0;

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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    // Pre-frozen Fluent 2 Dark & Light island palettes (zero per-render allocations, zero DropShadowEffects)
    private static readonly SolidColorBrush DarkIslandBg = Freeze(Color.FromArgb(0xF2, 0x16, 0x18, 0x20));
    private static readonly SolidColorBrush DarkIslandSolidBg = Freeze(Color.FromArgb(0xFF, 0x19, 0x1C, 0x24));
    private static readonly SolidColorBrush DarkIslandBorder = Freeze(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkDivider = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkTileHoverBg = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkTileHoverBorder = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkRingTrack = Freeze(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkPrimaryInk = Freeze(Color.FromRgb(0xF3, 0xF6, 0xFC));
    private static readonly SolidColorBrush DarkSecondaryInk = Freeze(Color.FromRgb(0xA4, 0xAE, 0xC2));
    private static readonly SolidColorBrush DarkMutedInk = Freeze(Color.FromRgb(0x78, 0x82, 0x96));
    private static readonly SolidColorBrush DarkButtonBg = Freeze(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkButtonHoverBg = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

    private static readonly SolidColorBrush LightIslandBg = Freeze(Color.FromArgb(0xF2, 0xFC, 0xFD, 0xFF));
    private static readonly SolidColorBrush LightIslandSolidBg = Freeze(Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFA));
    private static readonly SolidColorBrush LightIslandBorder = Freeze(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightDivider = Freeze(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightTileHoverBg = Freeze(Color.FromArgb(0x0F, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightTileHoverBorder = Freeze(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightRingTrack = Freeze(Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightPrimaryInk = Freeze(Color.FromRgb(0x18, 0x1A, 0x1F));
    private static readonly SolidColorBrush LightSecondaryInk = Freeze(Color.FromRgb(0x4E, 0x57, 0x69));
    private static readonly SolidColorBrush LightMutedInk = Freeze(Color.FromRgb(0x6E, 0x77, 0x8A));
    private static readonly SolidColorBrush LightButtonBg = Freeze(Color.FromArgb(0x0C, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightButtonHoverBg = Freeze(Color.FromArgb(0x18, 0x00, 0x00, 0x00));

    private static readonly Geometry FallbackMouseGlyph = FreezeGeometry("M1.6,6.0 A3.4,3.4 0 0 1 8.4,6.0 L8.4,10.0 A3.4,3.4 0 0 1 1.6,10.0 Z M5.0,4.8 L5.0,6.8");
    private static readonly Geometry FallbackKeyboardGlyph = FreezeGeometry("M1.4,3.8 L14.6,3.8 L14.6,12.2 L1.4,12.2 Z M3.8,6.6 L5.2,6.6 M7.3,6.6 L8.7,6.6 M10.8,6.6 L12.2,6.6 M4.6,9.6 L11.4,9.6");
    private static readonly Geometry FallbackHeadphonesGlyph = FreezeGeometry("M2.6,9.4 L2.6,8.0 A5.4,5.4 0 0 1 13.4,8.0 L13.4,9.4 M1.8,9.0 L4.4,9.0 L4.4,13.4 L1.8,13.4 Z M11.6,9.0 L14.2,9.0 L14.2,13.4 L11.6,13.4 Z");
    private static readonly Geometry FallbackGamepadGlyph = FreezeGeometry("M3.4,4.2 L12.6,4.2 A2.2,2.2 0 0 1 14.6,7.0 L13.8,11.2 A1.6,1.6 0 0 1 11.0,11.8 L9.8,10.2 L6.2,10.2 L5.0,11.8 A1.6,1.6 0 0 1 2.2,11.2 L1.4,7.0 A2.2,2.2 0 0 1 3.4,4.2 Z M4.6,7.2 L6.6,7.2 M5.6,6.2 L5.6,8.2");
    private static readonly Geometry FallbackBatteryGlyph = FreezeGeometry("M1.4,3.8 L12.4,3.8 L12.4,12.2 L1.4,12.2 Z M13.8,6.2 L14.6,6.2 L14.6,9.8 L13.8,9.8 Z");

    private static readonly System.Windows.Media.FontFamily TabularFont = new("Segoe UI Variable Text, Segoe UI");

    private sealed class RingLayerVisual
    {
        public required Ellipse Track { get; init; }
        public required Path Arc { get; init; }
        public double LastRatio { get; set; } = -1.0;
        public double LastCanvasSize { get; set; } = -1.0;
    }

    private sealed class IslandTileSlot
    {
        public required Border HitBox { get; init; }
        public required Grid RingStage { get; init; }
        public required Canvas RingsCanvas { get; init; }
        public required Image ArtworkImage { get; init; }
        public required Viewbox FallbackViewbox { get; init; }
        public required Path FallbackPath { get; init; }
        public required TextBlock PercentText { get; init; }
        public required TextBlock RuntimeText { get; init; }
        public required StackPanel SubBatteryRow { get; init; }
        public required TextBlock SubLeftText { get; init; }
        public required TextBlock SubDot1 { get; init; }
        public required TextBlock SubRightText { get; init; }
        public required TextBlock SubDot2 { get; init; }
        public required TextBlock SubCaseText { get; init; }
        public required TextBlock NameText { get; init; }
        public List<RingLayerVisual> Rings { get; } = new(3);
        public List<double> LastEvaluatedRatios { get; } = new(3);
        public DeviceInfo? BoundDevice { get; set; }
        public string? LastIconSignature { get; set; }
        public bool IsHovered { get; set; }
    }

    private readonly ObservableCollection<DeviceInfo> _devices;
    private readonly TaskbarEnvironmentService _taskbarEnvironment;
    private readonly MiniHudRingTelemetryEngine _telemetryEngine;
    private readonly Action<DeviceInfo> _onSelectDevice;
    private readonly Func<Task> _onRefresh;
    private readonly List<IslandTileSlot> _tileSlots = new(8);
    private readonly List<RadialRingDescriptor> _ringScratch = new(4);

    private InlineStripPlacement _anchorPillPlacement;
    private double _anchorPillWidthDip = 120.0;
    private double _anchorPillHeightDip = 26.0;
    private RadialIslandPlacement _lastPlacement;
    private bool _isFloatingContext;
    private bool _isRefreshHovered;
    private bool _isRefreshing;
    private string _lastRenderSignature = string.Empty;
    private int _renderedTileCount;
    private int _activeRingsPerDevice = 2;
    private bool _isDetached;

    public event Action? PointerEnteredIsland;
    public event Action? PointerLeftIsland;

    public int RenderedTileCount => _renderedTileCount;
    public int ActiveGridColumns => TilesUniformGrid.Columns;
    public int ActiveRingsPerDevice => _activeRingsPerDevice;
    public RadialIslandPlacement LastPlacement => _lastPlacement;

    public MiniHudRadialIslandWindow(
        ObservableCollection<DeviceInfo> devices,
        TaskbarEnvironmentService taskbarEnvironment,
        Action<DeviceInfo> onSelectDevice,
        Func<Task> onRefresh,
        MiniHudRingTelemetryEngine? telemetryEngine = null)
    {
        InitializeComponent();

        _devices = devices;
        _taskbarEnvironment = taskbarEnvironment;
        _telemetryEngine = telemetryEngine ?? MiniHudRingTelemetryEngine.Shared;
        _onSelectDevice = onSelectDevice;
        _onRefresh = onRefresh;

        _devices.CollectionChanged += OnDevicesChanged;
        _telemetryEngine.ProvidersChanged += OnTelemetryProvidersChanged;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, e) =>
        {
            if (IsVisible && (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5
                              || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5))
            {
                RepositionNearPill();
            }
        };
    }

    public void ShowAnchoredToPill(
        InlineStripPlacement pillPlacement,
        double pillWidthDip,
        double pillHeightDip,
        bool isFloatingContext)
    {
        if (_isDetached) return;

        _anchorPillPlacement = pillPlacement;
        _anchorPillWidthDip = pillWidthDip;
        _anchorPillHeightDip = pillHeightDip;
        _isFloatingContext = isFloatingContext;

        ApplyChromePalette();
        RefreshIsland(forceRebuild: true);

        if (!IsVisible)
        {
            Show();
        }
        UpdateLayout();
        RepositionNearPill();
    }

    public void UpdatePillAnchor(
        InlineStripPlacement pillPlacement,
        double pillWidthDip,
        double pillHeightDip,
        bool isFloatingContext)
    {
        _anchorPillPlacement = pillPlacement;
        _anchorPillWidthDip = pillWidthDip;
        _anchorPillHeightDip = pillHeightDip;
        if (_isFloatingContext != isFloatingContext)
        {
            _isFloatingContext = isFloatingContext;
            if (IsVisible) ApplyChromePalette();
        }

        if (IsVisible)
        {
            RefreshIsland(forceRebuild: false);
            RepositionNearPill();
        }
    }

    public void HideIsland()
    {
        if (_isDetached || !IsVisible) return;
        for (int i = 0; i < _tileSlots.Count; i++)
        {
            if (_tileSlots[i].IsHovered)
            {
                _tileSlots[i].IsHovered = false;
                _tileSlots[i].HitBox.Background = Brushes.Transparent;
                _tileSlots[i].HitBox.BorderBrush = Brushes.Transparent;
            }
        }
        Hide();
    }

    public void RefreshTheme()
    {
        if (_isDetached) return;
        ApplyChromePalette();
        if (IsVisible)
        {
            RefreshIsland(forceRebuild: true);
        }
        else
        {
            _lastRenderSignature = string.Empty;
        }
    }

    public void RefreshIsland(bool forceRebuild = false)
    {
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        bool isLight = UseLightPalette();
        var ordered = MiniHudRingTelemetryEngine.OrderActiveDevicesByCategory(_devices);
        double workWidthDip = _anchorPillPlacement.TargetScreen.WorkAreaDip.Width > 0
            ? _anchorPillPlacement.TargetScreen.WorkAreaDip.Width
            : 1920.0;
        int targetCols = ComputeOptimalColumns(ordered.Count, workWidthDip);
        int providerCount = _telemetryEngine.MaxRingCount;

        var sig = new StringBuilder(256);
        sig.Append(isLight ? 'L' : 'D').Append('|')
           .Append(targetCols).Append('|')
           .Append(providerCount).Append('|');

        int chgCount = 0;
        int critCount = 0;
        for (int i = 0; i < ordered.Count; i++)
        {
            var d = ordered[i];
            if (d.IsChargingState) chgCount++;
            else if (d.IsCriticalBattery) critCount++;

            sig.Append(d.Id).Append(':')
               .Append((int)d.Category).Append(':')
               .Append(d.BatteryPercent!.Value).Append(':')
               .Append(d.IsChargingState ? 'C' : d.IsCriticalBattery ? 'X' : d.IsLowBattery ? 'W' : 'N').Append(':')
               .Append(d.DisplayName).Append(':')
               .Append(d.IconKey).Append(':')
               .Append(d.DischargeEtaText).Append(':')
               .Append(d.ChargingEtaTooltip).Append(':')
               .Append(d.SubBatteryCompactSummary).Append(':')
               .Append(d.RelativeMaxCapacityPercent ?? -1)
               .Append(';');
        }

        string nextSig = sig.ToString();
        if (!forceRebuild && string.Equals(nextSig, _lastRenderSignature, StringComparison.Ordinal))
        {
            for (int i = 0; i < ordered.Count && i < _tileSlots.Count; i++)
            {
                _tileSlots[i].BoundDevice = ordered[i];
            }
            return;
        }
        _lastRenderSignature = nextSig;
        _renderedTileCount = ordered.Count;

        RebuildLegend(isLight);

        Brush secondaryInk = isLight ? LightSecondaryInk : DarkSecondaryInk;
        Brush mutedInk = isLight ? LightMutedInk : DarkMutedInk;
        Brush trackBrush = isLight ? LightRingTrack : DarkRingTrack;

        var summarySb = new StringBuilder(48);
        summarySb.Append("· ").Append(ordered.Count).Append(" connected");
        if (chgCount > 0) summarySb.Append(" · ").Append(chgCount).Append(" charging");
        if (critCount > 0) summarySb.Append(" · ").Append(critCount).Append(" critical");
        HeaderSummaryText.Text = summarySb.ToString();
        HeaderSummaryText.Foreground = mutedInk;

        if (ordered.Count == 0)
        {
            TilesUniformGrid.Visibility = Visibility.Collapsed;
            for (int i = 0; i < _tileSlots.Count; i++)
            {
                _tileSlots[i].BoundDevice = null;
                _tileSlots[i].HitBox.Visibility = Visibility.Collapsed;
            }
            EmptyStateText.Foreground = mutedInk;
            EmptyStateText.Visibility = Visibility.Visible;
            return;
        }

        EmptyStateText.Visibility = Visibility.Collapsed;
        TilesUniformGrid.Visibility = Visibility.Visible;
        if (TilesUniformGrid.Columns != targetCols)
        {
            TilesUniformGrid.Columns = targetCols;
        }

        // Keep UniformGrid.Children count strictly equal to visible tiles so UniformGrid never leaves trailing blank cells
        while (_tileSlots.Count < ordered.Count)
        {
            CreateTileSlot();
        }
        if (TilesUniformGrid.Children.Count != ordered.Count)
        {
            TilesUniformGrid.Children.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                TilesUniformGrid.Children.Add(_tileSlots[i].HitBox);
            }
        }

        double canvasSize = _telemetryEngine.ComputeRingCanvasSizeDip();
        double center = canvasSize * 0.5;
        int maxRingsObserved = 0;

        for (int i = 0; i < ordered.Count; i++)
        {
            var d = ordered[i];
            var slot = _tileSlots[i];
            slot.BoundDevice = d;
            slot.HitBox.Visibility = Visibility.Visible;

            if (!slot.IsHovered)
            {
                // Clean unbroken island background when not hovered!
                slot.HitBox.Background = Brushes.Transparent;
                slot.HitBox.BorderBrush = Brushes.Transparent;
            }
            else
            {
                slot.HitBox.Background = isLight ? LightTileHoverBg : DarkTileHoverBg;
                slot.HitBox.BorderBrush = isLight ? LightTileHoverBorder : DarkTileHoverBorder;
            }

            _telemetryEngine.EvaluateRings(d, _ringScratch);
            maxRingsObserved = Math.Max(maxRingsObserved, _ringScratch.Count);

            if (Math.Abs(slot.RingStage.Width - canvasSize) > 0.1)
            {
                slot.RingStage.Width = canvasSize;
                slot.RingStage.Height = canvasSize;
                slot.RingsCanvas.Width = canvasSize;
                slot.RingsCanvas.Height = canvasSize;
            }

            EnsureRingLayers(slot, _ringScratch.Count);
            slot.LastEvaluatedRatios.Clear();

            for (int rIdx = 0; rIdx < _ringScratch.Count; rIdx++)
            {
                var desc = _ringScratch[rIdx];
                var layer = slot.Rings[rIdx];
                double radius = MiniHudRingTelemetryEngine.BaseInnerRadiusDip
                    + (rIdx * MiniHudRingTelemetryEngine.RingRadiusStepDip);
                double diameter = radius * 2.0;

                Canvas.SetLeft(layer.Track, center - radius);
                Canvas.SetTop(layer.Track, center - radius);
                layer.Track.Width = diameter;
                layer.Track.Height = diameter;
                layer.Track.Stroke = trackBrush;
                layer.Track.Visibility = Visibility.Visible;

                if (Math.Abs(layer.LastRatio - desc.NormalizedRatio) > 0.002
                    || Math.Abs(layer.LastCanvasSize - canvasSize) > 0.1)
                {
                    layer.Arc.Data = MiniHudRingTelemetryEngine.BuildFrozenRingArcGeometry(center, radius, desc.NormalizedRatio);
                    layer.LastRatio = desc.NormalizedRatio;
                    layer.LastCanvasSize = canvasSize;
                }
                layer.Arc.Stroke = desc.GetStroke(isLight);
                layer.Arc.Visibility = Visibility.Visible;
                slot.LastEvaluatedRatios.Add(desc.NormalizedRatio);
            }

            for (int rIdx = _ringScratch.Count; rIdx < slot.Rings.Count; rIdx++)
            {
                slot.Rings[rIdx].Track.Visibility = Visibility.Collapsed;
                slot.Rings[rIdx].Arc.Visibility = Visibility.Collapsed;
            }

            // Center Device Studio Artwork (from shared 240px cache) with crisp vector silhouette fallback
            UpdateSlotArtwork(slot, d, secondaryInk);

            // Line 1: Charge % + Projected Days / Charging ETA
            Brush pctBrush = _ringScratch.Count > 0
                ? _ringScratch[0].GetStroke(isLight)
                : (isLight ? LightPrimaryInk : DarkPrimaryInk);
            string pctText = _ringScratch.Count > 0 && !string.IsNullOrEmpty(_ringScratch[0].CompactText)
                ? _ringScratch[0].CompactText!
                : $"{d.BatteryPercent!.Value}%";
            slot.PercentText.Text = pctText;
            slot.PercentText.Foreground = pctBrush;

            Brush runtimeBrush = _ringScratch.Count > 1
                ? _ringScratch[1].GetStroke(isLight)
                : secondaryInk;
            string runtimeText = _ringScratch.Count > 1 && !string.IsNullOrEmpty(_ringScratch[1].CompactText)
                ? _ringScratch[1].CompactText!
                : string.Empty;
            slot.RuntimeText.Text = runtimeText;
            slot.RuntimeText.Foreground = runtimeBrush;

            // Line 2 (optional): Equal-width compact L · R · C row for multi-component AirPods / split boards
            UpdateSubBatteryRow(slot, d, isLight, secondaryInk, mutedInk);

            // Bottom Line: Custom Alias / Hardware DisplayName
            slot.NameText.Text = d.DisplayName;
            slot.NameText.Foreground = d.HasSubBatteries ? mutedInk : secondaryInk;
            slot.HitBox.ToolTip = BuildTileTooltip(d);
        }

        for (int i = ordered.Count; i < _tileSlots.Count; i++)
        {
            _tileSlots[i].BoundDevice = null;
        }

        _activeRingsPerDevice = Math.Max(2, maxRingsObserved);
    }

    public static int ComputeOptimalColumns(int deviceCount, double availableWorkAreaWidthDip)
    {
        if (deviceCount <= 1) return 1;
        const double tileCellWidthWithMarginDip = TileFixedWidthDip + 4.0;
        int maxColsThatFit = Math.Max(1, (int)Math.Floor((availableWorkAreaWidthDip - 48.0) / tileCellWidthWithMarginDip));
        int desired = deviceCount switch
        {
            <= 3 => deviceCount,
            4 => 2,
            <= 6 => 3,
            <= 8 => 4,
            _ => 5
        };
        return Math.Clamp(desired, 1, maxColsThatFit);
    }

    public DeviceInfo? GetTileDevice(int index) =>
        index >= 0 && index < _renderedTileCount && index < _tileSlots.Count
            ? _tileSlots[index].BoundDevice
            : null;

    public IReadOnlyList<double> GetTileRingRatios(int index) =>
        index >= 0 && index < _renderedTileCount && index < _tileSlots.Count
            ? _tileSlots[index].LastEvaluatedRatios
            : Array.Empty<double>();

    public (Brush? Background, Brush? BorderBrush) GetTileSurface(int index) =>
        index >= 0 && index < _renderedTileCount && index < _tileSlots.Count
            ? (_tileSlots[index].HitBox.Background, _tileSlots[index].HitBox.BorderBrush)
            : (null, null);

    public double GetTileRenderedWidth(int index) =>
        index >= 0 && index < _renderedTileCount && index < _tileSlots.Count
            ? _tileSlots[index].HitBox.ActualWidth
            : 0.0;

    public void SetTileHoverForTest(int index, bool hovered)
    {
        if (index < 0 || index >= _renderedTileCount || index >= _tileSlots.Count)
            return;

        var slot = _tileSlots[index];
        bool isLight = UseLightPalette();
        slot.IsHovered = hovered;
        slot.HitBox.Background = hovered ? (isLight ? LightTileHoverBg : DarkTileHoverBg) : Brushes.Transparent;
        slot.HitBox.BorderBrush = hovered ? (isLight ? LightTileHoverBorder : DarkTileHoverBorder) : Brushes.Transparent;
    }

    public bool ClickDeviceTile(int index)
    {
        var dev = GetTileDevice(index);
        if (dev == null) return false;
        HideIsland();
        _onSelectDevice(dev);
        return true;
    }

    public void RepositionNearPill()
    {
        if (_isDetached) return;

        double iw = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 240.0);
        double ih = ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 110.0);

        var placement = TaskbarEnvironmentService.ComputeRadialIslandPlacement(
            _anchorPillPlacement,
            _anchorPillWidthDip,
            _anchorPillHeightDip,
            iw,
            ih);
        _lastPlacement = placement;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && !_taskbarEnvironment.HasCustomOverride
            && (Math.Abs(placement.PhysicalPositionPx.X) > 0.01 || Math.Abs(placement.PhysicalPositionPx.Y) > 0.01))
        {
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

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_isDetached) return;

        TilesUniformGrid.InvalidateMeasure();
        IslandChrome.InvalidateMeasure();
        InvalidateMeasure();
        if (IsLoaded && IsVisible)
        {
            UpdateLayout();
            RepositionNearPill();
        }
    }

    public void Detach()
    {
        if (_isDetached) return;
        _isDetached = true;

        _devices.CollectionChanged -= OnDevicesChanged;
        _telemetryEngine.ProvidersChanged -= OnTelemetryProvidersChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        Detach();
        base.OnClosed(e);
    }

    private void RebuildLegend(bool isLight)
    {
        LegendPanel.Children.Clear();
        Brush mutedInk = isLight ? LightMutedInk : DarkMutedInk;
        var providers = _telemetryEngine.Providers;
        for (int i = 0; i < providers.Count; i++)
        {
            var p = providers[i];
            var dot = new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = isLight ? p.LightLegendBrush : p.DarkLegendBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 0 : 9, 0, 4, 0)
            };
            var lbl = new TextBlock
            {
                Text = p.LegendLabel,
                FontFamily = TabularFont,
                FontSize = 11,
                Foreground = mutedInk,
                VerticalAlignment = VerticalAlignment.Center
            };
            LegendPanel.Children.Add(dot);
            LegendPanel.Children.Add(lbl);
        }
    }

    private IslandTileSlot CreateTileSlot()
    {
        var ringsCanvas = new Canvas { Width = 42, Height = 42 };
        var artworkImage = new Image
        {
            Width = 19,
            Height = 19,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(artworkImage, BitmapScalingMode.HighQuality);

        var fallbackPath = new Path
        {
            Data = FallbackBatteryGlyph,
            StrokeThickness = 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            Width = 16,
            Height = 16
        };
        var fallbackVb = new Viewbox
        {
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Child = fallbackPath,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        var ringStage = new Grid
        {
            Width = 42,
            Height = 42,
            VerticalAlignment = VerticalAlignment.Center
        };
        ringStage.Children.Add(ringsCanvas);
        ringStage.Children.Add(artworkImage);
        ringStage.Children.Add(fallbackVb);

        var percentText = new TextBlock
        {
            FontFamily = TabularFont,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = System.Windows.VerticalAlignment.Bottom
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(percentText, FontNumeralAlignment.Tabular);

        var runtimeText = new TextBlock
        {
            FontFamily = TabularFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(6, 0, 0, 0.75),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Bottom
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(runtimeText, FontNumeralAlignment.Tabular);

        var topLine = new Grid();
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(percentText, 0);
        Grid.SetColumn(runtimeText, 1);
        topLine.Children.Add(percentText);
        topLine.Children.Add(runtimeText);

        TextBlock MakeSubToken()
        {
            var tb = new TextBlock
            {
                FontFamily = TabularFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        var subL = MakeSubToken();
        var dot1 = new TextBlock { Text = " · ", FontFamily = TabularFont, FontSize = 10.5 };
        var subR = MakeSubToken();
        var dot2 = new TextBlock { Text = " · ", FontFamily = TabularFont, FontSize = 10.5 };
        var subC = MakeSubToken();

        var subRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Margin = new Thickness(0, 1.5, 0, 0),
            Visibility = Visibility.Collapsed
        };
        subRow.Children.Add(subL);
        subRow.Children.Add(dot1);
        subRow.Children.Add(subR);
        subRow.Children.Add(dot2);
        subRow.Children.Add(subC);

        var nameText = new TextBlock
        {
            FontFamily = TabularFont,
            FontSize = 11,
            Margin = new Thickness(0, 1.5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var rightStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        rightStack.Children.Add(topLine);
        rightStack.Children.Add(subRow);
        rightStack.Children.Add(nameText);

        var tileGrid = new Grid();
        tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(ringStage, 0);
        Grid.SetColumn(rightStack, 1);
        tileGrid.Children.Add(ringStage);
        tileGrid.Children.Add(rightStack);

        var hitBox = new Border
        {
            Width = TileFixedWidthDip,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(7, 6, 8, 6),
            Margin = new Thickness(2, 1.5, 2, 1.5),
            Cursor = Cursors.Hand,
            Child = tileGrid
        };

        var slot = new IslandTileSlot
        {
            HitBox = hitBox,
            RingStage = ringStage,
            RingsCanvas = ringsCanvas,
            ArtworkImage = artworkImage,
            FallbackViewbox = fallbackVb,
            FallbackPath = fallbackPath,
            PercentText = percentText,
            RuntimeText = runtimeText,
            SubBatteryRow = subRow,
            SubLeftText = subL,
            SubDot1 = dot1,
            SubRightText = subR,
            SubDot2 = dot2,
            SubCaseText = subC,
            NameText = nameText
        };

        hitBox.MouseEnter += (_, _) =>
        {
            slot.IsHovered = true;
            bool light = UseLightPalette();
            slot.HitBox.Background = light ? LightTileHoverBg : DarkTileHoverBg;
            slot.HitBox.BorderBrush = light ? LightTileHoverBorder : DarkTileHoverBorder;
        };
        hitBox.MouseLeave += (_, _) =>
        {
            slot.IsHovered = false;
            slot.HitBox.Background = Brushes.Transparent;
            slot.HitBox.BorderBrush = Brushes.Transparent;
        };
        hitBox.MouseLeftButtonDown += (_, e) =>
        {
            // Mark press handled so the non-activating overlay never loses the subsequent MouseLeftButtonUp
            e.Handled = true;
        };
        hitBox.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (slot.BoundDevice != null)
            {
                var target = slot.BoundDevice;
                HideIsland();
                _onSelectDevice(target);
            }
        };

        _tileSlots.Add(slot);
        return slot;
    }

    private static void EnsureRingLayers(IslandTileSlot slot, int count)
    {
        while (slot.Rings.Count < count)
        {
            var track = new Ellipse
            {
                StrokeThickness = MiniHudRingTelemetryEngine.RingStrokeThicknessDip,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false
            };
            var arc = new Path
            {
                StrokeThickness = MiniHudRingTelemetryEngine.RingStrokeThicknessDip,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false
            };
            slot.RingsCanvas.Children.Add(track);
            slot.RingsCanvas.Children.Add(arc);
            slot.Rings.Add(new RingLayerVisual { Track = track, Arc = arc });
        }
    }

    private static void UpdateSlotArtwork(IslandTileSlot slot, DeviceInfo d, Brush fallbackBrush)
    {
        var pose = d.IsChargingState ? DeviceArtworkPose.Charging : DeviceArtworkPose.Standard;
        string iconSig = $"{d.IconKey}:{(int)pose}:{(int)d.Category}";
        if (!string.Equals(slot.LastIconSignature, iconSig, StringComparison.Ordinal))
        {
            slot.LastIconSignature = iconSig;
            var bmp = DeviceImageMultiConverter.ResolveBitmap(d.IconKey, isInactive: false, pose);
            if (bmp != null)
            {
                slot.ArtworkImage.Source = bmp;
                slot.ArtworkImage.Visibility = Visibility.Visible;
                slot.FallbackViewbox.Visibility = Visibility.Collapsed;
            }
            else
            {
                slot.ArtworkImage.Source = null;
                slot.ArtworkImage.Visibility = Visibility.Collapsed;
                slot.FallbackPath.Data = d.Category switch
                {
                    DeviceCategory.Mouse => FallbackMouseGlyph,
                    DeviceCategory.Keyboard => FallbackKeyboardGlyph,
                    DeviceCategory.Headphones => FallbackHeadphonesGlyph,
                    DeviceCategory.Gamepad => FallbackGamepadGlyph,
                    _ => FallbackBatteryGlyph
                };
                slot.FallbackPath.Width = d.Category == DeviceCategory.Mouse ? 10.0 : 16.0;
                slot.FallbackViewbox.Visibility = Visibility.Visible;
            }
        }

        if (slot.FallbackViewbox.Visibility == Visibility.Visible)
        {
            slot.FallbackPath.Stroke = fallbackBrush;
        }
    }

    private static void UpdateSubBatteryRow(
        IslandTileSlot slot,
        DeviceInfo d,
        bool isLight,
        Brush normalSubInk,
        Brush dotInk)
    {
        if (!d.HasSubBatteries)
        {
            if (slot.SubBatteryRow.Visibility != Visibility.Collapsed)
            {
                slot.SubBatteryRow.Visibility = Visibility.Collapsed;
            }
            return;
        }

        Brush ComponentBrush(int? pct, bool chg)
        {
            if (chg) return isLight ? ChargeLevelRingProvider.LightCharging : ChargeLevelRingProvider.DarkCharging;
            if (pct.HasValue && pct.Value < DeviceInfo.CriticalBatteryThresholdPercent)
                return isLight ? ChargeLevelRingProvider.LightCritical : ChargeLevelRingProvider.DarkCritical;
            if (pct.HasValue && pct.Value < DeviceInfo.LowBatteryThresholdPercent)
                return isLight ? ChargeLevelRingProvider.LightLow : ChargeLevelRingProvider.DarkLow;
            return normalSubInk;
        }

        bool hasL = d.LeftBatteryPercent.HasValue;
        bool hasR = d.RightBatteryPercent.HasValue;
        bool hasC = d.CaseBatteryPercent.HasValue;

        slot.SubLeftText.Visibility = hasL ? Visibility.Visible : Visibility.Collapsed;
        if (hasL)
        {
            slot.SubLeftText.Text = $"L{d.LeftBatteryPercent!.Value}{(d.IsLeftCharging ? "⚡" : "")}";
            slot.SubLeftText.Foreground = ComponentBrush(d.LeftBatteryPercent, d.IsLeftCharging);
        }

        slot.SubDot1.Visibility = (hasL && (hasR || hasC)) ? Visibility.Visible : Visibility.Collapsed;
        slot.SubDot1.Foreground = dotInk;

        slot.SubRightText.Visibility = hasR ? Visibility.Visible : Visibility.Collapsed;
        if (hasR)
        {
            slot.SubRightText.Text = $"R{d.RightBatteryPercent!.Value}{(d.IsRightCharging ? "⚡" : "")}";
            slot.SubRightText.Foreground = ComponentBrush(d.RightBatteryPercent, d.IsRightCharging);
        }

        slot.SubDot2.Visibility = (hasR && hasC) ? Visibility.Visible : Visibility.Collapsed;
        slot.SubDot2.Foreground = dotInk;

        slot.SubCaseText.Visibility = hasC ? Visibility.Visible : Visibility.Collapsed;
        if (hasC)
        {
            slot.SubCaseText.Text = $"C{d.CaseBatteryPercent!.Value}{(d.IsCaseCharging ? "⚡" : "")}";
            slot.SubCaseText.Foreground = ComponentBrush(d.CaseBatteryPercent, d.IsCaseCharging);
        }

        slot.SubBatteryRow.Visibility = Visibility.Visible;
    }

    private static string BuildTileTooltip(DeviceInfo d)
    {
        string header = $"{d.DisplayName} — {d.BatteryDisplayText}{(d.IsChargingState ? " (Charging)" : "")}";
        string? detail = d.EffectiveBatteryTooltip;
        return string.IsNullOrWhiteSpace(detail)
            ? $"{header}\nClick to open device details"
            : $"{header}\n{detail}\nClick to open device details";
    }

    private bool UseLightPalette() =>
        ThemeManager.Preference switch
        {
            AppThemePreference.Light => true,
            AppThemePreference.Dark => false,
            _ => _isFloatingContext ? ThemeManager.IsLightTheme : ThemeManager.IsSystemTaskbarLightTheme
        };

    private void ApplyChromePalette()
    {
        bool isLight = UseLightPalette();
        bool translucent = ThemeManager.IsTransparencyEnabled;

        IslandChrome.Background = isLight
            ? (translucent ? LightIslandBg : LightIslandSolidBg)
            : (translucent ? DarkIslandBg : DarkIslandSolidBg);
        IslandChrome.BorderBrush = isLight ? LightIslandBorder : DarkIslandBorder;
        HeaderTitleText.Foreground = isLight ? LightPrimaryInk : DarkPrimaryInk;
        HeaderDivider.Background = isLight ? LightDivider : DarkDivider;

        RefreshPillBorder.Background = _isRefreshHovered
            ? (isLight ? LightButtonHoverBg : DarkButtonHoverBg)
            : (isLight ? LightButtonBg : DarkButtonBg);
        RefreshPillBorder.BorderBrush = isLight ? LightDivider : DarkDivider;
        RefreshPillText.Foreground = isLight ? LightSecondaryInk : DarkSecondaryInk;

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

            if (ThemeManager.SupportsWindows11Acrylic)
            {
                int backdrop = DWMSBT_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
        }
        catch { }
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
        RepositionNearPill();
    }

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isDetached || !IsVisible || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (Dispatcher.CheckAccess())
            RefreshIsland();
        else
            Dispatcher.BeginInvoke(() => RefreshIsland());
    }

    private void OnTelemetryProvidersChanged()
    {
        if (_isDetached || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        _lastRenderSignature = string.Empty;
        if (!IsVisible) return;

        if (Dispatcher.CheckAccess())
            RefreshIsland(forceRebuild: true);
        else
            Dispatcher.BeginInvoke(() => RefreshIsland(forceRebuild: true));
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        PointerEnteredIsland?.Invoke();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        PointerLeftIsland?.Invoke();
    }

    private void RefreshPill_MouseEnter(object sender, MouseEventArgs e)
    {
        _isRefreshHovered = true;
        bool isLight = UseLightPalette();
        RefreshPillBorder.Background = isLight ? LightButtonHoverBg : DarkButtonHoverBg;
    }

    private void RefreshPill_MouseLeave(object sender, MouseEventArgs e)
    {
        _isRefreshHovered = false;
        bool isLight = UseLightPalette();
        RefreshPillBorder.Background = isLight ? LightButtonBg : DarkButtonBg;
    }

    private async void RefreshPill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_isRefreshing) return;
        _isRefreshing = true;
        RefreshPillText.Text = "Scanning...";
        try
        {
            await _onRefresh();
            if (!_isDetached && IsVisible)
            {
                RefreshIsland(forceRebuild: false);
            }
        }
        finally
        {
            RefreshPillText.Text = "Refresh";
            _isRefreshing = false;
        }
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Geometry FreezeGeometry(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }
}
