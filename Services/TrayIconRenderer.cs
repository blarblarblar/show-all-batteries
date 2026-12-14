using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

public enum TrayIconAlertTier
{
    Default,
    Normal,
    Low,
    Critical
}

public enum TrayIconStyleKind
{
    RetroCells,
    FluentSpectrum,
    MonochromeCells,
    ClassicRainbow
}

public readonly record struct TrayIconState(
    bool DynamicEnabled,
    int? FillBucket,
    TrayIconAlertTier Tier,
    bool AnyCharging,
    TrayIconStyleKind Style = TrayIconStyleKind.RetroCells,
    bool IsLightTaskbar = false)
{
    public static TrayIconState StaticDefault =>
        new(false, null, TrayIconAlertTier.Default, false, TrayIconStyleKind.RetroCells, false);
}

/// <summary>
/// Computes and renders crisp, high-DPI system tray icons following Segoe Fluent Icons
/// 1 epx single-stroke principles (auto-adapting to Windows Light/Dark taskbar themes):
///   - RetroCells: Thin-stroke squared-pill shell + 4 crisp 1980s Google rainbow bars (dynamic)
///   - FluentSpectrum: Thin-stroke Windows 11 2025 capsule + smooth Google rainbow live fill (dynamic)
///   - MonochromeCells: Static macOS-style monochrome variant of RetroCells (auto Light/Dark, zero churn)
///   - ClassicRainbow: Original Google rainbow battery icon (with live level bar on native Windows taskbars)
/// Uses an immutable <see cref="TrayIconState"/> key so steady-state polls perform zero GDI allocations.
/// </summary>
public static class TrayIconRenderer
{
    // Thin 1 epx Segoe Fluent single stroke on a 32x32 2x-DPI tray canvas (clean ~0.8–1.0px at 16px Small Taskbar)
    private const float FluentStrokeWidth = 1.55f;

    private static readonly Color GoogleGreen = Color.FromArgb(0x34, 0xA8, 0x53);
    private static readonly Color GoogleBlue = Color.FromArgb(0x42, 0x85, 0xF4);
    private static readonly Color GoogleYellow = Color.FromArgb(0xFB, 0xBC, 0x05);
    private static readonly Color GoogleRed = Color.FromArgb(0xEA, 0x43, 0x35);

    private static readonly Color LowAmber = Color.FromArgb(0xF5, 0x9E, 0x0B);
    private static readonly Color CriticalRed = Color.FromArgb(0xEF, 0x44, 0x44);
    private static readonly Color ClassicGreen = Color.FromArgb(0x34, 0xD3, 0x99);

    private static readonly Lazy<Bitmap?> CachedBaseIcon = new(LoadBaseAppIconBitmap);

    public static TrayIconStyleKind ParseStyle(string? raw)
    {
        if (string.Equals(raw, AppSettings.TrayStyleFluentSpectrum, StringComparison.OrdinalIgnoreCase))
            return TrayIconStyleKind.FluentSpectrum;
        if (string.Equals(raw, AppSettings.TrayStyleMonochromeCells, StringComparison.OrdinalIgnoreCase))
            return TrayIconStyleKind.MonochromeCells;
        if (string.Equals(raw, AppSettings.TrayStyleClassicRainbow, StringComparison.OrdinalIgnoreCase))
            return TrayIconStyleKind.ClassicRainbow;
        return TrayIconStyleKind.RetroCells;
    }

    /// <summary>
    /// Returns true for styles that require live dynamic HICON updates (unsupported by static-caching proxy tray hosts).
    /// </summary>
    public static bool IsDynamicStyle(TrayIconStyleKind style) =>
        style is TrayIconStyleKind.RetroCells or TrayIconStyleKind.FluentSpectrum;

    /// <summary>
    /// Resolves the effective tray icon style for the active shell environment.
    /// All 4 styles are supported live on both standard Windows 11 and proxy tray hosts (such as Muelle,
    /// via <see cref="NotifyIconSnapshotSync"/>).
    /// </summary>
    public static TrayIconStyleKind ResolveEffectiveStyle(TrayIconStyleKind configuredStyle, bool isRestrictedTrayHost) =>
        configuredStyle;

