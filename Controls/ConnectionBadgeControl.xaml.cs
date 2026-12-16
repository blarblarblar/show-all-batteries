using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Image = System.Windows.Controls.Image;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Lightweight, zero-BAML, zero-ControlTemplate vector connection badge using shared frozen DrawingImages
/// for both Dark and Light Windows 11 themes.
/// </summary>
public sealed class ConnectionBadgeControl : Grid
{
    public static readonly DependencyProperty ConnectionTypeProperty =
        DependencyProperty.Register(nameof(ConnectionType), typeof(ConnectionType), typeof(ConnectionBadgeControl),
            new PropertyMetadata(ConnectionType.WirelessReceiver, OnChanged));

    public static readonly DependencyProperty ConnectionLabelProperty =
        DependencyProperty.Register(nameof(ConnectionLabel), typeof(string), typeof(ConnectionBadgeControl),
            new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty IsInactiveProperty =
        DependencyProperty.Register(nameof(IsInactive), typeof(bool), typeof(ConnectionBadgeControl),
            new PropertyMetadata(false, OnChanged));

    public ConnectionType ConnectionType
    {
        get => (ConnectionType)GetValue(ConnectionTypeProperty);
        set => SetValue(ConnectionTypeProperty, value);
    }

    public string ConnectionLabel
    {
        get => (string)GetValue(ConnectionLabelProperty);
        set => SetValue(ConnectionLabelProperty, value);
    }

    public bool IsInactive
    {
        get => (bool)GetValue(IsInactiveProperty);
        set => SetValue(IsInactiveProperty, value);
    }

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(System.Windows.Media.Brush brush, double thickness, PenLineCap cap = PenLineCap.Flat, PenLineJoin join = PenLineJoin.Miter)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = cap,
            EndLineCap = cap,
            LineJoin = join
        };
        pen.Freeze();
        return pen;
    }

    private static readonly SolidColorBrush ActiveFgDark = FrozenBrush(0xC2, 0xCC, 0xDC);
    private static readonly SolidColorBrush InactiveFgDark = FrozenBrush(0x5E, 0x67, 0x78);
    private static readonly SolidColorBrush ActiveFgLight = FrozenBrush(0x46, 0x50, 0x61);
    private static readonly SolidColorBrush InactiveFgLight = FrozenBrush(0x98, 0xA2, 0xB3);

    private static readonly SolidColorBrush BoltAccent = FrozenBrush(0x02, 0x84, 0xC7);
    private static readonly SolidColorBrush BoltAccentDark = FrozenBrush(0x38, 0xBD, 0xF8);
    private static readonly SolidColorBrush UnifyingAccent = FrozenBrush(0xEA, 0x58, 0x0C);
    private static readonly SolidColorBrush RazerAccent = FrozenBrush(0x22, 0xB5, 0x1A);
    private static readonly SolidColorBrush RazerAccentDark = FrozenBrush(0x44, 0xD6, 0x2C);
    private static readonly SolidColorBrush KeychronAccent = FrozenBrush(0xE1, 0x1D, 0x48);
    private static readonly SolidColorBrush BluetoothAccent = FrozenBrush(0x00, 0x67, 0xC0);
    private static readonly SolidColorBrush BluetoothAccentDark = FrozenBrush(0x60, 0xA5, 0xFA);

    private static readonly Dictionary<(ConnectionType, bool, bool), DrawingImage> IconCache = BuildIconCache();

    private readonly Image _badgeIcon;
    private bool _suppressVisualUpdate;

    public ConnectionBadgeControl() : this(deferInitialVisual: false)
    {
    }

    public ConnectionBadgeControl(bool deferInitialVisual)
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Height = 20;
        Width = 22;
        ToolTipService.SetInitialShowDelay(this, 150);

        _badgeIcon = new Image
        {
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        Children.Add(_badgeIcon);
        if (!deferInitialVisual)
        {
            UpdateVisual();
        }
    }

    public void RefreshVisual() => UpdateVisual();

    public void SetState(ConnectionType connectionType, string connectionLabel, bool isInactive)
    {
        _suppressVisualUpdate = true;
        try
        {
            ConnectionType = connectionType;
            ConnectionLabel = connectionLabel;
            IsInactive = isInactive;
        }
        finally
        {
            _suppressVisualUpdate = false;
        }
        UpdateVisual();
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (ConnectionBadgeControl)d;
        if (!ctrl._suppressVisualUpdate)
        {
            ctrl.UpdateVisual();
        }
    }

    private void UpdateVisual()
    {
        bool inactive = IsInactive;
        bool light = ThemeManager.IsLightTheme;
        _badgeIcon.Source = IconCache.TryGetValue((ConnectionType, inactive, light), out var img)
            ? img
            : IconCache[(ConnectionType.WirelessReceiver, inactive, light)];

        double size = ConnectionType == ConnectionType.Bluetooth ? 16 : 18;
        _badgeIcon.Width = size;
        _badgeIcon.Height = size;
        Opacity = inactive ? 0.55 : 1.0;
        ToolTip = string.IsNullOrWhiteSpace(ConnectionLabel) ? ConnectionType.ToString() : $"Connected via {ConnectionLabel}";
    }

    private static Dictionary<(ConnectionType, bool, bool), DrawingImage> BuildIconCache()
    {
        var cache = new Dictionary<(ConnectionType, bool, bool), DrawingImage>(28);
        foreach (ConnectionType ct in Enum.GetValues<ConnectionType>())
        {
            cache[(ct, false, false)] = CreateIcon(ct, ActiveFgDark, light: false);
            cache[(ct, true, false)] = CreateIcon(ct, InactiveFgDark, light: false);
            cache[(ct, false, true)] = CreateIcon(ct, ActiveFgLight, light: true);
            cache[(ct, true, true)] = CreateIcon(ct, InactiveFgLight, light: true);
        }
        return cache;
    }

    private static DrawingImage CreateIcon(ConnectionType type, SolidColorBrush fg, bool light)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(System.Windows.Media.Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));

        var stroke18 = FrozenPen(fg, 1.8, PenLineCap.Round, PenLineJoin.Round);
        var boltBrush = light ? BoltAccent : BoltAccentDark;
        var razerBrush = light ? RazerAccent : RazerAccentDark;
        var btBrush = light ? BluetoothAccent : BluetoothAccentDark;

        switch (type)
        {
            case ConnectionType.LogiBolt:
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(4, 2, 16, 16), 4, 4)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(8, 18, 8, 4), 1.2, 1.2)));
                group.Children.Add(new GeometryDrawing(boltBrush, null, Geometry.Parse("M13.2,5.2 L8.8,10.8 L11.8,10.8 L10.8,14.8 L15.2,9.2 L12.2,9.2 Z")));
                break;

            case ConnectionType.LogiUnifying:
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(4, 2, 16, 16), 4, 4)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(8, 18, 8, 4), 1.2, 1.2)));
                group.Children.Add(new GeometryDrawing(null, FrozenPen(UnifyingAccent, 1.9, PenLineCap.Round, PenLineJoin.Round),
                    Geometry.Parse("M12,5.5 L12,14.5 M8,7.8 L16,12.2 M16,7.8 L8,12.2")));
                break;

            case ConnectionType.RazerHyperPolling:
                var razerPen = FrozenPen(razerBrush, 1.8, PenLineCap.Round, PenLineJoin.Round);
                group.Children.Add(new GeometryDrawing(null, razerPen, Geometry.Parse("M7.5,7.2 A6.8,6.8 0 0 1 16.5,7.2")));
                group.Children.Add(new GeometryDrawing(null, razerPen, Geometry.Parse("M9.8,9.8 A3.6,3.6 0 0 1 14.2,9.8")));
                group.Children.Add(new GeometryDrawing(null, stroke18, Geometry.Parse("M5.5,19.5 L7.5,12.5 L16.5,12.5 L18.5,19.5 Z")));
                group.Children.Add(new GeometryDrawing(razerBrush, null, new EllipseGeometry(new Point(12.0, 16.4), 1.2, 1.2)));
                break;

            case ConnectionType.KeychronUltraLink:
                group.Children.Add(new GeometryDrawing(null, FrozenPen(KeychronAccent, 1.8, PenLineCap.Round, PenLineJoin.Round),
                    Geometry.Parse("M7.2,6.8 A7.2,7.2 0 0 1 16.8,6.8")));
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(6.5, 9.5, 11, 9), 2.5, 2.5)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(9, 18.5, 6, 3.5), 1, 1)));
                group.Children.Add(new GeometryDrawing(KeychronAccent, null, new EllipseGeometry(new Point(12.0, 14.0), 1.2, 1.2)));
                break;

            case ConnectionType.Bluetooth:
                group.Children.Add(new GeometryDrawing(null, FrozenPen(btBrush, 2.1, PenLineCap.Round, PenLineJoin.Round),
                    Geometry.Parse("M7,7 L17,17 L12,21.5 L12,2.5 L17,7 L7,17")));
                break;

            case ConnectionType.UsbWired:
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(6, 3, 12, 10), 2.5, 2.5)));
                group.Children.Add(new GeometryDrawing(null, FrozenPen(fg, 1.6, PenLineCap.Round, PenLineJoin.Round), new LineGeometry(new Point(10, 6.5), new Point(14, 6.5))));
                group.Children.Add(new GeometryDrawing(null, FrozenPen(fg, 2.0, PenLineCap.Round, PenLineJoin.Round), new LineGeometry(new Point(12, 13), new Point(12, 21))));
                break;

            default:
                group.Children.Add(new GeometryDrawing(null, stroke18, Geometry.Parse("M7,7.5 A7,7 0 0 1 17,7.5")));
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(6.5, 10, 11, 8.5), 2.5, 2.5)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(9, 18.5, 6, 3.5), 1, 1)));
                break;
        }

        group.Freeze();
        var drawingImage = new DrawingImage(group);
        drawingImage.Freeze();
        return drawingImage;
    }
}
