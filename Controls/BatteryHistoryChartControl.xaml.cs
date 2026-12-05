using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Lightweight, zero-dependency WPF vector area/line chart for 24H / 7D / 30D battery history
/// with emerald charging segments, sky-blue discharging segments, and interactive mouse hover scrubbing.
/// </summary>
public partial class BatteryHistoryChartControl : System.Windows.Controls.UserControl
{
    private const double PadLeft = 38;
    private const double PadRight = 14;
    private const double PadTop = 10;
    private const double PadBottom = 26;

    private static SolidColorBrush Frozen(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly FontFamily AxisFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly SolidColorBrush GridLineBrushDark = Frozen(0x2F, 0x35, 0x42);
    private static readonly SolidColorBrush GridLineBrushLight = Frozen(0xDC, 0xE2, 0xEC);
    private static readonly SolidColorBrush AxisTextBrushDark = Frozen(0x84, 0x90, 0xA4);
    private static readonly SolidColorBrush AxisTextBrushLight = Frozen(0x64, 0x6E, 0x80);
    private static readonly SolidColorBrush DischargeStrokeDark = Frozen(0x60, 0xCD, 0xFF);
    private static readonly SolidColorBrush DischargeStrokeLight = Frozen(0x00, 0x67, 0xC0);
    private static readonly SolidColorBrush ChargingStrokeDark = Frozen(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush ChargingStrokeLight = Frozen(0x0F, 0x8F, 0x67);
    private static readonly SolidColorBrush HoverGlowDischarge = Frozen(0x60, 0xA5, 0xFA, 70);
    private static readonly SolidColorBrush HoverGlowCharging = Frozen(0x34, 0xD3, 0x99, 70);
    private static readonly SolidColorBrush CrosshairBrushDark = Frozen(0x5A, 0x66, 0x7E, 190);
    private static readonly SolidColorBrush CrosshairBrushLight = Frozen(0x8B, 0x96, 0xA8, 190);
    private static readonly SolidColorBrush DotRingBrushDark = Frozen(0x1E, 0x21, 0x28);
    private static readonly SolidColorBrush DotRingBrushLight = Frozen(0xF6, 0xF8, 0xFC);
    private static readonly DoubleCollection GridDash = new(new[] { 3.0, 4.0 });
    private static readonly DoubleCollection CrosshairDash = new(new[] { 3.0, 3.0 });

    private static readonly LinearGradientBrush DischargeFillDark = CreateAreaGradient(0x60, 0xCD, 0xFF, 0x40, 0x05);
    private static readonly LinearGradientBrush DischargeFillLight = CreateAreaGradient(0x00, 0x67, 0xC0, 0x30, 0x04);
    private static readonly LinearGradientBrush ChargingFillDark = CreateAreaGradient(0x34, 0xD3, 0x99, 0x48, 0x06);
    private static readonly LinearGradientBrush ChargingFillLight = CreateAreaGradient(0x0F, 0x8F, 0x67, 0x34, 0x05);

    private static SolidColorBrush GridLineBrush => ThemeManager.IsLightTheme ? GridLineBrushLight : GridLineBrushDark;
    private static SolidColorBrush AxisTextBrush => ThemeManager.IsLightTheme ? AxisTextBrushLight : AxisTextBrushDark;
    private static SolidColorBrush DischargeStroke => ThemeManager.IsLightTheme ? DischargeStrokeLight : DischargeStrokeDark;
    private static SolidColorBrush ChargingStroke => ThemeManager.IsLightTheme ? ChargingStrokeLight : ChargingStrokeDark;
    private static SolidColorBrush CrosshairBrush => ThemeManager.IsLightTheme ? CrosshairBrushLight : CrosshairBrushDark;
    private static SolidColorBrush DotRingBrush => ThemeManager.IsLightTheme ? DotRingBrushLight : DotRingBrushDark;
    private static LinearGradientBrush DischargeFillBrush => ThemeManager.IsLightTheme ? DischargeFillLight : DischargeFillDark;
    private static LinearGradientBrush ChargingFillBrush => ThemeManager.IsLightTheme ? ChargingFillLight : ChargingFillDark;

    private readonly record struct PlottedPoint(BatterySample Sample, double X, double Y);

    private IReadOnlyList<BatterySample> _samples = Array.Empty<BatterySample>();
    private BatteryHistoryRange _range = BatteryHistoryRange.Hours24;
    private DateTime _windowEndUtc = DateTime.UtcNow;
    private readonly List<PlottedPoint> _plotted = new();

    private Line? _hoverLine;
    private Ellipse? _hoverDotOuter;
    private Ellipse? _hoverDotInner;

    public BatteryHistoryChartControl()
    {
        InitializeComponent();
        GridDash.Freeze();
        CrosshairDash.Freeze();
    }

    public void RefreshTheme() => RenderChart();

    public void SetData(IReadOnlyList<BatterySample> samples, BatteryHistoryRange range, DateTime? windowEndUtc = null)
    {
        _samples = samples ?? Array.Empty<BatterySample>();
        _range = range;
        _windowEndUtc = windowEndUtc ?? DateTime.UtcNow;
        RenderChart();
    }

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderChart();
    }

    private void RenderChart()
    {
        PlotCanvas.Children.Clear();
        _plotted.Clear();
        _hoverLine = null;
        _hoverDotOuter = null;
        _hoverDotInner = null;
        HoverTooltipBorder.Visibility = Visibility.Collapsed;

        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;
        if (width < 120 || height < 60) return;

        double plotW = Math.Max(10, width - PadLeft - PadRight);
        double plotH = Math.Max(10, height - PadTop - PadBottom);
        double bottomY = PadTop + plotH;

        // 1. Horizontal percentage gridlines & Y-axis labels
        int[] yTicks = { 0, 25, 50, 75, 100 };
        foreach (int pct in yTicks)
        {
            double y = PadTop + plotH * (1.0 - pct / 100.0);

            var line = new Line
            {
                X1 = PadLeft,
                X2 = PadLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = GridLineBrush,
                StrokeThickness = pct == 0 ? 1.1 : 0.9,
                StrokeDashArray = pct == 0 ? null : GridDash,
                IsHitTestVisible = false
            };
            PlotCanvas.Children.Add(line);

            var lbl = new TextBlock
            {
                Text = $"{pct}%",
                FontFamily = AxisFont,
                FontSize = 10.5,
                Foreground = AxisTextBrush,
                TextAlignment = TextAlignment.Right,
                Width = PadLeft - 8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 7.5);
            PlotCanvas.Children.Add(lbl);
        }

        // 2. X-axis time labels
        TimeSpan span = BatteryHistoryService.GetRangeDuration(_range);
        DateTime windowStartUtc = _windowEndUtc - span;
        const int xTickCount = 4;
        for (int i = 0; i <= xTickCount; i++)
        {
            double frac = i / (double)xTickCount;
            double x = PadLeft + plotW * frac;
            DateTime tickUtc = windowStartUtc + TimeSpan.FromSeconds(span.TotalSeconds * frac);
            string text = i == xTickCount ? "Now" : FormatAxisTime(tickUtc.ToLocalTime(), _range);

            var lbl = new TextBlock
            {
                Text = text,
                FontFamily = AxisFont,
                FontSize = 10.5,
                Foreground = AxisTextBrush,
                IsHitTestVisible = false
            };
            lbl.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double lx = x - lbl.DesiredSize.Width / 2.0;
            if (i == 0) lx = PadLeft;
            else if (i == xTickCount) lx = PadLeft + plotW - lbl.DesiredSize.Width;

            Canvas.SetLeft(lbl, lx);
            Canvas.SetTop(lbl, bottomY + 7);
            PlotCanvas.Children.Add(lbl);
        }

        if (_samples.Count < 2)
        {
            EmptyHistoryOverlay.Visibility = Visibility.Visible;
            return;
        }

        EmptyHistoryOverlay.Visibility = Visibility.Collapsed;

        // 3. Map samples into canvas coordinates
        double totalSeconds = Math.Max(1.0, span.TotalSeconds);
        foreach (var s in _samples)
        {
            double clampedSec = Math.Clamp((s.TimestampUtc - windowStartUtc).TotalSeconds, 0.0, totalSeconds);
            double x = PadLeft + (clampedSec / totalSeconds) * plotW;
            double y = PadTop + plotH * (1.0 - Math.Clamp(s.Percent, 0, 100) / 100.0);
            _plotted.Add(new PlottedPoint(s, x, y));
        }

        // 4. Draw color-coded area fills and crisp polylines per contiguous charging/discharging run
        int runStart = 0;
        while (runStart < _plotted.Count - 1)
        {
            bool segCharging = _plotted[runStart + 1].Sample.IsCharging;
            int runEnd = runStart + 1;
            while (runEnd + 1 < _plotted.Count && _plotted[runEnd + 1].Sample.IsCharging == segCharging)
            {
                runEnd++;
            }

            DrawSegmentRun(runStart, runEnd, bottomY, segCharging);
            runStart = runEnd;
        }

        // Subtle endpoint dot for the latest sample
        var last = _plotted[^1];
        var endBrush = last.Sample.IsCharging ? ChargingStroke : DischargeStroke;
        var endDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = endBrush,
            Stroke = DotRingBrush,
            StrokeThickness = 1.5,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(endDot, last.X - 3.5);
        Canvas.SetTop(endDot, last.Y - 3.5);
        PlotCanvas.Children.Add(endDot);

        // 5. Prepare hover crosshair & marker (hidden until mouse enters)
        _hoverLine = new Line
        {
            Y1 = PadTop,
            Y2 = bottomY,
            Stroke = CrosshairBrush,
            StrokeThickness = 1.1,
            StrokeDashArray = CrosshairDash,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _hoverDotOuter = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = HoverGlowDischarge,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _hoverDotInner = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = DischargeStroke,
            Stroke = System.Windows.Media.Brushes.White,
            StrokeThickness = 1.4,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        PlotCanvas.Children.Add(_hoverLine);
        PlotCanvas.Children.Add(_hoverDotOuter);
        PlotCanvas.Children.Add(_hoverDotInner);
    }

    private void DrawSegmentRun(int startIdx, int endIdx, double bottomY, bool isCharging)
    {
        var areaGeo = new StreamGeometry();
        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new Point(_plotted[startIdx].X, bottomY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(_plotted[startIdx].X, _plotted[startIdx].Y), isStroked: false, isSmoothJoin: false);
            for (int i = startIdx + 1; i <= endIdx; i++)
            {
                ctx.LineTo(new Point(_plotted[i].X, _plotted[i].Y), isStroked: false, isSmoothJoin: true);
            }
            ctx.LineTo(new Point(_plotted[endIdx].X, bottomY), isStroked: false, isSmoothJoin: false);
        }
        areaGeo.Freeze();

        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            ctx.BeginFigure(new Point(_plotted[startIdx].X, _plotted[startIdx].Y), isFilled: false, isClosed: false);
            for (int i = startIdx + 1; i <= endIdx; i++)
            {
                ctx.LineTo(new Point(_plotted[i].X, _plotted[i].Y), isStroked: true, isSmoothJoin: true);
            }
        }
        lineGeo.Freeze();

        PlotCanvas.Children.Add(new Path
        {
            Data = areaGeo,
            Fill = isCharging ? ChargingFillBrush : DischargeFillBrush,
            IsHitTestVisible = false
        });

        PlotCanvas.Children.Add(new Path
        {
            Data = lineGeo,
            Stroke = isCharging ? ChargingStroke : DischargeStroke,
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        });
    }

