using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;

namespace ShowAllBatteries.Converters;

/// <summary>
/// Converts (IconKey, IsInactive, IsChargingState) into a crisp full-color BitmapSource following
/// the locked-in artwork perspective standard:
/// <list type="bullet">
/// <item>Dashboard (in use / not charging): straight-on / top-down (<see cref="DeviceArtworkPose.Standard"/>).</item>
/// <item>Charging (dashboard or detail view): three-quarter charging pose (<see cref="DeviceArtworkPose.Charging"/>).</item>
/// <item>Device Details hero stage when not charging (<c>ConverterParameter="ThreeQuarter"</c> or <c>"Detail"</c>): three-quarter detail hero pose (<see cref="DeviceArtworkPose.Detail"/>, falling back to <see cref="DeviceArtworkPose.Charging"/>).</item>
/// </list>
/// Produces a desaturated grayscale BitmapSource when Inactive.
/// </summary>
public sealed class DeviceImageMultiConverter : IMultiValueConverter
{
    private static readonly Dictionary<string, BitmapSource> ColorCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, BitmapSource> GrayCache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not string iconKey) return null;
        bool isInactive = values[1] is bool b && b;
        bool isCharging = values.Length >= 3 && values[2] is bool c && c;
        bool isDetailView = parameter is string p
            && (p.Equals("ThreeQuarter", StringComparison.OrdinalIgnoreCase)
                || p.Equals("Detail", StringComparison.OrdinalIgnoreCase));

        DeviceArtworkPose pose = (isCharging && !isInactive)
            ? DeviceArtworkPose.Charging
            : (isDetailView ? DeviceArtworkPose.Detail : DeviceArtworkPose.Standard);

        return ResolveBitmap(iconKey, isInactive, pose);
    }

    public static BitmapSource? ResolveBitmap(string iconKey, bool isInactive, bool useThreeQuarter) =>
        ResolveBitmap(iconKey, isInactive, useThreeQuarter ? DeviceArtworkPose.Charging : DeviceArtworkPose.Standard);

    public static BitmapSource? ResolveBitmap(string iconKey, bool isInactive, DeviceArtworkPose pose)
    {
        string? sourceStr = DeviceIconResolver.GetImageSourceUri(iconKey, pose);
        if (sourceStr == null) return null;

        BitmapSource? colorBmp = (sourceStr.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) && DeviceIconResolver.IsWebpUnsupported)
            ? null
            : TryLoadColorBitmap(sourceStr);
        if (colorBmp == null)
        {
            if (sourceStr.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            {
                if (ColorCache.TryGetValue(sourceStr, out var cachedWebp))
                {
                    colorBmp = cachedWebp;
                }
                else
                {
                    // PC lacks the optional Windows WebP WIC codec: decode in-memory via libwebp immediately
                    // and persist a cached local PNG asynchronously so EVERY manufacturer colorway asset renders fast!
                    DeviceIconResolver.MarkWebpUnsupported();
                    colorBmp = DeviceArtworkCache.DecodeWebpToBitmapAndCacheAsync(sourceStr);
                    if (colorBmp != null)
                    {
                        ColorCache[sourceStr] = colorBmp;
                    }
                }
            }

            // Final safety fallback to embedded PNG if external file is unreadable
            if (colorBmp == null)
            {
                string? fallbackUri = DeviceIconResolver.GetBundledFallbackUri(iconKey, pose);
                if (!string.IsNullOrEmpty(fallbackUri) && !fallbackUri.Equals(sourceStr, StringComparison.OrdinalIgnoreCase))
                {
                    colorBmp = TryLoadColorBitmap(fallbackUri);
                    if (colorBmp != null)
                    {
                        ColorCache[sourceStr] = colorBmp;
                    }
                }
            }
        }

        if (colorBmp == null) return null;
        if (!isInactive) return colorBmp;

        if (!GrayCache.TryGetValue(sourceStr, out var grayBmp))
        {
            grayBmp = CreateDesaturatedTransparentBitmap(colorBmp);
            GrayCache[sourceStr] = grayBmp;
        }

        return grayBmp;
    }

    private static BitmapSource? TryLoadColorBitmap(string sourceStr)
    {
        if (ColorCache.TryGetValue(sourceStr, out var cached))
            return cached;

        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(sourceStr, UriKind.Absolute);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelHeight = 240;
            bi.EndInit();
            bi.Freeze();
            ColorCache[sourceStr] = bi;
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource CreateDesaturatedTransparentBitmap(BitmapSource source)
    {
        bool isPremultiplied = source.Format == PixelFormats.Pbgra32;
        BitmapSource workingSource = (isPremultiplied || source.Format == PixelFormats.Bgra32)
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        PixelFormat targetFormat = isPremultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32;
        int w = workingSource.PixelWidth;
        int h = workingSource.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[h * stride];
        workingSource.CopyPixels(pixels, stride, 0);

        if (isPremultiplied)
        {
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int a = pixels[i + 3];
                if (a == 0) continue; // Skip fully transparent background (~65% of pixels)

                int b = pixels[i];
                int g = pixels[i + 1];
                int r = pixels[i + 2];
                // Fast integer luminance directly in premultiplied Pbgra32 space (avoids FormatConvertedBitmap)
                int luma = (77 * r + 150 * g + 29 * b) >> 8;
                int gray = ((luma * 218) >> 8) + ((24 * a) >> 8);
                if (gray > a) gray = a;
                int blue = gray + ((5 * a) >> 8);
                if (blue > a) blue = a;
                pixels[i] = (byte)blue;
                pixels[i + 1] = (byte)gray;
                pixels[i + 2] = (byte)gray;
            }
        }
        else
        {
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;

                int b = pixels[i];
                int g = pixels[i + 1];
                int r = pixels[i + 2];
                int luma = (77 * r + 150 * g + 29 * b) >> 8;
                int gray = ((luma * 218) >> 8) + 24;
                if (gray > 255) gray = 255;
                pixels[i] = (byte)(gray > 250 ? 255 : gray + 5);
                pixels[i + 1] = (byte)gray;
                pixels[i + 2] = (byte)gray;
            }
        }

        var wb = BitmapSource.Create(w, h, source.DpiX, source.DpiY, targetFormat, null, pixels, stride);
        wb.Freeze();
        return wb;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasValue = value is string s ? !string.IsNullOrWhiteSpace(s) : value != null;
        if (Invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

internal static class FrozenBrushes
{
    public static SolidColorBrush Create(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class DeviceStateBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ConnectedDark = FrozenBrushes.Create(0xA0, 0xAA, 0xBF);
    private static readonly SolidColorBrush ChargingDark = FrozenBrushes.Create(0x5E, 0xEA, 0xD4);
    private static readonly SolidColorBrush InactiveDark = FrozenBrushes.Create(0x78, 0x82, 0x96);

    private static readonly SolidColorBrush ConnectedLight = FrozenBrushes.Create(0x57, 0x60, 0x71);
    private static readonly SolidColorBrush ChargingLight = FrozenBrushes.Create(0x0B, 0x87, 0x62);
    private static readonly SolidColorBrush InactiveLight = FrozenBrushes.Create(0x86, 0x90, 0xA2);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool light = ThemeManager.IsLightTheme;
        if (value is DeviceConnectionState state)
        {
            return state switch
            {
                DeviceConnectionState.Charging => light ? ChargingLight : ChargingDark,
                DeviceConnectionState.Inactive => light ? InactiveLight : InactiveDark,
                _ => light ? ConnectedLight : ConnectedDark
            };
        }
        return light ? ConnectedLight : ConnectedDark;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DeviceDotBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ConnectedDot = FrozenBrushes.Create(0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush ChargingDotDark = FrozenBrushes.Create(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush ChargingDotLight = FrozenBrushes.Create(0x0F, 0x9D, 0x71);
    private static readonly SolidColorBrush InactiveDotDark = FrozenBrushes.Create(0x52, 0x59, 0x69);
    private static readonly SolidColorBrush InactiveDotLight = FrozenBrushes.Create(0x9A, 0xA4, 0xB5);

    public static SolidColorBrush ResolveBrush(DeviceConnectionState state)
    {
        bool light = ThemeManager.IsLightTheme;
        return state switch
        {
            DeviceConnectionState.Charging => light ? ChargingDotLight : ChargingDotDark,
            DeviceConnectionState.Inactive => light ? InactiveDotLight : InactiveDotDark,
            _ => ConnectedDot
        };
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DeviceConnectionState state)
        {
            return ResolveBrush(state);
        }
        return ResolveBrush(DeviceConnectionState.Inactive);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodDark = FrozenBrushes.Create(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush FairDark = FrozenBrushes.Create(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush PoorDark = FrozenBrushes.Create(0xF8, 0x71, 0x71);
    private static readonly SolidColorBrush UnavailableDark = FrozenBrushes.Create(0x88, 0x93, 0xA8);

    private static readonly SolidColorBrush GoodLight = FrozenBrushes.Create(0x0F, 0x7B, 0x58);
    private static readonly SolidColorBrush FairLight = FrozenBrushes.Create(0xC2, 0x6A, 0x00);
    private static readonly SolidColorBrush PoorLight = FrozenBrushes.Create(0xC4, 0x2B, 0x1C);
    private static readonly SolidColorBrush UnavailableLight = FrozenBrushes.Create(0x64, 0x6E, 0x80);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool light = ThemeManager.IsLightTheme;
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => light ? GoodLight : GoodDark,
                BatteryHealthLevel.Fair => light ? FairLight : FairDark,
                BatteryHealthLevel.Poor => light ? PoorLight : PoorDark,
                _ => light ? UnavailableLight : UnavailableDark
            };
        }
        return light ? UnavailableLight : UnavailableDark;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBadgeBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodDark = FrozenBrushes.Create(0x14, 0x2F, 0x27);
    private static readonly SolidColorBrush FairDark = FrozenBrushes.Create(0x30, 0x24, 0x13);
    private static readonly SolidColorBrush PoorDark = FrozenBrushes.Create(0x33, 0x19, 0x1D);
    private static readonly SolidColorBrush UnavailableDark = FrozenBrushes.Create(0x1E, 0x22, 0x2B);

    private static readonly SolidColorBrush GoodLight = FrozenBrushes.Create(0xE7, 0xF7, 0xF0);
    private static readonly SolidColorBrush FairLight = FrozenBrushes.Create(0xFF, 0xF5, 0xE5);
    private static readonly SolidColorBrush PoorLight = FrozenBrushes.Create(0xFD, 0xEC, 0xEE);
    private static readonly SolidColorBrush UnavailableLight = FrozenBrushes.Create(0xF1, 0xF4, 0xF8);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool light = ThemeManager.IsLightTheme;
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => light ? GoodLight : GoodDark,
                BatteryHealthLevel.Fair => light ? FairLight : FairDark,
                BatteryHealthLevel.Poor => light ? PoorLight : PoorDark,
                _ => light ? UnavailableLight : UnavailableDark
            };
        }
        return light ? UnavailableLight : UnavailableDark;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBadgeBorderConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodDark = FrozenBrushes.Create(0x24, 0x63, 0x4E);
    private static readonly SolidColorBrush FairDark = FrozenBrushes.Create(0x6B, 0x4B, 0x19);
    private static readonly SolidColorBrush PoorDark = FrozenBrushes.Create(0x6E, 0x28, 0x30);
    private static readonly SolidColorBrush UnavailableDark = FrozenBrushes.Create(0x31, 0x37, 0x45);

    private static readonly SolidColorBrush GoodLight = FrozenBrushes.Create(0x8E, 0xD6, 0xBC);
    private static readonly SolidColorBrush FairLight = FrozenBrushes.Create(0xF0, 0xC4, 0x78);
    private static readonly SolidColorBrush PoorLight = FrozenBrushes.Create(0xF2, 0xA9, 0xAF);
    private static readonly SolidColorBrush UnavailableLight = FrozenBrushes.Create(0xD5, 0xDC, 0xE6);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool light = ThemeManager.IsLightTheme;
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => light ? GoodLight : GoodDark,
                BatteryHealthLevel.Fair => light ? FairLight : FairDark,
                BatteryHealthLevel.Poor => light ? PoorLight : PoorDark,
                _ => light ? UnavailableLight : UnavailableDark
            };
        }
        return light ? UnavailableLight : UnavailableDark;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PercentToWidthMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2) return 0.0;
        if (values[0] is not int pct) return 0.0;
        if (values[1] is not double trackWidth || double.IsNaN(trackWidth) || trackWidth <= 0) return 0.0;

        int clamped = Math.Clamp(pct, 0, 100);
        if (clamped == 0) return 0.0;
        return Math.Max(4.0, trackWidth * clamped / 100.0);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
