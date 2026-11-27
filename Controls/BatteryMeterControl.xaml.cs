using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Image = System.Windows.Controls.Image;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Lightweight, zero-BAML battery level meter with frozen brushes and a shared frozen lightning overlay.
/// </summary>
public sealed class BatteryMeterControl : System.Windows.Controls.UserControl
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

    private static readonly SolidColorBrush BrushBg = Frozen(0x14, 0x17, 0x1D);
    private static readonly SolidColorBrush BrushNormal = Frozen(0xE8, 0xEE, 0xF8);
    private static readonly SolidColorBrush BrushGood = Frozen(0x2E, 0xCC, 0x71);
    private static readonly SolidColorBrush BrushCharging = Frozen(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush BrushLow = Frozen(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush BrushCritical = Frozen(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush BrushShellActive = Frozen(0xA8, 0xB3, 0xC6);
    private static readonly SolidColorBrush BrushShellCharging = Frozen(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush BrushShellInactive = Frozen(0x52, 0x5A, 0x6B);
    private static readonly DrawingImage SharedLightningImage = CreateFrozenLightningImage();

    private readonly Border _shellBorder;
    private readonly Border _fillBar;
    private readonly Border _capBorder;
    private readonly Image _lightningOverlay;

    public BatteryMeterControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Height = 18;
        Width = 32;

        _fillBar = new Border
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(1.5),
            Width = 18,
            Background = BrushNormal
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
            BorderBrush = BrushShellActive,
            Background = BrushBg,
            Child = fillTrack
        };

        _capBorder = new Border
        {
            Width = 2.5,
            Height = 6,
            CornerRadius = new CornerRadius(0, 1.5, 1.5, 0),
            Background = BrushShellActive,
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

        var root = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Width = 32,
            Height = 18
        };
        root.Children.Add(_shellBorder);
        root.Children.Add(_capBorder);
        root.Children.Add(_lightningOverlay);

        Content = root;
        UpdateVisual();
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

    private static void OnVisualStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((BatteryMeterControl)d).UpdateVisual();
    }

    private void UpdateVisual()
    {
        const double maxInnerWidth = 21.0;

        if (IsInactive)
        {
            _shellBorder.BorderBrush = BrushShellInactive;
            _capBorder.Background = BrushShellInactive;
            _fillBar.Width = BatteryPercent.HasValue
                ? Math.Max(2.0, maxInnerWidth * Math.Clamp(BatteryPercent.Value, 0, 100) / 100.0)
                : 0;
            _fillBar.Background = BrushShellInactive;
            _lightningOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        if (IsCharging)
        {
            _shellBorder.BorderBrush = BrushShellCharging;
            _capBorder.Background = BrushShellCharging;
            int pct = BatteryPercent ?? 50;
            _fillBar.Width = Math.Max(2.0, maxInnerWidth * Math.Clamp(pct, 0, 100) / 100.0);
            _fillBar.Background = BrushCharging;
            _lightningOverlay.Visibility = Visibility.Visible;
            return;
        }

        _lightningOverlay.Visibility = Visibility.Collapsed;
        _shellBorder.BorderBrush = BrushShellActive;
        _capBorder.Background = BrushShellActive;

        if (!BatteryPercent.HasValue)
        {
            _fillBar.Width = 0;
            return;
        }

        int level = Math.Clamp(BatteryPercent.Value, 0, 100);
        _fillBar.Width = level == 0 ? 0 : Math.Max(2.0, maxInnerWidth * level / 100.0);

        _fillBar.Background = level switch
        {
            < 10 => BrushCritical,
            < 25 => BrushLow,
            >= 50 => BrushGood,
            _ => BrushNormal
        };
    }
}
