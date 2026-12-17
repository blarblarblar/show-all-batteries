using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ShowAllBatteries.Controls;

public sealed class DeviceAliasChangedEventArgs : EventArgs
{
    public DeviceInfo Device { get; }
    public string? NewAlias { get; }

    public DeviceAliasChangedEventArgs(DeviceInfo device, string? newAlias)
    {
        Device = device;
        NewAlias = newAlias;
    }
}

public sealed class DeviceProlongedNudgeMuteChangedEventArgs : EventArgs
{
    public DeviceInfo Device { get; }
    public bool IsMuted { get; }

    public DeviceProlongedNudgeMuteChangedEventArgs(DeviceInfo device, bool isMuted)
    {
        Device = device;
        IsMuted = isMuted;
    }
}

public partial class DeviceDetailView : System.Windows.Controls.UserControl
{
    private readonly ChargingPulseController _pulseController;
    private readonly ObservableCollection<CompanionAppAlertSource> _companionSources = new();
    private BatteryHistoryService? _historyService;
    private CompanionAlertService? _companionAlertService;
    private AppSettings? _lastSettings;
    private BatteryHistoryRange _selectedRange = BatteryHistoryRange.Hours24;
    private string? _lastCompanionDeviceKey;
    private bool _isEditingAlias;
    private bool _isSyncingProlongedNudge;

    public event EventHandler? BackRequested;
    public event EventHandler<DeviceInfo>? CompanionAlertsChanged;
    public event EventHandler<DeviceAliasChangedEventArgs>? AliasChangeRequested;
    public event EventHandler<DeviceProlongedNudgeMuteChangedEventArgs>? ProlongedNudgeMuteChangeRequested;

    public bool IsChargingAnimationActive => _pulseController.IsAnimating;
    public bool HeroSurfaceHasEffect => HeroCardSurface.Effect != null;
    public bool IsEditingAlias => _isEditingAlias;
    public string DisplayedTitleText => DetailDeviceTitleText.Text;
    public string BreadcrumbTitleText => BreadcrumbDeviceTitleText.Text;
    public bool IsAliasSubtitleVisible => AliasSubtitleRow.Visibility == Visibility.Visible;
    public bool IsProlongedNudgeMutedChecked => MuteProlongedNudgeToggle.IsChecked == true;
    public IReadOnlyList<CompanionAppAlertSource> CompanionSources => _companionSources;
    internal ScrollViewer ContentScrollViewer => DetailScrollViewer;

    public DeviceDetailView()
    {
        InitializeComponent();
        _pulseController = new ChargingPulseController(this, DetailChargingGlowHalo);
        CompanionSourcesList.ItemsSource = _companionSources;
        DataContextChanged += OnDataContextChanged;
    }

    public void AttachHistoryService(BatteryHistoryService historyService)
    {
        _historyService = historyService;
        RefreshHistory();
    }

    public void AttachCompanionAlertService(CompanionAlertService companionAlertService)
    {
        _companionAlertService = companionAlertService;
        RefreshCompanionAlerts(forceReload: true);
    }

    public void ScrollToTop()
    {
        DetailScrollViewer.ScrollToTop();
    }

    public void ScrollToCompanionAlerts()
    {
        DetailScrollViewer.ScrollToEnd();
    }

    public void StopAnimationsForExit()
    {
        DetailChargingGlowHalo.BeginAnimation(OpacityProperty, null);
    }

    public void RefreshThemeVisuals()
    {
        HistoryChart.RefreshTheme();
        RefreshHistory();
        UpdateCompanionSummaryBadge();
    }

    private void BreadcrumbAllDevices_Click(object sender, RoutedEventArgs e)
    {
        CancelAliasEdit();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    public void BeginAliasEdit()
    {
        if (DataContext is not DeviceInfo device)
            return;

        _isEditingAlias = true;
        TitleDisplayPanel.Visibility = Visibility.Collapsed;
        TitleEditPanel.Visibility = Visibility.Visible;

        AliasTextBox.MaxLength = AppSettings.MaxDeviceAliasLength;
        AliasTextBox.Text = device.DisplayName;

        bool isPreview = device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase);
        AliasEditHintText.Text = isPreview
            ? $"Default hardware name: {device.HardwareName} • Preview Mode (not saved to settings)"
            : $"Default hardware name: {device.HardwareName} • Leave blank to reset";

        AliasTextBox.Focus();
        AliasTextBox.SelectAll();
    }

