using System.Windows;
using System.Windows.Controls;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;

namespace ShowAllBatteries.Controls;

public partial class DeviceDetailView : System.Windows.Controls.UserControl
{
    private readonly ChargingPulseController _pulseController;
    private BatteryHistoryService? _historyService;
    private BatteryHistoryRange _selectedRange = BatteryHistoryRange.Hours24;

    public event EventHandler? BackRequested;

    public bool IsChargingAnimationActive => _pulseController.IsAnimating;
    public bool HeroSurfaceHasEffect => HeroCardSurface.Effect != null;

    public DeviceDetailView()
    {
        InitializeComponent();
        _pulseController = new ChargingPulseController(this, DetailChargingGlowHalo);
        DataContextChanged += OnDataContextChanged;
    }

    public void AttachHistoryService(BatteryHistoryService historyService)
    {
        _historyService = historyService;
        RefreshHistory();
    }

    public void StopAnimationsForExit()
    {
        DetailChargingGlowHalo.BeginAnimation(OpacityProperty, null);
    }

    public void RefreshThemeVisuals()
    {
        HistoryChart.RefreshTheme();
        RefreshHistory();
    }

    private void BreadcrumbAllDevices_Click(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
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

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        RefreshHistory();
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

        // Tile 1: Estimated Runtime (or Charging ETA while plugged in)
        if (device.IsChargingState)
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
