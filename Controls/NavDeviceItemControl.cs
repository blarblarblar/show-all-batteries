using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using ShowAllBatteries.Models;
using Binding = System.Windows.Data.Binding;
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
    private static Style? _batteryPercentStyle;
    private static Brush? _textPrimaryBrush;
    private static Brush? _selectedBgBrush;
    private static Brush? _accentBrush;
    private static IValueConverter? _dotBrush;
    private static bool _resolved;

    private readonly Border _accentPill;
    private readonly TextBlock _nameText;
    private readonly TextBlock _pctText;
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

        var dot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Margin = new Thickness(2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        dot.SetBinding(Shape.FillProperty, new Binding(nameof(DeviceInfo.State)) { Converter = _dotBrush });
        Grid.SetColumn(dot, 1);

        _nameText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12.5,
            Foreground = _textPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _nameText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.DisplayName)));
        Grid.SetColumn(_nameText, 2);

        _pctText = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Style = _batteryPercentStyle
        };
        _pctText.SetBinding(TextBlock.TextProperty, new Binding(nameof(DeviceInfo.BatteryDisplayText)));
        Grid.SetColumn(_pctText, 3);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_accentPill);
        grid.Children.Add(dot);
        grid.Children.Add(_nameText);
        grid.Children.Add(_pctText);

        Child = grid;
        MouseLeftButtonUp += (_, _) =>
        {
            if (DataContext is DeviceInfo)
            {
                RaiseEvent(new RoutedEventArgs(NavDeviceClickedEvent, this));
            }
        };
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
        _batteryPercentStyle = app.TryFindResource("DeviceCardBatteryPercentStyle") as Style;
        _textPrimaryBrush = app.TryFindResource("TextPrimaryBrush") as Brush;
        _selectedBgBrush = app.TryFindResource("NavItemSelectedBgBrush") as Brush;
        _accentBrush = app.TryFindResource("AccentBrush") as Brush;
    }

    public void RefreshThemeBrushes()
    {
        _accentPill.Background = _accentBrush;
        _nameText.Foreground = _textPrimaryBrush;
        _pctText.Style = _batteryPercentStyle;
        SetSelected(_isSelected);
    }

    private static void EnsureSharedResources()
    {
        if (_resolved) return;
        var app = System.Windows.Application.Current;
        if (app == null) return;

        _dotBrush = app.TryFindResource("SharedDotBrush") as IValueConverter;
        RefreshSharedThemeResources();
        _resolved = true;
    }
}
