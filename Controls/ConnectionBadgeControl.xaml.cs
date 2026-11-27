using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Image = System.Windows.Controls.Image;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Lightweight, zero-BAML vector connection badge using shared frozen DrawingImages.
/// </summary>
public sealed class ConnectionBadgeControl : System.Windows.Controls.UserControl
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

    private static readonly SolidColorBrush ActiveFg = FrozenBrush(0xC2, 0xCC, 0xDC);
    private static readonly SolidColorBrush InactiveFg = FrozenBrush(0x5E, 0x67, 0x78);
    private static readonly SolidColorBrush BoltAccent = FrozenBrush(0x38, 0xBD, 0xF8);
    private static readonly SolidColorBrush UnifyingAccent = FrozenBrush(0xF9, 0x73, 0x16);
    private static readonly SolidColorBrush RazerAccent = FrozenBrush(0x44, 0xD6, 0x2C);
    private static readonly SolidColorBrush KeychronAccent = FrozenBrush(0xF4, 0x3F, 0x5E);
    private static readonly SolidColorBrush BluetoothAccent = FrozenBrush(0x60, 0xA5, 0xFA);

    private static readonly Dictionary<(ConnectionType, bool), DrawingImage> IconCache = BuildIconCache();

    private readonly Image _badgeIcon;

    public ConnectionBadgeControl()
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

        Content = _badgeIcon;
        UpdateVisual();
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((ConnectionBadgeControl)d).UpdateVisual();
    }

    private void UpdateVisual()
    {
        bool inactive = IsInactive;
        _badgeIcon.Source = IconCache.TryGetValue((ConnectionType, inactive), out var img)
            ? img
            : IconCache[(ConnectionType.WirelessReceiver, inactive)];

        double size = ConnectionType == ConnectionType.Bluetooth ? 16 : 18;
        _badgeIcon.Width = size;
        _badgeIcon.Height = size;
        Opacity = inactive ? 0.55 : 1.0;
        ToolTip = string.IsNullOrWhiteSpace(ConnectionLabel) ? ConnectionType.ToString() : $"Connected via {ConnectionLabel}";
    }

    private static Dictionary<(ConnectionType, bool), DrawingImage> BuildIconCache()
    {
        var cache = new Dictionary<(ConnectionType, bool), DrawingImage>(14);
        foreach (ConnectionType ct in Enum.GetValues<ConnectionType>())
        {
            cache[(ct, false)] = CreateIcon(ct, ActiveFg);
            cache[(ct, true)] = CreateIcon(ct, InactiveFg);
        }
        return cache;
    }

    private static DrawingImage CreateIcon(ConnectionType type, SolidColorBrush fg)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(System.Windows.Media.Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));

        var stroke18 = FrozenPen(fg, 1.8, PenLineCap.Round, PenLineJoin.Round);

        switch (type)
        {
            case ConnectionType.LogiBolt:
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(4, 2, 16, 16), 4, 4)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(8, 18, 8, 4), 1.2, 1.2)));
                group.Children.Add(new GeometryDrawing(BoltAccent, null, Geometry.Parse("M13.2,5.2 L8.8,10.8 L11.8,10.8 L10.8,14.8 L15.2,9.2 L12.2,9.2 Z")));
                break;

            case ConnectionType.LogiUnifying:
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(4, 2, 16, 16), 4, 4)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(8, 18, 8, 4), 1.2, 1.2)));
                group.Children.Add(new GeometryDrawing(null, FrozenPen(UnifyingAccent, 1.9, PenLineCap.Round, PenLineJoin.Round),
                    Geometry.Parse("M12,5.5 L12,14.5 M8,7.8 L16,12.2 M16,7.8 L8,12.2")));
                break;

            case ConnectionType.RazerHyperPolling:
                var razerPen = FrozenPen(RazerAccent, 1.8, PenLineCap.Round, PenLineJoin.Round);
                group.Children.Add(new GeometryDrawing(null, razerPen, Geometry.Parse("M7.5,7.2 A6.8,6.8 0 0 1 16.5,7.2")));
                group.Children.Add(new GeometryDrawing(null, razerPen, Geometry.Parse("M9.8,9.8 A3.6,3.6 0 0 1 14.2,9.8")));
                group.Children.Add(new GeometryDrawing(null, stroke18, Geometry.Parse("M5.5,19.5 L7.5,12.5 L16.5,12.5 L18.5,19.5 Z")));
                group.Children.Add(new GeometryDrawing(RazerAccent, null, new EllipseGeometry(new Point(12.0, 16.4), 1.2, 1.2)));
                break;

            case ConnectionType.KeychronUltraLink:
                group.Children.Add(new GeometryDrawing(null, FrozenPen(KeychronAccent, 1.8, PenLineCap.Round, PenLineJoin.Round),
                    Geometry.Parse("M7.2,6.8 A7.2,7.2 0 0 1 16.8,6.8")));
                group.Children.Add(new GeometryDrawing(null, stroke18, new RectangleGeometry(new Rect(6.5, 9.5, 11, 9), 2.5, 2.5)));
                group.Children.Add(new GeometryDrawing(fg, null, new RectangleGeometry(new Rect(9, 18.5, 6, 3.5), 1, 1)));
                group.Children.Add(new GeometryDrawing(KeychronAccent, null, new EllipseGeometry(new Point(12.0, 14.0), 1.2, 1.2)));
                break;

            case ConnectionType.Bluetooth:
                group.Children.Add(new GeometryDrawing(null, FrozenPen(BluetoothAccent, 2.1, PenLineCap.Round, PenLineJoin.Round),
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
