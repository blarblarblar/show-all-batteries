using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using ShowAllBatteries.Converters;
using ShowAllBatteries.Models;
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

    // Cached pre-frozen theme brushes, effects & BitmapCache (zero per-card Style DataTrigger / DynamicResource overhead)
    private static Brush? _cardShadowBgBrush;
    private static Effect? _cardShadowEffect;
    private static CacheMode? _cardBitmapCache;

    private static Brush? _cardBgBrush;
    private static Brush? _cardBgHoverBrush;
    private static Brush? _cardBgInactiveBrush;
    private static Brush? _cardBgInactiveHoverBrush;
    private static Brush? _cardBorderBrush;
    private static Brush? _cardBorderHoverBrush;
    private static Brush? _cardBorderChargingBrush;
    private static Brush? _cardBorderInactiveBrush;

    private static Effect? _artworkShadowDefault;
    private static Effect? _artworkShadowCharging;
    private static Effect? _artworkShadowInactive;

    private static Brush? _textPrimaryBrush;
    private static Brush? _textSecondaryBrush;
    private static Brush? _textInactiveBrush;
    private static Brush? _chargingAccentBrush;
    private static Brush? _warningAccentBrush;
    private static Brush? _criticalAccentBrush;

    private static Brush? _statusPillBgBrush;
    private static Brush? _statusPillBorderBrush;
    private static Brush? _statusPillChargingBgBrush;
    private static Brush? _statusPillChargingBorderBrush;
    private static Brush? _statusPillInactiveBgBrush;
    private static Brush? _statusPillInactiveBorderBrush;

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
    private readonly Ellipse _stateDot;
    private readonly TextBlock _stateText;
    private readonly Border _stateSubtitleBorder;
    private readonly StackPanel _batteryPanel;
    private readonly BatteryMeterControl _batteryMeter;
    private readonly ConnectionBadgeControl _connBadge;
    private readonly TextBlock _subBatteryText;
    private readonly TextBlock _batteryPctText;
    private readonly Border _statusPill;
    private readonly Border _divider;
    private readonly ChargingPulseController _pulseController;
    private DeviceInfo? _boundDevice;
    private string? _lastArtIconKey;
    private bool _lastArtInactive;
    private bool _lastArtCharging;
    private bool _hasArtKey;
    private bool _isCardHovered;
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
        // Inset slightly so its solid backing never peeks out past the rounded card edge during hover lift
        _cardShadowLayer = new Border
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(9),
            IsHitTestVisible = false,
            Background = _cardShadowBgBrush,
            Effect = _cardShadowEffect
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
            Fill = _chargingHaloBrush,
            Visibility = Visibility.Collapsed
        };

        // Studio spotlight behind connected devices
        _spotlight = new Ellipse
        {
            Width = 148,
            Height = 148,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = _cardSpotlightBrush
        };

        // Device Studio Product Image
        _deviceArtwork = new Image
        {
            MaxWidth = 200,
            MaxHeight = 154,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = _artworkShadowDefault
        };
        RenderOptions.SetBitmapScalingMode(_deviceArtwork, BitmapScalingMode.HighQuality);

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
            Foreground = _textPrimaryBrush
        };
        Grid.SetRow(_nameText, 1);

        // Row 2: State Subtitle
        _stateDot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        _stateText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = _textSecondaryBrush
        };

        var stateRowPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        stateRowPanel.Children.Add(_stateDot);
        stateRowPanel.Children.Add(_stateText);

        _stateSubtitleBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 0, 10),
            Cursor = Cursors.Arrow,
            Child = stateRowPanel
        };
        ToolTipService.SetInitialShowDelay(_stateSubtitleBorder, 120);
        ToolTipService.SetShowDuration(_stateSubtitleBorder, 12000);
        Grid.SetRow(_stateSubtitleBorder, 2);

        // Row 3: Status Pill Box
        _batteryMeter = new BatteryMeterControl(deferInitialVisual: true) { VerticalAlignment = VerticalAlignment.Center };

        _batteryPctText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _textPrimaryBrush
        };

        _batteryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent
        };
        ToolTipService.SetInitialShowDelay(_batteryPanel, 100);
        _batteryPanel.Children.Add(_batteryMeter);
        _batteryPanel.Children.Add(_batteryPctText);

        _divider = new Border
        {
            Width = 1,
            Height = 18,
            Background = _dividerBrush,
            Margin = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_divider, 1);

        _connBadge = new ConnectionBadgeControl(deferInitialVisual: true) { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_connBadge, 2);

        var pillGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pillGrid.Children.Add(_batteryPanel);
        pillGrid.Children.Add(_divider);
        pillGrid.Children.Add(_connBadge);

        _statusPill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Height = 38,
            Padding = new Thickness(12, 0, 12, 0),
            BorderThickness = new Thickness(1),
            Background = _statusPillBgBrush,
            BorderBrush = _statusPillBorderBrush,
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
            Visibility = Visibility.Collapsed,
            Foreground = _textSecondaryBrush
        };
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
        cardContentGrid.Children.Add(_stateSubtitleBorder);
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
            Background = _cardBgBrush,
            BorderBrush = _cardBorderBrush,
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

        DataContextChanged += OnDeviceDataContextChanged;
        Loaded += OnCardLoaded;
        Unloaded += OnCardUnloaded;
    }

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        AttachDevice(DataContext as DeviceInfo);
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs e)
    {
        DetachDevice();
    }

    private void OnDeviceDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachDevice(e.NewValue as DeviceInfo);
    }

    private void AttachDevice(DeviceInfo? dev)
    {
        if (ReferenceEquals(_boundDevice, dev))
        {
            return;
        }

        DetachDevice();
        _boundDevice = dev;
        if (dev != null)
        {
            dev.PropertyChanged += OnBoundDevicePropertyChanged;
            SyncAllFromDevice(dev);
        }
    }

    private void DetachDevice()
    {
        if (_boundDevice != null)
        {
            _boundDevice.PropertyChanged -= OnBoundDevicePropertyChanged;
            _boundDevice = null;
        }
    }

    private void OnBoundDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundDevice == null) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_boundDevice != null) SyncAllFromDevice(_boundDevice);
            });
            return;
        }

        var dev = _boundDevice;
        switch (e.PropertyName)
        {
            case nameof(DeviceInfo.DisplayName):
            case nameof(DeviceInfo.Name):
            case nameof(DeviceInfo.CustomAlias):
                _nameText.Text = dev.DisplayName;
                break;
            case nameof(DeviceInfo.State):
            case nameof(DeviceInfo.StateDisplayText):
            case nameof(DeviceInfo.IsChargingState):
            case nameof(DeviceInfo.IsInactive):
                ApplyVisualState(dev);
                UpdateArtwork(dev);
                break;
            case nameof(DeviceInfo.BatteryPercent):
            case nameof(DeviceInfo.BatteryDisplayText):
            case nameof(DeviceInfo.IsLowBattery):
            case nameof(DeviceInfo.IsCriticalBattery):
                _batteryMeter.BatteryPercent = dev.BatteryPercent;
                _batteryPctText.Text = dev.BatteryDisplayText;
                _batteryPctText.Foreground = ResolveBatteryPercentBrush(dev);
                break;
            case nameof(DeviceInfo.EffectiveBatteryTooltip):
            case nameof(DeviceInfo.ChargingEtaTooltip):
                ApplyTooltips(dev);
                break;
            case nameof(DeviceInfo.IconKey):
                UpdateArtwork(dev);
                break;
            case nameof(DeviceInfo.ConnectionType):
                _connBadge.ConnectionType = dev.ConnectionType;
                break;
            case nameof(DeviceInfo.ConnectionLabel):
                _connBadge.ConnectionLabel = dev.ConnectionLabel;
                break;
            case nameof(DeviceInfo.SubBatteryCompactSummary):
            case nameof(DeviceInfo.HasSubBatteries):
                _subBatteryText.Text = dev.SubBatteryCompactSummary;
                _subBatteryText.Visibility = dev.HasSubBatteries ? Visibility.Visible : Visibility.Collapsed;
                break;
            case null:
            case "":
                SyncAllFromDevice(dev);
                break;
        }
    }

    private void SyncAllFromDevice(DeviceInfo dev)
    {
        _nameText.Text = dev.DisplayName;
        _batteryPctText.Text = dev.BatteryDisplayText;
        _subBatteryText.Text = dev.SubBatteryCompactSummary;
        _subBatteryText.Visibility = dev.HasSubBatteries ? Visibility.Visible : Visibility.Collapsed;
        ApplyVisualState(dev);
        ApplyTooltips(dev);
        UpdateArtwork(dev);
    }

    private void ApplyVisualState(DeviceInfo dev)
    {
        bool charging = dev.IsChargingState;
        bool inactive = dev.IsInactive;

        _chargingGlowHalo.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
        _spotlight.Visibility = inactive ? Visibility.Collapsed : Visibility.Visible;
        _cardShadowLayer.CacheMode = charging ? _cardBitmapCache : null;

        _deviceArtwork.Opacity = inactive ? 0.46 : 1.0;
        _deviceArtwork.Effect = inactive
            ? _artworkShadowInactive
            : (charging ? _artworkShadowCharging : _artworkShadowDefault);
        _deviceArtwork.CacheMode = charging ? _cardBitmapCache : null;

        _nameText.Foreground = inactive ? _textInactiveBrush : _textPrimaryBrush;

        Brush stateBrush = inactive
            ? _textInactiveBrush!
            : (charging ? _chargingAccentBrush! : _textSecondaryBrush!);
        _stateDot.Fill = DeviceDotBrushConverter.ResolveBrush(dev.State);
        _stateText.Text = dev.StateDisplayText;
        _stateText.Foreground = stateBrush;
        _subBatteryText.Foreground = stateBrush;
        _stateSubtitleBorder.Cursor = charging ? Cursors.Help : Cursors.Arrow;

        _batteryMeter.SetState(dev.BatteryPercent, charging, inactive);
        _connBadge.SetState(dev.ConnectionType, dev.ConnectionLabel, inactive);
        _batteryPctText.Foreground = ResolveBatteryPercentBrush(dev);

        _statusPill.Background = inactive
            ? _statusPillInactiveBgBrush
            : (charging ? _statusPillChargingBgBrush : _statusPillBgBrush);
        _statusPill.BorderBrush = inactive
            ? _statusPillInactiveBorderBrush
            : (charging ? _statusPillChargingBorderBrush : _statusPillBorderBrush);

        ApplyCardSurfaceBrushes(dev);
    }

    private void ApplyCardSurfaceBrushes(DeviceInfo? dev)
    {
        bool inactive = dev?.IsInactive == true;
        bool charging = dev?.IsChargingState == true;
        if (inactive)
        {
            _cardRoot.Background = _isCardHovered ? _cardBgInactiveHoverBrush : _cardBgInactiveBrush;
            _cardRoot.BorderBrush = _isCardHovered ? _cardBorderHoverBrush : _cardBorderInactiveBrush;
        }
        else if (charging)
        {
            _cardRoot.Background = _isCardHovered ? _cardBgHoverBrush : _cardBgBrush;
            _cardRoot.BorderBrush = _cardBorderChargingBrush;
        }
        else
        {
            _cardRoot.Background = _isCardHovered ? _cardBgHoverBrush : _cardBgBrush;
            _cardRoot.BorderBrush = _isCardHovered ? _cardBorderHoverBrush : _cardBorderBrush;
        }
    }

    private void ApplyTooltips(DeviceInfo dev)
    {
        string? tip = dev.IsChargingState ? dev.ChargingEtaTooltip : dev.EffectiveBatteryTooltip;
        _stateSubtitleBorder.ToolTip = tip;
        _batteryPanel.ToolTip = tip;
        _statusPill.ToolTip = tip;
    }

    private static Brush? ResolveBatteryPercentBrush(DeviceInfo dev)
    {
        if (dev.IsInactive) return _textInactiveBrush;
        if (dev.IsCriticalBattery) return _criticalAccentBrush;
        if (dev.IsLowBattery) return _warningAccentBrush;
        if (dev.IsChargingState) return _chargingAccentBrush;
        return _textPrimaryBrush;
    }

    private void UpdateArtwork(DeviceInfo dev)
    {
        if (_hasArtKey
            && _lastArtInactive == dev.IsInactive
            && _lastArtCharging == dev.IsChargingState
            && string.Equals(_lastArtIconKey, dev.IconKey, StringComparison.Ordinal))
        {
            return;
        }

        _hasArtKey = true;
        _lastArtIconKey = dev.IconKey;
        _lastArtInactive = dev.IsInactive;
        _lastArtCharging = dev.IsChargingState;

        var pose = (dev.IsChargingState && !dev.IsInactive)
            ? Services.DeviceArtworkPose.Charging
            : Services.DeviceArtworkPose.Standard;
        var bmp = DeviceImageMultiConverter.ResolveBitmap(dev.IconKey, dev.IsInactive, pose);
        _deviceArtwork.Source = bmp;
        _fallbackIcon.Visibility = bmp == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public static void RefreshSharedThemeResources()
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        _cardShadowBgBrush = app.TryFindResource("CardShadowBgBrush") as Brush;
        _cardShadowEffect = app.TryFindResource("CardShadowEffect") as Effect;
        _cardBitmapCache = app.TryFindResource("ThemeCardBitmapCache") as CacheMode;

        _cardBgBrush = app.TryFindResource("CardBackgroundBrush") as Brush;
        _cardBgHoverBrush = app.TryFindResource("CardBackgroundHoverBrush") as Brush;
        _cardBgInactiveBrush = app.TryFindResource("CardBackgroundInactiveBrush") as Brush;
        _cardBgInactiveHoverBrush = app.TryFindResource("CardBackgroundInactiveHoverBrush") as Brush;
        _cardBorderBrush = app.TryFindResource("CardBorderBrush") as Brush;
        _cardBorderHoverBrush = app.TryFindResource("CardBorderHoverBrush") as Brush;
        _cardBorderChargingBrush = app.TryFindResource("CardBorderChargingBrush") as Brush;
        _cardBorderInactiveBrush = app.TryFindResource("CardBorderInactiveBrush") as Brush;

        _artworkShadowDefault = app.TryFindResource("ArtworkShadowDefault") as Effect;
        _artworkShadowCharging = app.TryFindResource("ArtworkShadowCharging") as Effect;
        _artworkShadowInactive = app.TryFindResource("ArtworkShadowInactive") as Effect;

        _textPrimaryBrush = app.TryFindResource("TextPrimaryBrush") as Brush;
        _textSecondaryBrush = app.TryFindResource("TextSecondaryBrush") as Brush;
        _textInactiveBrush = app.TryFindResource("TextInactiveBrush") as Brush;
        _chargingAccentBrush = app.TryFindResource("ChargingAccentBrush") as Brush;
        _warningAccentBrush = app.TryFindResource("WarningAccentBrush") as Brush;
        _criticalAccentBrush = app.TryFindResource("CriticalAccentBrush") as Brush;

        _statusPillBgBrush = app.TryFindResource("StatusPillBgBrush") as Brush;
        _statusPillBorderBrush = app.TryFindResource("StatusPillBorderBrush") as Brush;
        _statusPillChargingBgBrush = app.TryFindResource("StatusPillChargingBgBrush") as Brush;
        _statusPillChargingBorderBrush = app.TryFindResource("StatusPillChargingBorderBrush") as Brush;
        _statusPillInactiveBgBrush = app.TryFindResource("StatusPillInactiveBgBrush") as Brush;
        _statusPillInactiveBorderBrush = app.TryFindResource("StatusPillInactiveBorderBrush") as Brush;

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
        _cardShadowLayer.Background = _cardShadowBgBrush;
        _cardShadowLayer.Effect = _cardShadowEffect;

        _hoverChevron.Background = _chevronBgBrush;
        _hoverChevron.BorderBrush = _chevronBorderBrush;
        _chevronPath.Stroke = _chevronStrokeBrush;
        _chargingGlowHalo.Fill = _chargingHaloBrush;
        _spotlight.Fill = _cardSpotlightBrush;
        _fallbackIcon.Stroke = _fallbackStrokeBrush;
        _divider.Background = _dividerBrush;

        if (_boundDevice != null)
        {
            ApplyVisualState(_boundDevice);
        }
        else
        {
            ApplyCardSurfaceBrushes(null);
        }
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }

    private static void EnsureSharedResources()
    {
        if (_resourcesResolved) return;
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
        double shadowY = cardY;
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
        _isCardHovered = true;
        ApplyCardSurfaceBrushes(_boundDevice);
        AnimateHoverState(elevated: true);
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        _isMouseDown = false;
        _isCardHovered = false;
        ApplyCardSurfaceBrushes(_boundDevice);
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

/// <summary>
/// Direct-container ItemsControl that instantiates <see cref="DeviceCardControl"/> directly in C#
/// with zero ContentPresenter wrapper or BAML DataTemplate inflation overhead per card.
/// </summary>
public sealed class DeviceCardItemsControl : ItemsControl
{
    protected override bool IsItemItsOwnContainerOverride(object item) => item is DeviceCardControl;

    protected override DependencyObject GetContainerForItemOverride() => new DeviceCardControl();
}
