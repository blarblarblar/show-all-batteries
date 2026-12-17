using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Minimalist, icon-first Windows 11 quick-glance tray flyout with adaptive 4-edge anchoring
/// (Top, Left, Right, Bottom) supporting both native movable Windows 11 taskbars and
/// third-party top menu bars such as Muelle. Slides smoothly in/out along the active edge axis.
/// </summary>
public partial class TrayFlyoutWindow : Window
{
    private static readonly Duration SlideInDuration = new(TimeSpan.FromMilliseconds(240));
    private static readonly Duration FadeInDuration = new(TimeSpan.FromMilliseconds(200));
    private static readonly Duration SlideOutDuration = new(TimeSpan.FromMilliseconds(180));
    private static readonly Duration FadeOutDuration = new(TimeSpan.FromMilliseconds(160));

    private static readonly IEasingFunction SlideInEase = CreateSlideInEase();
    private static readonly IEasingFunction SlideOutEase = CreateSlideOutEase();

    private static IEasingFunction CreateSlideInEase()
    {
        var ease = new PowerEase { Power = 3.2, EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static IEasingFunction CreateSlideOutEase()
    {
        var ease = new PowerEase { Power = 2.4, EasingMode = EasingMode.EaseIn };
        ease.Freeze();
        return ease;
    }

    private readonly ObservableCollection<DeviceInfo> _devices;
    private readonly Action<DeviceInfo> _onSelectDevice;
    private readonly Action _onOpenDashboard;
    private readonly Action _onOpenSettings;
    private readonly Func<Task> _onRefresh;
    private readonly TaskbarEnvironmentService _taskbarEnvironment;

    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _suppressDeactivateClose;
    private bool _isClosingAnimated;
    private int _animGeneration;
    private Point? _lastAnchorPointDip;
    private TaskbarEdge? _lastPreferredEdge;
    private FlyoutPlacement _lastPlacement = new(
        Left: 0,
        Top: 0,
        AnchorEdge: TaskbarEdge.Bottom,
        SlideHostMargin: new Thickness(16, 14, 12, 12),
        SlideStartX: 44.0,
        SlideStartY: 0.0,
        SlideOutX: 44.0,
        SlideOutY: 0.0);

    public bool WasRecentlyDeactivated =>
        _isClosingAnimated || (DateTime.UtcNow - _lastDeactivatedUtc) < TimeSpan.FromMilliseconds(320);

    public FlyoutPlacement LastPlacement => _lastPlacement;
    public TaskbarEdge ActiveAnchorEdge => _lastPlacement.AnchorEdge;

    public TrayFlyoutWindow(
        ObservableCollection<DeviceInfo> devices,
        Action<DeviceInfo> onSelectDevice,
        Action onOpenDashboard,
        Action onOpenSettings,
        Func<Task> onRefresh,
        Action? onExit = null,
        TaskbarEnvironmentService? taskbarEnvironment = null)
    {
        InitializeComponent();

        _devices = devices;
        _onSelectDevice = onSelectDevice;
        _onOpenDashboard = onOpenDashboard;
        _onOpenSettings = onOpenSettings;
        _onRefresh = onRefresh;
        _taskbarEnvironment = taskbarEnvironment ?? new TaskbarEnvironmentService();
        _ = onExit;

        FlyoutDevicesList.ItemsSource = _devices;
        _devices.CollectionChanged += OnDevicesChanged;
        PreviewMouseWheel += (_, e) =>
        {
            if (e.Handled || e.Delta == 0) return;
            if (MainWindow.TryScrollViewerByWheelDelta(FlyoutScrollViewer, e.Delta))
            {
                e.Handled = true;
            }
        };
        SourceInitialized += (_, _) => ApplyThemeBackdrop();
        SizeChanged += (_, _) => PositionNearTray(_lastAnchorPointDip, _lastPreferredEdge);
        UpdateSummary();
    }

    public void ApplyThemeBackdrop()
    {
        RootSurface.SetResourceReference(
            System.Windows.Controls.Border.BackgroundProperty,
            ThemeManager.IsTransparencyEnabled ? "FlyoutTintBrush" : "FlyoutSolidBrush");
    }

    public void ShowNearTray(Point? anchorPointDip = null, TaskbarEdge? preferredEdge = null)
    {
        _animGeneration++;
        _isClosingAnimated = false;
        _lastAnchorPointDip = anchorPointDip;
        _lastPreferredEdge = preferredEdge;

        UpdateSummary();
        PositionNearTray(anchorPointDip, preferredEdge);

        // Cancel any in-flight exit animation and start cleanly from the active edge
        SlideHost.BeginAnimation(OpacityProperty, null);
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        SlideHost.Opacity = 0;
        FlyoutSlideTransform.X = _lastPlacement.SlideStartX;
        FlyoutSlideTransform.Y = _lastPlacement.SlideStartY;

        if (!IsVisible)
        {
            Show();
        }
        ApplyThemeBackdrop();
        PositionNearTray(anchorPointDip, preferredEdge);
        Activate();

        if (Math.Abs(_lastPlacement.SlideStartX) > 0.01)
        {
            var slideInX = new DoubleAnimation(_lastPlacement.SlideStartX, 0, SlideInDuration)
            {
                EasingFunction = SlideInEase
            };
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideInX);
        }
        else
        {
            FlyoutSlideTransform.X = 0;
        }

        if (Math.Abs(_lastPlacement.SlideStartY) > 0.01)
        {
            var slideInY = new DoubleAnimation(_lastPlacement.SlideStartY, 0, SlideInDuration)
            {
                EasingFunction = SlideInEase
            };
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideInY);
        }
        else
        {
            FlyoutSlideTransform.Y = 0;
        }

        var fadeIn = new DoubleAnimation(0, 1, FadeInDuration)
        {
            EasingFunction = SlideInEase
        };
        SlideHost.BeginAnimation(OpacityProperty, fadeIn);
    }