    public void CancelAliasEdit()
    {
        if (!_isEditingAlias && TitleEditPanel.Visibility == Visibility.Collapsed)
            return;

        _isEditingAlias = false;
        TitleEditPanel.Visibility = Visibility.Collapsed;
        TitleDisplayPanel.Visibility = Visibility.Visible;
    }

    public void SaveAliasEdit()
    {
        SaveAliasEdit(AliasTextBox.Text);
    }

    public void SaveAliasEdit(string? rawAlias)
    {
        if (DataContext is not DeviceInfo device)
        {
            CancelAliasEdit();
            return;
        }

        string? normalized = AppSettings.NormalizeAlias(rawAlias);
        if (normalized != null && string.Equals(normalized, device.HardwareName.Trim(), StringComparison.Ordinal))
        {
            normalized = null;
        }

        CancelAliasEdit();
        AliasChangeRequested?.Invoke(this, new DeviceAliasChangedEventArgs(device, normalized));
    }

    public void ResetAliasToDefault()
    {
        if (DataContext is not DeviceInfo device)
        {
            CancelAliasEdit();
            return;
        }

        CancelAliasEdit();
        AliasChangeRequested?.Invoke(this, new DeviceAliasChangedEventArgs(device, null));
    }

    private void EditAliasButton_Click(object sender, RoutedEventArgs e)
    {
        BeginAliasEdit();
    }

    private void SaveAliasButton_Click(object sender, RoutedEventArgs e)
    {
        SaveAliasEdit();
    }

    private void CancelAliasButton_Click(object sender, RoutedEventArgs e)
    {
        CancelAliasEdit();
    }

    private void ResetAliasButton_Click(object sender, RoutedEventArgs e)
    {
        ResetAliasToDefault();
    }

