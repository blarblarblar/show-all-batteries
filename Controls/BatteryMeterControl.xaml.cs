using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShowAllBatteries.Services;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Image = System.Windows.Controls.Image;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Lightweight, zero-BAML, zero-ControlTemplate battery level meter with theme-aware frozen brushes
/// for crisp contrast in both Windows 11 Dark and Light themes.
/// </summary>
public sealed class BatteryMeterControl : Grid
{
    public static readonly DependencyProperty BatteryPercentProperty =
        DependencyProperty.Register(nameof(BatteryPercent), typeof(int?), typeof(BatteryMeterControl),
            new PropertyMetadata(null, OnVisualStateChanged));

    public static readonly DependencyProperty IsChargingProperty =
        DependencyProperty.Register(nameof(IsCharging), typeof(bool), typeof(BatteryMeterControl),
            new PropertyMetadata(false, OnVisualStateChanged));

    public static readonly DependencyProperty IsInactiveProperty =
        DependencyProperty.Register(nameof(IsInactive), typeof(bool), typeof(BatteryMeterControl),
            new PropertyMetadata(false, OnVisualStateChanged));

    public int? BatteryPercent
    {
        get => (int?)GetValue(BatteryPercentProperty);
        set => SetValue(BatteryPercentProperty, value);
    }

    public bool IsCharging
    {
        get => (bool)GetValue(IsChargingProperty);
        set => SetValue(IsChargingProperty, value);
    }

