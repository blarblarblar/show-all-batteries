using System.Windows;
using System.Windows.Controls;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ShowAllBatteries.Controls;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    private readonly StartupRegistrationService _startupService;
    private readonly Action<AppSettings> _onSettingsChanged;
    private AppSettings _currentSettings = AppSettings.CreateDefaults();
    private bool _isLoading;
    private bool _isRestrictedTrayHost;
    private string? _detectedHostName;

    public SettingsView(StartupRegistrationService startupService, Action<AppSettings> onSettingsChanged)
    {
        InitializeComponent();
        _startupService = startupService;
        _onSettingsChanged = onSettingsChanged;
    }

    public bool IsShowRecentlyInactiveChecked => ShowRecentlyInactiveToggle.IsChecked == true;
    public bool IsInlineBatteryStripChecked => InlineBatteryStripToggle.IsChecked == true;
    public bool IsProlongedChargeNudgeChecked => ProlongedChargeNudgeToggle.IsChecked == true;
    public int SelectedProlongedChargeDwellMinutes => _currentSettings.ProlongedChargeDwellMinutes;
    public int ProlongedExcludedDeviceCount => _currentSettings.ProlongedChargeExcludedDeviceKeys.Count;
    public bool IsStripFloatingModeSelected => StripModeFloatingRadio.IsChecked == true;
    public bool IsStripExpandOnHoverChecked => StripExpandOnHoverToggle.IsChecked == true;
    public bool IsStripPositionLockedChecked => StripLockPositionToggle.IsChecked == true;
    public bool IsResetStripPositionEnabled => ResetStripPositionButton.IsEnabled;
    public bool IsRetroCellsEnabled => TrayStyleRetroCellsRadio.IsEnabled;
    public bool IsFluentSpectrumEnabled => TrayStyleFluentSpectrumRadio.IsEnabled;
    public bool IsMonochromeCellsEnabled => TrayStyleMonochromeCellsRadio.IsEnabled;
    public bool IsClassicRainbowEnabled => TrayStyleClassicRainbowRadio.IsEnabled;
    public bool IsMonochromeCellsSelected => TrayStyleMonochromeCellsRadio.IsChecked == true;
    public bool IsClassicRainbowSelected => TrayStyleClassicRainbowRadio.IsChecked == true;
    public bool IsRestrictedTrayNoticeVisible => RestrictedTrayNoticeBorder.Visibility == Visibility.Visible;
    public string RestrictedTrayNoticeMessage => RestrictedTrayNoticeText.Text;
    internal ScrollViewer ContentScrollViewer => SettingsScrollViewer;

    public void SetShowRecentlyInactiveToggle(bool enabled)
    {
        ShowRecentlyInactiveToggle.IsChecked = enabled;
    }

    public void SetProlongedChargeNudgeToggle(bool enabled)
    {
        ProlongedChargeNudgeToggle.IsChecked = enabled;
    }

    public void SelectProlongedChargeDwellMinutes(int minutes)
    {
        int clamped = Math.Clamp(minutes, AppSettings.MinProlongedChargeDwellMinutes, AppSettings.MaxProlongedChargeDwellMinutes);
        _currentSettings.ProlongedChargeDwellMinutes = clamped;
        SelectProlongedDwellRadio(clamped);
        UpdateProlongedDwellUi();
        if (!_isLoading && IsLoaded)
        {
            EmitSettingsChanged("Saved");
        }
    }

    public void SetInlineStripFloatingMode(bool floating)
    {
        if (floating)
            StripModeFloatingRadio.IsChecked = true;
        else
            StripModeDockedRadio.IsChecked = true;
    }

    public void SetInlineStripLockPosition(bool locked)
    {
        StripLockPositionToggle.IsChecked = locked;
    }

    public void SetInlineStripExpandOnHover(bool expandOnHover)
    {
        StripExpandOnHoverToggle.IsChecked = expandOnHover;
    }

    public void LoadSettings(AppSettings settings, TaskbarEnvironmentSnapshot? environment = null)
    {
        _isLoading = true;
        try
        {
            _currentSettings = settings.Clone().Normalize();
            if (environment.HasValue)
            {
                _isRestrictedTrayHost = environment.Value.IsRestrictedTrayHost;
                _detectedHostName = environment.Value.DetectedHostName;
            }

            // Reflect actual HKCU Run registration state for Start with Windows
            bool actualStartup = _startupService.IsEnabled();
            _currentSettings.StartWithWindows = actualStartup;

            SelectThemeRadio(_currentSettings.ThemeMode);
            UpdateThemeSubtitle();
            ShowRecentlyInactiveToggle.IsChecked = _currentSettings.ShowRecentlyInactiveDevices;

            StartWithWindowsToggle.IsChecked = actualStartup;
            DynamicTrayIconToggle.IsChecked = _currentSettings.DynamicTrayIconEnabled;
            ApplyTrayHostRestrictions();

            InlineBatteryStripToggle.IsChecked = _currentSettings.InlineBatteryStripEnabled;
            StripModeFloatingRadio.IsChecked = _currentSettings.IsMiniHudFloating;
            StripModeDockedRadio.IsChecked = !_currentSettings.IsMiniHudFloating;
            StripLockPositionToggle.IsChecked = _currentSettings.InlineStripLockPosition;
            StripExpandOnHoverToggle.IsChecked = _currentSettings.InlineStripExpandOnHover;

            StripAutoHideFullscreenToggle.IsChecked = _currentSettings.InlineStripAutoHideInFullscreen;
            ResetStripPositionButton.IsEnabled = _currentSettings.HasCustomStripPosition;

            LowBatteryNoticesToggle.IsChecked = _currentSettings.LowBatteryNoticesEnabled;
            GentleThresholdSlider.Value = _currentSettings.GentleThresholdPercent;
            CriticalThresholdSlider.Value = _currentSettings.CriticalThresholdPercent;
            CriticalSoundToggle.IsChecked = _currentSettings.PlayCriticalAlertSound;

            SelectRadioByTag(new[] { GentleCooldown30, GentleCooldown60, GentleCooldown120 }, _currentSettings.GentleCooldownMinutes, fallback: GentleCooldown60);
            SelectRadioByTag(new[] { CriticalCooldown5, CriticalCooldown15, CriticalCooldown30 }, _currentSettings.CriticalCooldownMinutes, fallback: CriticalCooldown15);

            FullChargeNoticesToggle.IsChecked = _currentSettings.FullChargeNoticesEnabled;
            SelectRadioByTag(
                new[] { FullChargeTarget80, FullChargeTarget85, FullChargeTarget90, FullChargeTarget95, FullChargeTarget100 },
                _currentSettings.FullChargeTargetPercent,
                fallback: FullChargeTarget100);
            ProlongedChargeNudgeToggle.IsChecked = _currentSettings.ProlongedChargeNudgeEnabled;
            SelectProlongedDwellRadio(_currentSettings.ProlongedChargeDwellMinutes);
            UpdateProlongedDwellUi();
            FullscreenDndToggle.IsChecked = _currentSettings.SuppressAlertsInFullscreen;

            UpdateThresholdLabels();
            UpdateSubSectionStates();
            SaveStatusText.Text = "Changes are saved automatically";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void StartWithWindowsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        bool desired = StartWithWindowsToggle.IsChecked == true;
        if (!_startupService.SetEnabled(desired, out string? error))
        {
            _isLoading = true;
            StartWithWindowsToggle.IsChecked = !desired;
            _isLoading = false;
            StartupSubtitleText.Text = $"Could not update Windows startup entry: {error}";
            return;
        }

        StartupSubtitleText.Text = desired
            ? "Enabled — launches silently into the system tray at Windows sign-in (--startup)"
            : "Launch silently into the system tray when you sign in (--startup)";
        _currentSettings.StartWithWindows = desired;
        EmitSettingsChanged("Startup preference saved");
    }

    private void GentleThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || !IsLoaded) return;

        int gentle = (int)Math.Round(GentleThresholdSlider.Value);
        int critical = (int)Math.Round(CriticalThresholdSlider.Value);
        if (critical >= gentle)
        {
            _isLoading = true;
            CriticalThresholdSlider.Value = Math.Max(5, gentle - 5);
            _isLoading = false;
        }

        UpdateThresholdLabels();
        ReadUiIntoSettings();
        EmitSettingsChanged("Saved");
    }

    private void CriticalThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || !IsLoaded) return;

        int critical = (int)Math.Round(CriticalThresholdSlider.Value);
        int gentle = (int)Math.Round(GentleThresholdSlider.Value);
        if (critical >= gentle)
        {
            _isLoading = true;
            GentleThresholdSlider.Value = Math.Min(50, critical + 5);
            _isLoading = false;
        }

        UpdateThresholdLabels();
        ReadUiIntoSettings();
        EmitSettingsChanged("Saved");
    }

    private void ThemeMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        ReadUiIntoSettings();
        UpdateThemeSubtitle();
        EmitSettingsChanged("Theme updated");
    }

    private void TrayIconStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _currentSettings.TrayIconStyle = tag;
        }
        ReadUiIntoSettings(includeTrayStyle: false);
        EmitSettingsChanged("Tray icon style updated");
    }

    private void ResetStripPositionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        if (_currentSettings.IsMiniHudFloating)
        {
            _currentSettings.MiniHudMonitorId = null;
            _currentSettings.MiniHudFloatingLeftDip = null;
            _currentSettings.MiniHudFloatingTopDip = null;
        }
        else
        {
            _currentSettings.InlineStripRightOffsetDip = null;
        }
        ResetStripPositionButton.IsEnabled = false;
        EmitSettingsChanged("Mini-HUD position reset");
    }

    private void ProlongedDwell_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        if (sender is RadioButton rb && rb.Tag is string s && int.TryParse(s, out int minutes))
        {
            _currentSettings.ProlongedChargeDwellMinutes = minutes;
        }
        ReadUiIntoSettings();
        UpdateProlongedDwellUi();
        EmitSettingsChanged("Saved");
    }

    private void UnmuteAllProlongedDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _currentSettings.ProlongedChargeExcludedDeviceKeys.Clear();
        UpdateProlongedDwellUi();
        EmitSettingsChanged("Unplug reminders restored for all devices");
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        ReadUiIntoSettings();
        UpdateSubSectionStates();
        EmitSettingsChanged("Saved");
    }

    private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        var defaults = AppSettings.CreateDefaults();
        // Preserve current Windows startup registration unless user explicitly toggles it
        defaults.StartWithWindows = _startupService.IsEnabled();
        LoadSettings(defaults);
        EmitSettingsChanged("Restored default settings");
    }

    private void ReadUiIntoSettings(bool includeTrayStyle = true)
    {
        if (ThemeLightRadio.IsChecked == true)
            _currentSettings.ThemeMode = "Light";
        else if (ThemeDarkRadio.IsChecked == true)
            _currentSettings.ThemeMode = "Dark";
        else
            _currentSettings.ThemeMode = "System";

        _currentSettings.ShowRecentlyInactiveDevices = ShowRecentlyInactiveToggle.IsChecked == true;
        _currentSettings.DynamicTrayIconEnabled = DynamicTrayIconToggle.IsChecked == true;

        if (includeTrayStyle)
        {
            if (TrayStyleFluentSpectrumRadio.IsChecked == true)
                _currentSettings.TrayIconStyle = AppSettings.TrayStyleFluentSpectrum;
            else if (TrayStyleMonochromeCellsRadio.IsChecked == true)
                _currentSettings.TrayIconStyle = AppSettings.TrayStyleMonochromeCells;
            else if (TrayStyleClassicRainbowRadio.IsChecked == true)
                _currentSettings.TrayIconStyle = AppSettings.TrayStyleClassicRainbow;
            else
                _currentSettings.TrayIconStyle = AppSettings.TrayStyleRetroCells;
        }

        _currentSettings.InlineBatteryStripEnabled = InlineBatteryStripToggle.IsChecked == true;
        _currentSettings.InlineStripPlacement = StripModeFloatingRadio.IsChecked == true
            ? AppSettings.StripPlacementFloating
            : AppSettings.StripPlacementBelowMenuBar;
        _currentSettings.InlineStripLockPosition = StripLockPositionToggle.IsChecked == true;
        _currentSettings.InlineStripExpandOnHover = StripExpandOnHoverToggle.IsChecked == true;
        _currentSettings.InlineStripAutoHideInFullscreen = StripAutoHideFullscreenToggle.IsChecked == true;

        _currentSettings.LowBatteryNoticesEnabled = LowBatteryNoticesToggle.IsChecked == true;
        _currentSettings.GentleThresholdPercent = (int)Math.Round(GentleThresholdSlider.Value);
        _currentSettings.CriticalThresholdPercent = (int)Math.Round(CriticalThresholdSlider.Value);
        _currentSettings.GentleCooldownMinutes = ReadSelectedTag(new[] { GentleCooldown30, GentleCooldown60, GentleCooldown120 }, AppSettings.DefaultGentleCooldownMinutes);
        _currentSettings.CriticalCooldownMinutes = ReadSelectedTag(new[] { CriticalCooldown5, CriticalCooldown15, CriticalCooldown30 }, AppSettings.DefaultCriticalCooldownMinutes);
        _currentSettings.PlayCriticalAlertSound = CriticalSoundToggle.IsChecked == true;

        _currentSettings.FullChargeNoticesEnabled = FullChargeNoticesToggle.IsChecked == true;
        _currentSettings.FullChargeTargetPercent = ReadSelectedTag(
            new[] { FullChargeTarget80, FullChargeTarget85, FullChargeTarget90, FullChargeTarget95, FullChargeTarget100 },
            AppSettings.DefaultFullChargeTargetPercent);
        _currentSettings.ProlongedChargeNudgeEnabled = ProlongedChargeNudgeToggle.IsChecked == true;
        int? selectedDwell = TryReadSelectedTag(new[] { ProlongedDwell30, ProlongedDwell60, ProlongedDwell90, ProlongedDwell120, ProlongedDwell240 });
        if (selectedDwell.HasValue)
        {
            _currentSettings.ProlongedChargeDwellMinutes = selectedDwell.Value;
        }
        _currentSettings.SuppressAlertsInFullscreen = FullscreenDndToggle.IsChecked == true;
        _currentSettings.Normalize();
    }

    private void UpdateThresholdLabels()
    {
        int gentle = (int)Math.Round(GentleThresholdSlider.Value);
        int critical = (int)Math.Round(CriticalThresholdSlider.Value);
        GentleThresholdValueText.Text = $"Below {gentle}%";
        CriticalThresholdValueText.Text = $"Below {critical}%";
    }

    private void UpdateSubSectionStates()
    {
        InlineStripOptionsPanel.IsEnabled = InlineBatteryStripToggle.IsChecked == true;
        InlineStripOptionsPanel.Opacity = InlineStripOptionsPanel.IsEnabled ? 1.0 : 0.48;
        bool floating = StripModeFloatingRadio.IsChecked == true;
        StripModeHintText.Text = floating
            ? "Drag freely in 2D across any connected monitor with magnetic edge snapping & off-screen recovery"
            : "Anchored cleanly below your top menu bar / desktop edge · drag horizontally to adjust";
        bool expandOnHover = StripExpandOnHoverToggle.IsChecked == true;
        StripExpandHintText.Text = expandOnHover
            ? "Open the concentric Activity-Ring Island when resting the pointer on the mini pill · click any device to inspect"
            : "Click the mini pill to toggle the concentric Activity-Ring Island · click any device ring inside to inspect";
        bool hasCustomPos = floating
            ? (_currentSettings.MiniHudFloatingLeftDip.HasValue || _currentSettings.MiniHudFloatingTopDip.HasValue || !string.IsNullOrWhiteSpace(_currentSettings.MiniHudMonitorId))
            : _currentSettings.InlineStripRightOffsetDip.HasValue;
        ResetStripPositionButton.IsEnabled = InlineStripOptionsPanel.IsEnabled && hasCustomPos;

        LowBatteryOptionsPanel.IsEnabled = LowBatteryNoticesToggle.IsChecked == true;
        LowBatteryOptionsPanel.Opacity = LowBatteryOptionsPanel.IsEnabled ? 1.0 : 0.48;

        FullChargeTargetRow.IsEnabled = FullChargeNoticesToggle.IsChecked == true
            || ProlongedChargeNudgeToggle.IsChecked == true;
        FullChargeTargetRow.Opacity = FullChargeTargetRow.IsEnabled ? 1.0 : 0.48;

        ProlongedChargeOptionsPanel.IsEnabled = ProlongedChargeNudgeToggle.IsChecked == true;
        ProlongedChargeOptionsPanel.Opacity = ProlongedChargeOptionsPanel.IsEnabled ? 1.0 : 0.48;
    }

    private void ApplyTrayHostRestrictions()
    {
        // All 4 styles + Dynamic Tray Icon work live on both standard Windows 11 and proxy hosts like Muelle
        // (via NotifyIconSnapshotSync). Keep every card enabled and show a concise info banner on proxy hosts.
        DynamicTrayIconRow.IsEnabled = true;
        DynamicTrayIconRow.Opacity = 1.0;

        TrayStyleRetroCellsRadio.IsEnabled = true;
        TrayStyleFluentSpectrumRadio.IsEnabled = true;
        TrayStyleMonochromeCellsRadio.IsEnabled = true;
        TrayStyleClassicRainbowRadio.IsEnabled = true;

        if (_isRestrictedTrayHost)
        {
            string hostLabel = string.IsNullOrWhiteSpace(_detectedHostName)
                ? "Your active menu bar"
                : _detectedHostName;
            RestrictedTrayNoticeText.Text =
                $"{hostLabel} detected: Live tray icon sync is active — all 4 styles update live and adapt automatically " +
                $"to your menu bar's Light/Dark theme. Hover tooltips aren't displayed by {hostLabel}; click the tray icon " +
                "for the flyout or enable the Inline Battery Strip below.";
            RestrictedTrayNoticeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            RestrictedTrayNoticeBorder.Visibility = Visibility.Collapsed;
        }

        SelectTrayStyleRadio(_currentSettings.TrayIconStyle);
    }

    private void EmitSettingsChanged(string statusMessage)
    {
        SaveStatusText.Text = $"{statusMessage} • {DateTime.Now:h:mm:ss tt}";
        _onSettingsChanged(_currentSettings.Clone());
    }

    private void SelectThemeRadio(string themeMode)
    {
        if (string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase))
            ThemeLightRadio.IsChecked = true;
        else if (string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase))
            ThemeDarkRadio.IsChecked = true;
        else
            ThemeSystemRadio.IsChecked = true;
    }

    private void SelectTrayStyleRadio(string trayStyle)
    {
        if (string.Equals(trayStyle, AppSettings.TrayStyleFluentSpectrum, StringComparison.OrdinalIgnoreCase))
            TrayStyleFluentSpectrumRadio.IsChecked = true;
        else if (string.Equals(trayStyle, AppSettings.TrayStyleMonochromeCells, StringComparison.OrdinalIgnoreCase))
            TrayStyleMonochromeCellsRadio.IsChecked = true;
        else if (string.Equals(trayStyle, AppSettings.TrayStyleClassicRainbow, StringComparison.OrdinalIgnoreCase))
            TrayStyleClassicRainbowRadio.IsChecked = true;
        else
            TrayStyleRetroCellsRadio.IsChecked = true;
    }

    private void UpdateThemeSubtitle()
    {
        string active = ThemeManager.IsLightTheme ? "Light" : "Dark";
        string baseText = _currentSettings.ThemeMode switch
        {
            "Light" => "Always use Windows 11 Fluent Light with Acrylic backdrop",
            "Dark" => "Always use Windows 11 Fluent Dark with Acrylic backdrop",
            _ => $"Follows Windows system preference (currently {active}) with Acrylic backdrop"
        };
        ThemeSubtitleText.Text = $"{baseText} · The tray icon always follows your taskbar/menu-bar Light/Dark theme.";
    }

    private void SelectProlongedDwellRadio(int dwellMinutes)
    {
        var radios = new[] { ProlongedDwell30, ProlongedDwell60, ProlongedDwell90, ProlongedDwell120, ProlongedDwell240 };
        bool matched = false;
        foreach (var rb in radios)
        {
            bool isMatch = rb.Tag is string s && int.TryParse(s, out int tagVal) && tagVal == dwellMinutes;
            rb.IsChecked = isMatch;
            if (isMatch) matched = true;
        }
        ProlongedChargeDwellLabelText.Text = matched
            ? "Remind After Staying Full"
            : $"Remind After Staying Full (Custom: {dwellMinutes} min)";
    }

    private void UpdateProlongedDwellUi()
    {
        int excludedCount = _currentSettings.ProlongedChargeExcludedDeviceKeys.Count;
        if (excludedCount > 0)
        {
            string noun = excludedCount == 1 ? "device is" : "devices are";
            ProlongedMutedDevicesText.Text = $"{excludedCount} {noun} muted from unplug reminders (per-device setting in Device Details)";
            ProlongedMutedDevicesRow.Visibility = Visibility.Visible;
        }
        else
        {
            ProlongedMutedDevicesRow.Visibility = Visibility.Collapsed;
        }
    }

    private static int? TryReadSelectedTag(RadioButton[] radios)
    {
        foreach (var rb in radios)
        {
            if (rb.IsChecked == true && rb.Tag is string s && int.TryParse(s, out int tagVal))
            {
                return tagVal;
            }
        }
        return null;
    }

    private static void SelectRadioByTag(RadioButton[] radios, int value, RadioButton fallback)
    {
        foreach (var rb in radios)
        {
            if (rb.Tag is string s && int.TryParse(s, out int tagVal) && tagVal == value)
            {
                rb.IsChecked = true;
                return;
            }
        }
        fallback.IsChecked = true;
    }

    private static int ReadSelectedTag(RadioButton[] radios, int fallback)
    {
        foreach (var rb in radios)
        {
            if (rb.IsChecked == true && rb.Tag is string s && int.TryParse(s, out int tagVal))
            {
                return tagVal;
            }
        }
        return fallback;
    }
}
