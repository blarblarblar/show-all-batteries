using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ShowAllBatteries.Models;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace ShowAllBatteries.Controls;

/// <summary>
/// High-performance, zero-BAML Windows 11 Fluent 2 device card control.
/// Constructs its visual tree in C# using shared styles and cached theme brushes
/// — keeping 15-device layout well under 50 ms while supporting instant live Light/Dark switching.
/// </summary>
public sealed class DeviceCardControl : Grid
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

    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    private static readonly Geometry ChevronGeometry = CreateFrozenGeometry("M2.5,1 L7,5.5 L2.5,10");
    private static readonly Geometry FallbackGeometry = CreateFrozenGeometry("M12,3 C7.5,3 4,6.5 4,11 L4,13 C4,17.5 7.5,21 12,21 C16.5,21 20,17.5 20,13 L20,11 C20,6.5 16.5,3 12,3 Z M12,7 L12,11");

    // Shared frozen hover motion timings & easing curves (Fluent Decelerate / tactile press)
    private static readonly Duration HoverEnterDuration = new(TimeSpan.FromMilliseconds(210));
    private static readonly Duration HoverLeaveDuration = new(TimeSpan.FromMilliseconds(220));
    private static readonly Duration PressDuration = new(TimeSpan.FromMilliseconds(85));
    private static readonly Duration ChevronFadeDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly IEasingFunction HoverEaseOut = CreateHoverEaseOut();
    private static readonly IEasingFunction HoverReturnEase = CreateHoverReturnEase();

    private static IEasingFunction CreateHoverEaseOut()
    {
        var ease = new PowerEase { Power = 3.0, EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static IEasingFunction CreateHoverReturnEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    // Cached Application-level styles, converters & current-theme frozen brushes (zero per-card DynamicResource overhead)
    private static Style? _cardShadowLayerStyle;
    private static Style? _cardSurfaceStyle;
    private static Style? _artworkStyle;
    private static Style? _nameStyle;
    private static Style? _stateSubtitleStyle;
    private static Style? _stateTextStyle;
    private static Style? _statusPillStyle;
    private static Style? _batteryTooltipStyle;
    private static Style? _batteryPercentStyle;
    private static IMultiValueConverter? _deviceImageConverter;
    private static IValueConverter? _boolToVis;
    private static IValueConverter? _invBoolToVis;
    private static IValueConverter? _dotBrush;

    private static Brush? _chargingHaloBrush;
    private static Brush? _cardSpotlightBrush;
    private static Brush? _chevronBgBrush;
    private static Brush? _chevronBorderBrush;
    private static Brush? _chevronStrokeBrush;
    private static Brush? _dividerBrush;
    private static Brush? _fallbackStrokeBrush;
    private static bool _resourcesResolved;

    private readonly Border _cardShadowLayer;
    private readonly Border _cardRoot;
    private readonly Border _hoverChevron;
    private readonly Path _chevronPath;
    private readonly Ellipse _chargingGlowHalo;
    private readonly Ellipse _spotlight;
    private readonly Image _deviceArtwork;
    private readonly Path _fallbackIcon;
    private readonly TextBlock _nameText;
    private readonly TextBlock _stateText;
    private readonly TextBlock _subBatteryText;
    private readonly TextBlock _batteryPctText;
    private readonly Border _statusPill;
    private readonly Border _divider;
    private readonly ChargingPulseController _pulseController;
    private TranslateTransform? _cardLiftTransform;
    private TranslateTransform? _shadowLiftTransform;
    private TranslateTransform? _artworkLiftTransform;
    private ScaleTransform? _artworkScaleTransform;
    private TranslateTransform? _chevronSlideTransform;
    private bool _isMouseDown;
    private bool _isElevated;

    public bool IsChargingAnimationActive => _pulseController.IsAnimating;
    public bool CardSurfaceHasEffect => _cardRoot.Effect != null;
    internal string DisplayedNameText => _nameText.Text;

    public DeviceCardControl()
    {
        EnsureSharedResources();

        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Width = 244;
        Height = 304;
        Margin = new Thickness(9);

        // Layer 0: Static drop shadow decoupled from animated card content (GPU-cached on charging cards)
        _cardShadowLayer = new Border
        {
            CornerRadius = new CornerRadius(10),
            IsHitTestVisible = false,
            Style = _cardShadowLayerStyle
        };

        // Hover detail chevron
        _chevronPath = new Path
        {
            Data = ChevronGeometry,
            Width = 9,
            Height = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = _chevronStrokeBrush,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = System.Windows.Media.Brushes.Transparent
        };

        _hoverChevron = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = _chevronBgBrush,
            BorderBrush = _chevronBorderBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
            IsHitTestVisible = false,
            Child = _chevronPath
        };
        System.Windows.Controls.Panel.SetZIndex(_hoverChevron, 5);

        // Soft radial illumination halo when Charging (24 FPS managed by ChargingPulseController)
        _chargingGlowHalo = new Ellipse
        {
            Width = 170,
            Height = 170,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = _chargingHaloBrush
        };
        _chargingGlowHalo.SetBinding(VisibilityProperty, new Binding(nameof(DeviceInfo.IsChargingState)) { Converter = _boolToVis });

        // Studio spotlight behind connected devices
        _spotlight = new Ellipse
        {
            Width = 148,
            Height = 148,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = _cardSpotlightBrush
        };
        _spotlight.SetBinding(VisibilityProperty, new Binding(nameof(DeviceInfo.IsInactive)) { Converter = _invBoolToVis });

        // Device Studio Product Image
        _deviceArtwork = new Image
        {
            MaxWidth = 200,
            MaxHeight = 154,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Style = _artworkStyle
        };
        RenderOptions.SetBitmapScalingMode(_deviceArtwork, BitmapScalingMode.HighQuality);

        var imageBinding = new MultiBinding { Converter = _deviceImageConverter };
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IconKey)));
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IsInactive)));
        imageBinding.Bindings.Add(new Binding(nameof(DeviceInfo.IsChargingState)));
        _deviceArtwork.SetBinding(Image.SourceProperty, imageBinding);

        // Generic fallback icon when no PNG exists
        _fallbackIcon = new Path
        {
            Data = FallbackGeometry,
            Width = 54,
            Height = 54,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = _fallbackStrokeBrush,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Fill = System.Windows.Media.Brushes.Transparent,
            Visibility = Visibility.Collapsed
        };
        _fallbackIcon.SetBinding(VisibilityProperty, new Binding(nameof(Image.Source))
        {
            Source = _deviceArtwork,
            Converter = GetInvNullToVis()
        });

        var stageGrid = new Grid { Margin = new Thickness(0, 2, 0, 8) };
        stageGrid.Children.Add(_hoverChevron);
        stageGrid.Children.Add(_chargingGlowHalo);
        stageGrid.Children.Add(_spotlight);
        stageGrid.Children.Add(_deviceArtwork);
        stageGrid.Children.Add(_fallbackIcon);

        // Row 1: Device Name
        _nameText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 3),
            Style = _nameStyle
        };
        _nameText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.DisplayName)));
        Grid.SetRow(_nameText, 1);

        // Row 2: State Subtitle
        var stateDot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        stateDot.SetBinding(Shape.FillProperty, new Binding(nameof(DeviceInfo.State)) { Converter = _dotBrush });

        _stateText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = _stateTextStyle
        };
        _stateText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.StateDisplayText)));

        var stateRowPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        stateRowPanel.Children.Add(stateDot);
        stateRowPanel.Children.Add(_stateText);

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

        _batteryPctText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = _batteryPercentStyle
        };
        _batteryPctText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.BatteryDisplayText)));

        var batteryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent,
            Style = _batteryTooltipStyle
        };
        ToolTipService.SetInitialShowDelay(batteryPanel, 100);
        batteryPanel.Children.Add(batteryMeter);
        batteryPanel.Children.Add(_batteryPctText);

        _divider = new Border
        {
            Width = 1,
            Height = 18,
            Background = _dividerBrush,
            Margin = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_divider, 1);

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
        pillGrid.Children.Add(_divider);
        pillGrid.Children.Add(connBadge);

        _statusPill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Height = 38,
            Padding = new Thickness(12, 0, 12, 0),
            BorderThickness = new Thickness(1),
            Style = _statusPillStyle,
            Child = pillGrid
        };
        ToolTipService.SetInitialShowDelay(_statusPill, 120);
        ToolTipService.SetShowDuration(_statusPill, 12000);
        Grid.SetRow(_statusPill, 3);

        // Row 4: Compact Multi-Component Sub-Battery Strip (Left / Right / Case — collapsed for single-battery devices)
        _subBatteryText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 6, 0, 0),
            Style = _stateTextStyle
        };
        _subBatteryText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.SubBatteryCompactSummary)));
        _subBatteryText.SetBinding(VisibilityProperty, new Binding(nameof(DeviceInfo.HasSubBatteries)) { Converter = _boolToVis });
        Grid.SetRow(_subBatteryText, 4);

        // Main card layout grid
        var cardContentGrid = new Grid();
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardContentGrid.Children.Add(stageGrid);
        cardContentGrid.Children.Add(_nameText);
        cardContentGrid.Children.Add(stateSubtitleBorder);
        cardContentGrid.Children.Add(_statusPill);
        cardContentGrid.Children.Add(_subBatteryText);

        // Layer 1: Interactive Fluent 2 card surface (Effect intentionally null so halo pulse never re-blurs the card)
        _cardRoot = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 14),
            Cursor = Cursors.Hand,
            Focusable = true,
            Style = _cardSurfaceStyle,
            Child = cardContentGrid
        };
        // Hover events live on the stationary outer Grid so lifting the inner card never causes edge jitter
        MouseEnter += Card_MouseEnter;
        MouseLeave += Card_MouseLeave;
        IsVisibleChanged += Card_IsVisibleChanged;

        _cardRoot.MouseLeftButtonDown += CardRoot_MouseLeftButtonDown;
        _cardRoot.MouseLeftButtonUp += CardRoot_MouseLeftButtonUp;
        _cardRoot.KeyDown += CardRoot_KeyDown;
        _cardRoot.GotKeyboardFocus += CardRoot_GotKeyboardFocus;
        _cardRoot.LostKeyboardFocus += CardRoot_LostKeyboardFocus;

        Children.Add(_cardShadowLayer);
        Children.Add(_cardRoot);

        _pulseController = new ChargingPulseController(this, _chargingGlowHalo);
    }

    public static void RefreshSharedThemeResources()
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        _cardShadowLayerStyle = app.TryFindResource("DeviceCardShadowLayerStyle") as Style;
        _cardSurfaceStyle = app.TryFindResource("DeviceCardSurfaceStyle") as Style;
        _artworkStyle = app.TryFindResource("DeviceCardArtworkStyle") as Style;
        _nameStyle = app.TryFindResource("DeviceCardNameStyle") as Style;
        _stateTextStyle = app.TryFindResource("DeviceStateTextStyle") as Style;
        _statusPillStyle = app.TryFindResource("DeviceCardStatusPillStyle") as Style;
        _batteryPercentStyle = app.TryFindResource("DeviceCardBatteryPercentStyle") as Style;

        _chargingHaloBrush = app.TryFindResource("ChargingHaloBrush") as Brush;
        _cardSpotlightBrush = app.TryFindResource("CardSpotlightBrush") as Brush;
        _chevronBgBrush = app.TryFindResource("ChevronBgBrush") as Brush;
        _chevronBorderBrush = app.TryFindResource("ControlBorderBrush") as Brush;
        _chevronStrokeBrush = app.TryFindResource("ChevronStrokeBrush") as Brush;
        _dividerBrush = app.TryFindResource("DividerBrush") as Brush;
        _fallbackStrokeBrush = app.TryFindResource("TextTertiaryBrush") as Brush;
    }

    public void RefreshThemeBrushes()
    {
        _cardShadowLayer.Style = _cardShadowLayerStyle;
        _cardRoot.Style = _cardSurfaceStyle;
        _deviceArtwork.Style = _artworkStyle;
        _nameText.Style = _nameStyle;
        _stateText.Style = _stateTextStyle;
        _subBatteryText.Style = _stateTextStyle;
        _statusPill.Style = _statusPillStyle;
        _batteryPctText.Style = _batteryPercentStyle;

        _hoverChevron.Background = _chevronBgBrush;
        _hoverChevron.BorderBrush = _chevronBorderBrush;
        _chevronPath.Stroke = _chevronStrokeBrush;
        _chargingGlowHalo.Fill = _chargingHaloBrush;
        _spotlight.Fill = _cardSpotlightBrush;
        _fallbackIcon.Stroke = _fallbackStrokeBrush;
        _divider.Background = _dividerBrush;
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
        _stateTextStyle = app.TryFindResource("DeviceStateTextStyle") as Style;
        _statusPillStyle = app.TryFindResource("DeviceCardStatusPillStyle") as Style;
        _batteryTooltipStyle = app.TryFindResource("DeviceCardBatteryTooltipStyle") as Style;
        _batteryPercentStyle = app.TryFindResource("DeviceCardBatteryPercentStyle") as Style;
        _deviceImageConverter = app.TryFindResource("SharedDeviceImageConverter") as IMultiValueConverter;
        _boolToVis = app.TryFindResource("SharedBoolToVis") as IValueConverter;
        _invBoolToVis = app.TryFindResource("SharedInvBoolToVis") as IValueConverter;
        _dotBrush = app.TryFindResource("SharedDotBrush") as IValueConverter;
        RefreshSharedThemeResources();
        _resourcesResolved = true;
    }

    private void EnsureHoverTransforms()
    {
        if (_cardLiftTransform != null) return;

        _cardLiftTransform = new TranslateTransform();
        _cardRoot.RenderTransform = _cardLiftTransform;

        _shadowLiftTransform = new TranslateTransform();
        _cardShadowLayer.RenderTransform = _shadowLiftTransform;

        _artworkScaleTransform = new ScaleTransform(1.0, 1.0);
        _artworkLiftTransform = new TranslateTransform();
        var artworkGroup = new TransformGroup();
        artworkGroup.Children.Add(_artworkScaleTransform);
        artworkGroup.Children.Add(_artworkLiftTransform);
        _deviceArtwork.RenderTransformOrigin = new Point(0.5, 0.5);
        _deviceArtwork.RenderTransform = artworkGroup;

        _chevronSlideTransform = new TranslateTransform(4, 0);
        _hoverChevron.RenderTransform = _chevronSlideTransform;
    }

    private void AnimateHoverState(bool elevated, bool pressed = false)
    {
        if (!elevated && _cardLiftTransform == null) return;
        EnsureHoverTransforms();

        _isElevated = elevated;

        double cardY = pressed ? -2.0 : (elevated ? -6.0 : 0.0);
        double shadowY = pressed ? -1.0 : (elevated ? -2.5 : 0.0);
        double artY = pressed ? -2.0 : (elevated ? -5.0 : 0.0);
        double artScale = pressed ? 1.01 : (elevated ? 1.035 : 1.0);
        double chevronOpacity = elevated ? 0.92 : 0.0;
        double chevronX = elevated ? 0.0 : 4.0;

        Duration dur = pressed ? PressDuration : (elevated ? HoverEnterDuration : HoverLeaveDuration);
        IEasingFunction ease = elevated ? HoverEaseOut : HoverReturnEase;

        _cardLiftTransform!.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(cardY, dur) { EasingFunction = ease });
        _shadowLiftTransform!.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(shadowY, dur) { EasingFunction = ease });
        _artworkLiftTransform!.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(artY, dur) { EasingFunction = ease });
        _artworkScaleTransform!.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(artScale, dur) { EasingFunction = ease });
        _artworkScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(artScale, dur) { EasingFunction = ease });

        _hoverChevron.BeginAnimation(OpacityProperty,
            new DoubleAnimation(chevronOpacity, ChevronFadeDuration) { EasingFunction = ease });
        _chevronSlideTransform!.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(chevronX, ChevronFadeDuration) { EasingFunction = ease });
    }

    private void SnapHoverToRest()
    {
        _isMouseDown = false;
        _isElevated = false;
        if (_cardLiftTransform == null) return;

        _cardLiftTransform.BeginAnimation(TranslateTransform.YProperty, null);
        _cardLiftTransform.Y = 0;
        _shadowLiftTransform!.BeginAnimation(TranslateTransform.YProperty, null);
        _shadowLiftTransform.Y = 0;
        _artworkLiftTransform!.BeginAnimation(TranslateTransform.YProperty, null);
        _artworkLiftTransform.Y = 0;
        _artworkScaleTransform!.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _artworkScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _artworkScaleTransform.ScaleX = 1.0;
        _artworkScaleTransform.ScaleY = 1.0;
        _hoverChevron.BeginAnimation(OpacityProperty, null);
        _hoverChevron.Opacity = 0;
        _chevronSlideTransform!.BeginAnimation(TranslateTransform.XProperty, null);
        _chevronSlideTransform.X = 4;
    }

    private void Card_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible && _isElevated)
        {
            SnapHoverToRest();
        }
    }

    private void CardRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isMouseDown = true;
        AnimateHoverState(elevated: true, pressed: true);
    }

    private void CardRoot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isMouseDown) return;
        _isMouseDown = false;
        RaiseDeviceClicked();
    }

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        AnimateHoverState(elevated: true);
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        _isMouseDown = false;
        if (!_cardRoot.IsKeyboardFocused)
        {
            AnimateHoverState(elevated: false);
        }
    }

    private void CardRoot_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AnimateHoverState(elevated: true);
    }

    private void CardRoot_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsMouseOver)
        {
            AnimateHoverState(elevated: false);
        }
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