    public void HideFlyout(bool animate = false)
    {
        if (!IsVisible) return;

        if (!animate)
        {
            _animGeneration++;
            _isClosingAnimated = false;
            SlideHost.BeginAnimation(OpacityProperty, null);
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            SlideHost.Opacity = 0;
            FlyoutSlideTransform.X = _lastPlacement.SlideOutX;
            FlyoutSlideTransform.Y = _lastPlacement.SlideOutY;

            _suppressDeactivateClose = true;
            Hide();
            _suppressDeactivateClose = false;
            return;
        }

        if (_isClosingAnimated) return;
        _isClosingAnimated = true;
        int gen = ++_animGeneration;

        double startX = FlyoutSlideTransform.X;
        double startY = FlyoutSlideTransform.Y;
        double startOpacity = SlideHost.Opacity;

        if (Math.Abs(_lastPlacement.SlideOutX) > 0.01 || Math.Abs(startX) > 0.01)
        {
            var slideOutX = new DoubleAnimation(startX, _lastPlacement.SlideOutX, SlideOutDuration)
            {
                EasingFunction = SlideOutEase
            };
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOutX);
        }

        if (Math.Abs(_lastPlacement.SlideOutY) > 0.01 || Math.Abs(startY) > 0.01)
        {
            var slideOutY = new DoubleAnimation(startY, _lastPlacement.SlideOutY, SlideOutDuration)
            {
                EasingFunction = SlideOutEase
            };
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideOutY);
        }

        var fadeOut = new DoubleAnimation(startOpacity, 0, FadeOutDuration)
        {
            EasingFunction = SlideOutEase
        };
        fadeOut.Completed += (_, _) =>
        {
            if (_animGeneration != gen) return;
            _isClosingAnimated = false;
            _suppressDeactivateClose = true;
            Hide();
            _suppressDeactivateClose = false;
        };

        SlideHost.BeginAnimation(OpacityProperty, fadeOut);
    }

    public void UpdateSummary()
    {
        FlyoutEmptyState.Visibility = _devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Detach()
    {
        _devices.CollectionChanged -= OnDevicesChanged;
    }

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        UpdateSummary();
        if (IsVisible)
        {
            PositionNearTray(_lastAnchorPointDip, _lastPreferredEdge);
        }
    }

    private void PositionNearTray(Point? anchorPointDip = null, TaskbarEdge? preferredEdge = null)
    {
        var env = _taskbarEnvironment.ResolveForAnchor(anchorPointDip);
        if (preferredEdge.HasValue && env.Edge != preferredEdge.Value)
        {
            env = env with { Edge = preferredEdge.Value };
        }
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 180;

        var placement = TaskbarEnvironmentService.ComputeFlyoutPlacement(env, w, h, anchorPointDip);
        _lastPlacement = placement;

        if (SlideHost.Margin != placement.SlideHostMargin)
        {
            SlideHost.Margin = placement.SlideHostMargin;
        }

        Left = placement.Left;
        Top = placement.Top;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_suppressDeactivateClose || !IsVisible) return;
        _lastDeactivatedUtc = DateTime.UtcNow;
        HideFlyout(animate: true);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _lastDeactivatedUtc = DateTime.UtcNow;
            HideFlyout(animate: true);
        }
    }

    private void DeviceRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is DeviceInfo device)
        {
            HideFlyout(animate: false);
            _onSelectDevice(device);
        }
    }

    private void OpenDashboardButton_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout(animate: false);
        _onOpenDashboard();
    }

    private void SettingsIconButton_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout(animate: false);
        _onOpenSettings();
    }

    private async void RefreshIconButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshIconButton.IsEnabled = false;
        try
        {
            await _onRefresh();
            UpdateSummary();
        }
        finally
        {
            RefreshIconButton.IsEnabled = true;
        }
    }
}
