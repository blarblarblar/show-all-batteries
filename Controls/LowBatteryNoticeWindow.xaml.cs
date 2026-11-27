using System.Globalization;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShowAllBatteries.Converters;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Color = System.Windows.Media.Color;

namespace ShowAllBatteries.Controls;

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

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly SolidColorBrush CriticalCardBg = Frozen(0x25, 0x18, 0x1C);
    private static readonly SolidColorBrush CriticalBorder = Frozen(0xDC, 0x26, 0x26);
    private static readonly SolidColorBrush CriticalAccent = Frozen(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush CriticalPillBorder = Frozen(0xF8, 0x71, 0x71);
    private static readonly SolidColorBrush CriticalCadenceFg = Frozen(0xE0, 0xA3, 0xAC);
    private static readonly SolidColorBrush CriticalThumbBg = Frozen(0x2F, 0x1B, 0x20);
    private static readonly SolidColorBrush CriticalThumbBorder = Frozen(0x5B, 0x2A, 0x33);
    private static readonly SolidColorBrush CriticalPercentFg = Frozen(0xFF, 0x6B, 0x6B);
    private static readonly SolidColorBrush CriticalMsgFg = Frozen(0xEB, 0xD2, 0xD6);
    private static readonly SolidColorBrush CriticalTrackBg = Frozen(0x1B, 0x11, 0x14);

    private static readonly SolidColorBrush GentleCardBg = Frozen(0x1E, 0x22, 0x2B);
    private static readonly SolidColorBrush GentleBorder = Frozen(0x6B, 0x4B, 0x19);
    private static readonly SolidColorBrush GentleAccent = Frozen(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush GentlePillBg = Frozen(0x30, 0x24, 0x13);
    private static readonly SolidColorBrush GentleCadenceFg = Frozen(0x7E, 0x88, 0x9B);
    private static readonly SolidColorBrush GentleMsgFg = Frozen(0xA8, 0xB3, 0xC6);
    private static readonly SolidColorBrush GentleTrackBg = Frozen(0x15, 0x18, 0x20);

    private readonly LowBatteryAlert _alert;
    private readonly Action<DeviceInfo>? _onInspectDevice;
    private readonly DispatcherTimer _dismissTimer;
    private readonly double _totalDurationSeconds;
    private double _remainingSeconds;
    private bool _isHovered;
    private bool _isClosing;
    private readonly bool _playSound;

    public string DeviceCanonicalKey { get; }
    public LowBatteryAlert Alert => _alert;

    public LowBatteryNoticeWindow(
        LowBatteryAlert alert,
        Action<DeviceInfo>? onInspectDevice,
        bool playSound = true)
    {
        InitializeComponent();

        _alert = alert;
        _onInspectDevice = onInspectDevice;
        _playSound = playSound;
        DeviceCanonicalKey = DeviceMonitorService.CanonicalDeviceKey(alert.Device);

        bool isCritical = alert.Severity == LowBatteryAlertSeverity.Critical;
        _totalDurationSeconds = isCritical ? 16.0 : 10.0;
        _remainingSeconds = _totalDurationSeconds;

        ApplyAlertVisuals(alert, isCritical);

        _dismissTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _dismissTimer.Tick += OnDismissTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void ApplyAlertVisuals(LowBatteryAlert alert, bool isCritical)
    {
        DeviceNameText.Text = alert.Device.Name;
        PercentText.Text = $"{alert.BatteryPercent}%";
        NoticeBatteryMeter.BatteryPercent = alert.BatteryPercent;
        NoticeBatteryMeter.IsCharging = false;
        NoticeBatteryMeter.IsInactive = false;

        var imgSource = ImageConverter.Convert(
            new object[] { alert.Device.IconKey, false, false },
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

        if (isCritical)
        {
            CardBorder.Background = CriticalCardBg;
            CardBorder.BorderBrush = CriticalBorder;
            CardBorder.BorderThickness = new Thickness(1.6);
            CardShadow.Color = Color.FromRgb(0xB9, 0x1C, 0x1C);
            CardShadow.Opacity = 0.45;
            CardShadow.BlurRadius = 26;

            AccentStrip.Background = CriticalAccent;
            SeverityPill.Background = CriticalBorder;
            SeverityPill.BorderBrush = CriticalPillBorder;
            GentleIcon.Visibility = Visibility.Collapsed;
            CriticalIcon.Visibility = Visibility.Visible;

            SeverityTitleText.Text = "CRITICAL BATTERY";
            SeverityTitleText.Foreground = System.Windows.Media.Brushes.White;
            CadenceText.Text = "•  Every 15 min";
            CadenceText.Foreground = CriticalCadenceFg;

            ThumbFrame.Background = CriticalThumbBg;
            ThumbFrame.BorderBrush = CriticalThumbBorder;

            PercentText.Foreground = CriticalPercentFg;
            MessageText.Text = "Battery is under 10%! Connect a charger right away to avoid losing connection.";
            MessageText.Foreground = CriticalMsgFg;

            CriticalActionRow.Visibility = Visibility.Visible;
            CountdownTrack.Background = CriticalTrackBg;
            CountdownBar.Background = CriticalAccent;
        }
        else
        {
            CardBorder.Background = GentleCardBg;
            CardBorder.BorderBrush = GentleBorder;
            CardBorder.BorderThickness = new Thickness(1.2);

            AccentStrip.Background = GentleAccent;
            SeverityPill.Background = GentlePillBg;
            SeverityPill.BorderBrush = GentleBorder;
            GentleIcon.Visibility = Visibility.Visible;
            CriticalIcon.Visibility = Visibility.Collapsed;

            SeverityTitleText.Text = "LOW BATTERY";
            SeverityTitleText.Foreground = GentleAccent;
            CadenceText.Text = "•  Hourly notice";
            CadenceText.Foreground = GentleCadenceFg;

            PercentText.Foreground = GentleAccent;
            MessageText.Text = "Battery is under 25%. Consider charging soon — click to view details.";
            MessageText.Foreground = GentleMsgFg;

            CriticalActionRow.Visibility = Visibility.Collapsed;
            CountdownTrack.Background = GentleTrackBg;
            CountdownBar.Background = GentleAccent;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RootContainer.Opacity = 0;
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootContainer.BeginAnimation(OpacityProperty, fadeIn);

        if (_alert.Severity == LowBatteryAlertSeverity.Critical)
        {
            if (_playSound)
            {
                try { SystemSounds.Exclamation.Play(); } catch { }
            }

            // Subtle pulsing red accent bar for critical alerts (capped at 24fps for low GPU impact)
            var pulse = new DoubleAnimation(1.0, 0.48, TimeSpan.FromMilliseconds(850))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Timeline.SetDesiredFrameRate(pulse, 24);
            AccentStrip.BeginAnimation(OpacityProperty, pulse);
        }

        UpdateCountdownBar();
        _dismissTimer.Start();
    }

    private void OnDismissTick(object? sender, EventArgs e)
    {
        if (_isHovered || _isClosing) return;

        _remainingSeconds -= 0.1;
        if (_remainingSeconds <= 0)
        {
            DismissAnimated();
            return;
        }
        UpdateCountdownBar();
    }

    private void UpdateCountdownBar()
    {
        double trackWidth = CountdownTrack.ActualWidth;
        if (trackWidth <= 0) trackWidth = Width - 54;
        double ratio = Math.Clamp(_remainingSeconds / _totalDurationSeconds, 0.0, 1.0);
        CountdownBar.Width = trackWidth * ratio;
    }

    public void DismissAnimated()
    {
        if (_isClosing) return;
        _isClosing = true;
        _dismissTimer.Stop();

        var fadeOut = new DoubleAnimation(RootContainer.Opacity, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        RootContainer.BeginAnimation(OpacityProperty, fadeOut);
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

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissAnimated();
    }

    private void ViewDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _onInspectDevice?.Invoke(_alert.Device);
        DismissAnimated();
    }

    private void CardBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _onInspectDevice?.Invoke(_alert.Device);
        DismissAnimated();
    }
}
