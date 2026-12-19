using System.Globalization;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShowAllBatteries.Converters;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Simplified, focused Windows 11 Acrylic toast notification for low battery, critical battery,
/// and charge-target reached events. Non-focus-stealing, single-glance, and automatically themed
/// for both Windows 11 Light and Dark modes.
/// </summary>
public partial class LowBatteryNoticeWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private static readonly DeviceImageMultiConverter ImageConverter = new();

    private readonly LowBatteryAlert _alert;
    private readonly Action<DeviceInfo>? _onInspectDevice;
    private readonly Action<DeviceInfo, TimeSpan>? _onSnoozeProlongedNudge;
    private readonly Action<DeviceInfo>? _onMuteProlongedNudgeDevice;
    private readonly DispatcherTimer _dismissTimer;
    private double _remainingSeconds;
    private bool _isHovered;
    private bool _isClosing;
    private readonly bool _playSound;

    public string DeviceCanonicalKey { get; }
    public LowBatteryAlert Alert => _alert;
    public string DisplayedDeviceName => DeviceNameText.Text;
    public string DisplayedMessageText => MessageText.Text;
    public bool IsProlongedActionRowVisible => ProlongedActionRow.Visibility == Visibility.Visible;

    public void RefreshDeviceName()
    {
        DeviceNameText.Text = _alert.Device.DisplayName;
    }

    public LowBatteryNoticeWindow(
        LowBatteryAlert alert,
        Action<DeviceInfo>? onInspectDevice,
        bool playSound = true,
        Action<DeviceInfo, TimeSpan>? onSnoozeProlongedNudge = null,
        Action<DeviceInfo>? onMuteProlongedNudgeDevice = null)
    {
        InitializeComponent();

        _alert = alert;
        _onInspectDevice = onInspectDevice;
        _onSnoozeProlongedNudge = onSnoozeProlongedNudge;
        _onMuteProlongedNudgeDevice = onMuteProlongedNudgeDevice;
        _playSound = playSound;
        DeviceCanonicalKey = DeviceMonitorService.CanonicalDeviceKey(alert.Device);

        _remainingSeconds = alert.Severity switch
        {
            LowBatteryAlertSeverity.Critical => 14.0,
            LowBatteryAlertSeverity.ProlongedFullCharge => 12.0,
            LowBatteryAlertSeverity.FullCharge => 8.0,
            _ => 9.0
        };

        ApplyAlertVisuals(alert);

        _dismissTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        _dismissTimer.Tick += OnDismissTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    public void ApplyThemeBackdrop()
    {
        bool acrylicActive = ThemeManager.ApplyWindowBackdrop(this, enableAcrylic: true, roundCorners: true);
        CardBorder.SetResourceReference(
            Border.BackgroundProperty,
            acrylicActive ? "NoticeTintBrush" : "NoticeSolidBrush");
    }

    private void ApplyAlertVisuals(LowBatteryAlert alert)
    {
        bool isFullCharge = alert.Severity == LowBatteryAlertSeverity.FullCharge;
        bool isProlongedFullCharge = alert.Severity == LowBatteryAlertSeverity.ProlongedFullCharge;
        bool isCritical = alert.Severity == LowBatteryAlertSeverity.Critical;
        bool useChargingPose = isFullCharge || isProlongedFullCharge;

        DeviceNameText.Text = alert.Device.DisplayName;
        PercentText.Text = $"{alert.BatteryPercent}%";

        var imgSource = ImageConverter.Convert(
            new object[] { alert.Device.IconKey, false, useChargingPose },
            typeof(ImageSource),
            string.Empty,
            CultureInfo.InvariantCulture) as ImageSource;

        if (imgSource != null)
        {
            NoticeDeviceArtwork.Source = imgSource;
            FallbackIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            FallbackIcon.Visibility = Visibility.Visible;
        }

        if (isProlongedFullCharge)
        {
            int target = alert.ThresholdPercent ?? AppSettings.DefaultFullChargeTargetPercent;
            AccentStrip.SetResourceReference(Border.BackgroundProperty, "ChargingAccentBrush");
            PercentText.SetResourceReference(TextBlock.ForegroundProperty, "ChargingAccentBrush");
            MessageText.TextWrapping = TextWrapping.Wrap;
            MessageText.TextTrimming = TextTrimming.None;
            MessageText.Text = target >= 100 || alert.BatteryPercent >= 100
                ? $"Still plugged in at {alert.BatteryPercent}% — unplug when charged to protect Li-ion battery health."
                : $"Still plugged in at {alert.BatteryPercent}% (target {target}%) — unplug to protect Li-ion battery health.";
            ProlongedActionRow.Visibility = Visibility.Visible;
        }
        else if (isFullCharge)
        {
            int target = alert.ThresholdPercent ?? AppSettings.DefaultFullChargeTargetPercent;
            AccentStrip.SetResourceReference(Border.BackgroundProperty, "ChargingAccentBrush");
            PercentText.SetResourceReference(TextBlock.ForegroundProperty, "ChargingAccentBrush");
            MessageText.TextWrapping = TextWrapping.NoWrap;
            MessageText.TextTrimming = TextTrimming.CharacterEllipsis;
            MessageText.Text = target >= 100
                ? "Fully charged — ready to unplug"
                : $"Reached {target}% — ready to unplug";
            ProlongedActionRow.Visibility = Visibility.Collapsed;
        }
        else if (isCritical)
        {
            AccentStrip.SetResourceReference(Border.BackgroundProperty, "CriticalAccentBrush");
            PercentText.SetResourceReference(TextBlock.ForegroundProperty, "CriticalAccentBrush");
            MessageText.TextWrapping = TextWrapping.NoWrap;
            MessageText.TextTrimming = TextTrimming.CharacterEllipsis;
            MessageText.Text = "Critically low — plug in now";
            ProlongedActionRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            AccentStrip.SetResourceReference(Border.BackgroundProperty, "WarningAccentBrush");
            PercentText.SetResourceReference(TextBlock.ForegroundProperty, "WarningAccentBrush");
            MessageText.TextWrapping = TextWrapping.NoWrap;
            MessageText.TextTrimming = TextTrimming.CharacterEllipsis;
            MessageText.Text = "Low battery — charge soon";
            ProlongedActionRow.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        ApplyThemeBackdrop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Calm Fluent entrance (decelerate upward slide + fade)
        RootContainer.Opacity = 0;
        NoticeSlideTransform.Y = 18;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        var slideIn = new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
        RootContainer.BeginAnimation(OpacityProperty, fadeIn);
        NoticeSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideIn);

        if (_alert.Severity == LowBatteryAlertSeverity.Critical)
        {
            if (_playSound)
            {
                try { SystemSounds.Exclamation.Play(); } catch { }
            }

            // Gentle low-FPS pulse on the left semantic bar for urgent visibility without clutter
            var pulse = new DoubleAnimation(1.0, 0.42, TimeSpan.FromMilliseconds(900))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Timeline.SetDesiredFrameRate(pulse, 24);
            AccentStrip.BeginAnimation(OpacityProperty, pulse);
        }

        _dismissTimer.Start();
    }

    private void OnDismissTick(object? sender, EventArgs e)
    {
        if (_isHovered || _isClosing) return;

        _remainingSeconds -= 0.2;
        if (_remainingSeconds <= 0)
        {
            DismissAnimated();
        }
    }

    public void DismissAnimated()
    {
        if (_isClosing) return;
        _isClosing = true;
        _dismissTimer.Stop();

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fadeOut = new DoubleAnimation(RootContainer.Opacity, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        var slideOut = new DoubleAnimation(0, 14, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        RootContainer.BeginAnimation(OpacityProperty, fadeOut);
        NoticeSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
    }

    public void DismissImmediately()
    {
        if (_isClosing) return;
        _isClosing = true;
        _dismissTimer.Stop();
        try { Close(); } catch { }
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = true;
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = false;
    }

    public void TriggerSnoozeAction()
    {
        _onSnoozeProlongedNudge?.Invoke(
            _alert.Device,
            TimeSpan.FromMinutes(AppSettings.DefaultProlongedChargeSnoozeMinutes));
        DismissAnimated();
    }

    public void TriggerMuteDeviceAction()
    {
        _onMuteProlongedNudgeDevice?.Invoke(_alert.Device);
        DismissAnimated();
    }

    private void SnoozeButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        TriggerSnoozeAction();
    }

    private void MuteDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        TriggerMuteDeviceAction();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissAnimated();
    }

    private void CardBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        _onInspectDevice?.Invoke(_alert.Device);
        DismissAnimated();
    }
}
