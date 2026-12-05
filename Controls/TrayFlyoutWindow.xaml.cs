using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Minimalist, icon-first Windows 11 quick-glance tray flyout anchored to the right edge above
/// the notification area. Smoothly fades and slides in from the right on open, and fades and
/// slides back out to the right when dismissed.
/// </summary>
public partial class TrayFlyoutWindow : Window
{
    private const double SlideOffsetX = 44.0;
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

    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _suppressDeactivateClose;
    private bool _isClosingAnimated;
    private int _animGeneration;

    public bool WasRecentlyDeactivated =>
        _isClosingAnimated || (DateTime.UtcNow - _lastDeactivatedUtc) < TimeSpan.FromMilliseconds(320);

    public TrayFlyoutWindow(
        ObservableCollection<DeviceInfo> devices,
        Action<DeviceInfo> onSelectDevice,
        Action onOpenDashboard,
        Action onOpenSettings,
        Func<Task> onRefresh,
        Action? onExit = null)
    {
        InitializeComponent();

        _devices = devices;
        _onSelectDevice = onSelectDevice;
        _onOpenDashboard = onOpenDashboard;
        _onOpenSettings = onOpenSettings;
        _onRefresh = onRefresh;
        _ = onExit;

        FlyoutDevicesList.ItemsSource = _devices;
        _devices.CollectionChanged += OnDevicesChanged;
        SourceInitialized += (_, _) => ApplyThemeBackdrop();
        SizeChanged += (_, _) => PositionNearTray();
        UpdateSummary();
    }

    public void ApplyThemeBackdrop()
    {
        RootSurface.SetResourceReference(
            System.Windows.Controls.Border.BackgroundProperty,
            ThemeManager.IsTransparencyEnabled ? "FlyoutTintBrush" : "FlyoutSolidBrush");
    }

    public void ShowNearTray()
    {
        _animGeneration++;
        _isClosingAnimated = false;

        UpdateSummary();
        PositionNearTray();

        // Cancel any in-flight exit animation and start cleanly from the right edge
        SlideHost.BeginAnimation(OpacityProperty, null);
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        SlideHost.Opacity = 0;
        FlyoutSlideTransform.X = SlideOffsetX;

        if (!IsVisible)
        {
            Show();
        }
        ApplyThemeBackdrop();
        PositionNearTray();
        Activate();

        var slideIn = new DoubleAnimation(SlideOffsetX, 0, SlideInDuration)
        {
            EasingFunction = SlideInEase
        };
        var fadeIn = new DoubleAnimation(0, 1, FadeInDuration)
        {
            EasingFunction = SlideInEase
        };

        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideIn);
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
            SlideHost.Opacity = 0;
            FlyoutSlideTransform.X = SlideOffsetX;

            _suppressDeactivateClose = true;
            Hide();
            _suppressDeactivateClose = false;
            return;
        }

        if (_isClosingAnimated) return;
        _isClosingAnimated = true;
        int gen = ++_animGeneration;

        double startX = FlyoutSlideTransform.X;
        double startOpacity = SlideHost.Opacity;

        var slideOut = new DoubleAnimation(startX, SlideOffsetX, SlideOutDuration)
        {
            EasingFunction = SlideOutEase
        };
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

        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOut);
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
            PositionNearTray();
        }
    }

    private void PositionNearTray()
    {
        Rect workArea = SystemParameters.WorkArea;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 180;

        // Flush to the right edge of the work area (inner SlideHost margin provides crisp 12px resting inset)
        Left = Math.Max(workArea.Left, workArea.Right - w);
        Top = Math.Max(workArea.Top, workArea.Bottom - h);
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