    public static TrayIconState ComputeState(
        IEnumerable<DeviceInfo> devices,
        AppSettings settings,
        bool? isLightTaskbarOverride = null,
        bool isRestrictedTrayHost = false)
    {
        var style = ResolveEffectiveStyle(ParseStyle(settings.TrayIconStyle), isRestrictedTrayHost);
        bool isLightTaskbar = isLightTaskbarOverride ?? ThemeManager.IsSystemTaskbarLightTheme;

        if (!settings.DynamicTrayIconEnabled)
        {
            return new TrayIconState(
                DynamicEnabled: false,
                FillBucket: null,
                Tier: TrayIconAlertTier.Default,
                AnyCharging: false,
                Style: style,
                IsLightTaskbar: isLightTaskbar);
        }

        int? lowestDischarging = null;
        int? lowestAny = null;
        bool anyCharging = false;

        foreach (var d in devices)
        {
            if (!d.IsConnectedOrCharging) continue;
            if (d.IsChargingState) anyCharging = true;
            if (!d.HasBatteryReading || !d.BatteryPercent.HasValue) continue;

            int pct = Math.Clamp(d.BatteryPercent.Value, 0, 100);
            if (!lowestAny.HasValue || pct < lowestAny.Value)
            {
                lowestAny = pct;
            }

            if (!d.IsChargingState && (!lowestDischarging.HasValue || pct < lowestDischarging.Value))
            {
                lowestDischarging = pct;
            }
        }

        if (!lowestAny.HasValue)
        {
            return new TrayIconState(
                DynamicEnabled: false,
                FillBucket: null,
                Tier: TrayIconAlertTier.Default,
                AnyCharging: false,
                Style: style,
                IsLightTaskbar: isLightTaskbar);
        }

        int representativePct = lowestDischarging ?? lowestAny.Value;
        TrayIconAlertTier tier;
        if (lowestDischarging.HasValue && lowestDischarging.Value < settings.CriticalThresholdPercent)
        {
            tier = TrayIconAlertTier.Critical;
        }
        else if (lowestDischarging.HasValue && lowestDischarging.Value < settings.GentleThresholdPercent)
        {
            tier = TrayIconAlertTier.Low;
        }
        else
        {
            tier = TrayIconAlertTier.Normal;
        }

        // Quantize fill into 5% buckets (21 steps) so minor 1-2% fluctuations don't churn GDI icons unnecessarily
        int bucket = representativePct <= 5 ? 5 : (int)Math.Round(representativePct / 5.0) * 5;
        bucket = Math.Clamp(bucket, 5, 100);

        return new TrayIconState(
            DynamicEnabled: true,
            FillBucket: bucket,
            Tier: tier,
            AnyCharging: anyCharging,
            Style: style,
            IsLightTaskbar: isLightTaskbar);
    }

    public static (Icon icon, IntPtr handle) RenderIcon(TrayIconState state)
    {
        if (state.Style == TrayIconStyleKind.ClassicRainbow)
        {
            if (!state.DynamicEnabled || !state.FillBucket.HasValue || state.Tier == TrayIconAlertTier.Default)
                return CreateStaticAppIcon(TrayIconStyleKind.ClassicRainbow, state.IsLightTaskbar);

            return RenderClassicRainbowIcon(state.FillBucket.Value, state.Tier, state.AnyCharging);
        }

        int fillPct = (state.DynamicEnabled && state.FillBucket.HasValue) ? state.FillBucket.Value : 100;
        var effectiveTier = (state.DynamicEnabled && state.FillBucket.HasValue)
            ? state.Tier
            : TrayIconAlertTier.Normal;
        bool charging = state.DynamicEnabled && state.AnyCharging;

        return state.Style switch
        {
            TrayIconStyleKind.FluentSpectrum => RenderFluentSpectrumIcon(fillPct, effectiveTier, charging, state.IsLightTaskbar),
            TrayIconStyleKind.MonochromeCells => RenderMonochromeCellsIcon(fillPct, effectiveTier, charging, state.IsLightTaskbar),
            _ => RenderRetroCellsIcon(fillPct, effectiveTier, charging, state.IsLightTaskbar)
        };
    }

