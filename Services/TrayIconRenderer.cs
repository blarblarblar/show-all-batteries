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

public readonly record struct TrayIconState(
    bool DynamicEnabled,
    int? FillBucket,
    TrayIconAlertTier Tier,
    bool AnyCharging)
{
    public static TrayIconState StaticDefault => new(false, null, TrayIconAlertTier.Default, false);
}

/// <summary>
/// Computes and renders a crisp, high-DPI system tray icon built on the app's Google-styled
/// battery mark, adding a sleek live level bar underneath and low/critical warning badge
/// when Dynamic System Tray Icon is enabled.
/// Uses an immutable <see cref="TrayIconState"/> key so steady-state polls perform zero GDI allocations.
/// </summary>
public static class TrayIconRenderer
{
    private static readonly Lazy<Bitmap?> CachedBaseIcon = new(LoadBaseAppIconBitmap);

    public static TrayIconState ComputeState(IEnumerable<DeviceInfo> devices, AppSettings settings)
    {
        if (!settings.DynamicTrayIconEnabled)
        {
            return TrayIconState.StaticDefault;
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
            return TrayIconState.StaticDefault;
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
            AnyCharging: anyCharging);
    }

    public static (Icon icon, IntPtr handle) RenderIcon(TrayIconState state)
    {
        if (!state.DynamicEnabled || !state.FillBucket.HasValue || state.Tier == TrayIconAlertTier.Default)
        {
            return CreateStaticAppIcon();
        }

        return RenderDynamicBatteryIcon(state.FillBucket.Value, state.Tier, state.AnyCharging);
    }

    public static (Icon icon, IntPtr handle) CreateStaticAppIcon()
    {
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
            // Fall back to procedural / bitmap-backed tray icon
        }

        return RenderDynamicBatteryIcon(80, TrayIconAlertTier.Normal, anyCharging: false);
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
                    // Clone into an independent 32bpp ARGB bitmap so the resource stream can close cleanly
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

    private static (Icon icon, IntPtr handle) RenderDynamicBatteryIcon(int fillPercent, TrayIconAlertTier tier, bool anyCharging)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            Color barColor = tier switch
            {
                TrayIconAlertTier.Critical => Color.FromArgb(0xEF, 0x44, 0x44),
                TrayIconAlertTier.Low => Color.FromArgb(0xF5, 0xA6, 0x23),
                _ => Color.FromArgb(0x34, 0xD3, 0x99)
            };

            var baseIcon = CachedBaseIcon.Value;
            if (baseIcon != null)
            {
                // Draw the vibrant Google-styled battery icon cleanly in the upper-center of the 32x32 tray slot
                // (app_icon.png is a square canvas with the horizontal battery centered vertically;
                // shifting slightly up by 2.5px gives balanced room for the sleek live level bar underneath)
                g.DrawImage(baseIcon, new RectangleF(0.5f, -2.5f, 31f, 31f));

                // Sleek live battery meter bar tucked neatly below the Google battery silhouette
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
                // Procedural fallback if embedded resource is unavailable
                DrawProceduralBatteryFallback(g, fillPercent, tier, barColor, anyCharging);
            }

            // Crisp top-right warning badge dot for Low / Critical battery states
            if (tier is TrayIconAlertTier.Low or TrayIconAlertTier.Critical)
            {
                using var haloBrush = new SolidBrush(Color.FromArgb(240, 18, 21, 28));
                g.FillEllipse(haloBrush, 20.0f, 0.5f, 11.5f, 11.5f);

                using var dotBrush = new SolidBrush(barColor);
                g.FillEllipse(dotBrush, 21.8f, 2.3f, 7.9f, 7.9f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static void DrawProceduralBatteryFallback(Graphics g, int fillPercent, TrayIconAlertTier tier, Color fillColor, bool anyCharging)
    {
        Color shellColor = tier switch
        {
            TrayIconAlertTier.Critical => Color.FromArgb(0xFF, 0xB4, 0xB4),
            TrayIconAlertTier.Low => Color.FromArgb(0xFD, 0xE2, 0xB0),
            _ => Color.FromArgb(0xF0, 0xF4, 0xFA)
        };

        using (var bgPath = CreateRoundedRect(2f, 8f, 23f, 16f, 3.5f))
        using (var bgBrush = new SolidBrush(Color.FromArgb(215, 20, 23, 30)))
        {
            g.FillPath(bgBrush, bgPath);
        }

        float fillW = Math.Max(2.5f, 17f * Math.Clamp(fillPercent, 5, 100) / 100f);
        using (var fillPath = CreateRoundedRect(5f, 11f, fillW, 10f, 1.8f))
        using (var fillBrush = new SolidBrush(fillColor))
        {
            g.FillPath(fillBrush, fillPath);
        }

        using (var shellPath = CreateRoundedRect(2f, 8f, 23f, 16f, 3.5f))
        using (var shellPen = new Pen(shellColor, 2.2f))
        {
            g.DrawPath(shellPen, shellPath);
        }

        using (var capPath = CreateRoundedRect(26.5f, 12.2f, 3.2f, 7.6f, 1.2f))
        using (var capBrush = new SolidBrush(shellColor))
        {
            g.FillPath(capBrush, capPath);
        }

        if (anyCharging && tier == TrayIconAlertTier.Normal)
        {
            var bolt = new PointF[]
            {
                new(15.2f, 8.2f),
                new(9.8f, 16.4f),
                new(13.6f, 16.4f),
                new(12.2f, 23.8f),
                new(17.8f, 15.2f),
                new(14.0f, 15.2f)
            };
            using var boltOutline = new Pen(Color.FromArgb(230, 16, 19, 24), 2.4f) { LineJoin = LineJoin.Round };
            using var boltFill = new SolidBrush(Color.White);
            g.DrawPolygon(boltOutline, bolt);
            g.FillPolygon(boltFill, bolt);
        }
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