    private void PlotCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_plotted.Count < 2 || _hoverLine == null || _hoverDotOuter == null || _hoverDotInner == null)
            return;

        Point pos = e.GetPosition(PlotCanvas);
        if (pos.X < PadLeft - 8 || pos.X > PlotCanvas.ActualWidth - PadRight + 8)
        {
            HideHover();
            return;
        }

        // Binary-like linear scan for nearest plotted X coordinate
        PlottedPoint nearest = _plotted[0];
        double bestDist = Math.Abs(pos.X - nearest.X);
        for (int i = 1; i < _plotted.Count; i++)
        {
            double d = Math.Abs(pos.X - _plotted[i].X);
            if (d < bestDist)
            {
                bestDist = d;
                nearest = _plotted[i];
            }
        }

        var accent = nearest.Sample.IsCharging ? ChargingStroke : DischargeStroke;
        _hoverLine.X1 = nearest.X;
        _hoverLine.X2 = nearest.X;
        _hoverLine.Visibility = Visibility.Visible;

        _hoverDotOuter.Fill = nearest.Sample.IsCharging ? HoverGlowCharging : HoverGlowDischarge;
        Canvas.SetLeft(_hoverDotOuter, nearest.X - 6);
        Canvas.SetTop(_hoverDotOuter, nearest.Y - 6);
        _hoverDotOuter.Visibility = Visibility.Visible;

        _hoverDotInner.Fill = accent;
        Canvas.SetLeft(_hoverDotInner, nearest.X - 3.5);
        Canvas.SetTop(_hoverDotInner, nearest.Y - 3.5);
        _hoverDotInner.Visibility = Visibility.Visible;

        HoverStateDot.Fill = accent;
        HoverPercentText.Text = $"{nearest.Sample.Percent}%";
        HoverStateText.Text = nearest.Sample.IsCharging
            ? (nearest.Sample.Percent >= 100 ? " • Fully Charged" : " • Charging")
            : (nearest.Sample.Percent >= 100 ? " • Full" : " • On Battery");
        HoverTimeText.Text = FormatTooltipTime(nearest.Sample.TimestampUtc.ToLocalTime());

        HoverTooltipBorder.Visibility = Visibility.Visible;
        HoverTooltipBorder.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double tipW = HoverTooltipBorder.DesiredSize.Width;
        double tipH = HoverTooltipBorder.DesiredSize.Height;

        double left = nearest.X + 14;
        if (left + tipW > PlotCanvas.ActualWidth - 4)
        {
            left = Math.Max(PadLeft + 4, nearest.X - tipW - 14);
        }
        double top = Math.Clamp(nearest.Y - tipH / 2.0, 4, Math.Max(4, PlotCanvas.ActualHeight - PadBottom - tipH - 4));
        HoverTooltipBorder.Margin = new Thickness(left, top, 0, 0);
    }

    private void PlotCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        HideHover();
    }

    private void HideHover()
    {
        if (_hoverLine != null) _hoverLine.Visibility = Visibility.Collapsed;
        if (_hoverDotOuter != null) _hoverDotOuter.Visibility = Visibility.Collapsed;
        if (_hoverDotInner != null) _hoverDotInner.Visibility = Visibility.Collapsed;
        HoverTooltipBorder.Visibility = Visibility.Collapsed;
    }

    private static string FormatAxisTime(DateTime localTime, BatteryHistoryRange range) => range switch
    {
        BatteryHistoryRange.Hours24 => localTime.ToString("h tt"),
        BatteryHistoryRange.Days7 => localTime.ToString("ddd d"),
        _ => localTime.ToString("MMM d")
    };

    private static string FormatTooltipTime(DateTime localTime)
    {
        var today = DateTime.Now.Date;
        if (localTime.Date == today) return $"Today, {localTime:h:mm tt}";
        if (localTime.Date == today.AddDays(-1)) return $"Yesterday, {localTime:h:mm tt}";
        return localTime.ToString("MMM d, h:mm tt");
    }

    private static LinearGradientBrush CreateAreaGradient(byte r, byte g, byte b, byte topAlpha, byte bottomAlpha)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(topAlpha, r, g, b), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(bottomAlpha, r, g, b), 1.0));
        brush.Freeze();
        return brush;
    }
}
