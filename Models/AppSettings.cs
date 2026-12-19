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
    public const int DefaultProlongedChargeDwellMinutes = 90;
    public const int MinProlongedChargeDwellMinutes = 30;
    public const int MaxProlongedChargeDwellMinutes = 480;
    public const int DefaultProlongedChargeSnoozeMinutes = 120;
    public const int MaxDeviceAliasLength = 48;

    public const string TrayStyleRetroCells = "RetroCells";
    public const string TrayStyleFluentSpectrum = "FluentSpectrum";
    public const string TrayStyleMonochromeCells = "MonochromeCells";
    public const string TrayStyleClassicRainbow = "ClassicRainbow";

    public const string StripPlacementInsideMenuBar = "InsideMenuBar";
    public const string StripPlacementBelowMenuBar = "BelowMenuBar";
    public const string StripPlacementFloating = "Floating";

    public const string StripClickInspectDevice = "InspectDevice";
    public const string StripClickToggleFlyout = "ToggleFlyout";
    public const string StripClickOpenDashboard = "OpenDashboard";
    public const int MaxMonitorIdLength = 64;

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
    /// Mini-HUD / Inline battery strip placement mode:
    /// "BelowMenuBar" (default — docked cleanly below top menu bar / desktop edge with zero widget collisions)
    /// or "Floating" (free-floating 2D Mini-HUD draggable across any connected monitor).
    /// </summary>
    public string InlineStripPlacement { get; set; } = StripPlacementBelowMenuBar;

    /// <summary>
    /// Left-click action for the Mini-HUD / Inline battery strip:
    /// "InspectDevice" (default — clicking a device chip opens its Device Detail View; empty/background area toggles Flyout),
    /// "ToggleFlyout", or "OpenDashboard".
    /// </summary>
    public string InlineStripClickAction { get; set; } = StripClickInspectDevice;

    /// <summary>
    /// Automatically hide the inline battery percentage strip while a fullscreen game, video, or presentation is active.
    /// </summary>
    public bool InlineStripAutoHideInFullscreen { get; set; } = true;

    /// <summary>
    /// Optional user-dragged horizontal distance (in WPF DIPs) from the right edge of the target screen in Docked mode.
    /// Null uses the automatic default offset for the active placement mode.
    /// </summary>
    public double? InlineStripRightOffsetDip { get; set; }

    /// <summary>
    /// Expands the Muelle-style Concentric Activity-Ring Island automatically when hovering the resting Mini Pill
    /// (Flow 1). When false, clicking the resting Mini Pill toggles the expanded Island open/closed.
    /// </summary>
    public bool InlineStripExpandOnHover { get; set; } = true;

    /// <summary>
    /// Locks the Mini-HUD / Inline strip position so accidental mouse drags do not move it when clicking device chips.
    /// </summary>
    public bool InlineStripLockPosition { get; set; } = false;

    /// <summary>
    /// Normalized display identifier (e.g., "DISPLAY1", "DISPLAY2") where the Free-Floating Mini-HUD was placed.
    /// </summary>
    public string? MiniHudMonitorId { get; set; }

    /// <summary>
    /// Persisted logical X coordinate (in WPF DIPs) of the Free-Floating Mini-HUD.
    /// </summary>
    public double? MiniHudFloatingLeftDip { get; set; }

    /// <summary>
    /// Persisted logical Y coordinate (in WPF DIPs) of the Free-Floating Mini-HUD.
    /// </summary>
    public double? MiniHudFloatingTopDip { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsMiniHudFloating =>
        string.Equals(InlineStripPlacement, StripPlacementFloating, StringComparison.OrdinalIgnoreCase);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCustomStripPosition =>
        IsMiniHudFloating
            ? (MiniHudFloatingLeftDip.HasValue || MiniHudFloatingTopDip.HasValue || !string.IsNullOrWhiteSpace(MiniHudMonitorId))
            : InlineStripRightOffsetDip.HasValue;

    public bool LowBatteryNoticesEnabled { get; set; } = true;
    public int GentleThresholdPercent { get; set; } = DefaultGentleThresholdPercent;
    public int CriticalThresholdPercent { get; set; } = DefaultCriticalThresholdPercent;
    public int GentleCooldownMinutes { get; set; } = DefaultGentleCooldownMinutes;
    public int CriticalCooldownMinutes { get; set; } = DefaultCriticalCooldownMinutes;
    public bool PlayCriticalAlertSound { get; set; } = true;

    public bool FullChargeNoticesEnabled { get; set; } = true;
    public int FullChargeTargetPercent { get; set; } = DefaultFullChargeTargetPercent;

    /// <summary>
    /// When enabled, fires a gentle, non-focus-stealing battery-longevity nudge if a connected device
    /// remains plugged in at or above <see cref="FullChargeTargetPercent"/> continuously past
    /// <see cref="ProlongedChargeDwellMinutes"/>.
    /// </summary>
    public bool ProlongedChargeNudgeEnabled { get; set; } = true;

    /// <summary>
    /// Continuous dwell duration (in minutes, clamped to 30–480) at or above <see cref="FullChargeTargetPercent"/>
    /// before showing the prolonged full-charge longevity nudge.
    /// </summary>
    public int ProlongedChargeDwellMinutes { get; set; } = DefaultProlongedChargeDwellMinutes;

    /// <summary>
    /// Canonical hardware device keys opted out of prolonged full-charge unplug reminders
    /// (for peripherals that live on a charging dock or stay wired intentionally).
    /// </summary>
    public List<string> ProlongedChargeExcludedDeviceKeys { get; set; } = new();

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

    public bool IsProlongedChargeNudgeExcluded(string? canonicalDeviceKey)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey) || ProlongedChargeExcludedDeviceKeys == null)
            return false;

        string key = canonicalDeviceKey.Trim();
        for (int i = 0; i < ProlongedChargeExcludedDeviceKeys.Count; i++)
        {
            if (string.Equals(ProlongedChargeExcludedDeviceKeys[i]?.Trim(), key, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Opts a device in or out of prolonged full-charge unplug reminders by canonical hardware key.
    /// Returns true if the exclusion list changed.
    /// </summary>
    public bool SetProlongedChargeNudgeExcluded(string? canonicalDeviceKey, bool excluded)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey))
            return false;

        NormalizeProlongedChargeExcludedDeviceKeys();
        string key = canonicalDeviceKey.Trim();

        int existingIndex = -1;
        for (int i = 0; i < ProlongedChargeExcludedDeviceKeys.Count; i++)
        {
            if (string.Equals(ProlongedChargeExcludedDeviceKeys[i], key, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (excluded)
        {
            if (existingIndex >= 0)
                return false;
            ProlongedChargeExcludedDeviceKeys.Add(key);
            return true;
        }

        if (existingIndex < 0)
            return false;
        ProlongedChargeExcludedDeviceKeys.RemoveAt(existingIndex);
        return true;
    }

    private void NormalizeProlongedChargeExcludedDeviceKeys()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>();
        if (ProlongedChargeExcludedDeviceKeys != null)
        {
            for (int i = 0; i < ProlongedChargeExcludedDeviceKeys.Count; i++)
            {
                string? raw = ProlongedChargeExcludedDeviceKeys[i];
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                string trimmed = raw.Trim();
                if (seen.Add(trimmed))
                {
                    normalized.Add(trimmed);
                }
            }
        }
        ProlongedChargeExcludedDeviceKeys = normalized;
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

    /// <summary>
    /// Normalizes a Win32 GDI monitor device string (such as "\\.\DISPLAY2") into a clean,
    /// portable identifier ("DISPLAY2") suitable for settings.json persistence.
    /// </summary>
    public static string? NormalizeMonitorId(string? rawMonitorId)
    {
        if (string.IsNullOrWhiteSpace(rawMonitorId))
            return null;

        ReadOnlySpan<char> span = rawMonitorId.AsSpan().Trim();
        if (span.StartsWith(@"\\.\", StringComparison.Ordinal))
            span = span[4..];
        else if (span.StartsWith(@"\\?\", StringComparison.Ordinal))
            span = span[4..];

        while (span.Length > 0 && (span[0] == '\\' || span[0] == '/' || char.IsWhiteSpace(span[0]) || char.IsControl(span[0])))
        {
            span = span[1..];
        }
        while (span.Length > 0 && (char.IsWhiteSpace(span[^1]) || char.IsControl(span[^1])))
        {
            span = span[..^1];
        }

        if (span.IsEmpty)
            return null;

        if (span.Length > MaxMonitorIdLength)
            span = span[..MaxMonitorIdLength];

        return span.ToString();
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
        ProlongedChargeDwellMinutes = Math.Clamp(
            ProlongedChargeDwellMinutes,
            MinProlongedChargeDwellMinutes,
            MaxProlongedChargeDwellMinutes);
        NormalizeProlongedChargeExcludedDeviceKeys();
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

        // Normalize Mini-HUD mode: "Floating" for 2D multi-monitor free-floating HUD; all other/legacy values
        // (including "InsideMenuBar" and "BelowMenuBar") normalize to "BelowMenuBar" so docked mode sits cleanly
        // in WorkArea without fighting Muelle's HWND_TOPMOST ticks or Notch/Bubble/Media/AI islands.
        InlineStripPlacement =
            string.Equals(InlineStripPlacement, StripPlacementFloating, StringComparison.OrdinalIgnoreCase)
            || string.Equals(InlineStripPlacement, "FreeFloating", StringComparison.OrdinalIgnoreCase)
            || string.Equals(InlineStripPlacement, "MiniHud", StringComparison.OrdinalIgnoreCase)
                ? StripPlacementFloating
                : StripPlacementBelowMenuBar;

        if (string.Equals(InlineStripClickAction, StripClickOpenDashboard, StringComparison.OrdinalIgnoreCase))
            InlineStripClickAction = StripClickOpenDashboard;
        else if (string.Equals(InlineStripClickAction, StripClickToggleFlyout, StringComparison.OrdinalIgnoreCase))
            InlineStripClickAction = StripClickToggleFlyout;
        else
            InlineStripClickAction = StripClickInspectDevice;

        if (InlineStripRightOffsetDip.HasValue)
        {
            double offset = InlineStripRightOffsetDip.Value;
            InlineStripRightOffsetDip = double.IsFinite(offset)
                ? Math.Clamp(offset, 0.0, 10000.0)
                : null;
        }

        MiniHudMonitorId = NormalizeMonitorId(MiniHudMonitorId);
        if (MiniHudFloatingLeftDip.HasValue && MiniHudFloatingTopDip.HasValue
            && double.IsFinite(MiniHudFloatingLeftDip.Value) && double.IsFinite(MiniHudFloatingTopDip.Value))
        {
            MiniHudFloatingLeftDip = Math.Clamp(MiniHudFloatingLeftDip.Value, -32768.0, 32768.0);
            MiniHudFloatingTopDip = Math.Clamp(MiniHudFloatingTopDip.Value, -32768.0, 32768.0);
        }
        else
        {
            MiniHudFloatingLeftDip = null;
            MiniHudFloatingTopDip = null;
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
            InlineStripExpandOnHover = InlineStripExpandOnHover,
            InlineStripLockPosition = InlineStripLockPosition,
            MiniHudMonitorId = MiniHudMonitorId,
            MiniHudFloatingLeftDip = MiniHudFloatingLeftDip,
            MiniHudFloatingTopDip = MiniHudFloatingTopDip,
            LowBatteryNoticesEnabled = LowBatteryNoticesEnabled,
            GentleThresholdPercent = GentleThresholdPercent,
            CriticalThresholdPercent = CriticalThresholdPercent,
            GentleCooldownMinutes = GentleCooldownMinutes,
            CriticalCooldownMinutes = CriticalCooldownMinutes,
            PlayCriticalAlertSound = PlayCriticalAlertSound,
            FullChargeNoticesEnabled = FullChargeNoticesEnabled,
            FullChargeTargetPercent = FullChargeTargetPercent,
            ProlongedChargeNudgeEnabled = ProlongedChargeNudgeEnabled,
            ProlongedChargeDwellMinutes = ProlongedChargeDwellMinutes,
            ProlongedChargeExcludedDeviceKeys = new List<string>(ProlongedChargeExcludedDeviceKeys ?? new List<string>()),
            SuppressAlertsInFullscreen = SuppressAlertsInFullscreen,
            DismissedCompanionBannerDeviceKeys = new List<string>(DismissedCompanionBannerDeviceKeys ?? new List<string>()),
            CustomDeviceAliases = clonedAliases,
            ThemeMode = ThemeMode,
            ShowRecentlyInactiveDevices = ShowRecentlyInactiveDevices
        };
    }

    public static AppSettings CreateDefaults() => new AppSettings().Normalize();
}
