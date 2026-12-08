namespace ShowAllBatteries.Models;

/// <summary>
/// Persisted user preferences for Show All Batteries.
/// Stored as JSON in %LocalAppData%\ShowAllBatteries\settings.json.
/// </summary>
public sealed class AppSettings
{
    public const int DefaultGentleThresholdPercent = 25;
    public const int DefaultCriticalThresholdPercent = 10;
    public const int DefaultGentleCooldownMinutes = 60;
    public const int DefaultCriticalCooldownMinutes = 15;
    public const int DefaultFullChargeTargetPercent = 100;

    public const string TrayStyleRetroCells = "RetroCells";
    public const string TrayStyleFluentSpectrum = "FluentSpectrum";
    public const string TrayStyleClassicRainbow = "ClassicRainbow";

    public bool StartWithWindows { get; set; }
    public bool DynamicTrayIconEnabled { get; set; } = true;

    /// <summary>
    /// System tray icon style: "RetroCells" (4-bar retro Google cells in thin Fluent shell),
    /// "FluentSpectrum" (Win11 2025 capsule with smooth rainbow fill), or "ClassicRainbow" (original app icon).
    /// </summary>
    public string TrayIconStyle { get; set; } = TrayStyleRetroCells;

    public bool LowBatteryNoticesEnabled { get; set; } = true;
    public int GentleThresholdPercent { get; set; } = DefaultGentleThresholdPercent;
    public int CriticalThresholdPercent { get; set; } = DefaultCriticalThresholdPercent;
    public int GentleCooldownMinutes { get; set; } = DefaultGentleCooldownMinutes;
    public int CriticalCooldownMinutes { get; set; } = DefaultCriticalCooldownMinutes;
    public bool PlayCriticalAlertSound { get; set; } = true;

    public bool FullChargeNoticesEnabled { get; set; } = true;
    public int FullChargeTargetPercent { get; set; } = DefaultFullChargeTargetPercent;
    public bool SuppressAlertsInFullscreen { get; set; } = true;

    /// <summary>
    /// Canonical device keys for which the user has already dismissed or handled the
    /// "newly detected device has duplicate companion app alerts" banner.
    /// </summary>
    public List<string> DismissedCompanionBannerDeviceKeys { get; set; } = new();

    /// <summary>
    /// App visual theme preference: "System" (default, follows Windows Light/Dark mode), "Dark", or "Light".
    /// </summary>
    public string ThemeMode { get; set; } = "System";

    /// <summary>
    /// When enabled, displays recently disconnected or sleeping devices (seen within the last 7 days)
    /// visually muted below active devices with their last-known battery level and "Last seen X ago" subtitle.
    /// Defaults to false to keep the dashboard focused strictly on live connected/charging devices.
    /// </summary>
    public bool ShowRecentlyInactiveDevices { get; set; } = false;

    public AppSettings Normalize()
    {
        GentleThresholdPercent = Math.Clamp(GentleThresholdPercent, 10, 50);
        CriticalThresholdPercent = Math.Clamp(CriticalThresholdPercent, 5, 30);

        if (CriticalThresholdPercent >= GentleThresholdPercent)
        {
            CriticalThresholdPercent = Math.Max(5, GentleThresholdPercent - 5);
            if (CriticalThresholdPercent >= GentleThresholdPercent)
            {
                GentleThresholdPercent = Math.Min(50, CriticalThresholdPercent + 5);
            }
        }

        GentleCooldownMinutes = Math.Clamp(GentleCooldownMinutes, 5, 240);
        CriticalCooldownMinutes = Math.Clamp(CriticalCooldownMinutes, 5, 120);
        FullChargeTargetPercent = Math.Clamp(FullChargeTargetPercent, 70, 100);
        DismissedCompanionBannerDeviceKeys ??= new List<string>();

        if (string.Equals(TrayIconStyle, TrayStyleFluentSpectrum, StringComparison.OrdinalIgnoreCase))
            TrayIconStyle = TrayStyleFluentSpectrum;
        else if (string.Equals(TrayIconStyle, TrayStyleClassicRainbow, StringComparison.OrdinalIgnoreCase))
            TrayIconStyle = TrayStyleClassicRainbow;
        else
            TrayIconStyle = TrayStyleRetroCells;

        if (!string.Equals(ThemeMode, "Dark", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ThemeMode, "Light", StringComparison.OrdinalIgnoreCase))
        {
            ThemeMode = "System";
        }
        else
        {
            ThemeMode = string.Equals(ThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        }

        return this;
    }

    public AppSettings Clone() => new()
    {
        StartWithWindows = StartWithWindows,
        DynamicTrayIconEnabled = DynamicTrayIconEnabled,
        TrayIconStyle = TrayIconStyle,
        LowBatteryNoticesEnabled = LowBatteryNoticesEnabled,
        GentleThresholdPercent = GentleThresholdPercent,
        CriticalThresholdPercent = CriticalThresholdPercent,
        GentleCooldownMinutes = GentleCooldownMinutes,
        CriticalCooldownMinutes = CriticalCooldownMinutes,
        PlayCriticalAlertSound = PlayCriticalAlertSound,
        FullChargeNoticesEnabled = FullChargeNoticesEnabled,
        FullChargeTargetPercent = FullChargeTargetPercent,
        SuppressAlertsInFullscreen = SuppressAlertsInFullscreen,
        DismissedCompanionBannerDeviceKeys = new List<string>(DismissedCompanionBannerDeviceKeys ?? new List<string>()),
        ThemeMode = ThemeMode,
        ShowRecentlyInactiveDevices = ShowRecentlyInactiveDevices
    };

    public static AppSettings CreateDefaults() => new AppSettings().Normalize();
}