    public static (Icon icon, IntPtr handle) CreateStaticAppIcon(
        TrayIconStyleKind style = TrayIconStyleKind.ClassicRainbow,
        bool isLightTaskbar = false)
    {
        if (style == TrayIconStyleKind.MonochromeCells)
            return RenderMonochromeCellsIcon(100, TrayIconAlertTier.Normal, anyCharging: false, isLightTaskbar);
        if (style == TrayIconStyleKind.FluentSpectrum)
            return RenderFluentSpectrumIcon(100, TrayIconAlertTier.Normal, anyCharging: false, isLightTaskbar);
        if (style == TrayIconStyleKind.RetroCells)
            return RenderRetroCellsIcon(100, TrayIconAlertTier.Normal, anyCharging: false, isLightTaskbar);

        try
        {
            var res = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/ShowAllBatteries;component/Assets/app_icon.ico", UriKind.Absolute));
            if (res?.Stream != null)
            {
                using (res.Stream)
                {
                    return (new Icon(res.Stream, new Size(32, 32)), IntPtr.Zero);
                }
            }
        }
        catch
        {
            // Fall back to bitmap-backed tray icon
        }

        return RenderClassicRainbowIcon(80, TrayIconAlertTier.Normal, anyCharging: false);
    }

    /// <summary>
    /// Renders a 32x32 PNG byte array matching <paramref name="state"/> for synchronizing Windows 11's
    /// <c>NotifyIconSettings\...\IconSnapshot</c> cache in proxy tray hosts such as Muelle.
    /// </summary>
    public static byte[] RenderPngBytes(TrayIconState state)
    {
        using var bmp = RenderStateBitmap(state);
        using var ms = new MemoryStream(1024);
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    private static Bitmap RenderStateBitmap(TrayIconState state)
    {
        if (state.Style == TrayIconStyleKind.ClassicRainbow && (!state.DynamicEnabled || !state.FillBucket.HasValue))
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                ConfigureGraphics(g);
                var baseIcon = CachedBaseIcon.Value;
                if (baseIcon != null)
                {
                    g.DrawImage(baseIcon, new RectangleF(0, 0, 32, 32));
                }
                else
                {
                    DrawClassicRainbow(g, 80, TrayIconAlertTier.Normal, anyCharging: false);
                }
            }
            return bmp;
        }

        int fillPct = state.DynamicEnabled && state.FillBucket.HasValue
            ? Math.Clamp(state.FillBucket.Value, 5, 100)
            : 100;
        var tier = state.DynamicEnabled && state.FillBucket.HasValue ? state.Tier : TrayIconAlertTier.Normal;
        bool charging = state.DynamicEnabled && state.AnyCharging;

