using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ShowAllBatteries.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace ShowAllBatteries.Services;

public enum RadialRingSemantic
{
    ChargeLevel,
    ProjectedRuntime,
    BatteryHealth,
    Custom
}

/// <summary>
/// Immutable visual &amp; semantic descriptor for a single concentric Activity Ring around a device thumbnail.
/// <see cref="NormalizedRatio"/> is clamped to [0.0 .. 1.0], where 1.0 renders a seamlessly closed ring.
/// </summary>
public readonly record struct RadialRingDescriptor(
    string MetricId,
    string LegendLabel,
    RadialRingSemantic Semantic,
    double NormalizedRatio,
    SolidColorBrush DarkStroke,
    SolidColorBrush LightStroke,
    string? CompactText = null)
{
    public Brush GetStroke(bool isLightTheme) => isLightTheme ? LightStroke : DarkStroke;
}

/// <summary>
/// Extensible plug-in contract for concentric Mini-HUD Activity Rings.
/// Register additional providers on <see cref="MiniHudRingTelemetryEngine"/> to add a 3rd+ concentric ring
/// without modifying island layout or ring-rendering code.
/// </summary>
public interface IMiniHudRingMetricProvider
{
    string MetricId { get; }
    string LegendLabel { get; }
    SolidColorBrush DarkLegendBrush { get; }
    SolidColorBrush LightLegendBrush { get; }
    bool TryEvaluate(DeviceInfo device, out RadialRingDescriptor descriptor);
}

/// <summary>
/// Built-in Inner Ring (Ring 0): Current Battery Percentage (0–100%), dynamically colored by
/// charging, healthy discharging, gentle-low, or critical-low state.
/// </summary>
public sealed class ChargeLevelRingProvider : IMiniHudRingMetricProvider
{
    internal static readonly SolidColorBrush DarkHealthy = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    internal static readonly SolidColorBrush LightHealthy = Freeze(Color.FromRgb(0x0E, 0x9F, 0x6E));

    internal static readonly SolidColorBrush DarkCharging = Freeze(Color.FromRgb(0x5E, 0xEA, 0xD4));
    internal static readonly SolidColorBrush LightCharging = Freeze(Color.FromRgb(0x0B, 0x87, 0x62));

    internal static readonly SolidColorBrush DarkLow = Freeze(Color.FromRgb(0xF5, 0xA6, 0x23));
    internal static readonly SolidColorBrush LightLow = Freeze(Color.FromRgb(0xC2, 0x6A, 0x00));

    internal static readonly SolidColorBrush DarkCritical = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    internal static readonly SolidColorBrush LightCritical = Freeze(Color.FromRgb(0xC4, 0x2B, 0x1C));

    public string MetricId => "charge_percent";
    public string LegendLabel => "Charge %";
    public SolidColorBrush DarkLegendBrush => DarkHealthy;
    public SolidColorBrush LightLegendBrush => LightHealthy;

    public bool TryEvaluate(DeviceInfo device, out RadialRingDescriptor descriptor)
    {
        if (!device.HasBatteryReading || !device.BatteryPercent.HasValue)
        {
            descriptor = default;
            return false;
        }

        int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);
        double ratio = pct / 100.0;

        SolidColorBrush dark;
        SolidColorBrush light;
        if (device.IsChargingState)
        {
            dark = DarkCharging;
            light = LightCharging;
        }
        else if (device.IsCriticalBattery)
        {
            dark = DarkCritical;
            light = LightCritical;
        }
        else if (device.IsLowBattery)
        {
            dark = DarkLow;
            light = LightLow;
        }
        else
        {
            dark = DarkHealthy;
            light = LightHealthy;
        }

        string text = device.IsChargingState ? $"{pct}%⚡" : $"{pct}%";
        descriptor = new RadialRingDescriptor(
            MetricId,
            LegendLabel,
            RadialRingSemantic.ChargeLevel,
            ratio,
            dark,
            light,
            text);
        return true;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Built-in Outer Ring (Ring 1): Projected Remaining Days / Runtime normalized against the device's
/// full-charge runtime baseline (so a 100% healthy AirPods Max closes both inner and outer rings at 1.0).
/// </summary>
public sealed class ProjectedRuntimeRingProvider : IMiniHudRingMetricProvider
{
    internal static readonly SolidColorBrush DarkRuntime = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    internal static readonly SolidColorBrush LightRuntime = Freeze(Color.FromRgb(0x02, 0x84, 0xC7));

    internal static readonly SolidColorBrush DarkChargingRuntime = Freeze(Color.FromRgb(0x81, 0x8C, 0xF8));
    internal static readonly SolidColorBrush LightChargingRuntime = Freeze(Color.FromRgb(0x4F, 0x46, 0xE5));

