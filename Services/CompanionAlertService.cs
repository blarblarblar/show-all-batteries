using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Abstraction over Windows notification settings and installed companion-app probing
/// so unit &amp; E2E tests can run deterministically without touching the host registry.
/// </summary>
public interface ICompanionNotificationBackend
{
    IReadOnlyList<string> GetExistingNotificationAppIds();
    bool IsAppMuted(IReadOnlyList<string> appIds);
    bool SetAppMuted(IReadOnlyList<string> appIds, bool muted, out string? errorMessage);
    bool IsInstalled(IEnumerable<string> directoryOrFileCandidates, IEnumerable<string> uninstallNameTokens, IEnumerable<string> processNameTokens, out string? launchExePath);
}

/// <summary>
/// Real Windows 11 backend that reads/writes per-app notification toggles under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\&lt;AppId&gt;
/// (the exact per-user setting controlled by Windows Settings &gt; System &gt; Notifications).
/// </summary>
public sealed class WindowsCompanionNotificationBackend : ICompanionNotificationBackend
{
    private const string NotificationsSettingsRoot = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";

    private static readonly string[] UninstallRoots =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    };

    private static readonly object CacheLock = new();
    private static HashSet<string>? _cachedUninstallDisplayNames;
    private static DateTime _uninstallCacheTimeUtc = DateTime.MinValue;
    private static HashSet<string>? _cachedProcessNames;
    private static DateTime _processCacheTimeUtc = DateTime.MinValue;

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public IReadOnlyList<string> GetExistingNotificationAppIds()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NotificationsSettingsRoot, writable: false);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public bool IsAppMuted(IReadOnlyList<string> appIds)
    {
        if (appIds.Count == 0) return false;

        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotificationsSettingsRoot, writable: false);
            if (root == null) return false;

            bool anyChecked = false;
            foreach (string appId in appIds)
            {
                if (string.IsNullOrWhiteSpace(appId)) continue;
                using var sub = root.OpenSubKey(appId, writable: false);
                if (sub == null) return false;

                object? val = sub.GetValue("Enabled");
                if (val is int dword)
                {
                    anyChecked = true;
                    if (dword != 0) return false;
                }
                else
                {
                    return false;
                }
            }

            return anyChecked;
        }
        catch
        {
            return false;
        }
    }

    public bool SetAppMuted(IReadOnlyList<string> appIds, bool muted, out string? errorMessage)
    {
        errorMessage = null;
        if (appIds.Count == 0)
        {
            errorMessage = "No Windows notification AppID found for this app.";
            return false;
        }

        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(NotificationsSettingsRoot, writable: true);
            if (root == null)
            {
                errorMessage = "Unable to open Windows notification settings registry key.";
                return false;
            }

            int enabledValue = muted ? 0 : 1;
            foreach (string appId in appIds)
            {
                if (string.IsNullOrWhiteSpace(appId)) continue;
                using var sub = root.CreateSubKey(appId, writable: true);
                if (sub == null) continue;

                sub.SetValue("Enabled", enabledValue, RegistryValueKind.DWord);
                sub.SetValue("ShowInActionCenter", enabledValue, RegistryValueKind.DWord);
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool IsInstalled(
        IEnumerable<string> directoryOrFileCandidates,
        IEnumerable<string> uninstallNameTokens,
        IEnumerable<string> processNameTokens,
        out string? launchExePath)
    {
        launchExePath = null;
        bool found = false;

        foreach (string rawPath in directoryOrFileCandidates)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            string expanded = Environment.ExpandEnvironmentVariables(rawPath);
            if (File.Exists(expanded))
            {
                found = true;
                if (launchExePath == null && expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    launchExePath = expanded;
                }
            }
            else if (Directory.Exists(expanded))
            {
                found = true;
            }
        }

        if (!found)
        {
            var displayNames = GetUninstallDisplayNames();
            foreach (string token in uninstallNameTokens)
            {
                if (displayNames.Any(n => n.Contains(token, StringComparison.OrdinalIgnoreCase)))
                {
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            try
            {
                var tokens = processNameTokens as IReadOnlyList<string> ?? processNameTokens.ToList();
                if (tokens.Count > 0)
                {
                    var runningNames = GetRunningProcessNames();
                    foreach (string pname in runningNames)
                    {
                        for (int i = 0; i < tokens.Count; i++)
                        {
                            if (pname.Contains(tokens[i], StringComparison.OrdinalIgnoreCase))
                            {
                                found = true;
                                break;
                            }
                        }
                        if (found) break;
                    }
                }
            }
            catch
            {
                // Best-effort process probe
            }
        }

        return found;
    }

    private static HashSet<string> GetRunningProcessNames()
    {
        DateTime nowUtc = DateTime.UtcNow;
        lock (CacheLock)
        {
            if (_cachedProcessNames != null && (nowUtc - _processCacheTimeUtc) < TimeSpan.FromSeconds(30))
            {
                return _cachedProcessNames;
            }
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap != IntPtr.Zero && snap != new IntPtr(-1))
        {
            try
            {
                var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        if (!string.IsNullOrEmpty(entry.szExeFile))
                        {
                            names.Add(Path.GetFileNameWithoutExtension(entry.szExeFile));
                        }
                    }
                    while (Process32NextW(snap, ref entry));
                }
            }
            finally
            {
                CloseHandle(snap);
            }
        }

        lock (CacheLock)
        {
            _cachedProcessNames = names;
            _processCacheTimeUtc = nowUtc;
            return names;
        }
    }

    private static HashSet<string> GetUninstallDisplayNames()
    {
        DateTime nowUtc = DateTime.UtcNow;
        lock (CacheLock)
        {
            if (_cachedUninstallDisplayNames != null && (nowUtc - _uninstallCacheTimeUtc) < TimeSpan.FromMinutes(2))
            {
                return _cachedUninstallDisplayNames;
            }
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectUninstallNames(Registry.LocalMachine, names);
        CollectUninstallNames(Registry.CurrentUser, names);
        lock (CacheLock)
        {
            _cachedUninstallDisplayNames = names;
            _uninstallCacheTimeUtc = nowUtc;
            return names;
        }
    }

    private static void CollectUninstallNames(RegistryKey hive, HashSet<string> names)
    {
        foreach (string rootPath in UninstallRoots)
        {
            try
            {
                using var root = hive.OpenSubKey(rootPath, writable: false);
                if (root == null) continue;
                foreach (string subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName, writable: false);
                        if (sub?.GetValue("DisplayName") is string dn && !string.IsNullOrWhiteSpace(dn))
                        {
                            names.Add(dn);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}

/// <summary>
/// Detects installed companion apps and Windows system alert sources associated with a specific
/// wireless device, allowing users to silence duplicate Windows toast alerts in one click directly
/// from the Device Detail View or the newly-detected device prompt.
/// </summary>
public sealed class CompanionAlertService
{
    private readonly ICompanionNotificationBackend _backend;

    public CompanionAlertService(ICompanionNotificationBackend? backend = null)
    {
        _backend = backend ?? new WindowsCompanionNotificationBackend();
    }

    public IReadOnlyList<CompanionAppAlertSource> DetectForDevice(DeviceInfo device)
    {
        if (device.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase))
        {
            return BuildPreviewSources(device);
        }

        var results = new List<CompanionAppAlertSource>();
        var existingAppIds = _backend.GetExistingNotificationAppIds();

        string brand = (device.Brand ?? string.Empty).Trim();
        string name = (device.Name ?? string.Empty).Trim();

        bool isLogitech = brand.Contains("Logitech", StringComparison.OrdinalIgnoreCase)
            || device.ConnectionType is ConnectionType.LogiBolt or ConnectionType.LogiUnifying
            || (device.ConnectionLabel ?? string.Empty).Contains("Lightspeed", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MX Master", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Logi ", StringComparison.OrdinalIgnoreCase);

        bool isRazer = brand.Contains("Razer", StringComparison.OrdinalIgnoreCase)
            || device.ConnectionType == ConnectionType.RazerHyperPolling
            || name.Contains("DeathAdder", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Viper", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Basilisk", StringComparison.OrdinalIgnoreCase);

        bool isKeychron = brand.Contains("Keychron", StringComparison.OrdinalIgnoreCase)
            || device.ConnectionType == ConnectionType.KeychronUltraLink
            || name.Contains("Keychron", StringComparison.OrdinalIgnoreCase);

        bool isApple = brand.Contains("Apple", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Magic ", StringComparison.OrdinalIgnoreCase);

        bool isCorsair = brand.Contains("Corsair", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Corsair", StringComparison.OrdinalIgnoreCase);

        bool isSteelSeries = brand.Contains("SteelSeries", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SteelSeries", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arctis", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Aerox", StringComparison.OrdinalIgnoreCase);

        if (isLogitech)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:logi_options_plus",
                displayName: "Logi Options+",
                description: "Sends Windows low-battery & charging notifications for Logi Bolt and Bluetooth mice/keyboards.",
                inAppGuidance: "For Logi Options+ custom on-screen overlays, also toggle off Notifications inside Logi Options+ → Settings.",
                canonicalAppIds: new[] { "Logi.OptionsPlus.App" },
                dynamicAppIdTokens: new[] { "Logi.OptionsPlus", "LogiOptionsPlus" },
                pathCandidates: new[]
                {
                    @"%ProgramFiles%\LogiOptionsPlus\logioptionsplus.exe",
                    @"%ProgramFiles%\LogiOptionsPlus",
                    @"%LocalAppData%\LogiOptionsPlus"
                },
                uninstallTokens: new[] { "Logi Options+" },
                processTokens: new[] { "logioptionsplus" });

            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:logi_ghub",
                displayName: "Logitech G HUB",
                description: "Sends battery level and charging popups for Logitech Lightspeed gaming gear.",
                inAppGuidance: "Inside G HUB, open Settings → Notifications to also turn off in-app battery alerts.",
                canonicalAppIds: new[] { "Logitech.GHUB", "LGHUB" },
                dynamicAppIdTokens: new[] { "LGHUB", "Logitech.G" },
                pathCandidates: new[]
                {
                    @"%ProgramFiles%\LGHUB\lghub.exe",
                    @"%ProgramFiles%\LGHUB"
                },
                uninstallTokens: new[] { "Logitech G HUB" },
                processTokens: new[] { "lghub" });
        }

        if (isRazer)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:razer_synapse",
                displayName: "Razer Synapse",
                description: "Shows low-battery, charging, and dongle notifications for Razer wireless peripherals.",
                inAppGuidance: "Inside Razer Synapse, open Settings → Notifications to disable any in-app overlay alerts.",
                canonicalAppIds: new[] { "Razer.Synapse", "Razer.Synapse3", "Razer.Synapse4", "Razer.RazerCentral" },
                dynamicAppIdTokens: new[] { "Razer", "Synapse" },
                pathCandidates: new[]
                {
                    @"%ProgramFiles%\Razer\RazerAppEngine\RazerAppEngine.exe",
                    @"%ProgramFiles(x86)%\Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe",
                    @"%ProgramFiles%\Razer",
                    @"%ProgramFiles(x86)%\Razer"
                },
                uninstallTokens: new[] { "Razer Synapse", "Razer Central" },
                processTokens: new[] { "RazerAppEngine", "Razer Synapse", "RazerCentral" });
        }

        if (isKeychron)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:keychron_launcher",
                displayName: "Keychron Launcher",
                description: "Keychron companion web/desktop app that can post browser or system notifications.",
                inAppGuidance: "Mutes Windows notifications from the installed Keychron Launcher app.",
                canonicalAppIds: new[] { "Chrome._crx_cbfedpnlilkokpfoibmlbghlhg" },
                dynamicAppIdTokens: new[] { "Keychron", "cbfedpnlilkokpfoibmlbghlhg" },
                pathCandidates: new[]
                {
                    @"%LocalAppData%\Programs\Keychron Launcher"
                },
                uninstallTokens: new[] { "Keychron Launcher" },
                processTokens: new[] { "keychron" });
        }

        if (isApple)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:magicpods",
                displayName: "MagicPods",
                description: "Third-party AirPods companion app that displays battery popups and tray alerts.",
                inAppGuidance: "You can also disable MagicPods' own popup animation inside MagicPods settings.",
                canonicalAppIds: new[] { "MagicPods" },
                dynamicAppIdTokens: new[] { "MagicPods", "AirPodsDesktop" },
                pathCandidates: Array.Empty<string>(),
                uninstallTokens: new[] { "MagicPods", "AirPodsDesktop" },
                processTokens: new[] { "MagicPods", "AirPodsDesktop" });
        }

        if (isCorsair)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:corsair_icue",
                displayName: "Corsair iCUE",
                description: "Sends low-battery and charging status toasts for Corsair Slipstream wireless gear.",
                inAppGuidance: "Inside iCUE, open Settings → Notifications to disable in-app battery notices.",
                canonicalAppIds: new[] { "Corsair.iCUE" },
                dynamicAppIdTokens: new[] { "Corsair", "iCUE" },
                pathCandidates: new[]
                {
                    @"%ProgramFiles%\Corsair\Corsair iCUE5 Software\iCUE.exe",
                    @"%ProgramFiles%\Corsair\Corsair iCUE4 Software\iCUE.exe",
                    @"%ProgramFiles%\Corsair"
                },
                uninstallTokens: new[] { "CORSAIR iCUE" },
                processTokens: new[] { "iCUE" });
        }

        if (isSteelSeries)
        {
            TryAddVendorSource(
                results,
                existingAppIds,
                id: "companion:steelseries_gg",
                displayName: "SteelSeries GG",
                description: "Displays low-battery notifications for SteelSeries headsets and mice.",
                inAppGuidance: "Inside SteelSeries GG, open Settings → Engine to turn off any custom battery alerts.",
                canonicalAppIds: new[] { "SteelSeries.GG" },
                dynamicAppIdTokens: new[] { "SteelSeries" },
                pathCandidates: new[]
                {
                    @"%ProgramFiles%\SteelSeries\GG\SteelSeriesGG.exe",
                    @"%ProgramFiles%\SteelSeries\GG"
                },
                uninstallTokens: new[] { "SteelSeries GG" },
                processTokens: new[] { "SteelSeriesGG" });
        }

        // For any Bluetooth device, offer 1-click silencing of Windows' built-in Bluetooth toast notifications
        if (device.ConnectionType == ConnectionType.Bluetooth)
        {
            var btAppIds = MergeAppIds(
                new[] { "Windows.SystemToast.BthQuickPair" },
                existingAppIds,
                new[] { "Bluetooth", "BthQuickPair" });

            results.Add(new CompanionAppAlertSource
            {
                Id = "companion:windows_bluetooth",
                DisplayName = "Windows Bluetooth Alerts",
                CategoryLabel = "Windows System",
                Description = "Built-in Windows Bluetooth connection and low-battery toast notifications.",
                InAppGuidance = "Mutes Windows Bluetooth toast banners while keeping Bluetooth pairing & Audio fully functional.",
                NotificationAppIds = btAppIds,
                IsMuted = _backend.IsAppMuted(btAppIds)
            });
        }

        return results;
    }

    public bool SetSourceMuted(CompanionAppAlertSource source, bool muted, out string? errorMessage)
    {
        if (source.IsPreviewSimulated)
        {
            source.IsMuted = muted;
            source.StatusMessage = muted
                ? "Preview: alerts silenced (no Windows settings modified in Preview Mode)"
                : "Preview: companion alerts active";
            errorMessage = null;
            return true;
        }

        bool ok = _backend.SetAppMuted(source.NotificationAppIds, muted, out errorMessage);
        if (ok)
        {
            source.IsMuted = muted;
            source.StatusMessage = muted
                ? "Windows notifications silenced — only Show All Batteries will alert"
                : "Windows notifications re-enabled";
        }
        else
        {
            source.StatusMessage = $"Could not update Windows notifications: {errorMessage}";
        }
        return ok;
    }

    public static void OpenWindowsNotificationSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true });
        }
        catch
        {
            // Best-effort shell open
        }
    }

    public static void LaunchCompanionApp(CompanionAppAlertSource source)
    {
        if (string.IsNullOrWhiteSpace(source.LaunchExecutablePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(source.LaunchExecutablePath) { UseShellExecute = true });
        }
        catch
        {
            // Best-effort app launch
        }
    }

    private void TryAddVendorSource(
        List<CompanionAppAlertSource> results,
        IReadOnlyList<string> existingAppIds,
        string id,
        string displayName,
        string description,
        string inAppGuidance,
        string[] canonicalAppIds,
        string[] dynamicAppIdTokens,
        string[] pathCandidates,
        string[] uninstallTokens,
        string[] processTokens)
    {
        bool installed = _backend.IsInstalled(pathCandidates, uninstallTokens, processTokens, out string? launchExe);
        var matchedDynamic = existingAppIds
            .Where(a => dynamicAppIdTokens.Any(t => a.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (!installed && matchedDynamic.Count == 0)
            return;

        var appIds = MergeAppIds(canonicalAppIds, existingAppIds, dynamicAppIdTokens);
        results.Add(new CompanionAppAlertSource
        {
            Id = id,
            DisplayName = displayName,
            CategoryLabel = "Companion App",
            Description = description,
            InAppGuidance = inAppGuidance,
            NotificationAppIds = appIds,
            LaunchExecutablePath = launchExe,
            IsMuted = _backend.IsAppMuted(appIds)
        });
    }

    private static List<string> MergeAppIds(string[] canonicalIds, IReadOnlyList<string> existingAppIds, string[] tokens)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in canonicalIds)
        {
            if (!string.IsNullOrWhiteSpace(id)) set.Add(id);
        }
        foreach (var existing in existingAppIds)
        {
            if (tokens.Any(t => existing.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                set.Add(existing);
            }
        }
        return set.ToList();
    }

    private static IReadOnlyList<CompanionAppAlertSource> BuildPreviewSources(DeviceInfo device)
    {
        var list = new List<CompanionAppAlertSource>();
        if (device.Brand.Contains("Logitech", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(new CompanionAppAlertSource
            {
                Id = "preview:logi_options_plus",
                DisplayName = "Logi Options+",
                CategoryLabel = "Companion App",
                Description = "Sends Windows low-battery & charging notifications for Logi Bolt and Bluetooth mice/keyboards.",
                InAppGuidance = "For Logi Options+ custom on-screen overlays, also toggle off Notifications inside Logi Options+ → Settings.",
                NotificationAppIds = new[] { "Logi.OptionsPlus.App" },
                IsMuted = false,
                IsPreviewSimulated = true
            });
        }
        else if (device.Brand.Contains("Razer", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(new CompanionAppAlertSource
            {
                Id = "preview:razer_synapse",
                DisplayName = "Razer Synapse",
                CategoryLabel = "Companion App",
                Description = "Shows low-battery, charging, and dongle notifications for Razer wireless peripherals.",
                InAppGuidance = "Inside Razer Synapse, open Settings → Notifications to disable any in-app overlay alerts.",
                NotificationAppIds = new[] { "Razer.Synapse" },
                IsMuted = false,
                IsPreviewSimulated = true
            });
        }
        else if (device.Brand.Contains("Keychron", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(new CompanionAppAlertSource
            {
                Id = "preview:keychron_launcher",
                DisplayName = "Keychron Launcher",
                CategoryLabel = "Companion App",
                Description = "Keychron companion web/desktop app that can post browser or system notifications.",
                InAppGuidance = "Mutes Windows notifications from the installed Keychron Launcher app.",
                NotificationAppIds = new[] { "Keychron.Launcher" },
                IsMuted = true,
                IsPreviewSimulated = true
            });
        }

        if (device.ConnectionType == ConnectionType.Bluetooth)
        {
            list.Add(new CompanionAppAlertSource
            {
                Id = "preview:windows_bluetooth",
                DisplayName = "Windows Bluetooth Alerts",
                CategoryLabel = "Windows System",
                Description = "Built-in Windows Bluetooth connection and low-battery toast notifications.",
                InAppGuidance = "Mutes Windows Bluetooth toast banners while keeping Bluetooth pairing & Audio fully functional.",
                NotificationAppIds = new[] { "Windows.SystemToast.BthQuickPair" },
                IsMuted = false,
                IsPreviewSimulated = true
            });
        }

        return list;
    }
}