    private void AliasTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveAliasEdit();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelAliasEdit();
        }
    }

    public void SelectHistoryRange(BatteryHistoryRange range)
    {
        _selectedRange = range;
        switch (range)
        {
            case BatteryHistoryRange.Hours24:
                Range24hRadio.IsChecked = true;
                break;
            case BatteryHistoryRange.Days7:
                Range7dRadio.IsChecked = true;
                break;
            case BatteryHistoryRange.Days30:
                Range30dRadio.IsChecked = true;
                break;
        }
        RefreshHistory();
    }

    public void SyncProlongedNudgeSettings(AppSettings? settings)
    {
        _lastSettings = settings;
        _isSyncingProlongedNudge = true;
        try
        {
            if (DataContext is not DeviceInfo device)
            {
                MuteProlongedNudgeToggle.IsChecked = false;
                return;
            }

            bool isPreview = device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase);
            string key = DeviceMonitorService.CanonicalDeviceKey(device);
            bool isExcluded = !isPreview && (settings?.IsProlongedChargeNudgeExcluded(key) ?? false);
            bool globalEnabled = settings?.ProlongedChargeNudgeEnabled ?? true;

            MuteProlongedNudgeToggle.IsChecked = isExcluded;

            if (isPreview)
            {
                ProlongedNudgeMuteSubtitleText.Text =
                    "Skip prolonged full-charge longevity nudges for this device • Preview Mode (not saved to settings)";
            }
            else if (isExcluded)
            {
                ProlongedNudgeMuteSubtitleText.Text =
                    "Unplug reminders are muted for this device — turn off to re-enable prolonged full-charge nudges";
            }
            else if (!globalEnabled)
            {
                ProlongedNudgeMuteSubtitleText.Text =
                    "Global prolonged full-charge reminders are currently turned off in Settings";
            }
            else
            {
                int dwell = settings?.ProlongedChargeDwellMinutes ?? AppSettings.DefaultProlongedChargeDwellMinutes;
                int target = settings?.FullChargeTargetPercent ?? AppSettings.DefaultFullChargeTargetPercent;
                ProlongedNudgeMuteSubtitleText.Text =
                    $"Skip prolonged full-charge nudges (currently after {dwell} min at ≥ {target}%) for docked or wired peripherals";
            }
        }
        finally
        {
            _isSyncingProlongedNudge = false;
        }
    }

    public void SetProlongedNudgeMuted(bool muted)
    {
        MuteProlongedNudgeToggle.IsChecked = muted;
    }

    private void MuteProlongedNudgeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingProlongedNudge) return;
        if (DataContext is not DeviceInfo device) return;

        bool isMuted = MuteProlongedNudgeToggle.IsChecked == true;
        ProlongedNudgeMuteChangeRequested?.Invoke(this, new DeviceProlongedNudgeMuteChangedEventArgs(device, isMuted));
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CancelAliasEdit();
        RefreshHistory();
        RefreshCompanionAlerts(forceReload: true);
        SyncProlongedNudgeSettings(_lastSettings);
    }

    private void HistoryRange_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        if (Range7dRadio.IsChecked == true)
            _selectedRange = BatteryHistoryRange.Days7;
        else if (Range30dRadio.IsChecked == true)
            _selectedRange = BatteryHistoryRange.Days30;
        else
            _selectedRange = BatteryHistoryRange.Hours24;

        RefreshHistory();
    }

    public void RefreshCompanionAlerts(bool forceReload = false)
    {
        if (DataContext is not DeviceInfo device || _companionAlertService == null)
        {
            _companionSources.Clear();
            _lastCompanionDeviceKey = null;
            CompanionEmptyPanel.Visibility = Visibility.Collapsed;
            MuteAllCompanionButton.Visibility = Visibility.Collapsed;
            return;
        }

        string deviceKey = $"{device.Id}|{device.ConnectionType}";
        if (!forceReload && string.Equals(deviceKey, _lastCompanionDeviceKey, StringComparison.Ordinal))
        {
            return;
        }
        _lastCompanionDeviceKey = deviceKey;

        var detected = _companionAlertService.DetectForDevice(device);
        _companionSources.Clear();
        foreach (var src in detected)
        {
            _companionSources.Add(src);
        }

        CompanionEmptyPanel.Visibility = _companionSources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCompanionSummaryBadge();
    }

    private void UpdateCompanionSummaryBadge()
    {
        int total = _companionSources.Count;
        int unmuted = _companionSources.Count(s => !s.IsMuted);

        if (total == 0)
        {
            CompanionStatusText.Text = "No Duplicate Apps Detected";
            CompanionStatusBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBgBrush");
            CompanionStatusBadge.SetResourceReference(Border.BorderBrushProperty, "SuccessSoftBorderBrush");
            CompanionStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessAccentBrush");
            CompanionStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessAccentBrush");
            MuteAllCompanionButton.Visibility = Visibility.Collapsed;
        }
        else if (unmuted == 0)
        {
            CompanionStatusText.Text = "Alerts Consolidated";
            CompanionStatusBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBgBrush");
            CompanionStatusBadge.SetResourceReference(Border.BorderBrushProperty, "SuccessSoftBorderBrush");
            CompanionStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessAccentBrush");
            CompanionStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessAccentBrush");
            MuteAllCompanionButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            CompanionStatusText.Text = unmuted == 1
                ? "1 App May Duplicate Alerts"
                : $"{unmuted} Apps May Duplicate Alerts";
            CompanionStatusBadge.SetResourceReference(Border.BackgroundProperty, "WarningSoftBgBrush");
            CompanionStatusBadge.SetResourceReference(Border.BorderBrushProperty, "WarningSoftBorderBrush");
            CompanionStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningAccentBrush");
            CompanionStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningAccentBrush");
            MuteAllCompanionButton.Visibility = unmuted >= 2 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ToggleCompanionMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_companionAlertService == null) return;
        if (sender is FrameworkElement fe && fe.DataContext is CompanionAppAlertSource source)
        {
            bool targetMute = !source.IsMuted;
            _companionAlertService.SetSourceMuted(source, targetMute, out _);
            UpdateCompanionSummaryBadge();
            if (DataContext is DeviceInfo device)
            {
                CompanionAlertsChanged?.Invoke(this, device);
            }
        }
    }

    private void MuteAllCompanionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_companionAlertService == null) return;
        foreach (var source in _companionSources)
        {
            if (!source.IsMuted)
            {
                _companionAlertService.SetSourceMuted(source, muted: true, out _);
            }
        }
        UpdateCompanionSummaryBadge();
        if (DataContext is DeviceInfo device)
        {
            CompanionAlertsChanged?.Invoke(this, device);
        }
    }

    private void OpenCompanionAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is CompanionAppAlertSource source)
        {
            CompanionAlertService.LaunchCompanionApp(source);
        }
    }

    private void OpenWindowsNotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        CompanionAlertService.OpenWindowsNotificationSettings();
    }

    public void RefreshHistory()
    {
        if (DataContext is not DeviceInfo device || _historyService == null)
        {
            HistoryChart.SetData(Array.Empty<BatterySample>(), _selectedRange);
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        var samples = _historyService.GetSamples(device, _selectedRange, nowUtc);
        var insights = _historyService.GetInsights(device, nowUtc);

        HistoryChart.SetData(samples, _selectedRange, nowUtc);

        bool isPreview = device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase);
        HistorySampleSummaryText.Text = samples.Count >= 2
            ? (isPreview ? $"Preview curve ({samples.Count} points) • Hover to inspect" : $"{samples.Count} readings • Hover to inspect")
            : "Waiting for additional readings";

        // Tile 1: Estimated Runtime (or Charging ETA while plugged in, or Last Seen while inactive)
        if (device.IsInactive)
        {
            RuntimeTileHeaderText.Text = "LAST SEEN";
            RuntimeValueText.Text = string.IsNullOrWhiteSpace(device.LastSeenText)
                ? "Inactive"
                : device.LastSeenText.Replace("Last seen ", "", StringComparison.OrdinalIgnoreCase);
            RuntimeValueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            RuntimeSubtitleText.Text = device.HasBatteryReading
                ? $"Last known battery: {device.BatteryPercent}% before disconnect"
                : "Device is currently disconnected or sleeping";
        }
        else if (device.IsChargingState)
        {
            RuntimeTileHeaderText.Text = "TIME TO FULL CHARGE";
            RuntimeValueText.Text = string.IsNullOrWhiteSpace(device.ChargingEtaTooltip)
                ? "Charging..."
                : device.ChargingEtaTooltip.Replace(" until fully charged", "", StringComparison.OrdinalIgnoreCase);
            RuntimeValueText.SetResourceReference(TextBlock.ForegroundProperty, "ChargingAccentBrush");
            RuntimeSubtitleText.Text = device.BatteryPercent == 100
                ? "Battery is full and ready to unplug"
                : "Li-ion CC/CV estimate refined by live charge rate";
        }
        else if (!string.IsNullOrWhiteSpace(insights.DischargeEtaText))
        {
            RuntimeTileHeaderText.Text = "ESTIMATED RUNTIME";
            RuntimeValueText.Text = insights.DischargeEtaText;
            RuntimeValueText.SetResourceReference(TextBlock.ForegroundProperty, "RuntimeBlueBrush");
            RuntimeSubtitleText.Text = "Projected from your real-world drain rate";
        }
        else if (device.BatteryPercent == 100)
        {
            RuntimeTileHeaderText.Text = "ESTIMATED RUNTIME";
            RuntimeValueText.Text = "Full (100%)";
            RuntimeValueText.SetResourceReference(TextBlock.ForegroundProperty, "ChargingAccentBrush");
            RuntimeSubtitleText.Text = "Battery is full — runtime projects once it starts discharging";
        }
        else
        {
            RuntimeTileHeaderText.Text = "ESTIMATED RUNTIME";
            RuntimeValueText.Text = device.HasBatteryReading ? "Collecting data" : "Unavailable";
            RuntimeValueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            RuntimeSubtitleText.Text = device.HasBatteryReading
                ? "Needs 15+ min and ≥2% discharge to project runtime"
                : "Device does not report battery percentage";
        }

        // Tile 2: Average Drain Rate
        DrainRateValueText.Text = insights.DrainRateDisplayText;
        DrainRateSubtitleText.Text = insights.DrainRateSubtitle;

        // Tile 3: Last Charged & Cadence
        LastChargedValueText.Text = insights.LastChargedDisplayText;
        LastChargedSubtitleText.Text = insights.LastChargedSubtitle;
        ChargeCadenceText.Text = insights.AverageHoursBetweenCharges.HasValue
            ? insights.ChargeCadenceDisplayText
            : string.Empty;
    }
}