        return RenderPreviewBitmap(state.Style, fillPct, tier, charging, state.IsLightTaskbar);
    }

    /// <summary>
    /// Renders a 32x32 GDI bitmap of any style/state (used both for live tray HICON creation
    /// and for exact pixel-matched visual verification / tests).
    /// </summary>
    internal static Bitmap RenderPreviewBitmap(
        TrayIconStyleKind style,
        int fillPercent,
        TrayIconAlertTier tier,
        bool anyCharging,
        bool isLightTaskbar)
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            ConfigureGraphics(g);
            switch (style)
            {
                case TrayIconStyleKind.FluentSpectrum:
                    DrawFluentSpectrum(g, fillPercent, tier, anyCharging, isLightTaskbar);
                    break;
                case TrayIconStyleKind.MonochromeCells:
                    DrawMonochromeCells(g, fillPercent, tier, anyCharging, isLightTaskbar);
                    break;
                case TrayIconStyleKind.ClassicRainbow:
                    DrawClassicRainbow(g, fillPercent, tier, anyCharging);
                    break;
                default:
                    DrawRetroCells(g, fillPercent, tier, anyCharging, isLightTaskbar);
                    break;
            }
        }
        return bmp;
    }

    private static (Icon icon, IntPtr handle) RenderRetroCellsIcon(int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        using var bmp = RenderPreviewBitmap(TrayIconStyleKind.RetroCells, fillPercent, tier, anyCharging, isLightTaskbar);
        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static (Icon icon, IntPtr handle) RenderFluentSpectrumIcon(int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        using var bmp = RenderPreviewBitmap(TrayIconStyleKind.FluentSpectrum, fillPercent, tier, anyCharging, isLightTaskbar);
        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static (Icon icon, IntPtr handle) RenderMonochromeCellsIcon(int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        using var bmp = RenderPreviewBitmap(TrayIconStyleKind.MonochromeCells, fillPercent, tier, anyCharging, isLightTaskbar);
        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static (Icon icon, IntPtr handle) RenderClassicRainbowIcon(int fillPercent, TrayIconAlertTier tier, bool anyCharging)
    {
        using var bmp = RenderPreviewBitmap(TrayIconStyleKind.ClassicRainbow, fillPercent, tier, anyCharging, isLightTaskbar: false);
        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    /// <summary>
    /// macOS-style monochrome variant of 2A-1 ("Retro Cells"): crisp single-color shell,
    /// terminal nub, and 4 vertical cells. Supports both static (100% 4-bar) and live dynamic
    /// fill + charging bolt + subtle Low/Critical dot while staying pure monochrome at normal levels.
    /// Automatically adapts between Dark (white) and Light (charcoal) menu bars / taskbars.
    /// </summary>
    private static void DrawMonochromeCells(Graphics g, int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        Color ink = isLightTaskbar ? Color.FromArgb(0x18, 0x1A, 0x1F) : Color.White;
        Color cutout = isLightTaskbar ? Color.FromArgb(0xEB, 0xF0, 0xF7) : Color.FromArgb(0x1C, 0x1E, 0x26);
        Color emptyCell = isLightTaskbar
            ? Color.FromArgb(30, 0x18, 0x1A, 0x1F)
            : Color.FromArgb(34, 255, 255, 255);

        const float shellX = 1.5f;
        const float shellY = 9.2f;
        const float shellW = 25.4f;
        const float shellH = 13.6f;
        const float shellR = 3.2f;

        float[] xs = { 3.8f, 9.5f, 15.2f, 20.9f };
        const float cellY = 11.4f;
        const float cellW = 3.6f;
        const float cellH = 9.2f;

        int clampedPct = Math.Clamp(fillPercent, 0, 100);
        if (anyCharging)
        {
            // While charging, use a clean dimmed continuous level fill behind the tall white bolt
            // so buried middle bar corners never leave tiny 1px specks around the bolt cutout.
            Color chargingFill = Color.FromArgb(isLightTaskbar ? 118 : 115, ink);
            const float innerX = 3.6f;
            const float innerY = 11.3f;
            const float innerMaxW = 21.0f;
            const float innerH = 9.4f;
            float fillW = Math.Max(2.6f, innerMaxW * Math.Clamp(clampedPct, 5, 100) / 100f);

            using (var trackPath = CreateRoundedRect(innerX, innerY, innerMaxW, innerH, 1.5f))
            using (var trackBrush = new SolidBrush(emptyCell))
            {
                g.FillPath(trackBrush, trackPath);
            }

            using (var fillPath = CreateRoundedRect(innerX, innerY, fillW, innerH, 1.5f))
            using (var fillBrush = new SolidBrush(chargingFill))
            {
                g.FillPath(fillBrush, fillPath);
            }
        }
        else
        {
            for (int i = 0; i < 4; i++)
            {
                float cellStart = i * 25f;
                float cellFrac = Math.Clamp((clampedPct - cellStart) / 25f, 0f, 1f);
                bool filled = cellFrac >= 0.35f || (i == 0 && clampedPct > 0);

                using var cellPath = CreateRoundedRect(xs[i], cellY, cellW, cellH, 0.9f);
                using var cellBrush = new SolidBrush(filled ? ink : emptyCell);
                g.FillPath(cellBrush, cellPath);
            }
        }

        using (var shellPath = CreateRoundedRect(shellX, shellY, shellW, shellH, shellR))
        using (var shellPen = new Pen(ink, 1.55f))
        {
            g.DrawPath(shellPen, shellPath);
        }

        using (var nubPath = CreateRoundedRect(28.1f, 13.2f, 2.0f, 5.6f, 1.0f))
        using (var nubBrush = new SolidBrush(ink))
        {
            g.FillPath(nubBrush, nubPath);
        }

        if (anyCharging)
        {
            DrawChargingBolt(g, ink, cutout, centerY: 16.0f);
        }

        if (!anyCharging && tier is TrayIconAlertTier.Low or TrayIconAlertTier.Critical)
        {
            DrawAlertDot(g, tier == TrayIconAlertTier.Critical ? CriticalRed : LowAmber, cutout, cx: 26.6f, cy: 8.2f);
        }
    }

    /// <summary>
    /// Option 2A-1 ("Retro Cells — Slim Open Cells"): Sleek 13.6px transparent horizontal housing
    /// with Segoe Fluent 1 epx single stroke and 4 wide-gap (2.1px) 1980s Google rainbow vertical bars
    /// engineered to stay individually crisp even on a Small 16px Windows taskbar.
    /// </summary>
    private static void DrawRetroCells(Graphics g, int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        Color shell = isLightTaskbar ? Color.FromArgb(0x18, 0x1A, 0x1F) : Color.White;
        Color cutout = isLightTaskbar ? Color.FromArgb(0xEB, 0xF0, 0xF7) : Color.FromArgb(0x1C, 0x1E, 0x26);
        Color emptyCell = isLightTaskbar
            ? Color.FromArgb(28, 0x18, 0x1A, 0x1F)
            : Color.FromArgb(30, 255, 255, 255);

        const float shellX = 1.5f;
        const float shellY = 9.2f;
        const float shellW = 25.4f;
        const float shellH = 13.6f;
        const float shellR = 3.2f;

        // 4 crisp wide-gap 1980s Google rainbow vertical bars (3.6px wide + 2.1px clear gaps = >=1px gap at 16px)
        Color[] palette = { GoogleGreen, GoogleBlue, GoogleYellow, GoogleRed };
        float[] xs = { 3.8f, 9.5f, 15.2f, 20.9f };
        const float cellY = 11.4f;
        const float cellW = 3.6f;
        const float cellH = 9.2f;

        int clampedPct = Math.Clamp(fillPercent, 0, 100);
        for (int i = 0; i < 4; i++)
        {
            float x = xs[i];
            float frac = Math.Clamp((clampedPct - (i * 25f)) / 25f, 0f, 1f);

            using (var emptyPath = CreateRoundedRect(x, cellY, cellW, cellH, 0.9f))
            using (var emptyBrush = new SolidBrush(emptyCell))
            {
                g.FillPath(emptyBrush, emptyPath);
            }

            if (frac > 0f)
            {
                Color cellColor = tier switch
                {
                    TrayIconAlertTier.Critical => CriticalRed,
                    TrayIconAlertTier.Low => LowAmber,
                    _ => palette[i]
                };

                float w = frac >= 0.7f ? cellW : Math.Max(2.0f, cellW * frac);
                using var fillPath = CreateRoundedRect(x, cellY, w, cellH, 0.9f);
                using var fillBrush = new SolidBrush(cellColor);
                g.FillPath(fillBrush, fillPath);
            }
        }

        // Thin 1 epx Segoe Fluent monochrome shell (transparent interior) + sleek right terminal nub
        using (var shellPath = CreateRoundedRect(shellX, shellY, shellW, shellH, shellR))
        using (var shellPen = new Pen(shell, 1.5f))
        {
            g.DrawPath(shellPen, shellPath);
        }

        using (var nubPath = CreateRoundedRect(28.1f, 13.2f, 2.0f, 5.6f, 1.0f))
        using (var nubBrush = new SolidBrush(shell))
        {
            g.FillPath(nubBrush, nubPath);
        }

        if (anyCharging)
        {
            DrawChargingBolt(g, shell, cutout, centerY: 16.0f);
        }

        if (!anyCharging && tier is TrayIconAlertTier.Low or TrayIconAlertTier.Critical)
        {
            DrawAlertDot(g, tier == TrayIconAlertTier.Critical ? CriticalRed : LowAmber, cutout, cx: 26.6f, cy: 8.2f);
        }
    }

    /// <summary>
    /// Option 1 ("Fluent Spectrum"): Windows 11 2025 horizontal pill-rounded battery with
    /// Segoe Fluent 1 epx single stroke and smooth 4-color Google rainbow live fill.
    /// </summary>
    private static void DrawFluentSpectrum(Graphics g, int fillPercent, TrayIconAlertTier tier, bool anyCharging, bool isLightTaskbar)
    {
        Color shell = isLightTaskbar ? Color.FromArgb(0x18, 0x1A, 0x1F) : Color.White;
        Color cutout = isLightTaskbar ? Color.FromArgb(0xEB, 0xF0, 0xF7) : Color.FromArgb(0x1C, 0x1E, 0x26);
        Color trackBg = isLightTaskbar ? Color.FromArgb(24, 0x18, 0x1A, 0x1F) : Color.FromArgb(28, 255, 255, 255);

        const float shellX = 1.8f;
        const float shellY = 8.0f;
        const float shellW = 24.4f;
        const float shellH = 16.0f;
        const float shellR = 4.2f;

        // Subtle interior capsule track
        using (var trackPath = CreateRoundedRect(shellX, shellY, shellW, shellH, shellR))
        using (var trackBrush = new SolidBrush(trackBg))
        {
            g.FillPath(trackBrush, trackPath);
        }

        // Smooth full-span Google rainbow gradient clipped to live percentage
        const float innerX = 3.9f;
        const float innerY = 10.1f;
        const float innerMaxW = 20.2f;
        const float innerH = 11.8f;
        float fillW = Math.Max(2.6f, innerMaxW * Math.Clamp(fillPercent, 5, 100) / 100f);

        using (var fillClipPath = CreateRoundedRect(innerX, innerY, fillW, innerH, 2.2f))
        {
            if (tier is TrayIconAlertTier.Critical or TrayIconAlertTier.Low)
            {
                using var solid = new SolidBrush(tier == TrayIconAlertTier.Critical ? CriticalRed : LowAmber);
                g.FillPath(solid, fillClipPath);
            }
            else
            {
                using var fullGrad = new LinearGradientBrush(
                    new PointF(innerX, innerY),
                    new PointF(innerX + innerMaxW, innerY),
                    GoogleGreen,
                    GoogleRed);
                fullGrad.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { GoogleGreen, GoogleBlue, GoogleYellow, GoogleRed },
                    Positions = new[] { 0.0f, 0.38f, 0.72f, 1.0f }
                };
                g.FillPath(fullGrad, fillClipPath);
            }
        }

        // Thin 1 epx Segoe Fluent monochrome shell + clean rounded right nub
        using (var shellPath = CreateRoundedRect(shellX, shellY, shellW, shellH, shellR))
        using (var shellPen = new Pen(shell, FluentStrokeWidth))
        {
            g.DrawPath(shellPen, shellPath);
        }

        using (var nubPath = CreateRoundedRect(27.5f, 12.6f, 2.2f, 6.8f, 1.1f))
        using (var nubBrush = new SolidBrush(shell))
        {
            g.FillPath(nubBrush, nubPath);
        }

        if (anyCharging)
        {
            DrawChargingBolt(g, shell, cutout, centerY: 16.0f);
        }

        if (!anyCharging && tier is TrayIconAlertTier.Low or TrayIconAlertTier.Critical)
        {
            DrawAlertDot(g, tier == TrayIconAlertTier.Critical ? CriticalRed : LowAmber, cutout, cx: 26.4f, cy: 7.4f);
        }
    }

    /// <summary>
    /// Original Google Rainbow battery icon with sleek live progress bar underneath + Low/Critical dot.
    /// </summary>
    private static void DrawClassicRainbow(Graphics g, int fillPercent, TrayIconAlertTier tier, bool anyCharging)
    {
        Color barColor = tier switch
        {
            TrayIconAlertTier.Critical => CriticalRed,
            TrayIconAlertTier.Low => LowAmber,
            _ => ClassicGreen
        };

        var baseIcon = CachedBaseIcon.Value;
        if (baseIcon != null)
        {
            g.DrawImage(baseIcon, new RectangleF(0.5f, -2.5f, 31f, 31f));

            const float barX = 2.5f;
            const float barY = 25.5f;
            const float barW = 27f;
            const float barH = 4.5f;

            using (var trackPath = CreateRoundedRect(barX, barY, barW, barH, 2.2f))
            using (var trackBg = new SolidBrush(Color.FromArgb(225, 22, 26, 34)))
            using (var trackRim = new Pen(Color.FromArgb(140, 226, 232, 240), 0.7f))
            {
                g.FillPath(trackBg, trackPath);
                g.DrawPath(trackRim, trackPath);
            }

            float innerW = barW - 2f;
            float fillW = Math.Max(3.2f, innerW * Math.Clamp(fillPercent, 5, 100) / 100f);
            using (var fillPath = CreateRoundedRect(barX + 1f, barY + 1f, fillW, barH - 2f, 1.3f))
            using (var fillBrush = new SolidBrush(barColor))
            {
                g.FillPath(fillBrush, fillPath);
            }
        }
        else
        {
            DrawFluentSpectrum(g, fillPercent, tier, anyCharging, isLightTaskbar: false);
            return;
        }

        if (tier is TrayIconAlertTier.Low or TrayIconAlertTier.Critical)
        {
            DrawAlertDot(g, barColor, Color.FromArgb(240, 18, 21, 28), cx: 25.8f, cy: 6.2f);
        }
    }

    /// <summary>
    /// Draws a bold, tall macOS/Fluent-style charging lightning bolt centered on the battery body.
    /// Uses a true transparent cutout (CompositingMode.SourceCopy) so the bolt never collides with
    /// underlying battery bars or leaves a mismatched opaque halo on Dark, Light, Acrylic, or Muelle bars.
    /// </summary>
    private static void DrawChargingBolt(Graphics g, Color fill, Color outline, float centerY)
    {
        float dy = centerY - 16.0f;
        var bolt = new PointF[]
        {
            new(16.2f, 4.6f + dy),   // crisp top peak extending cleanly above shell
            new(9.2f,  16.8f + dy),  // bold left shoulder
            new(13.8f, 16.8f + dy),  // clean center step
            new(12.2f, 27.4f + dy),  // crisp bottom tip extending cleanly below shell
            new(19.2f, 14.8f + dy),  // bold right shoulder
            new(14.6f, 14.8f + dy)   // clean center step
        };

        // Punch a crisp true-transparent moat through underlying bars & shell borders
        var prevMode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var clearPen = new Pen(Color.Transparent, 3.3f) { LineJoin = LineJoin.Round })
        using (var clearBrush = new SolidBrush(Color.Transparent))
        {
            g.DrawPolygon(clearPen, bolt);
            g.FillPolygon(clearBrush, bolt);
        }

        // Paint razor-sharp solid bolt on top
        g.CompositingMode = CompositingMode.SourceOver;
        using (var boltFill = new SolidBrush(fill))
        {
            g.FillPolygon(boltFill, bolt);
        }
        g.CompositingMode = prevMode;
    }

    private static void DrawAlertDot(Graphics g, Color dotColor, Color haloColor, float cx, float cy)
    {
        const float outerR = 4.3f;
        const float innerR = 2.9f;

        // Punch a true-transparent cutout ring so the dot floats cleanly over any taskbar/Muelle color
        var prevMode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var clearBrush = new SolidBrush(Color.Transparent))
        {
            g.FillEllipse(clearBrush, cx - outerR, cy - outerR, outerR * 2f, outerR * 2f);
        }

        g.CompositingMode = CompositingMode.SourceOver;
        using (var dotBrush = new SolidBrush(dotColor))
        {
            g.FillEllipse(dotBrush, cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
        }
        g.CompositingMode = prevMode;
    }

    private static void ConfigureGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(Color.Transparent);
    }

    private static Bitmap? LoadBaseAppIconBitmap()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/ShowAllBatteries;component/Assets/app_icon.png", UriKind.Absolute));
            if (res?.Stream != null)
            {
                using (res.Stream)
                using (var loaded = new Bitmap(res.Stream))
                {
                    return new Bitmap(loaded);
                }
            }
        }
        catch
        {
            // Fallback below (e.g. if called before WPF Application is initialized)
        }

        try
        {
            string diskPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon.png");
            if (File.Exists(diskPath))
            {
                using var loaded = new Bitmap(diskPath);
                return new Bitmap(loaded);
            }
        }
        catch
        {
            // Ignore fallback failure
        }

        return null;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float width, float height, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(width, height));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
