using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ShowAllBatteries.Controls;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using Forms = System.Windows.Forms;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ShowAllBatteries;

public partial class MainWindow : Window
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly DeviceMonitorService _monitor;
    private readonly LowBatteryAlertService _alertService = new();
    private readonly LowBatteryNoticeManager _noticeManager;
    private readonly bool _ownsMonitor;
    private readonly bool _autoStartMonitor;
    private readonly ObservableCollection<DeviceInfo> _previewDevices = new();
    private DeviceDetailView? _deviceDetailView;
    private DeviceInfo? _selectedDevice;
    private Forms.NotifyIcon? _trayIcon;
    private IntPtr _trayIconHandle;
    private bool _monitoringStarted;
    private bool _wasInBackground;
    private bool _reallyExiting;
    private bool _resourcesCleanedUp;

    public DeviceMonitorService Monitor => _monitor;
    public DeviceInfo? SelectedDevice => _selectedDevice;
    public DeviceDetailView? DetailView => _deviceDetailView;
    public ItemsControl DevicesListControl => DevicesItemsControl;

    public MainWindow()
        : this(monitor: null, autoStartMonitor: true, createTrayIcon: true)
    {
    }

    public MainWindow(DeviceMonitorService? monitor, bool autoStartMonitor = true, bool createTrayIcon = true, bool? enableLowBatteryNotices = null)
    {
        InitializeComponent();

        _monitor = monitor ?? new DeviceMonitorService();
        _noticeManager = new LowBatteryNoticeManager(OnNoticeInspectDevice)
        {
            IsEnabled = enableLowBatteryNotices ?? createTrayIcon
        };
        _ownsMonitor = monitor == null;
        _autoStartMonitor = autoStartMonitor;

        DevicesItemsControl.ItemsSource = _monitor.Devices;
        _monitor.Devices.CollectionChanged += OnDevicesCollectionChanged;
        _monitor.PollCompleted += OnPollCompleted;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        IsVisibleChanged += OnWindowVisibilityOrStateChanged;
        StateChanged += OnWindowStateChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        MouseDown += OnWindowMouseDown;

        if (createTrayIcon)
        {
            InitializeTrayIcon();
        }
    }

    public void StartMonitoring(bool startInForeground = true)
    {
        if (_monitoringStarted) return;
        _monitoringStarted = true;
        _wasInBackground = !startInForeground;
        _monitor.Start(startInForeground);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;

        // Enable native Windows 11 dark title bar
        int useDark = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        // Hook WM_DEVICECHANGE for instant plug/unplug & automatic device removal
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_autoStartMonitor)
        {
            StartMonitoring(startInForeground: IsVisible && WindowState != WindowState.Minimized);
        }
    }

    private void OnWindowVisibilityOrStateChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateForegroundMonitoringState();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateForegroundMonitoringState();
    }

    private void UpdateForegroundMonitoringState()
    {
        bool isForeground = IsVisible && WindowState != WindowState.Minimized;
        bool returningFromBackground = isForeground && _wasInBackground;
        _wasInBackground = !isForeground;
        _monitor.SetForegroundActive(isForeground, refreshImmediately: returningFromBackground);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE)
        {
            _monitor.NotifyHardwareChanged();
        }
        return IntPtr.Zero;
    }

    private void OnDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // If the currently inspected live device became inactive or was unplugged/unpaired, return to All Devices cleanly
        if (_selectedDevice != null && PreviewToggle.IsChecked != true && !_monitor.Devices.Contains(_selectedDevice))
        {
            NavigateBackToAllDevices();
        }
        UpdateSummaryUi();
    }

    private void OnPollCompleted()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        void UpdateUi()
        {
            UpdateSummaryUi();
            if (_selectedDevice != null)
            {
                DetailHeaderTitleText.Text = _selectedDevice.Name;
                DetailHeaderSubtitleText.Text = $"{_selectedDevice.Brand} • {_selectedDevice.ConnectionLabel}";
            }
            LastUpdatedText.Text = $"Updated {DateTime.Now:h:mm:ss tt}";
            UpdateTrayTooltip();

            if (_noticeManager.IsEnabled)
            {
                // Dismiss any open low-battery notice if a device starts charging, disconnects, or recovers
                if (_noticeManager.HasActiveNotices)
                {
                    foreach (var d in _monitor.Devices)
                    {
                        if (d.IsChargingState || d.IsInactive || !d.HasBatteryReading || d.BatteryPercent >= LowBatteryAlertService.GentleThresholdPercent)
                        {
                            _noticeManager.DismissForDevice(d);
                        }
                    }
                }

                // Evaluate live connected devices for low (<25%, hourly) and critical (<10%, every 15 min) notices
                var alerts = _alertService.Evaluate(_monitor.Devices);
                foreach (var alert in alerts)
                {
                    _noticeManager.ShowNotice(alert);
                }
            }
        }

        if (Dispatcher.CheckAccess())
            UpdateUi();
        else
            Dispatcher.BeginInvoke(UpdateUi);
    }

    private void OnNoticeInspectDevice(DeviceInfo device)
    {
        RestoreFromTray();
        if (PreviewToggle.IsChecked == true && _monitor.Devices.Contains(device))
        {
            PreviewToggle.IsChecked = false;
        }
        OpenDeviceDetail(device);
    }

    public LowBatteryNoticeWindow? ShowSampleNotice(LowBatteryAlert alert, bool playSound = false) =>
        _noticeManager.ShowNotice(alert, playSound: playSound, ignoreEnabledFlag: true);

    public void CloseAllNotices() => _noticeManager.CloseAll();

    private void DeviceCard_Clicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is DeviceInfo device)
        {
            OpenDeviceDetail(device);
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateBackToAllDevices();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_selectedDevice == null) return;

        bool isAltLeft = e.Key == Key.System && e.SystemKey == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (e.Key == Key.Escape || e.Key == Key.BrowserBack || isAltLeft)
        {
            NavigateBackToAllDevices();
            e.Handled = true;
        }
    }

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectedDevice != null && e.ChangedButton == MouseButton.XButton1)
        {
            NavigateBackToAllDevices();
            e.Handled = true;
        }
    }

    public void OpenDeviceDetail(DeviceInfo device)
    {
        if (_deviceDetailView == null)
        {
            _deviceDetailView = new DeviceDetailView();
            DeviceDetailHost.Content = _deviceDetailView;
        }

        _selectedDevice = device;
        _deviceDetailView.DataContext = device;

        DetailHeaderTitleText.Text = device.Name;
        DetailHeaderSubtitleText.Text = $"{device.Brand} • {device.ConnectionLabel}";

        AllDevicesHeaderPanel.Visibility = Visibility.Collapsed;
        DetailHeaderPanel.Visibility = Visibility.Visible;

        AllDevicesScrollViewer.Visibility = Visibility.Collapsed;
        DeviceDetailHost.Visibility = Visibility.Visible;
    }

    public void NavigateBackToAllDevices()
    {
        _selectedDevice = null;
        if (_deviceDetailView != null)
        {
            _deviceDetailView.DataContext = null;
        }

        DetailHeaderPanel.Visibility = Visibility.Collapsed;
        AllDevicesHeaderPanel.Visibility = Visibility.Visible;

        DeviceDetailHost.Visibility = Visibility.Collapsed;
        AllDevicesScrollViewer.Visibility = Visibility.Visible;
    }

    public bool OpenDeviceDetailByIndex(int index)
    {
        var source = PreviewToggle.IsChecked == true ? _previewDevices : _monitor.Devices;
        if (index < 0 || index >= source.Count) return false;
        OpenDeviceDetail(source[index]);
        return true;
    }

    private void UpdateSummaryUi()
    {
        var source = PreviewToggle.IsChecked == true ? _previewDevices : _monitor.Devices;
        int total = source.Count;
        int charging = source.Count(d => d.IsChargingState);

        EmptyStatePanel.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (PreviewToggle.IsChecked == true)
        {
            SubtitleText.Text = "Preview Mode — demonstrating Connected, Charging (hover for ETA), and Inactive states";
            return;
        }

        if (total == 0)
        {
            SubtitleText.Text = "No wireless devices connected";
        }
        else
        {
            string noun = total == 1 ? "device" : "devices";
            string chgPart = charging > 0 ? $" • {charging} charging" : string.Empty;
            SubtitleText.Text = $"{total} {noun} connected{chgPart}";
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        RefreshButton.Content = "Scanning...";
        try
        {
            await _monitor.RefreshNowAsync();
        }
        finally
        {
            RefreshButton.Content = "Refresh";
            RefreshButton.IsEnabled = true;
        }
    }

    private void PreviewToggle_Changed(object sender, RoutedEventArgs e)
    {
        NavigateBackToAllDevices();
        if (PreviewToggle.IsChecked == true)
        {
            PopulatePreviewDevices();
            DevicesItemsControl.ItemsSource = _previewDevices;
        }
        else
        {
            DevicesItemsControl.ItemsSource = _monitor.Devices;
        }
        UpdateSummaryUi();
    }

    private void PopulatePreviewDevices()
    {
        _previewDevices.Clear();
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:mx4",
            Name = "MX Master 4",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 75,
            IsCharging = false,
            ConnectionType = ConnectionType.LogiBolt,
            ConnectionLabel = "Logi Bolt Receiver",
            IconKey = "mx_master_4",
            RelativeMaxCapacityPercent = 96,
            ChargeCycleCount = 42,
            DesignedCycleCount = 500
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:mx3",
            Name = "MX Master 3",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 58,
            IsCharging = true,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            ChargingEtaTooltip = "~42 min until fully charged",
            IconKey = "mx_master_3",
            RelativeMaxCapacityPercent = 74,
            ChargeCycleCount = 318,
            DesignedCycleCount = 500
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:mx3mac",
            Name = "MX Master 3 Mac",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Inactive,
            BatteryPercent = 30,
            IsCharging = false,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            IconKey = "mx_master_3_mac",
            RelativeMaxCapacityPercent = 52,
            ChargeCycleCount = 612,
            DesignedCycleCount = 500
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:dav4",
            Name = "Razer DeathAdder V4 Pro",
            Brand = "Razer",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 64,
            IsCharging = true,
            ConnectionType = ConnectionType.RazerHyperPolling,
            ConnectionLabel = "Razer HyperPolling Dongle",
            ChargingEtaTooltip = "~34 min until fully charged",
            IconKey = "deathadder_v4_pro",
            RelativeMaxCapacityPercent = 91,
            ChargeCycleCount = 87
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:q11",
            Name = "Keychron Q11 Ultra 8K",
            Brand = "Keychron",
            Category = DeviceCategory.Keyboard,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 42,
            IsCharging = true,
            ConnectionType = ConnectionType.KeychronUltraLink,
            ConnectionLabel = "Keychron Ultra-Link 8K",
            ChargingEtaTooltip = "~55 min until fully charged",
            IconKey = "keychron_q11_ultra"
        });
        _previewDevices.Add(new DeviceInfo
        {
            Id = "preview:apm",
            Name = "AirPods Max",
            Brand = "Apple",
            Category = DeviceCategory.Headphones,
            State = DeviceConnectionState.Charging,
            BatteryPercent = 82,
            IsCharging = true,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            ChargingEtaTooltip = "~18 min until fully charged",
            IconKey = "airpods_max",
            RelativeMaxCapacityPercent = 86,
            ChargeCycleCount = 215
        });
    }

    private void InitializeTrayIcon()
    {
        var (icon, hIcon) = CreateBatteryTrayIcon();
        _trayIconHandle = hIcon;
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Show All Batteries",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show Devices", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Refresh Now", null, (_, _) => _ = _monitor.RefreshNowAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());

        var noticesToggleItem = new Forms.ToolStripMenuItem("Low Battery Notices")
        {
            Checked = true,
            CheckOnClick = true
        };
        noticesToggleItem.CheckedChanged += (_, _) =>
        {
            _noticeManager.IsEnabled = noticesToggleItem.Checked;
            if (!_noticeManager.IsEnabled)
            {
                Dispatcher.Invoke(() => _noticeManager.CloseAll());
            }
        };
        menu.Items.Add(noticesToggleItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null) return;
        var summary = _monitor.Devices
            .Where(d => d.IsConnectedOrCharging && d.HasBatteryReading)
            .Take(3)
            .Select(d => $"{ShortName(d.Name)}: {d.BatteryPercent}%{(d.IsChargingState ? "⚡" : "")}");

        string tip = string.Join(" | ", summary);
        if (string.IsNullOrWhiteSpace(tip)) tip = "Show All Batteries";
        _trayIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private static string ShortName(string name)
    {
        if (name.Contains("MX Master 4", StringComparison.OrdinalIgnoreCase)) return "MX4";
        if (name.Contains("MX Master 3", StringComparison.OrdinalIgnoreCase) && name.Contains("Mac", StringComparison.OrdinalIgnoreCase)) return "MX3M";
        if (name.Contains("MX Master 3", StringComparison.OrdinalIgnoreCase)) return "MX3";
        if (name.Contains("MX Master", StringComparison.OrdinalIgnoreCase)) return "MX";
        if (name.Contains("DeathAdder", StringComparison.OrdinalIgnoreCase)) return "DAv4";
        if (name.Contains("Keychron", StringComparison.OrdinalIgnoreCase) || name.Contains("Q11", StringComparison.OrdinalIgnoreCase)) return "Q11";
        if (name.Contains("AirPods Max", StringComparison.OrdinalIgnoreCase)) return "AirPods";
        return name.Length > 10 ? name[..10] : name;
    }

    private static (Icon icon, IntPtr handle) CreateBatteryTrayIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/ShowAllBatteries;component/Assets/app_icon.ico", UriKind.Absolute));
            if (res?.Stream != null)
            {
                using (res.Stream)
                {
                    return (new Icon(res.Stream, new System.Drawing.Size(32, 32)), IntPtr.Zero);
                }
            }
        }
        catch
        {
            // Fall back to procedural battery tray icon
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var pen = new Pen(Color.FromArgb(240, 244, 250), 2.5f);
            g.DrawRectangle(pen, 3, 8, 22, 16);
            using var capBrush = new SolidBrush(Color.FromArgb(240, 244, 250));
            g.FillRectangle(capBrush, 26, 12, 3, 8);
            using var fillBrush = new SolidBrush(Color.FromArgb(52, 211, 153));
            g.FillRectangle(fillBrush, 6, 11, 16, 10);
        }
        IntPtr hIcon = bmp.GetHicon();
        return (System.Drawing.Icon.FromHandle(hIcon), hIcon);
    }

    public void RestoreFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        UpdateForegroundMonitoringState();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_reallyExiting)
        {
            e.Cancel = true;
            Hide();
            UpdateForegroundMonitoringState();
            return;
        }

        CleanupResources();
    }

    private void CleanupResources()
    {
        if (_resourcesCleanedUp) return;
        _resourcesCleanedUp = true;

        _noticeManager.CloseAll();
        _monitor.Devices.CollectionChanged -= OnDevicesCollectionChanged;
        _monitor.PollCompleted -= OnPollCompleted;

        if (_ownsMonitor)
        {
            _monitor.Dispose();
        }

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Icon?.Dispose();
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_trayIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_trayIconHandle);
            _trayIconHandle = IntPtr.Zero;
        }
    }

    public void SetPreviewMode(bool enabled)
    {
        PreviewToggle.IsChecked = enabled;
    }

    public void ForceExit() => ExitApplication();

    public void CloseForTest()
    {
        _reallyExiting = true;
        Close();
        CleanupResources();
    }

    private void ExitApplication()
    {
        _reallyExiting = true;
        CleanupResources();
        if (IsLoaded)
        {
            Close();
        }
        System.Windows.Application.Current?.Shutdown(0);
    }
}
