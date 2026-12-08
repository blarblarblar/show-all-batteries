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

    public SettingsView(StartupRegistrationService startupService, Action<AppSettings> onSettingsChanged)
    {
        InitializeComponent();
        _startupService = startupService;
        _onSettingsChanged = onSettingsChanged;
    }

    public bool IsShowRecentlyInactiveChecked => ShowRecentlyInactiveToggle.IsChecked == true;

    public void SetShowRecentlyInactiveToggle(bool enabled)
    {
        ShowRecentlyInactiveToggle.IsChecked = enabled;
    }

    public void LoadSettings(AppSettings settings)
    {
        _isLoading = true;
        try
        {
            _currentSettings = settings.Clone().Normalize();

            // Reflect actual HKCU Run registration state for Start with Windows
            bool actualStartup = _startupService.IsEnabled();
            _currentSettings.StartWithWindows = actualStartup;

            SelectThemeRadio(_currentSettings.ThemeMode);
            UpdateThemeSubtitle();
            ShowRecentlyInactiveToggle.IsChecked = _currentSettings.ShowRecentlyInactiveDevices;

            StartWithWindowsToggle.IsChecked = actualStartup;
            DynamicTrayIconToggle.IsChecked = _currentSettings.DynamicTrayIconEnabled;
            SelectTrayStyleRadio(_currentSettings.TrayIconStyle);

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

        ReadUiIntoSettings();
        EmitSettingsChanged("Tray icon style updated");
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        UpdateSubSectionStates();
        ReadUiIntoSettings();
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

    private void ReadUiIntoSettings()
    {
        if (ThemeLightRadio.IsChecked == true)
            _currentSettings.ThemeMode = "Light";
        else if (ThemeDarkRadio.IsChecked == true)
            _currentSettings.ThemeMode = "Dark";
        else
            _currentSettings.ThemeMode = "System";

        _currentSettings.ShowRecentlyInactiveDevices = ShowRecentlyInactiveToggle.IsChecked == true;
        _currentSettings.DynamicTrayIconEnabled = DynamicTrayIconToggle.IsChecked == true;
        if (TrayStyleFluentSpectrumRadio.IsChecked == true)
            _currentSettings.TrayIconStyle = AppSettings.TrayStyleFluentSpectrum;
        else if (TrayStyleClassicRainbowRadio.IsChecked == true)
            _currentSettings.TrayIconStyle = AppSettings.TrayStyleClassicRainbow;
        else
            _currentSettings.TrayIconStyle = AppSettings.TrayStyleRetroCells;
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
        LowBatteryOptionsPanel.IsEnabled = LowBatteryNoticesToggle.IsChecked == true;
        LowBatteryOptionsPanel.Opacity = LowBatteryOptionsPanel.IsEnabled ? 1.0 : 0.48;

        FullChargeTargetRow.IsEnabled = FullChargeNoticesToggle.IsChecked == true;
        FullChargeTargetRow.Opacity = FullChargeTargetRow.IsEnabled ? 1.0 : 0.48;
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
        else if (string.Equals(trayStyle, AppSettings.TrayStyleClassicRainbow, StringComparison.OrdinalIgnoreCase))
            TrayStyleClassicRainbowRadio.IsChecked = true;
        else
            TrayStyleRetroCellsRadio.IsChecked = true;
    }

    private void UpdateThemeSubtitle()
    {
        string active = ThemeManager.IsLightTheme ? "Light" : "Dark";
        ThemeSubtitleText.Text = _currentSettings.ThemeMode switch
        {
            "Light" => "Always use Windows 11 Fluent Light with Acrylic backdrop",
            "Dark" => "Always use Windows 11 Fluent Dark with Acrylic backdrop",
            _ => $"Follows Windows system preference (currently {active}) with Acrylic backdrop"
        };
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
