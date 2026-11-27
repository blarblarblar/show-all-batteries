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
/// Converts (IconKey, IsInactive, IsChargingState) into a crisp full-color BitmapSource:
/// top-down view when connected, three-quarter view when charging, or a desaturated
/// grayscale BitmapSource when Inactive.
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

        string? sourceStr = DeviceIconResolver.GetImageSourceUri(iconKey, isCharging: isCharging && !isInactive);
        if (sourceStr == null) return null;

        try
        {
            if (!ColorCache.TryGetValue(sourceStr, out var colorBmp))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(sourceStr, UriKind.Absolute);
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelHeight = 240;
                bi.EndInit();
                bi.Freeze();
                colorBmp = bi;
                ColorCache[sourceStr] = colorBmp;
            }

            if (!isInactive) return colorBmp;

            if (!GrayCache.TryGetValue(sourceStr, out var grayBmp))
            {
                grayBmp = CreateDesaturatedTransparentBitmap(colorBmp);
                GrayCache[sourceStr] = grayBmp;
            }

            return grayBmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource CreateDesaturatedTransparentBitmap(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = converted.PixelWidth;
        int h = converted.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[h * stride];
        converted.CopyPixels(pixels, stride, 0);

        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            // Perceptual luminance desaturated + slightly lifted toward cool slate gray
            byte gray = (byte)Math.Clamp((int)(0.299 * r + 0.587 * g + 0.114 * b) * 0.85 + 24, 0, 255);
            pixels[i] = (byte)Math.Min(255, gray + 5); // subtle cool tint
            pixels[i + 1] = gray;
            pixels[i + 2] = gray;
        }

        var wb = BitmapSource.Create(w, h, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, stride);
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
    private static readonly SolidColorBrush ConnectedBrush = FrozenBrushes.Create(0x9C, 0xA6, 0xB8);
    private static readonly SolidColorBrush ChargingBrush = FrozenBrushes.Create(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush InactiveBrush = FrozenBrushes.Create(0x6E, 0x76, 0x87);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DeviceConnectionState state)
        {
            return state switch
            {
                DeviceConnectionState.Charging => ChargingBrush,
                DeviceConnectionState.Inactive => InactiveBrush,
                _ => ConnectedBrush
            };
        }
        return ConnectedBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DeviceDotBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ConnectedDot = FrozenBrushes.Create(0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush ChargingDot = FrozenBrushes.Create(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush InactiveDot = FrozenBrushes.Create(0x52, 0x59, 0x69);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DeviceConnectionState state)
        {
            return state switch
            {
                DeviceConnectionState.Charging => ChargingDot,
                DeviceConnectionState.Inactive => InactiveDot,
                _ => ConnectedDot
            };
        }
        return InactiveDot;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodBrush = FrozenBrushes.Create(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush FairBrush = FrozenBrushes.Create(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush PoorBrush = FrozenBrushes.Create(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush UnavailableBrush = FrozenBrushes.Create(0x7C, 0x86, 0x9A);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => GoodBrush,
                BatteryHealthLevel.Fair => FairBrush,
                BatteryHealthLevel.Poor => PoorBrush,
                _ => UnavailableBrush
            };
        }
        return UnavailableBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBadgeBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodBg = FrozenBrushes.Create(0x14, 0x2F, 0x27);
    private static readonly SolidColorBrush FairBg = FrozenBrushes.Create(0x30, 0x24, 0x13);
    private static readonly SolidColorBrush PoorBg = FrozenBrushes.Create(0x33, 0x19, 0x1D);
    private static readonly SolidColorBrush UnavailableBg = FrozenBrushes.Create(0x1A, 0x1E, 0x26);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => GoodBg,
                BatteryHealthLevel.Fair => FairBg,
                BatteryHealthLevel.Poor => PoorBg,
                _ => UnavailableBg
            };
        }
        return UnavailableBg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryHealthBadgeBorderConverter : IValueConverter
{
    private static readonly SolidColorBrush GoodBorder = FrozenBrushes.Create(0x24, 0x63, 0x4E);
    private static readonly SolidColorBrush FairBorder = FrozenBrushes.Create(0x6B, 0x4B, 0x19);
    private static readonly SolidColorBrush PoorBorder = FrozenBrushes.Create(0x6E, 0x28, 0x30);
    private static readonly SolidColorBrush UnavailableBorder = FrozenBrushes.Create(0x2D, 0x33, 0x40);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is BatteryHealthLevel health)
        {
            return health switch
            {
                BatteryHealthLevel.Good => GoodBorder,
                BatteryHealthLevel.Fair => FairBorder,
                BatteryHealthLevel.Poor => PoorBorder,
                _ => UnavailableBorder
            };
        }
        return UnavailableBorder;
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
