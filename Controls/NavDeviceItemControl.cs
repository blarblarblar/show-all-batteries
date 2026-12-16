using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShowAllBatteries.Converters;
using ShowAllBatteries.Models;
using Brush = System.Windows.Media.Brush;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Ultra-lightweight, zero-BAML, zero-ControlTemplate left-rail device shortcut item.
/// Derives directly from Border so there is no UserControl / ContentPresenter overhead.
/// </summary>
public sealed class NavDeviceItemControl : Border
{
    public static readonly RoutedEvent NavDeviceClickedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(NavDeviceClicked),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(NavDeviceItemControl));

    public event RoutedEventHandler NavDeviceClicked
    {
        add => AddHandler(NavDeviceClickedEvent, value);
        remove => RemoveHandler(NavDeviceClickedEvent, value);
    }

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    private static Style? _rowStyle;
    private static Brush? _textPrimaryBrush;
    private static Brush? _textInactiveBrush;
    private static Brush? _chargingAccentBrush;
    private static Brush? _warningAccentBrush;
    private static Brush? _criticalAccentBrush;
    private static Brush? _selectedBgBrush;
    private static Brush? _accentBrush;
    private static bool _resolved;

    private readonly Border _accentPill;
    private readonly Ellipse _dot;
    private readonly TextBlock _nameText;
    private readonly TextBlock _pctText;
    private DeviceInfo? _boundDevice;
    private bool _isSelected;

    internal string DisplayedNameText => _nameText.Text;

    public NavDeviceItemControl()
    {
        EnsureSharedResources();

        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        CornerRadius = new CornerRadius(5);
        Padding = new Thickness(4, 6, 10, 6);
        Margin = new Thickness(0, 1, 0, 1);
        Cursor = Cursors.Hand;
        Style = _rowStyle;

        _accentPill = new Border
        {
            Width = 3,
            Height = 14,
            CornerRadius = new CornerRadius(1.5),
            Background = _accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0),
            Visibility = Visibility.Hidden
        };

        _dot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Margin = new Thickness(2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_dot, 1);

        _nameText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _textPrimaryBrush
        };
        Grid.SetColumn(_nameText, 2);

        _pctText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _textPrimaryBrush
        };
        Grid.SetColumn(_pctText, 3);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_accentPill);
        grid.Children.Add(_dot);
        grid.Children.Add(_nameText);
        grid.Children.Add(_pctText);

        Child = grid;
        DataContextChanged += OnDeviceDataContextChanged;
        Loaded += (_, _) => AttachDevice(DataContext as DeviceInfo);
        Unloaded += (_, _) => DetachDevice();
        MouseLeftButtonUp += (_, _) =>
        {
            if (DataContext is DeviceInfo)
            {
                RaiseEvent(new RoutedEventArgs(NavDeviceClickedEvent, this));
            }
        };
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
            SyncAll(dev);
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
                if (_boundDevice != null) SyncAll(_boundDevice);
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
            case nameof(DeviceInfo.BatteryPercent):
            case nameof(DeviceInfo.BatteryDisplayText):
            case nameof(DeviceInfo.IsLowBattery):
            case nameof(DeviceInfo.IsCriticalBattery):
                _pctText.Text = dev.BatteryDisplayText;
                _pctText.Foreground = ResolvePercentBrush(dev);
                break;
            case nameof(DeviceInfo.State):
            case nameof(DeviceInfo.IsChargingState):
            case nameof(DeviceInfo.IsInactive):
                _dot.Fill = DeviceDotBrushConverter.ResolveBrush(dev.State);
                _nameText.Foreground = dev.IsInactive ? _textInactiveBrush : _textPrimaryBrush;
                _pctText.Foreground = ResolvePercentBrush(dev);
                break;
            case null:
            case "":
                SyncAll(dev);
                break;
        }
    }

    private void SyncAll(DeviceInfo dev)
    {
        _dot.Fill = DeviceDotBrushConverter.ResolveBrush(dev.State);
        _nameText.Text = dev.DisplayName;
        _nameText.Foreground = dev.IsInactive ? _textInactiveBrush : _textPrimaryBrush;
        _pctText.Text = dev.BatteryDisplayText;
        _pctText.Foreground = ResolvePercentBrush(dev);
    }

    private static Brush? ResolvePercentBrush(DeviceInfo dev)
    {
        if (dev.IsInactive) return _textInactiveBrush;
        if (dev.IsCriticalBattery) return _criticalAccentBrush;
        if (dev.IsLowBattery) return _warningAccentBrush;
        if (dev.IsChargingState) return _chargingAccentBrush;
        return _textPrimaryBrush;
    }

    public void SetSelected(bool selected)
    {
        _isSelected = selected;
        _accentPill.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
        if (selected)
        {
            Style = null;
            Background = _selectedBgBrush;
        }
        else
        {
            ClearValue(BackgroundProperty);
            Style = _rowStyle;
        }
    }

    public static void RefreshSharedThemeResources()
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        _rowStyle = app.TryFindResource("NavDeviceRowStyle") as Style;
        _textPrimaryBrush = app.TryFindResource("TextPrimaryBrush") as Brush;
        _textInactiveBrush = app.TryFindResource("TextInactiveBrush") as Brush;
        _chargingAccentBrush = app.TryFindResource("ChargingAccentBrush") as Brush;
        _warningAccentBrush = app.TryFindResource("WarningAccentBrush") as Brush;
        _criticalAccentBrush = app.TryFindResource("CriticalAccentBrush") as Brush;
        _selectedBgBrush = app.TryFindResource("NavItemSelectedBgBrush") as Brush;
        _accentBrush = app.TryFindResource("AccentBrush") as Brush;
    }

    public void RefreshThemeBrushes()
    {
        _accentPill.Background = _accentBrush;
        if (_boundDevice != null)
        {
            SyncAll(_boundDevice);
        }
        else
        {
            _nameText.Foreground = _textPrimaryBrush;
            _pctText.Foreground = _textPrimaryBrush;
        }
        SetSelected(_isSelected);
    }

    private static void EnsureSharedResources()
    {
        if (_resolved) return;
        RefreshSharedThemeResources();
        _resolved = true;
    }
}

/// <summary>
/// Direct-container ItemsControl that instantiates <see cref="NavDeviceItemControl"/> directly in C#
/// with zero ContentPresenter wrapper or BAML DataTemplate inflation overhead per nav item.
/// </summary>
public sealed class NavDeviceItemsControl : ItemsControl
{
    protected override bool IsItemItsOwnContainerOverride(object item) => item is NavDeviceItemControl;

    protected override DependencyObject GetContainerForItemOverride() => new NavDeviceItemControl();
}
