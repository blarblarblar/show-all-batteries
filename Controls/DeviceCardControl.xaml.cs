using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShowAllBatteries.Models;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;

namespace ShowAllBatteries.Controls;

/// <summary>
/// High-performance, zero-BAML device card control.
/// Constructs the exact same visual tree in C# using shared frozen styles, brushes,
/// converters, and effects from App.xaml — eliminating per-card BAML deserialization overhead
/// so rendering 15 connected devices stays well under 50 ms.
/// </summary>
public sealed class DeviceCardControl : System.Windows.Controls.UserControl
{
    public static readonly RoutedEvent DeviceClickedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(DeviceClicked),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(DeviceCardControl));

    public event RoutedEventHandler DeviceClicked
    {
        add => AddHandler(DeviceClickedEvent, value);
        remove => RemoveHandler(DeviceClickedEvent, value);
    }

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    private static readonly SolidColorBrush ShadowCardBg = FrozenBrush(0x22, 0x26, 0x2E);
    private static readonly SolidColorBrush ChevronBg = FrozenBrush(0x2B, 0x31, 0x3E);
    private static readonly SolidColorBrush ChevronBorder = FrozenBrush(0x3C, 0x45, 0x57);
    private static readonly SolidColorBrush ChevronStroke = FrozenBrush(0xD4, 0xDC, 0xEB);
    private static readonly SolidColorBrush FallbackStroke = FrozenBrush(0x8B, 0x96, 0xA9);
    private static readonly SolidColorBrush DividerBrush = FrozenBrush(0x2C, 0x32, 0x3E);

    private static readonly Geometry ChevronGeometry = CreateFrozenGeometry("M2.5,1 L7,5.5 L2.5,10");
    private static readonly Geometry FallbackGeometry = CreateFrozenGeometry("M12,3 C7.5,3 4,6.5 4,11 L4,13 C4,17.5 7.5,21 12,21 C16.5,21 20,17.5 20,13 L20,11 C20,6.5 16.5,3 12,3 Z M12,7 L12,11");

    // Cached Application-level frozen resources (resolved once across all cards)
    private static Style? _cardShadowLayerStyle;
    private static Style? _cardSurfaceStyle;
    private static Style? _artworkStyle;
    private static Style? _nameStyle;
    private static Style? _stateSubtitleStyle;
    private static Style? _statusPillStyle;
    private static Style? _batteryTooltipStyle;
    private static Style? _batteryPercentStyle;
    private static Brush? _chargingHaloBrush;
    private static Brush? _cardSpotlightBrush;
    private static IMultiValueConverter? _deviceImageConverter;
    private static IValueConverter? _boolToVis;
    private static IValueConverter? _invBoolToVis;
    private static IValueConverter? _dotBrush;
    private static IValueConverter? _stateBrush;
    private static bool _resourcesResolved;

    private readonly Border _cardRoot;
    private readonly Border _hoverChevron;
    private readonly ChargingPulseController _pulseController;
    private bool _isMouseDown;

    public bool IsChargingAnimationActive => _pulseController.IsAnimating;
    public bool CardSurfaceHasEffect => _cardRoot.Effect != null;

    public DeviceCardControl()
    {
        EnsureSharedResources();

        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Width = 244;
        Height = 306;
        Margin = new Thickness(10);

        // Layer 0: Static drop shadow decoupled from animated card content (GPU-cached on charging cards)
        var cardShadowLayer = new Border
        {
            CornerRadius = new CornerRadius(20),
            Background = ShadowCardBg,
            IsHitTestVisible = false,
            Style = _cardShadowLayerStyle
        };

        // Hover detail chevron
        _hoverChevron = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = ChevronBg,
            BorderBrush = ChevronBorder,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
            IsHitTestVisible = false,
            Child = new Path
            {
                Data = ChevronGeometry,
                Width = 9,
                Height = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Stroke = ChevronStroke,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = System.Windows.Media.Brushes.Transparent
            }
        };
        System.Windows.Controls.Panel.SetZIndex(_hoverChevron, 5);

        // Soft radial illumination halo when Charging (24 FPS managed by ChargingPulseController)
        var chargingGlowHalo = new Ellipse
        {
            Width = 172,
            Height = 172,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = _chargingHaloBrush
        };
        chargingGlowHalo.SetBinding(VisibilityProperty, new Binding(nameof(DeviceInfo.IsChargingState)) { Converter = _boolToVis });

        // Studio spotlight behind connected devices
        var spotlight = new Ellipse
        {
            Width = 150,
            Height = 150,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = _cardSpotlightBrush
        };
        spotlight.SetBinding(VisibilityProperty, new Binding(nameof(DeviceInfo.IsInactive)) { Converter = _invBoolToVis });

        // Device Studio Product Image
        var deviceArtwork = new Image
        {
            MaxWidth = 202,
            MaxHeight = 156,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Style = _artworkStyle
        };
        RenderOptions.SetBitmapScalingMode(deviceArtwork, BitmapScalingMode.HighQuality);

        var imageBinding = new MultiBinding { Converter = _deviceImageConverter };
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IconKey)));
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IsInactive)));
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IsChargingState)));
        deviceArtwork.SetBinding(Image.SourceProperty, imageBinding);

        // Generic fallback icon when no PNG exists
        var fallbackIcon = new Path
        {
            Data = FallbackGeometry,
            Width = 54,
            Height = 54,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = FallbackStroke,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Fill = System.Windows.Media.Brushes.Transparent,
            Visibility = Visibility.Collapsed
        };
        fallbackIcon.SetBinding(VisibilityProperty, new Binding(nameof(Image.Source))
        {
            Source = deviceArtwork,
            Converter = GetInvNullToVis()
        });

        var stageGrid = new Grid { Margin = new Thickness(0, 2, 0, 8) };
        stageGrid.Children.Add(_hoverChevron);
        stageGrid.Children.Add(chargingGlowHalo);
        stageGrid.Children.Add(spotlight);
        stageGrid.Children.Add(deviceArtwork);
        stageGrid.Children.Add(fallbackIcon);

        // Row 1: Device Name
        var nameText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 3),
            Style = _nameStyle
        };
        nameText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.Name)));
        Grid.SetRow(nameText, 1);

        // Row 2: State Subtitle
        var stateDot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        stateDot.SetBinding(Shape.FillProperty, new Binding(nameof(DeviceInfo.State)) { Converter = _dotBrush });

        var stateText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            FontWeight = FontWeights.Medium
        };
        stateText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.StateDisplayText)));
        stateText.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(DeviceInfo.State)) { Converter = _stateBrush });

        var stateRowPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        stateRowPanel.Children.Add(stateDot);
        stateRowPanel.Children.Add(stateText);

        var stateSubtitleBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 0, 10),
            Cursor = Cursors.Arrow,
            Style = _stateSubtitleStyle,
            Child = stateRowPanel
        };
        ToolTipService.SetInitialShowDelay(stateSubtitleBorder, 120);
        ToolTipService.SetShowDuration(stateSubtitleBorder, 12000);
        Grid.SetRow(stateSubtitleBorder, 2);

        // Row 3: Status Pill Box
        var batteryMeter = new BatteryMeterControl { VerticalAlignment = VerticalAlignment.Center };
        batteryMeter.SetBinding(BatteryMeterControl.BatteryPercentProperty, new Binding(nameof(DeviceInfo.BatteryPercent)));
        batteryMeter.SetBinding(BatteryMeterControl.IsChargingProperty, new Binding(nameof(DeviceInfo.IsChargingState)));
        batteryMeter.SetBinding(BatteryMeterControl.IsInactiveProperty, new Binding(nameof(DeviceInfo.IsInactive)));

        var batteryPctText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = _batteryPercentStyle
        };
        batteryPctText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.BatteryDisplayText)));

        var batteryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent,
            Style = _batteryTooltipStyle
        };
        ToolTipService.SetInitialShowDelay(batteryPanel, 100);
        batteryPanel.Children.Add(batteryMeter);
        batteryPanel.Children.Add(batteryPctText);

        var divider = new Border
        {
            Width = 1,
            Height = 18,
            Background = DividerBrush,
            Margin = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(divider, 1);

        var connBadge = new ConnectionBadgeControl { VerticalAlignment = VerticalAlignment.Center };
        connBadge.SetBinding(ConnectionBadgeControl.ConnectionTypeProperty, new Binding(nameof(DeviceInfo.ConnectionType)));
        connBadge.SetBinding(ConnectionBadgeControl.ConnectionLabelProperty, new Binding(nameof(DeviceInfo.ConnectionLabel)));
        connBadge.SetBinding(ConnectionBadgeControl.IsInactiveProperty, new Binding(nameof(DeviceInfo.IsInactive)));
        Grid.SetColumn(connBadge, 2);

        var pillGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pillGrid.Children.Add(batteryPanel);
        pillGrid.Children.Add(divider);
        pillGrid.Children.Add(connBadge);

        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Height = 40,
            Padding = new Thickness(14, 0, 14, 0),
            BorderThickness = new Thickness(1),
            Style = _statusPillStyle,
            Child = pillGrid
        };
        ToolTipService.SetInitialShowDelay(statusPill, 120);
        ToolTipService.SetShowDuration(statusPill, 12000);
        Grid.SetRow(statusPill, 3);

        // Main card layout grid
        var cardContentGrid = new Grid();
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.Children.Add(stageGrid);
        cardContentGrid.Children.Add(nameText);
        cardContentGrid.Children.Add(stateSubtitleBorder);
        cardContentGrid.Children.Add(statusPill);

        // Layer 1: Interactive card surface (Effect intentionally null so halo pulse never re-blurs the card)
        _cardRoot = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            Cursor = Cursors.Hand,
            Focusable = true,
            Style = _cardSurfaceStyle,
            Child = cardContentGrid
        };
        _cardRoot.MouseEnter += CardRoot_MouseEnter;
        _cardRoot.MouseLeftButtonDown += CardRoot_MouseLeftButtonDown;
        _cardRoot.MouseLeftButtonUp += CardRoot_MouseLeftButtonUp;
        _cardRoot.MouseLeave += CardRoot_MouseLeave;
        _cardRoot.KeyDown += CardRoot_KeyDown;

        var outerGrid = new Grid();
        outerGrid.Children.Add(cardShadowLayer);
        outerGrid.Children.Add(_cardRoot);

        Content = outerGrid;
        _pulseController = new ChargingPulseController(this, chargingGlowHalo);
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }

    private static IValueConverter? _invNullToVis;
    private static IValueConverter? GetInvNullToVis()
    {
        _invNullToVis ??= System.Windows.Application.Current?.TryFindResource("SharedInvNullToVis") as IValueConverter;
        return _invNullToVis;
    }

    private static void EnsureSharedResources()
    {
        if (_resourcesResolved) return;
        var app = System.Windows.Application.Current;
        if (app == null) return;

        _cardShadowLayerStyle = app.TryFindResource("DeviceCardShadowLayerStyle") as Style;
        _cardSurfaceStyle = app.TryFindResource("DeviceCardSurfaceStyle") as Style;
        _artworkStyle = app.TryFindResource("DeviceCardArtworkStyle") as Style;
        _nameStyle = app.TryFindResource("DeviceCardNameStyle") as Style;
        _stateSubtitleStyle = app.TryFindResource("DeviceCardStateSubtitleStyle") as Style;
        _statusPillStyle = app.TryFindResource("DeviceCardStatusPillStyle") as Style;
        _batteryTooltipStyle = app.TryFindResource("DeviceCardBatteryTooltipStyle") as Style;
        _batteryPercentStyle = app.TryFindResource("DeviceCardBatteryPercentStyle") as Style;
        _chargingHaloBrush = app.TryFindResource("ChargingHaloBrush") as Brush;
        _cardSpotlightBrush = app.TryFindResource("CardSpotlightBrush") as Brush;
        _deviceImageConverter = app.TryFindResource("SharedDeviceImageConverter") as IMultiValueConverter;
        _boolToVis = app.TryFindResource("SharedBoolToVis") as IValueConverter;
        _invBoolToVis = app.TryFindResource("SharedInvBoolToVis") as IValueConverter;
        _dotBrush = app.TryFindResource("SharedDotBrush") as IValueConverter;
        _stateBrush = app.TryFindResource("SharedStateBrush") as IValueConverter;
        _resourcesResolved = true;
    }

    private void CardRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isMouseDown = true;
    }

    private void CardRoot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isMouseDown) return;
        _isMouseDown = false;
        RaiseDeviceClicked();
    }

    private void CardRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverChevron.Opacity = 0.92;
    }

    private void CardRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        _isMouseDown = false;
        _hoverChevron.Opacity = 0;
    }

    private void CardRoot_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            RaiseDeviceClicked();
        }
    }

    private void RaiseDeviceClicked()
    {
        if (DataContext is DeviceInfo)
        {
            RaiseEvent(new RoutedEventArgs(DeviceClickedEvent, this));
        }
    }
}
