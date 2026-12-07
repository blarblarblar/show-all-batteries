using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Locked-in studio artwork perspective standard across Show All Batteries:
/// <list type="bullet">
/// <item><see cref="Standard"/> — Straight-on / top-down view when the device is in use on the dashboard.</item>
/// <item><see cref="Charging"/> — Three-quarter perspective when the device is charging (on both the dashboard and device detail view).</item>
/// <item><see cref="Detail"/> — Three-quarter hero perspective when viewing a device's detail page while not charging (falls back to <see cref="Charging"/> for devices that share one 3/4 asset).</item>
/// </list>
/// </summary>
public enum DeviceArtworkPose
{
    Standard = 0,
    Charging = 1,
    Detail = 2
}

public static class DeviceIconResolver
{
    private static readonly Lazy<LogiOptionsCatalog> LogiCatalog = new(LogiOptionsCatalog.Load);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string IconKey, DeviceArtworkPose Pose), string?> ImageUriCache = new();
    private static volatile bool _webpUnsupported;

    public static bool IsWebpUnsupported => _webpUnsupported;

    public static void MarkWebpUnsupported()
    {
        if (_webpUnsupported) return;
        _webpUnsupported = true;
        ImageUriCache.Clear();
    }

    public static string ResolveIconKey(
        string name,
        string brand,
        DeviceCategory category,
        ushort? logiPid = null,
        byte? logiExtModel = null,
        string? deviceIdOrMac = null,
        string? explicitIconKey = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitIconKey)
            && !explicitIconKey.StartsWith("generic", StringComparison.OrdinalIgnoreCase))
        {
            return explicitIconKey;
        }

        string n = name.ToLowerInvariant();
        bool isLogitech = brand.Equals("Logitech", StringComparison.OrdinalIgnoreCase)
                          || logiPid.HasValue
                          || n.Contains("mx master")
                          || n.Contains("mx anywhere")
                          || n.Contains("mx keys")
                          || n.Contains("mx vertical")
                          || n.Contains("mx ergo")
                          || n.Contains("mx mechanical")
                          || n.Contains("logi");

        if (isLogitech)
        {
            string fallback = ResolveBundledLogitechFallback(n);
            var match = LogiCatalog.Value.Resolve(name, logiPid, logiExtModel, deviceIdOrMac);
            if (match != null)
            {
                string extPart = match.ExtendedModel.HasValue ? match.ExtendedModel.Value.ToString() : string.Empty;
                return $"logi:{match.Depot}:{extPart}|{fallback}";
            }
            if (!string.IsNullOrEmpty(fallback))
                return fallback;
        }

        if (n.Contains("deathadder")) return "deathadder_v4_pro";
        if (n.Contains("keychron") || n.Contains("q11")) return "keychron_q11_ultra";
        if (n.Contains("airpods max")) return "airpods_max:silver";
        if (n.Contains("airpods pro")) return "airpods_pro_3";

        return category switch
        {
            DeviceCategory.Mouse => "generic_mouse",
            DeviceCategory.Keyboard => "generic_keyboard",
            DeviceCategory.Headphones => "generic_headphones",
            DeviceCategory.Gamepad => "generic_gamepad",
            _ => "generic_wireless"
        };
    }

    /// <summary>
    /// Extracts a Logitech (PID, ExtendedModel) identity from C:\ProgramData\LogiOptionsPlus\devio_cache if available.
    /// </summary>
    public static (ushort? Pid, byte? ExtendedModel) LookupLogiCachedIdentity(string deviceName, ushort? pid, string? deviceIdOrMac) =>
        LogiCatalog.Value.LookupCachedIdentity(deviceName, pid, deviceIdOrMac);

    public static string? GetImagePackUri(string iconKey) => GetImageSourceUri(iconKey, DeviceArtworkPose.Standard);

    /// <summary>
    /// Resolves the image URI or local filesystem path for a device icon.
    /// Uses the three-quarter charging view when <paramref name="isCharging"/> is true, and the straight-on / top-down view otherwise.
    /// For Logitech devices, prefers official assets directly from C:\ProgramData\LogiOptionsPlus
    /// and falls back cleanly to embedded PNG resources.
    /// </summary>
    public static string? GetImageSourceUri(string iconKey, bool isCharging) =>
        GetImageSourceUri(iconKey, isCharging ? DeviceArtworkPose.Charging : DeviceArtworkPose.Standard);

    /// <summary>
    /// Resolves the image URI or local filesystem path for a device icon in the requested
    /// <see cref="DeviceArtworkPose"/> (Standard top-down/straight-on, Charging 3/4, or Detail 3/4 hero).
    /// </summary>
    public static string? GetImageSourceUri(string iconKey, DeviceArtworkPose pose)
    {
        if (string.IsNullOrWhiteSpace(iconKey)) return null;

        return ImageUriCache.GetOrAdd((iconKey, pose), static key => ResolveImageSourceUriCore(key.IconKey, key.Pose));
    }

    private static string? ResolveImageSourceUriCore(string iconKey, DeviceArtworkPose pose)
    {
        bool useThreeQuarter = pose != DeviceArtworkPose.Standard;

        if (iconKey.StartsWith("logi:", StringComparison.OrdinalIgnoreCase))
        {
            string payload = iconKey[5..];
            string fallbackKey = string.Empty;
            int pipeIdx = payload.IndexOf('|');
            if (pipeIdx >= 0)
            {
                fallbackKey = payload[(pipeIdx + 1)..];
                payload = payload[..pipeIdx];
            }

            string depot = payload;
            int? ext = null;
            int colonIdx = payload.IndexOf(':');
            if (colonIdx >= 0)
            {
                depot = payload[..colonIdx];
                if (int.TryParse(payload[(colonIdx + 1)..], out int parsedExt))
                    ext = parsedExt;
            }

            string? localPath = LogiCatalog.Value.FindImageFile(depot, ext, isCharging: useThreeQuarter);
            if (localPath != null)
                return ResolveLocalAssetPath(localPath);

            // If 3/4 image isn't present in LogiOptionsPlus for this depot,
            // try bundled 3/4 fallback first, then fall back to LogiOptionsPlus top-down.
            if (useThreeQuarter)
            {
                string? bundled3Q = ResolveBundledPackUriWithFallback(fallbackKey, pose, allowStandardFallback: false);
                if (bundled3Q != null) return bundled3Q;

                string? localTopDown = LogiCatalog.Value.FindImageFile(depot, ext, isCharging: false);
                if (localTopDown != null) return ResolveLocalAssetPath(localTopDown);
            }

            return ResolveBundledPackUriWithFallback(fallbackKey, pose, allowStandardFallback: true);
        }

        // Apple AirPods Max color-variant keys (e.g. "airpods_max:space_gray", "airpods_max:sky_blue", "airpods_max:midnight")
        if (iconKey.StartsWith("airpods_max:", StringComparison.OrdinalIgnoreCase))
        {
            string colorway = iconKey["airpods_max:".Length..].Trim();
            string? colorPng = DeviceArtworkCache.EnsureAirPodsMaxColorPng(colorway, isCharging: useThreeQuarter);
            if (!string.IsNullOrEmpty(colorPng))
                return colorPng;

            return ResolveBundledPackUriWithFallback("airpods_max", pose, allowStandardFallback: true);
        }

        // Bundled keys: if it's a known MX Master key (e.g. from Preview Mode), prefer live LogiOptionsPlus assets too!
        string? logiPreviewPath = TryResolveBundledKeyFromLogiOptions(iconKey, isCharging: useThreeQuarter);
        if (logiPreviewPath != null)
            return ResolveLocalAssetPath(logiPreviewPath);

        return ResolveBundledPackUriWithFallback(iconKey, pose, allowStandardFallback: true);
    }

    private static string ResolveLocalAssetPath(string localPath)
    {
        if (localPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            // Fast path: reuse an already-transcoded local PNG immediately (avoids WIC WebP exceptions on cold launch)
            string? existingPng = DeviceArtworkCache.TryGetExistingCachedPng(localPath);
            if (!string.IsNullOrEmpty(existingPng))
                return existingPng;
        }
        return localPath;
    }

    public static string? GetBundledFallbackUri(string iconKey, bool isCharging) =>
        GetBundledFallbackUri(iconKey, isCharging ? DeviceArtworkPose.Charging : DeviceArtworkPose.Standard);

    public static string? GetBundledFallbackUri(string iconKey, DeviceArtworkPose pose)
    {
        if (string.IsNullOrWhiteSpace(iconKey)) return null;

        string key = iconKey;
        if (key.StartsWith("logi:", StringComparison.OrdinalIgnoreCase))
        {
            int pipeIdx = key.IndexOf('|');
            key = pipeIdx >= 0 ? key[(pipeIdx + 1)..] : string.Empty;
        }
        else if (key.StartsWith("airpods_max:", StringComparison.OrdinalIgnoreCase))
        {
            key = "airpods_max";
        }

        return ResolveBundledPackUriWithFallback(key, pose, allowStandardFallback: true);
    }

    private static string? ResolveBundledPackUriWithFallback(string iconKey, DeviceArtworkPose pose, bool allowStandardFallback)
    {
        if (string.IsNullOrEmpty(iconKey)) return null;

        if (pose == DeviceArtworkPose.Detail)
        {
            return GetBundledPackUri(iconKey, DeviceArtworkPose.Detail)
                   ?? GetBundledPackUri(iconKey, DeviceArtworkPose.Charging)
                   ?? (allowStandardFallback ? GetBundledPackUri(iconKey, DeviceArtworkPose.Standard) : null);
        }

        if (pose == DeviceArtworkPose.Charging)
        {
            return GetBundledPackUri(iconKey, DeviceArtworkPose.Charging)
                   ?? (allowStandardFallback ? GetBundledPackUri(iconKey, DeviceArtworkPose.Standard) : null);
        }

        return GetBundledPackUri(iconKey, DeviceArtworkPose.Standard);
    }

    private static string? TryResolveBundledKeyFromLogiOptions(string iconKey, bool isCharging) => iconKey switch
    {
        "mx_master_4" => LogiCatalog.Value.FindImageFile("2334eaeb-eeeb-4249-abfd-67002f421230", 2, isCharging),
        "mx_master_3" => LogiCatalog.Value.FindImageFile("mx_master_3", 2, isCharging),
        "mx_master_3_mac" => LogiCatalog.Value.FindImageFile("mx_master_3", 3, isCharging),
        _ => null
    };

    private static string ResolveBundledLogitechFallback(string lowerName)
    {
        if (lowerName.Contains("mx master 4")) return "mx_master_4";
        if (lowerName.Contains("mx master 3") && lowerName.Contains("mac")) return "mx_master_3_mac";
        if (lowerName.Contains("mx master 3")) return "mx_master_3";
        if (lowerName.Contains("mx master")) return "mx_master_4";
        return string.Empty;
    }

    private static string? GetBundledPackUri(string iconKey, DeviceArtworkPose pose)
    {
        if (string.IsNullOrEmpty(iconKey)) return null;

        if (pose == DeviceArtworkPose.Detail)
        {
            return iconKey switch
            {
                "airpods_pro_3" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_pro_3_detail.png",
                _ => null
            };
        }

        if (pose == DeviceArtworkPose.Charging)
        {
            return iconKey switch
            {
                "mx_master_4" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_4_charging.png",
                "mx_master_3" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_3_charging.png",
                "mx_master_3_mac" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_3_mac_charging.png",
                "deathadder_v4_pro" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/deathadder_v4_pro_charging.png",
                "keychron_q11_ultra" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/keychron_q11_ultra_charging.png",
                "airpods_max" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_max_charging.png",
                "airpods_pro_3" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_pro_3_charging.png",
                _ => null
            };
        }

        return iconKey switch
        {
            "mx_master_4" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_4.png",
            "mx_master_3" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_3.png",
            "mx_master_3_mac" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/mx_master_3_mac.png",
            "deathadder_v4_pro" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/deathadder_v4_pro.png",
            "keychron_q11_ultra" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/keychron_q11_ultra.png",
            "airpods_max" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_max.png",
            "airpods_pro_3" => "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_pro_3.png",
            _ => null
        };
    }

    /// <summary>
    /// Reads Logitech Options+ local metadata (C:\ProgramData\LogiOptionsPlus) and cached device info
    /// (%LOCALAPPDATA%\LogiOptionsPlus\devio_cache) to resolve exact model &amp; color variant icons
    /// (front_* top-down and side_* three-quarter views).
    /// </summary>
    private sealed class LogiOptionsCatalog
    {
        private const string ProgramDataRoot = @"C:\ProgramData\LogiOptionsPlus";

        internal sealed record ResolvedDevice(string Depot, int? ExtendedModel);

        private sealed class DeviceEntry
        {
            public required string Depot { get; init; }
            public string DisplayName { get; init; } = string.Empty;
            public string ExtendedDisplayName { get; init; } = string.Empty;
            public string? DefaultThumbnail { get; init; }
            public Dictionary<int, string> DerivativeThumbnails { get; } = new();
            public Dictionary<string, int> DerivativeNameToExt { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed record CachedIdentity(ushort Pid, byte? ExtendedModel, string? FirmwareName);

        private readonly string? _depotBaseDir;
        private readonly Dictionary<ushort, DeviceEntry> _byPid = new();
        private readonly List<DeviceEntry> _allEntries = new();
        private readonly Dictionary<string, DeviceEntry> _byDepot = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CachedIdentity> _cacheByMac = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CachedIdentity> _cacheByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ushort, CachedIdentity> _cacheByPid = new();

        private LogiOptionsCatalog(string? depotBaseDir)
        {
            _depotBaseDir = depotBaseDir;
        }

        public static LogiOptionsCatalog Load()
        {
            string? depotBase = FindActiveDepotDirectory();
            var catalog = new LogiOptionsCatalog(depotBase);
            catalog.LoadDevicesJson();
            catalog.LoadDevioCache();
            return catalog;
        }

        public (ushort? Pid, byte? ExtendedModel) LookupCachedIdentity(string deviceName, ushort? pid, string? deviceIdOrMac)
        {
            byte? extModel = null;
            string? mac = ExtractMacHex(deviceIdOrMac);
            if (mac != null && _cacheByMac.TryGetValue(mac, out var macHit))
            {
                pid ??= macHit.Pid;
                extModel ??= macHit.ExtendedModel;
            }

            if (!pid.HasValue || !extModel.HasValue)
            {
                string normName = NormalizeName(deviceName);
                if (_cacheByName.TryGetValue(normName, out var nameHit))
                {
                    pid ??= nameHit.Pid;
                    extModel ??= nameHit.ExtendedModel;
                }
                else if (pid.HasValue && _cacheByPid.TryGetValue(pid.Value, out var pidHit))
                {
                    extModel ??= pidHit.ExtendedModel;
                }
            }

            return (pid, extModel);
        }

        public ResolvedDevice? Resolve(string deviceName, ushort? pid, byte? extModel, string? deviceIdOrMac)
        {
            // 1. Enrich missing PID or extendedModel from LogiOptionsPlus devio_cache (especially for BLE devices)
            var (cachedPid, cachedExt) = LookupCachedIdentity(deviceName, pid, deviceIdOrMac);
            pid ??= cachedPid;
            extModel ??= cachedExt;

            // 2. Look up device entry by PID first
            if (pid.HasValue && _byPid.TryGetValue(pid.Value, out var byPidEntry))
            {
                int? resolvedExt = extModel ?? MatchDerivativeExtByName(byPidEntry, deviceName);
                return new ResolvedDevice(byPidEntry.Depot, resolvedExt);
            }

            // 3. Fallback: match by device name against devices.json display names & derivative names
            string targetNorm = NormalizeName(deviceName);
            DeviceEntry? bestEntry = null;
            int? bestExt = extModel;
            int bestScore = 0;

            foreach (var entry in _allEntries)
            {
                foreach (var kv in entry.DerivativeNameToExt)
                {
                    int score = ScoreNameMatch(targetNorm, NormalizeName(kv.Key));
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestEntry = entry;
                        bestExt = extModel ?? kv.Value;
                    }
                }

                int s1 = ScoreNameMatch(targetNorm, NormalizeName(entry.DisplayName));
                int s2 = ScoreNameMatch(targetNorm, NormalizeName(entry.ExtendedDisplayName));
                int s = Math.Max(s1, s2);
                if (s > bestScore)
                {
                    bestScore = s;
                    bestEntry = entry;
                    bestExt = extModel ?? MatchDerivativeExtByName(entry, deviceName);
                }
            }

            if (bestEntry != null && bestScore >= 60)
            {
                return new ResolvedDevice(bestEntry.Depot, bestExt);
            }

            return null;
        }

        public string? FindImageFile(string depot, int? ext, bool isCharging)
        {
            if (string.IsNullOrEmpty(_depotBaseDir) || string.IsNullOrEmpty(depot))
                return null;

            string deviceDir = Path.Combine(_depotBaseDir, depot);
            string prefix = isCharging ? "side" : "front";

            if (Directory.Exists(deviceDir))
            {
                if (ext.HasValue && ext.Value > 0)
                {
                    string? extFile = FirstExisting(
                        Path.Combine(deviceDir, $"{prefix}_ext_{ext.Value}.png"),
                        Path.Combine(deviceDir, $"{prefix}_ext_{ext.Value}.webp"));
                    if (extFile != null) return extFile;
                }

                string? coreFile = FirstExisting(
                    Path.Combine(deviceDir, $"{prefix}_core.png"),
                    Path.Combine(deviceDir, $"{prefix}.png"),
                    Path.Combine(deviceDir, $"{prefix}_core.webp"),
                    Path.Combine(deviceDir, $"{prefix}.webp"));
                if (coreFile != null) return coreFile;
            }

            // For top-down view, fall back to LogiOptionsPlus thumbnails folder (400+ Logitech models)
            if (!isCharging && _byDepot.TryGetValue(depot, out var entry))
            {
                string thumbDir = Path.Combine(_depotBaseDir, "logioptionsplus", "thumbnails");
                if (ext.HasValue && entry.DerivativeThumbnails.TryGetValue(ext.Value, out var derivThumb))
                {
                    string p = Path.Combine(thumbDir, derivThumb);
                    if (File.Exists(p)) return p;
                }
                if (!string.IsNullOrEmpty(entry.DefaultThumbnail))
                {
                    string p = Path.Combine(thumbDir, entry.DefaultThumbnail);
                    if (File.Exists(p)) return p;
                }
            }

            return null;
        }

        private static string? FindActiveDepotDirectory()
        {
            try
            {
                string currentJson = Path.Combine(ProgramDataRoot, "current.json");
                if (File.Exists(currentJson))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(currentJson));
                    if (doc.RootElement.TryGetProperty("buildId", out var buildProp))
                    {
                        string? buildId = buildProp.GetString();
                        if (!string.IsNullOrWhiteSpace(buildId))
                        {
                            string candidate = Path.Combine(ProgramDataRoot, "depots", buildId);
                            if (Directory.Exists(candidate)) return candidate;
                        }
                    }
                }

                string depotsRoot = Path.Combine(ProgramDataRoot, "depots");
                if (Directory.Exists(depotsRoot))
                {
                    return Directory.GetDirectories(depotsRoot)
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                }
            }
            catch
            {
                // Ignore if LogiOptionsPlus is not installed or inaccessible
            }
            return null;
        }

        private void LoadDevicesJson()
        {
            try
            {
                string devicesPath = Path.Combine(ProgramDataRoot, "devices.json");
                if (!File.Exists(devicesPath)) return;

                using var doc = JsonDocument.Parse(File.ReadAllText(devicesPath));
                if (!doc.RootElement.TryGetProperty("devices", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return;

                foreach (var dev in arr.EnumerateArray())
                {
                    string? depot = dev.TryGetProperty("depot", out var dp) ? dp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(depot)) continue;

                    string displayName = dev.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? string.Empty : string.Empty;
                    string extDisplayName = dev.TryGetProperty("extendedDisplayName", out var edn) ? edn.GetString() ?? string.Empty : string.Empty;
                    string? thumb = ExtractThumbnailFilename(dev.TryGetProperty("thumbnail", out var th) ? th.GetString() : null);

                    var entry = new DeviceEntry
                    {
                        Depot = depot,
                        DisplayName = displayName,
                        ExtendedDisplayName = extDisplayName,
                        DefaultThumbnail = thumb
                    };

                    if (dev.TryGetProperty("modes", out var modes) && modes.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var mode in modes.EnumerateArray())
                        {
                            if (!mode.TryGetProperty("interfaces", out var ifaces) || ifaces.ValueKind != JsonValueKind.Array)
                                continue;

                            foreach (var iface in ifaces.EnumerateArray())
                            {
                                if (iface.TryGetProperty("id", out var idProp))
                                {
                                    if (TryParseLogiPid(idProp.GetString(), out ushort parsedPid))
                                        _byPid.TryAdd(parsedPid, entry);
                                }

                                if (iface.TryGetProperty("derivatives", out var derivs) && derivs.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var d in derivs.EnumerateArray())
                                    {
                                        if (!d.TryGetProperty("extendedModel", out var emProp) || !emProp.TryGetInt32(out int extId))
                                            continue;

                                        string? dThumb = ExtractThumbnailFilename(d.TryGetProperty("thumbnail", out var dth) ? dth.GetString() : null);
                                        if (!string.IsNullOrEmpty(dThumb))
                                            entry.DerivativeThumbnails.TryAdd(extId, dThumb);

                                        string? dName = d.TryGetProperty("displayName", out var ddn) ? ddn.GetString() : null;
                                        if (!string.IsNullOrWhiteSpace(dName))
                                            entry.DerivativeNameToExt.TryAdd(dName, extId);
                                    }
                                }
                            }
                        }
                    }

                    _allEntries.Add(entry);
                    _byDepot.TryAdd(depot, entry);
                }
            }
            catch
            {
                // Ignore parse failures
            }
        }

        private void LoadDevioCache()
        {
            try
            {
                string cacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LogiOptionsPlus",
                    "devio_cache");
                if (!Directory.Exists(cacheDir)) return;

                foreach (string xmlFile in Directory.EnumerateFiles(cacheDir, "*.xml"))
                {
                    string fileName = Path.GetFileNameWithoutExtension(xmlFile);
                    int underscore = fileName.IndexOf('_');
                    if (underscore != 4) continue;
                    if (!ushort.TryParse(fileName[..4], System.Globalization.NumberStyles.HexNumber, null, out ushort filePid))
                        continue;

                    try
                    {
                        var xdoc = XDocument.Load(xmlFile);
                        var root = xdoc.Root;
                        if (root == null || root.Name != "cache") continue;

                        string? pathAttr = root.Attribute("path")?.Value;
                        string? mac = ExtractMacHex(pathAttr);

                        byte? extModel = null;
                        ushort parsedPid = filePid;
                        byte? devInfoFeatIdx = null;
                        byte? devNameFeatIdx = null;
                        var nameChunks = new SortedDictionary<int, string>();

                        foreach (var cmdEl in root.Elements("command"))
                        {
                            string? cmdHex = cmdEl.Attribute("cmd")?.Value;
                            string? rspHex = cmdEl.Attribute("rsp")?.Value;
                            if (string.IsNullOrEmpty(cmdHex) || string.IsNullOrEmpty(rspHex)) continue;

                            byte[]? cmd = ParseHex(cmdHex);
                            byte[]? rsp = ParseHex(rspHex);
                            if (cmd == null || rsp == null || cmd.Length < 4 || rsp.Length < 5) continue;

                            // Root GetFeature (feature 0x00, func 0x0)
                            if (cmd[2] == 0x00 && (cmd[3] & 0xF0) == 0x00 && cmd.Length >= 6)
                            {
                                ushort featId = (ushort)((cmd[4] << 8) | cmd[5]);
                                if (featId == 0x0003 && rsp[4] > 0) devInfoFeatIdx = rsp[4];
                                else if (featId == 0x0005 && rsp[4] > 0) devNameFeatIdx = rsp[4];
                            }
                            // Feature 0x0003 DeviceInfo func 0 -> bytes 11..12 = modelId (PID), byte 17 = extendedModelId
                            else if (devInfoFeatIdx.HasValue && cmd[2] == devInfoFeatIdx.Value && (cmd[3] & 0xF0) == 0x00 && rsp.Length >= 18)
                            {
                                ushort hwPid = (ushort)((rsp[11] << 8) | rsp[12]);
                                if (hwPid != 0) parsedPid = hwPid;
                                extModel = rsp[17];
                            }
                            // Feature 0x0005 DeviceName func 1 -> ASCII name chunks
                            else if (devNameFeatIdx.HasValue && cmd[2] == devNameFeatIdx.Value && (cmd[3] & 0xF0) == 0x10 && cmd.Length >= 5 && rsp.Length >= 20)
                            {
                                int offset = cmd[4];
                                nameChunks[offset] = Encoding.ASCII.GetString(rsp, 4, 16);
                            }
                        }

                        string? fwName = null;
                        if (nameChunks.Count > 0)
                        {
                            fwName = string.Concat(nameChunks.Values).Trim('\0', ' ');
                            if (string.IsNullOrWhiteSpace(fwName)) fwName = null;
                        }

                        var identity = new CachedIdentity(parsedPid, extModel, fwName);
                        if (mac != null)
                            _cacheByMac[mac] = identity;
                        if (fwName != null)
                            _cacheByName[NormalizeName(fwName)] = identity;
                        _cacheByPid[parsedPid] = identity;
                    }
                    catch
                    {
                        // Ignore malformed individual cache file
                    }
                }
            }
            catch
            {
                // Ignore devio_cache failure
            }
        }

        private static int? MatchDerivativeExtByName(DeviceEntry entry, string deviceName)
        {
            string lower = deviceName.ToLowerInvariant();
            if (lower.Contains("mac"))
            {
                foreach (var kv in entry.DerivativeNameToExt)
                {
                    if (kv.Key.Contains("mac", StringComparison.OrdinalIgnoreCase))
                        return kv.Value;
                }
            }
            return null;
        }

        private static int ScoreNameMatch(string deviceNorm, string candidateNorm)
        {
            if (string.IsNullOrEmpty(deviceNorm) || string.IsNullOrEmpty(candidateNorm)) return 0;
            if (deviceNorm == candidateNorm) return 100;

            // Handle "mx master 3 mac" matching "mx master 3 for mac"
            bool devMac = deviceNorm.Contains("mac");
            bool candMac = candidateNorm.Contains("mac");
            if (devMac != candMac)
            {
                // Penalize Mac vs non-Mac mismatch slightly so exact Mac derivative wins
                if (deviceNorm.Contains(candidateNorm) || candidateNorm.Contains(deviceNorm))
                    return 65;
                return 0;
            }

            if (deviceNorm.Contains(candidateNorm) || candidateNorm.Contains(deviceNorm))
                return 80 + Math.Min(15, candidateNorm.Length / 2);

            // Token overlap score (e.g. "mx master 3 mac" vs "mx master 3 for mac")
            var devTokens = deviceNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var candTokens = candidateNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t != "for" && t != "wireless" && t != "mouse" && t != "keyboard")
                .ToArray();
            if (candTokens.Length == 0) return 0;

            int matched = candTokens.Count(t => devTokens.Contains(t));
            if (matched == candTokens.Length && matched >= 2)
                return 85 + matched;

            return 0;
        }

        private static string NormalizeName(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.ToLowerInvariant())
            {
                sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private static string? ExtractThumbnailFilename(string? rawThumb)
        {
            if (string.IsNullOrWhiteSpace(rawThumb)) return null;
            int idx = rawThumb.LastIndexOf('/');
            return idx >= 0 ? rawThumb[(idx + 1)..] : rawThumb;
        }

        private static bool TryParseLogiPid(string? ifaceId, out ushort pid)
        {
            pid = 0;
            if (string.IsNullOrWhiteSpace(ifaceId)) return false;
            int idx = ifaceId.IndexOf('_');
            if (idx < 0 || idx + 1 >= ifaceId.Length) return false;
            return ushort.TryParse(ifaceId[(idx + 1)..], System.Globalization.NumberStyles.HexNumber, null, out pid);
        }

        private static string? ExtractMacHex(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            // Match colon-separated BLE MAC (take the LAST match, since Windows BLE IDs look like
            // "BluetoothLE#BluetoothLE<adapterMac>-<deviceMac>")
            var colonMatches = Regex.Matches(text, @"([0-9a-fA-F]{2}(?::[0-9a-fA-F]{2}){5})");
            if (colonMatches.Count > 0)
                return colonMatches[^1].Groups[1].Value.Replace(":", string.Empty).ToLowerInvariant();

            // Match devio_cache HID path pattern _rev&0015_<12hex>&
            var revMatch = Regex.Match(text, @"_rev&[0-9a-fA-F]+_([0-9a-fA-F]{12})");
            if (revMatch.Success)
                return revMatch.Groups[1].Value.ToLowerInvariant();

            // Match DEV_<12hex>
            var devMatch = Regex.Match(text, @"DEV_([0-9a-fA-F]{12})", RegexOptions.IgnoreCase);
            if (devMatch.Success)
                return devMatch.Groups[1].Value.ToLowerInvariant();

            return null;
        }

        private static byte[]? ParseHex(string hex)
        {
            if (hex.Length % 2 != 0) return null;
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                    return null;
            }
            return bytes;
        }

        private static string? FirstExisting(params string?[] paths)
        {
            foreach (var p in paths)
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            }
            return null;
        }
    }
}
