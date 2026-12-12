using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;

namespace ShowAllBatteries.Services;

public enum AppThemePreference
{
    System,
    Dark,
    Light
}

/// <summary>
/// Manages Windows 11 Fluent Dark/Light theme switching (automatically synced to Windows
/// system preferences by default) and applies native Windows 11 DWM Acrylic backdrops
/// (DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW) with clean solid fallback when
/// system transparency effects are disabled or on older Windows builds.
/// </summary>
public static class ThemeManager
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    // DWM Window Attributes (Windows 11 SDK)
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;

    // DWMSBT_NONE = 1, DWMSBT_MAINWINDOW (Mica) = 2, DWMSBT_TRANSIENTWINDOW (Acrylic) = 3
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW_ACRYLIC = 3;

    private const int GWL_STYLE = -16;
    private const int WS_SYSMENU = 0x00080000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly Uri DarkThemeUri = new("pack://application:,,,/ShowAllBatteries;component/Themes/FluentDark.xaml", UriKind.Absolute);
    private static readonly Uri LightThemeUri = new("pack://application:,,,/ShowAllBatteries;component/Themes/FluentLight.xaml", UriKind.Absolute);

    private static ResourceDictionary? _darkDictionary;
    private static ResourceDictionary? _lightDictionary;
    private static ResourceDictionary? _activeDictionary;

    private static bool _initialized;
    private static AppThemePreference _preference = AppThemePreference.System;
    private static bool _isLightTheme;
    private static bool _isSystemTaskbarLightTheme;
    private static bool _isTransparencyEnabled = true;

    public static AppThemePreference Preference => _preference;
    public static bool IsLightTheme => _isLightTheme;
    public static bool IsDarkTheme => !_isLightTheme;
    public static bool IsSystemTaskbarLightTheme => _isSystemTaskbarLightTheme;
    public static bool IsTransparencyEnabled => _isTransparencyEnabled;
    public static bool SupportsWindows11Acrylic => Environment.OSVersion.Version.Build >= 22621;

    public static event EventHandler? ThemeChanged;

    public static void Initialize(AppThemePreference preference = AppThemePreference.System)
    {
        _preference = preference;
        if (!_initialized)
        {
            _initialized = true;
            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        }
        RefreshFromSystemAndApply(force: true);
    }

    public static void Shutdown()
    {
        if (_initialized)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            _initialized = false;
        }
    }

    public static AppThemePreference ParsePreference(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return AppThemePreference.System;
        if (raw.Equals("Light", StringComparison.OrdinalIgnoreCase)) return AppThemePreference.Light;
        if (raw.Equals("Dark", StringComparison.OrdinalIgnoreCase)) return AppThemePreference.Dark;
        return AppThemePreference.System;
    }

    public static string ToPreferenceString(AppThemePreference pref) => pref switch
    {
        AppThemePreference.Light => "Light",
        AppThemePreference.Dark => "Dark",
        _ => "System"
    };

    public static void SetPreference(AppThemePreference preference)
    {
        if (_preference == preference && _initialized)
            return;

        _preference = preference;
        if (!_initialized)
        {
            Initialize(preference);
            return;
        }
        RefreshFromSystemAndApply(force: false);
    }

    /// <summary>
    /// Called by MainWindow WndProc when WM_SETTINGCHANGE ("ImmersiveColorSet") arrives,
    /// ensuring instantaneous live sync with Windows Settings -> Personalization -> Colors.
    /// </summary>
    public static void NotifySystemThemeChanged()
    {
        RefreshFromSystemAndApply(force: false);
    }

    public static bool ReadSystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int intVal) return intVal != 0;
        }
        catch
        {
            // Fallback to dark theme if registry read fails
        }
        return false;
    }

    /// <summary>
    /// Reads Windows' SystemUsesLightTheme value which specifically controls the Windows 11 Taskbar &amp; System Tray
    /// (independent of AppsUseLightTheme when the user selects Custom mode in Windows Settings).
    /// </summary>
    public static bool ReadSystemTaskbarUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            object? val = key?.GetValue("SystemUsesLightTheme");
            if (val is int intVal) return intVal != 0;
        }
        catch
        {
            // Fallback to dark taskbar if registry read fails
        }
        return false;
    }

    public static bool ReadSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            object? val = key?.GetValue("EnableTransparency");
            if (val is int intVal) return intVal != 0;
        }
        catch
        {
            // Assume enabled on Windows 11 if unreadable
        }
        return true;
    }

    private static void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            var app = System.Windows.Application.Current;
            if (app != null)
            {
                app.Dispatcher.BeginInvoke(() => RefreshFromSystemAndApply(force: false));
            }
            else
            {
                RefreshFromSystemAndApply(force: false);
            }
        }
    }

    private static void RefreshFromSystemAndApply(bool force)
    {
        bool systemLight = false;
        bool nextTaskbarLight = false;
        bool nextTransparency = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            if (key != null)
            {
                if (key.GetValue("AppsUseLightTheme") is int appsVal) systemLight = appsVal != 0;
                if (key.GetValue("SystemUsesLightTheme") is int sysVal) nextTaskbarLight = sysVal != 0;
                if (key.GetValue("EnableTransparency") is int transVal) nextTransparency = transVal != 0;
            }
        }
        catch
        {
            // Keep defaults on registry read failure
        }

        bool nextLight = _preference switch
        {
            AppThemePreference.Light => true,
            AppThemePreference.Dark => false,
            _ => systemLight
        };

        if (!force
            && nextLight == _isLightTheme
            && nextTaskbarLight == _isSystemTaskbarLightTheme
            && nextTransparency == _isTransparencyEnabled
            && _activeDictionary != null)
        {
            return;
        }

        _isLightTheme = nextLight;
        _isSystemTaskbarLightTheme = nextTaskbarLight;
        _isTransparencyEnabled = nextTransparency;

        ApplyResourceDictionary(nextLight);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void ApplyResourceDictionary(bool useLight)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        var merged = app.Resources.MergedDictionaries;

        // Fast startup path: adopt the ResourceDictionary already loaded by App.xaml without re-parsing XAML
        if (_activeDictionary == null)
        {
            string expectedFile = useLight ? "FluentLight.xaml" : "FluentDark.xaml";
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src != null && src.Contains(expectedFile, StringComparison.OrdinalIgnoreCase))
                {
                    if (useLight) _lightDictionary = merged[i];
                    else _darkDictionary = merged[i];
                    _activeDictionary = merged[i];
                    return;
                }
            }
        }

        var targetDict = useLight
            ? (_lightDictionary ??= new ResourceDictionary { Source = LightThemeUri })
            : (_darkDictionary ??= new ResourceDictionary { Source = DarkThemeUri });

        if (ReferenceEquals(_activeDictionary, targetDict) && merged.Contains(targetDict))
            return;
        // Replace existing theme dictionary in-place (index 0) so DynamicResource lookups stay O(1)
        if (_activeDictionary != null)
        {
            int idx = merged.IndexOf(_activeDictionary);
            if (idx >= 0)
            {
                merged[idx] = targetDict;
                _activeDictionary = targetDict;
                return;
            }
        }

        // Remove any previously loaded FluentDark/FluentLight dictionary from App.xaml startup
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString;
            if (src != null && (src.Contains("FluentDark.xaml", StringComparison.OrdinalIgnoreCase)
                             || src.Contains("FluentLight.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Insert(0, targetDict);
        _activeDictionary = targetDict;
    }

    /// <summary>
    /// Applies Windows 11 DWM Acrylic (DWMSBT_TRANSIENTWINDOW), immersive dark/light mode,
    /// and native rounded corners to a WPF Window. When <paramref name="hideNativeCaptionButtons"/>
    /// is true (custom WindowChrome title bar), removes WS_SYSMENU so Windows 11 DWM does not
    /// paint ghost/reflected native minimize/maximize/close buttons behind the translucent Acrylic layer.
    /// Returns true when OS Acrylic is active.
    /// </summary>
    public static bool ApplyWindowBackdrop(
        Window window,
        bool enableAcrylic = true,
        bool roundCorners = true,
        bool hideNativeCaptionButtons = false)
    {
        var helper = new WindowInteropHelper(window);
        IntPtr hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero) return false;

        // 0. Strip WS_SYSMENU for custom-chrome windows so DWM never draws ghost Win32 caption buttons behind Acrylic
        if (hideNativeCaptionButtons)
        {
            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_SYSMENU) != 0)
                {
                    SetWindowLong(hwnd, GWL_STYLE, style & ~WS_SYSMENU);
                    if (window.IsVisible)
                    {
                        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    }
                }
            }
            catch { }
        }

        // 1. Sync titlebar / system chrome dark vs light mode
        int darkMode = _isLightTheme ? 0 : 1;
        try
        {
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
        }
        catch { }

        // 2. Native Windows 11 rounded corners
        if (roundCorners)
        {
            int cornerPref = DWMWCP_ROUND;
            try
            {
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
            }
            catch { }
        }

        // 3. Native Windows 11 DWM Acrylic backdrop (falls back gracefully when transparency is disabled)
        bool wantAcrylic = enableAcrylic && SupportsWindows11Acrylic && _isTransparencyEnabled && !window.AllowsTransparency;
        bool acrylicApplied = false;

        var hwndSource = HwndSource.FromHwnd(hwnd);

        if (wantAcrylic)
        {
            try
            {
                if (hwndSource?.CompositionTarget != null)
                {
                    hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
                }

                var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(window);
                bool chromeAlreadyExtendsGlass = chrome != null && chrome.GlassFrameThickness.Left < 0;
                if (!chromeAlreadyExtendsGlass)
                {
                    var margins = new MARGINS
                    {
                        cxLeftWidth = -1,
                        cxRightWidth = -1,
                        cyTopHeight = -1,
                        cyBottomHeight = -1
                    };
                    DwmExtendFrameIntoClientArea(hwnd, ref margins);
                }

                int backdrop = DWMSBT_TRANSIENTWINDOW_ACRYLIC;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                acrylicApplied = hr == 0;
            }
            catch
            {
                acrylicApplied = false;
            }
        }

        if (!acrylicApplied && !window.AllowsTransparency)
        {
            try
            {
                if (SupportsWindows11Acrylic)
                {
                    int none = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
                }

                if (hwndSource?.CompositionTarget != null)
                {
                    hwndSource.CompositionTarget.BackgroundColor = _isLightTheme
                        ? Color.FromRgb(0xF3, 0xF5, 0xF8)
                        : Color.FromRgb(0x1C, 0x1E, 0x24);
                }
            }
            catch { }
        }

        return acrylicApplied;
    }

    public static System.Windows.Media.Brush GetBrush(string key, System.Windows.Media.Brush fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is System.Windows.Media.Brush b)
            return b;
        return fallback;
    }
}
