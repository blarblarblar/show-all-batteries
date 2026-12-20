using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Manages GPU-friendly charging glow animations:
///  - Uses a single frozen 12 FPS DoubleAnimation (80% fewer DWM Acrylic recomposites than 60 FPS, visually smooth for a 2.4s ambient pulse).
///  - Runs strictly when the target control is loaded &amp; visible, its bound device is Charging,
///    and the host Window is visible &amp; not minimized.
///  - Completely detaches the animation clock when hidden, minimized, non-charging, or unloaded.
/// </summary>
internal sealed class ChargingPulseController : IDisposable
{
    public const int DesiredFrameRate = 12;

    private static readonly DoubleAnimation SharedPulseAnimation = CreateFrozenPulseAnimation();

    private readonly FrameworkElement _owner;
    private readonly UIElement _haloTarget;
    private DeviceInfo? _subscribedDevice;
    private Window? _hostWindow;
    private bool _isAnimating;

    public bool IsAnimating => _isAnimating;

    public ChargingPulseController(FrameworkElement owner, UIElement haloTarget)
    {
        _owner = owner;
        _haloTarget = haloTarget;

        _owner.Loaded += OnOwnerLoaded;
        _owner.Unloaded += OnOwnerUnloaded;
        _owner.IsVisibleChanged += OnOwnerIsVisibleChanged;
        _owner.DataContextChanged += OnOwnerDataContextChanged;

        AttachDevice(_owner.DataContext as DeviceInfo);
    }

    private static DoubleAnimation CreateFrozenPulseAnimation()
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();

        var anim = new DoubleAnimation
        {
            From = 0.64,
            To = 1.0,
            Duration = new Duration(TimeSpan.FromSeconds(2.4)),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(anim, DesiredFrameRate);
        anim.Freeze();
        return anim;
    }

    private void OnOwnerLoaded(object sender, RoutedEventArgs e)
    {
        AttachWindow(Window.GetWindow(_owner));
        UpdateAnimationState();
    }

    private void OnOwnerUnloaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        StopAnimation();
    }

    private void OnOwnerIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateAnimationState();
    }

    private void OnOwnerDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachDevice(e.NewValue as DeviceInfo);
        UpdateAnimationState();
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(DeviceInfo.IsChargingState)
                or nameof(DeviceInfo.State)
                or nameof(DeviceInfo.IsCharging)
                or nameof(DeviceInfo.BatteryPercent))
        {
            UpdateAnimationState();
        }
    }

    private void OnHostWindowChanged(object? sender, EventArgs e)
    {
        UpdateAnimationState();
    }

    private void OnHostWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateAnimationState();
    }

    private void AttachDevice(DeviceInfo? device)
    {
        if (ReferenceEquals(_subscribedDevice, device)) return;
        if (_subscribedDevice != null)
        {
            _subscribedDevice.PropertyChanged -= OnDevicePropertyChanged;
        }
        _subscribedDevice = device;
        if (_subscribedDevice != null)
        {
            _subscribedDevice.PropertyChanged += OnDevicePropertyChanged;
        }
    }

    private void AttachWindow(Window? window)
    {
        if (ReferenceEquals(_hostWindow, window)) return;
        DetachWindow();
        _hostWindow = window;
        if (_hostWindow != null)
        {
            _hostWindow.IsVisibleChanged += OnHostWindowIsVisibleChanged;
            _hostWindow.StateChanged += OnHostWindowChanged;
        }
    }

    private void DetachWindow()
    {
        if (_hostWindow != null)
        {
            _hostWindow.IsVisibleChanged -= OnHostWindowIsVisibleChanged;
            _hostWindow.StateChanged -= OnHostWindowChanged;
            _hostWindow = null;
        }
    }

    public void UpdateAnimationState()
    {
        bool windowVisible = _hostWindow == null
                             || (_hostWindow.IsVisible && _hostWindow.WindowState != WindowState.Minimized);

        // Automatically settle to a steady solid glow once a charging peripheral reaches 100% ("Fully Charged")
        // so docked/wired 100% peripherals consume zero perpetual 24 FPS composition frames.
        bool isActivelyChargingBelowFull = _subscribedDevice is { IsChargingState: true }
                                           && (_subscribedDevice.BatteryPercent ?? 0) < 100;

        bool shouldAnimate = _owner.IsLoaded
                             && _owner.IsVisible
                             && windowVisible
                             && isActivelyChargingBelowFull;

        if (shouldAnimate)
        {
            if (!_isAnimating)
            {
                _haloTarget.BeginAnimation(UIElement.OpacityProperty, SharedPulseAnimation, HandoffBehavior.SnapshotAndReplace);
                _isAnimating = true;
            }
        }
        else
        {
            StopAnimation();
        }
    }

    public void StopAnimation()
    {
        if (!_isAnimating) return;
        _haloTarget.BeginAnimation(UIElement.OpacityProperty, null);
        _haloTarget.Opacity = 0.85;
        _isAnimating = false;
    }

    public void Dispose()
    {
        StopAnimation();
        DetachWindow();
        AttachDevice(null);
        _owner.Loaded -= OnOwnerLoaded;
        _owner.Unloaded -= OnOwnerUnloaded;
        _owner.IsVisibleChanged -= OnOwnerIsVisibleChanged;
        _owner.DataContextChanged -= OnOwnerDataContextChanged;
    }
}