    internal static readonly SolidColorBrush DarkCriticalRuntime = Freeze(Color.FromRgb(0xFB, 0x71, 0x85));
    internal static readonly SolidColorBrush LightCriticalRuntime = Freeze(Color.FromRgb(0xD1, 0x34, 0x38));

    private static readonly Regex DaysRegex = new(@"(\d+(?:\.\d+)?)\s*d(?:ay)?s?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HoursRegex = new(@"(\d+(?:\.\d+)?)\s*h(?:(?:ou)?r)?s?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MinutesRegex = new(@"(\d+)\s*m(?:in(?:ute)?s?)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string MetricId => "projected_days";
    public string LegendLabel => "Days Left";
    public SolidColorBrush DarkLegendBrush => DarkRuntime;
    public SolidColorBrush LightLegendBrush => LightRuntime;

    public bool TryEvaluate(DeviceInfo device, out RadialRingDescriptor descriptor)
    {
        if (!device.HasBatteryReading || !device.BatteryPercent.HasValue)
        {
            descriptor = default;
            return false;
        }

        int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);
        double healthFactor = device.RelativeMaxCapacityPercent.HasValue
            ? Math.Clamp(device.RelativeMaxCapacityPercent.Value / 100.0, 0.45, 1.0)
            : 1.0;

        // Healthy batteries (>= 85% max capacity) normalize full tank to 1.0 at 100% charge;
        // noticeably worn batteries (< 85% capacity) reflect reduced max projected days on the outer ring.
        double wearScale = healthFactor >= 0.85 ? 1.0 : (healthFactor / 0.85);
        double ratedFullHours = EstimateCalibratedFullTankHours(device);

        if (device.IsChargingState)
        {
            double bankedRatio = Math.Clamp((pct / 100.0) * wearScale, 0.0, 1.0);
            if (pct >= 100)
            {
                bankedRatio = Math.Clamp(wearScale, 0.0, 1.0);
            }
            string chgCompact = FormatCompactChargingText(pct, device.ChargingEtaTooltip, ratedFullHours);
            descriptor = new RadialRingDescriptor(
                MetricId,
                LegendLabel,
                RadialRingSemantic.ProjectedRuntime,
                bankedRatio,
                DarkChargingRuntime,
                LightChargingRuntime,
                chgCompact);
            return true;
        }

        double ratio;
        string compactRuntime;
        if (TryParseDurationHours(device.DischargeEtaText, out double observedRemainingHours) && observedRemainingHours > 0)
        {
            // Compare observed remaining hours against the higher of rated full-tank baseline or implied full tank
            // so high-drain sessions (e.g., 8K polling) visibly pull the outer ring below the raw charge % ring,
            // while normal 100% full-tank devices close the outer ring cleanly at 1.0.
            double impliedFullHours = pct >= 15 ? (observedRemainingHours / (pct / 100.0)) : ratedFullHours;
            double referenceFullHours = Math.Max(ratedFullHours * 0.85, impliedFullHours);
            ratio = Math.Clamp((observedRemainingHours / Math.Max(1.0, referenceFullHours)) * wearScale, 0.0, 1.0);
            if (pct == 100 && wearScale >= 0.99 && observedRemainingHours >= ratedFullHours * 0.80)
            {
                ratio = 1.0;
            }
            compactRuntime = FormatCompactDurationLeft(observedRemainingHours);
        }
        else
        {
            double projectedHours = ratedFullHours * (pct / 100.0) * healthFactor;
            ratio = Math.Clamp((pct / 100.0) * wearScale, 0.0, 1.0);
            compactRuntime = FormatCompactDurationLeft(projectedHours);
        }

        var dark = device.IsCriticalBattery ? DarkCriticalRuntime : DarkRuntime;
        var light = device.IsCriticalBattery ? LightCriticalRuntime : LightRuntime;

        descriptor = new RadialRingDescriptor(
            MetricId,
            LegendLabel,
            RadialRingSemantic.ProjectedRuntime,
            ratio,
            dark,
            light,
            compactRuntime);
        return true;
    }

    public static double EstimateCalibratedFullTankHours(DeviceInfo device)
    {
        string key = device.IconKey ?? string.Empty;
        if (key.StartsWith("airpods_pro", StringComparison.OrdinalIgnoreCase))
            return 6.0; // Single-charge active earbud listening baseline (~6h; case extends across recharges)
        if (key.StartsWith("airpods_max", StringComparison.OrdinalIgnoreCase))
            return 108.0; // ~4.5 days typical mixed desk/standby cycle
        if (key.StartsWith("mx_master", StringComparison.OrdinalIgnoreCase))
            return 168.0; // ~7.0 days typical active desk cycle
        if (key.StartsWith("deathadder", StringComparison.OrdinalIgnoreCase))
            return 90.0;  // ~3.8 days HyperPolling gaming mouse baseline
        if (key.StartsWith("keychron", StringComparison.OrdinalIgnoreCase))
            return 160.0; // ~6.7 days wireless mechanical keyboard baseline

        return device.Category switch
        {
            DeviceCategory.Mouse => 144.0,
            DeviceCategory.Keyboard => 160.0,
            DeviceCategory.Headphones => 36.0,
            DeviceCategory.Gamepad => 40.0,
            _ => 120.0
        };
    }

    internal static bool TryParseDurationHours(string? text, out double totalHours)
    {
        totalHours = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        bool matched = false;
        var dMatch = DaysRegex.Match(text);
        if (dMatch.Success && double.TryParse(dMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double days))
        {
            totalHours += days * 24.0;
            matched = true;
        }

        var hMatch = HoursRegex.Match(text);
        if (hMatch.Success && double.TryParse(hMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double hrs))
        {
            totalHours += hrs;
            matched = true;
        }

        var mMatch = MinutesRegex.Match(text);
        if (mMatch.Success && int.TryParse(mMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins))
        {
            totalHours += mins / 60.0;
            matched = true;
        }

        return matched && totalHours > 0;
    }

    internal static string FormatCompactDurationLeft(double hours)
    {
        if (hours <= 0.05)
            return "<5m left";
        if (hours < 1.0)
            return $"~{Math.Max(5, (int)Math.Round(hours * 60.0))}m left";
        if (hours < 24.0)
            return hours >= 10.0 ? $"~{Math.Round(hours):F0}h left" : $"~{hours:F1}h left";

        double days = hours / 24.0;
        return days >= 10.0 ? $"~{Math.Round(days):F0}d left" : $"~{days:F1}d left";
    }

    private static string FormatCompactChargingText(int pct, string? chargingEtaTooltip, double ratedFullHours)
    {
        if (pct >= 100)
        {
            return ratedFullHours >= 24.0
                ? $"Full · ~{ratedFullHours / 24.0:F1}d"
                : $"Full · ~{ratedFullHours:F0}h";
        }

        if (TryParseDurationHours(chargingEtaTooltip, out double remHours) && remHours > 0)
        {
            int totalMins = Math.Max(1, (int)Math.Round(remHours * 60.0));
            if (totalMins < 60)
                return $"~{totalMins}m full";

            int h = totalMins / 60;
            int m = totalMins % 60;
            return m > 0 ? $"~{h}h {m}m" : $"~{h}h full";
        }

        return "Charging";
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Optional 3rd Ring Plug-In Provider: Overall Battery Health / Relative Max Capacity (%).
/// Demonstrates &amp; verifies the extensible N-ring telemetry framework when registered on
/// <see cref="MiniHudRingTelemetryEngine"/>.
/// </summary>
public sealed class BatteryHealthRingProvider : IMiniHudRingMetricProvider
{
    private static readonly SolidColorBrush DarkPink = Freeze(Color.FromRgb(0xF4, 0x72, 0xB6));
    private static readonly SolidColorBrush LightPink = Freeze(Color.FromRgb(0xDB, 0x27, 0x77));

    public string MetricId => "battery_health";
    public string LegendLabel => "Health %";
    public SolidColorBrush DarkLegendBrush => DarkPink;
    public SolidColorBrush LightLegendBrush => LightPink;

    public bool TryEvaluate(DeviceInfo device, out RadialRingDescriptor descriptor)
    {
        int healthPct = device.RelativeMaxCapacityPercent ?? (device.BatteryHealth switch
        {
            BatteryHealthLevel.Good => 92,
            BatteryHealthLevel.Fair => 72,
            BatteryHealthLevel.Poor => 52,
            _ => 100
        });

        double ratio = Math.Clamp(healthPct / 100.0, 0.0, 1.0);
        descriptor = new RadialRingDescriptor(
            MetricId,
            LegendLabel,
            RadialRingSemantic.BatteryHealth,
            ratio,
            DarkPink,
            LightPink,
            $"{healthPct}%");
        return true;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Evaluates concentric Activity Rings per device from an extensible ordered list of
/// <see cref="IMiniHudRingMetricProvider"/> instances, provides frozen WPF arc geometries,
/// and groups active devices deterministically by <see cref="DeviceCategory"/> so common
/// peripherals (all Mice, all Keyboards, all Headphones, etc.) stay organized together.
/// </summary>
public sealed class MiniHudRingTelemetryEngine
{
    public const double RingStrokeThicknessDip = 2.4;
    public const double BaseInnerRadiusDip = 13.0;
    public const double RingRadiusStepDip = 4.0;
    private const double MinVisibleArcRatio = 0.03;

    private readonly List<IMiniHudRingMetricProvider> _providers = new(4)
    {
        new ChargeLevelRingProvider(),
        new ProjectedRuntimeRingProvider()
    };

    public static MiniHudRingTelemetryEngine Shared { get; } = new();

    public IReadOnlyList<IMiniHudRingMetricProvider> Providers => _providers;
    public int MaxRingCount => _providers.Count;

    public event Action? ProvidersChanged;

    public void RegisterProvider(IMiniHudRingMetricProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        for (int i = 0; i < _providers.Count; i++)
        {
            if (string.Equals(_providers[i].MetricId, provider.MetricId, StringComparison.OrdinalIgnoreCase))
            {
                _providers[i] = provider;
                ProvidersChanged?.Invoke();
                return;
            }
        }
        _providers.Add(provider);
        ProvidersChanged?.Invoke();
    }

    public bool UnregisterProvider(string metricId)
    {
        for (int i = _providers.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_providers[i].MetricId, metricId, StringComparison.OrdinalIgnoreCase))
            {
                _providers.RemoveAt(i);
                ProvidersChanged?.Invoke();
                return true;
            }
        }
        return false;
    }

    public void EvaluateRings(DeviceInfo device, List<RadialRingDescriptor> destination)
    {
        destination.Clear();
        for (int i = 0; i < _providers.Count; i++)
        {
            if (_providers[i].TryEvaluate(device, out var ring))
            {
                destination.Add(ring);
            }
        }
    }

    public double ComputeRingCanvasSizeDip()
    {
        int count = Math.Max(2, _providers.Count);
        double outerRadius = BaseInnerRadiusDip + ((count - 1) * RingRadiusStepDip);
        return Math.Ceiling((outerRadius + (RingStrokeThicknessDip * 0.5) + 1.8) * 2.0);
    }

    /// <summary>
    /// Groups active connected/charging devices deterministically by category (Mice -> Keyboards -> Headphones ->
    /// Gamepads -> Generic), preserving stable order within each category so chips never shuffle on battery ticks.
    /// </summary>
    public static List<DeviceInfo> OrderActiveDevicesByCategory(IReadOnlyList<DeviceInfo> devices)
    {
        var active = new List<DeviceInfo>(devices.Count);
        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (d.IsConnectedOrCharging && d.HasBatteryReading && d.BatteryPercent.HasValue)
            {
                active.Add(d);
            }
        }

        active.Sort(static (a, b) =>
        {
            int catCmp = GetCategoryGroupRank(a.Category).CompareTo(GetCategoryGroupRank(b.Category));
            if (catCmp != 0) return catCmp;

            int prioCmp = a.SortPriority.CompareTo(b.SortPriority);
            if (prioCmp != 0) return prioCmp;

            int nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (nameCmp != 0) return nameCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id);
        });

        return active;
    }

    public static int GetCategoryGroupRank(DeviceCategory category) => category switch
    {
        DeviceCategory.Mouse => 0,
        DeviceCategory.Keyboard => 1,
        DeviceCategory.Headphones => 2,
        DeviceCategory.Gamepad => 3,
        _ => 4
    };

    /// <summary>
    /// Builds a frozen clockwise arc (or closed circle when ratio &gt;= 0.995) starting at 12 o'clock (-90°).
    /// </summary>
    public static Geometry BuildFrozenRingArcGeometry(double centerDip, double radiusDip, double ratio)
    {
        double clamped = Math.Clamp(ratio, MinVisibleArcRatio, 1.0);
        if (clamped >= 0.995)
        {
            var fullCircle = new EllipseGeometry(new Point(centerDip, centerDip), radiusDip, radiusDip);
            fullCircle.Freeze();
            return fullCircle;
        }

        double sweepDegrees = clamped * 360.0;
        double startRad = -Math.PI * 0.5;
        double endRad = startRad + (sweepDegrees * (Math.PI / 180.0));

        Point startPt = new(
            centerDip + (radiusDip * Math.Cos(startRad)),
            centerDip + (radiusDip * Math.Sin(startRad)));
        Point endPt = new(
            centerDip + (radiusDip * Math.Cos(endRad)),
            centerDip + (radiusDip * Math.Sin(endRad)));

        var sg = new StreamGeometry();
        using (var ctx = sg.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(
                endPt,
                new Size(radiusDip, radiusDip),
                rotationAngle: 0.0,
                isLargeArc: sweepDegrees > 180.0,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }
        sg.Freeze();
        return sg;
    }
}