    public bool IsInactive
    {
        get => (bool)GetValue(IsInactiveProperty);
        set => SetValue(IsInactiveProperty, value);
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    // Dark theme brushes
    private static readonly SolidColorBrush BrushBgDark = Frozen(0x16, 0x19, 0x20);
    private static readonly SolidColorBrush BrushNormalDark = Frozen(0xE8, 0xEE, 0xF8);
    private static readonly SolidColorBrush BrushGoodDark = Frozen(0x2E, 0xCC, 0x71);
    private static readonly SolidColorBrush BrushChargingDark = Frozen(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush BrushLowDark = Frozen(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush BrushCriticalDark = Frozen(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush BrushShellActiveDark = Frozen(0xA8, 0xB3, 0xC6);
    private static readonly SolidColorBrush BrushShellInactiveDark = Frozen(0x52, 0x5A, 0x6B);

    // Light theme brushes
    private static readonly SolidColorBrush BrushBgLight = Frozen(0xEA, 0xEE, 0xF5);
    private static readonly SolidColorBrush BrushNormalLight = Frozen(0x2B, 0x33, 0x42);
    private static readonly SolidColorBrush BrushGoodLight = Frozen(0x10, 0x98, 0x67);
    private static readonly SolidColorBrush BrushChargingLight = Frozen(0x0D, 0x8F, 0x67);
    private static readonly SolidColorBrush BrushLowLight = Frozen(0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush BrushCriticalLight = Frozen(0xC4, 0x2B, 0x1C);
    private static readonly SolidColorBrush BrushShellActiveLight = Frozen(0x57, 0x60, 0x71);
    private static readonly SolidColorBrush BrushShellInactiveLight = Frozen(0x98, 0xA2, 0xB3);

    private static readonly DrawingImage SharedLightningImage = CreateFrozenLightningImage();

    private readonly Border _shellBorder;
    private readonly Border _fillBar;
    private readonly Border _capBorder;
    private readonly Image _lightningOverlay;
    private bool _suppressVisualUpdate;

    public BatteryMeterControl() : this(deferInitialVisual: false)
    {
    }

    public BatteryMeterControl(bool deferInitialVisual)
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Height = 18;
        Width = 32;

        _fillBar = new Border
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(1.5),
            Width = 18
        };

        var fillTrack = new Grid { Margin = new Thickness(2) };
        fillTrack.Children.Add(_fillBar);

        _shellBorder = new Border
        {
            Width = 28,
            Height = 14,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1.5),
            Child = fillTrack
        };

        _capBorder = new Border
        {
            Width = 2.5,
            Height = 6,
            CornerRadius = new CornerRadius(0, 1.5, 1.5, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 1, 0)
        };

        _lightningOverlay = new Image
        {
            Source = SharedLightningImage,
            Width = 14,
            Height = 16,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-3, -1, 0, 0),
            Visibility = Visibility.Collapsed
        };

        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        Children.Add(_shellBorder);
        Children.Add(_capBorder);
        Children.Add(_lightningOverlay);

        if (!deferInitialVisual)
        {
            UpdateVisual();
        }
    }

    private static DrawingImage CreateFrozenLightningImage()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(System.Windows.Media.Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 18))));

        var boltGeo = Geometry.Parse("M9.8,1 L3.5,9.6 L7.8,9.6 L6.2,17 L12.5,8.4 L8.2,8.4 Z");
        boltGeo.Freeze();

        var outlineBrush = Frozen(0x10, 0x13, 0x18);
        var outlinePen = new Pen(outlineBrush, 2.4) { LineJoin = PenLineJoin.Round };
        outlinePen.Freeze();

        group.Children.Add(new GeometryDrawing(outlineBrush, outlinePen, boltGeo));
        group.Children.Add(new GeometryDrawing(System.Windows.Media.Brushes.White, null, boltGeo));
        group.Freeze();

        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    public void SetState(int? batteryPercent, bool isCharging, bool isInactive)
    {
        _suppressVisualUpdate = true;
        try
        {
            BatteryPercent = batteryPercent;
            IsCharging = isCharging;
            IsInactive = isInactive;
        }
        finally
        {
            _suppressVisualUpdate = false;
        }
        UpdateVisual();
    }

    private static void OnVisualStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (BatteryMeterControl)d;
        if (!ctrl._suppressVisualUpdate)
        {
            ctrl.UpdateVisual();
        }
    }

    private void UpdateVisual()
    {
        const double maxInnerWidth = 21.0;
        bool light = ThemeManager.IsLightTheme;

        _shellBorder.Background = light ? BrushBgLight : BrushBgDark;

        var shellInactive = light ? BrushShellInactiveLight : BrushShellInactiveDark;
        var shellActive = light ? BrushShellActiveLight : BrushShellActiveDark;
        var charging = light ? BrushChargingLight : BrushChargingDark;

        if (IsInactive)
        {
            _shellBorder.BorderBrush = shellInactive;
            _capBorder.Background = shellInactive;
            _fillBar.Width = BatteryPercent.HasValue
                ? Math.Max(2.0, maxInnerWidth * Math.Clamp(BatteryPercent.Value, 0, 100) / 100.0)
                : 0;
            _fillBar.Background = shellInactive;
            _lightningOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        if (IsCharging)
        {
            _shellBorder.BorderBrush = charging;
            _capBorder.Background = charging;
            int pct = BatteryPercent ?? 50;
            _fillBar.Width = Math.Max(2.0, maxInnerWidth * Math.Clamp(pct, 0, 100) / 100.0);
            _fillBar.Background = charging;
            _lightningOverlay.Visibility = Visibility.Visible;
            return;
        }

        _lightningOverlay.Visibility = Visibility.Collapsed;
        _shellBorder.BorderBrush = shellActive;
        _capBorder.Background = shellActive;

        if (!BatteryPercent.HasValue)
        {
            _fillBar.Width = 0;
            return;
        }

        int level = Math.Clamp(BatteryPercent.Value, 0, 100);
        _fillBar.Width = level == 0 ? 0 : Math.Max(2.0, maxInnerWidth * level / 100.0);

        int critical = Models.DeviceInfo.CriticalBatteryThresholdPercent;
        int low = Models.DeviceInfo.LowBatteryThresholdPercent;

        if (level < critical)
            _fillBar.Background = light ? BrushCriticalLight : BrushCriticalDark;
        else if (level < low)
            _fillBar.Background = light ? BrushLowLight : BrushLowDark;
        else if (level >= 50)
            _fillBar.Background = light ? BrushGoodLight : BrushGoodDark;
        else
            _fillBar.Background = light ? BrushNormalLight : BrushNormalDark;
    }

    public void RefreshVisual() => UpdateVisual();
}
