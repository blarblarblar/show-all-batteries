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
    public const int MaxDeviceAliasLength = 48;

    public const string TrayStyleRetroCells = "RetroCells";
    public const string TrayStyleFluentSpectrum = "FluentSpectrum";
    public const string TrayStyleMonochromeCells = "MonochromeCells";
    public const string TrayStyleClassicRainbow = "ClassicRainbow";

    public const string StripPlacementInsideMenuBar = "InsideMenuBar";
    public const string StripPlacementBelowMenuBar = "BelowMenuBar";

    public const string StripClickToggleFlyout = "ToggleFlyout";
    public const string StripClickOpenDashboard = "OpenDashboard";

    public bool StartWithWindows { get; set; }
    public bool DynamicTrayIconEnabled { get; set; } = true;

    /// <summary>
    /// System tray icon style: "RetroCells" (4-bar retro Google cells in thin Fluent shell),
    /// "FluentSpectrum" (Win11 2025 capsule with smooth rainbow fill),
    /// "MonochromeCells" (static macOS-style monochrome 4-bar cells for Light/Dark bars),
    /// or "ClassicRainbow" (original app icon).
    /// </summary>
    public string TrayIconStyle { get; set; } = TrayStyleRetroCells;

    /// <summary>
    /// Displays a compact, always-on-top inline battery percentage strip (designed for top menu bars
    /// like Muelle as well as standard Windows desktops) for instant zero-click glanceability.
    /// </summary>
    public bool InlineBatteryStripEnabled { get; set; } = false;

    /// <summary>
    /// Inline battery strip vertical placement: "BelowMenuBar" (default — compact frosted Acrylic pill
    /// docked cleanly below the top menu bar / work-area edge with zero Z-order or Notch/Bubble collisions).
    /// </summary>
    public string InlineStripPlacement { get; set; } = StripPlacementBelowMenuBar;

    /// <summary>
    /// Left-click action for the inline battery percentage strip: "ToggleFlyout" (default) or "OpenDashboard".
    /// </summary>
    public string InlineStripClickAction { get; set; } = StripClickToggleFlyout;

    /// <summary>
    /// Automatically hide the inline battery percentage strip while a fullscreen game, video, or presentation is active.
    /// </summary>
    public bool InlineStripAutoHideInFullscreen { get; set; } = true;

    /// <summary>
    /// Optional user-dragged horizontal distance (in WPF DIPs) from the right edge of the target screen.
    /// Null uses the automatic default offset for the active placement mode.
    /// </summary>
    public double? InlineStripRightOffsetDip { get; set; }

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
    /// User-defined display aliases keyed by canonical hardware device key
    /// (e.g., "logi_mx_master_4" -> "Desk MX Master"). Case-insensitive keys, trimmed/clamped values.
    /// </summary>
    public Dictionary<string, string> CustomDeviceAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>
    /// Trims, flattens line breaks/tabs, and clamps a user-supplied device alias.
    /// Returns null if blank/whitespace (meaning "reset to hardware default").
    /// </summary>
    public static string? NormalizeAlias(string? rawAlias)
    {
        if (string.IsNullOrWhiteSpace(rawAlias))
            return null;

        Span<char> buffer = stackalloc char[Math.Min(rawAlias.Length, MaxDeviceAliasLength * 2)];
        int written = 0;
        bool lastWasSpace = true;

        for (int i = 0; i < rawAlias.Length && written < buffer.Length; i++)
        {
            char c = rawAlias[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    buffer[written++] = ' ';
                    lastWasSpace = true;
                }
            }
            else
            {
                buffer[written++] = c;
                lastWasSpace = false;
            }
        }

        while (written > 0 && buffer[written - 1] == ' ')
        {
            written--;
        }

        if (written == 0)
            return null;

        if (written > MaxDeviceAliasLength)
        {
            written = MaxDeviceAliasLength;
            while (written > 0 && buffer[written - 1] == ' ')
            {
                written--;
            }
        }

        return written > 0 ? new string(buffer[..written]) : null;
    }

    public string? GetDeviceAlias(string? canonicalDeviceKey)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey) || CustomDeviceAliases == null)
            return null;

        string key = canonicalDeviceKey.Trim();
        if (CustomDeviceAliases.TryGetValue(key, out string? existing))
            return NormalizeAlias(existing);

        foreach (var kvp in CustomDeviceAliases)
        {
            if (string.Equals(kvp.Key?.Trim(), key, StringComparison.OrdinalIgnoreCase))
                return NormalizeAlias(kvp.Value);
        }

        return null;
    }

    /// <summary>
    /// Sets or clears (when null/whitespace) a custom alias for the given canonical hardware key.
    /// Returns true if the dictionary changed.
    /// </summary>
    public bool SetDeviceAlias(string? canonicalDeviceKey, string? rawAlias)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey))
            return false;

        NormalizeAliases();

        string key = canonicalDeviceKey.Trim();
        string? normalized = NormalizeAlias(rawAlias);

        if (normalized == null)
        {
            return CustomDeviceAliases.Remove(key);
        }

        if (CustomDeviceAliases.TryGetValue(key, out string? existing)
            && string.Equals(existing, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        CustomDeviceAliases[key] = normalized;
        return true;
    }

    private void NormalizeAliases()
    {
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (CustomDeviceAliases != null)
        {
            foreach (var kvp in CustomDeviceAliases)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                    continue;

                string key = kvp.Key.Trim();
                string? value = NormalizeAlias(kvp.Value);
                if (value != null)
                {
                    normalized[key] = value;
                }
            }
        }

        CustomDeviceAliases = normalized;
    }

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
        NormalizeAliases();

        if (string.Equals(TrayIconStyle, TrayStyleFluentSpectrum, StringComparison.OrdinalIgnoreCase))
            TrayIconStyle = TrayStyleFluentSpectrum;
        else if (string.Equals(TrayIconStyle, TrayStyleMonochromeCells, StringComparison.OrdinalIgnoreCase))
            TrayIconStyle = TrayStyleMonochromeCells;
        else if (string.Equals(TrayIconStyle, TrayStyleClassicRainbow, StringComparison.OrdinalIgnoreCase))
            TrayIconStyle = TrayStyleClassicRainbow;
        else
            TrayIconStyle = TrayStyleRetroCells;

        // Always normalize to BelowMenuBar so the strip sits cleanly in WorkArea without fighting Muelle's
        // HWND_TOPMOST ticks or colliding with Notch/Bubble/Media/AI Usage islands.
        InlineStripPlacement = StripPlacementBelowMenuBar;

        InlineStripClickAction = string.Equals(InlineStripClickAction, StripClickOpenDashboard, StringComparison.OrdinalIgnoreCase)
            ? StripClickOpenDashboard
            : StripClickToggleFlyout;

        if (InlineStripRightOffsetDip.HasValue)
        {
            double offset = InlineStripRightOffsetDip.Value;
            InlineStripRightOffsetDip = double.IsFinite(offset)
                ? Math.Clamp(offset, 0.0, 10000.0)
                : null;
        }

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

    public AppSettings Clone()
    {
        var clonedAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (CustomDeviceAliases != null)
        {
            foreach (var kvp in CustomDeviceAliases)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    clonedAliases[kvp.Key.Trim()] = kvp.Value;
                }
            }
        }

        return new AppSettings
        {
            StartWithWindows = StartWithWindows,
            DynamicTrayIconEnabled = DynamicTrayIconEnabled,
            TrayIconStyle = TrayIconStyle,
            InlineBatteryStripEnabled = InlineBatteryStripEnabled,
            InlineStripPlacement = InlineStripPlacement,
            InlineStripClickAction = InlineStripClickAction,
            InlineStripAutoHideInFullscreen = InlineStripAutoHideInFullscreen,
            InlineStripRightOffsetDip = InlineStripRightOffsetDip,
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
            CustomDeviceAliases = clonedAliases,
            ThemeMode = ThemeMode,
            ShowRecentlyInactiveDevices = ShowRecentlyInactiveDevices
        };
    }

    public static AppSettings CreateDefaults() => new AppSettings().Normalize();
}
