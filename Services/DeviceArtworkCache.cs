using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowAllBatteries.Services;

/// <summary>
/// Provides universal WebP-to-PNG caching via Google's libwebp (so Logitech Options+ .webp colorway
/// assets render on every Windows PC even without Microsoft Store WebP WIC extensions) and
/// color-accurate studio colorway rendering for Apple AirPods Max hardware variants using native WPF imaging.
/// All generated PNGs are persisted under %LOCALAPPDATA%\ShowAllBatteries\icon_cache\ so
/// steady-state icon loads are native WPF PNG reads (&lt;2 ms) with zero startup penalty.
/// </summary>
public static class DeviceArtworkCache
{
    private const string CacheVersion = "v2";

    private static readonly string CacheDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShowAllBatteries",
        "icon_cache");

    private static readonly ConcurrentDictionary<string, string?> ResolvedFileCache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("libwebp", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr WebPDecodeBGRA(byte[] data, nuint dataSize, out int width, out int height);

    [DllImport("libwebp", CallingConvention = CallingConvention.Cdecl)]
    private static extern void WebPFree(IntPtr ptr);

    /// <summary>
    /// Three-point tonal ramp (shadow, midtone, highlight) calibrated to match Apple's anodized
    /// aluminum earcups and color-matched knit canopy / ear cushions when re-grading the studio Silver render.
    /// </summary>
    private readonly record struct ColorGrade(
        (byte R, byte G, byte B) Shadow,
        (byte R, byte G, byte B) Midtone,
        (byte R, byte G, byte B) Highlight,
        float Gamma = 1.0f);

    private static readonly Dictionary<string, ColorGrade> AirPodsMaxColorGrades = new(StringComparer.OrdinalIgnoreCase)
    {
        // Lightning (A2096) — Apple Part Numbers MGYH3AM / MGYL3AM / MGYM3AM / MGYN3AM
        ["space_gray"] = new((22, 24, 28), (62, 66, 73), (126, 131, 140), Gamma: 1.18f),
        ["sky_blue"]   = new((58, 86, 112), (138, 174, 204), (218, 232, 244), Gamma: 1.0f),
        ["pink"]       = new((132, 62, 64), (222, 134, 134), (247, 214, 212), Gamma: 0.98f),
        ["green"]      = new((68, 92, 74), (154, 182, 158), (222, 234, 222), Gamma: 1.0f),

        // USB-C (A3184) — Apple Part Numbers MWW43AM / MWW53AM / MWW63AM / MWW73AM / MWW83AM
        ["midnight"]   = new((18, 24, 36), (44, 54, 72), (104, 118, 138), Gamma: 1.24f),
        ["starlight"]  = new((112, 102, 88), (206, 196, 178), (246, 242, 232), Gamma: 0.96f),
        ["blue"]       = new((46, 68, 96), (118, 148, 180), (202, 218, 234), Gamma: 1.04f),
        ["orange"]     = new((146, 76, 52), (232, 154, 120), (250, 222, 204), Gamma: 0.98f),
        ["purple"]     = new((86, 74, 112), (168, 154, 194), (228, 222, 240), Gamma: 1.0f),
    };

    /// <summary>
    /// Fast non-decoding lookup: if a local .webp has already been transcoded to our local PNG cache,
    /// returns the cached .png path immediately so WPF avoids both WIC exceptions and libwebp calls.
    /// </summary>
    public static string? TryGetExistingCachedPng(string webpPath)
    {
        if (string.IsNullOrWhiteSpace(webpPath))
            return null;

        try
        {
            if (!File.Exists(webpPath)) return null;
            long ticks = File.GetLastWriteTimeUtc(webpPath).Ticks;
            string cacheKey = $"webp:{webpPath}|{ticks}";
            if (ResolvedFileCache.TryGetValue(cacheKey, out var cached) && !string.IsNullOrEmpty(cached))
                return cached;

            string hash = ComputeShortHash($"{CacheVersion}|{webpPath.ToLowerInvariant()}|{ticks}");
            string pngPath = Path.Combine(CacheDirectory, $"logi_{hash}.png");
            if (File.Exists(pngPath) && new FileInfo(pngPath).Length > 0)
            {
                ResolvedFileCache[cacheKey] = pngPath;
                return pngPath;
            }
        }
        catch
        {
            // Ignore cache lookup errors
        }
        return null;
    }

    /// <summary>
    /// Decodes a local .webp file via libwebp into an immediately usable frozen WPF BitmapSource
    /// (scaled cleanly to target pixel height when needed) and persists the PNG cache asynchronously
    /// off the UI thread so first-time colorway rendering stays well under frame budget.
    /// </summary>
    public static BitmapSource? DecodeWebpToBitmapAndCacheAsync(string webpPath)
    {
        if (string.IsNullOrWhiteSpace(webpPath) || !File.Exists(webpPath))
            return null;

        try
        {
            long ticks = File.GetLastWriteTimeUtc(webpPath).Ticks;
            string cacheKey = $"webp:{webpPath}|{ticks}";
            string hash = ComputeShortHash($"{CacheVersion}|{webpPath.ToLowerInvariant()}|{ticks}");
            string pngPath = Path.Combine(CacheDirectory, $"logi_{hash}.png");

            byte[] webpBytes = File.ReadAllBytes(webpPath);
            if (webpBytes.Length < 12) return null;

            IntPtr decodedPtr = WebPDecodeBGRA(webpBytes, (nuint)webpBytes.Length, out int width, out int height);
            if (decodedPtr == IntPtr.Zero || width <= 0 || height <= 0)
                return null;

            BitmapSource fullBmp;
            try
            {
                int stride = width * 4;
                int byteLen = checked(stride * height);
                byte[] bgra = new byte[byteLen];
                Marshal.Copy(decodedPtr, bgra, 0, byteLen);

                fullBmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, stride);
                fullBmp.Freeze();
            }
            finally
            {
                WebPFree(decodedPtr);
            }

            // Downscale in-memory UI bitmap to 240 px height (matching TryLoadColorBitmap DecodePixelHeight = 240)
            // so 700x1024 raw BGRA textures (~2.9 MB each) never bloat ColorCache or D3D9 GPU staging memory.
            BitmapSource displayBmp = fullBmp;
            if (height > 240)
            {
                double scale = 240.0 / height;
                var scaled = new TransformedBitmap(fullBmp, new ScaleTransform(scale, scale));
                scaled.Freeze();
                displayBmp = scaled;
            }

            // Persist the PNG cache asynchronously on a background thread so UI layout never blocks on PNG encoding
            _ = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(CacheDirectory);
                    if (!File.Exists(pngPath) || new FileInfo(pngPath).Length == 0)
                    {
                        SaveBitmapAsPngAtomic(fullBmp, pngPath);
                    }
                    ResolvedFileCache[cacheKey] = pngPath;
                }
                catch
                {
                    // Non-fatal background cache write
                }
            });

            return displayBmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Converts a local .webp file (e.g. from C:\ProgramData\LogiOptionsPlus) into a cached local .png file.
    /// Returns the cached .png path on success, or null if decoding fails.
    /// </summary>
    public static string? EnsureWebpCachedAsPng(string webpPath)
    {
        if (string.IsNullOrWhiteSpace(webpPath) || !File.Exists(webpPath))
            return null;

        try
        {
            long ticks = File.GetLastWriteTimeUtc(webpPath).Ticks;
            string cacheKey = $"webp:{webpPath}|{ticks}";
            return ResolvedFileCache.GetOrAdd(cacheKey, _ => ConvertWebpToCachedPngCore(webpPath, ticks));
        }
        catch
        {
            return null;
        }
    }

    private static string? ConvertWebpToCachedPngCore(string webpPath, long lastWriteTicks)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            string hash = ComputeShortHash($"{CacheVersion}|{webpPath.ToLowerInvariant()}|{lastWriteTicks}");
            string pngPath = Path.Combine(CacheDirectory, $"logi_{hash}.png");
            if (File.Exists(pngPath) && new FileInfo(pngPath).Length > 0)
                return pngPath;

            byte[] webpBytes = File.ReadAllBytes(webpPath);
            if (webpBytes.Length < 12) return null;

            IntPtr decodedPtr = WebPDecodeBGRA(webpBytes, (nuint)webpBytes.Length, out int width, out int height);
            if (decodedPtr == IntPtr.Zero || width <= 0 || height <= 0)
                return null;

            try
            {
                int stride = width * 4;
                int byteLen = checked(stride * height);
                byte[] bgra = new byte[byteLen];
                Marshal.Copy(decodedPtr, bgra, 0, byteLen);

                var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, stride);
                bmp.Freeze();
                SaveBitmapAsPngAtomic(bmp, pngPath);
                return pngPath;
            }
            finally
            {
                WebPFree(decodedPtr);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns a cached color-graded PNG path for the requested Apple AirPods Max colorway
    /// (e.g. "space_gray", "sky_blue", "pink", "green", "midnight", "starlight", "blue", "orange", "purple").
    /// For "silver", returns null so the caller uses the bundled Silver pack URI directly.
    /// </summary>
    public static string? EnsureAirPodsMaxColorPng(string colorway, bool isCharging)
    {
        if (string.IsNullOrWhiteSpace(colorway)
            || colorway.Equals("silver", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!AirPodsMaxColorGrades.TryGetValue(colorway, out var grade))
            return null;

        string normalized = colorway.ToLowerInvariant();
        string pose = isCharging ? "3q" : "top";
        string cacheKey = $"apm:{normalized}:{pose}";
        return ResolvedFileCache.GetOrAdd(cacheKey, _ => RenderAirPodsMaxColorPngCore(normalized, isCharging, grade));
    }

    private static string? RenderAirPodsMaxColorPngCore(string normalizedColor, bool isCharging, ColorGrade grade)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            string pose = isCharging ? "charging" : "top";
            string pngPath = Path.Combine(CacheDirectory, $"airpods_max_{normalizedColor}_{pose}_{CacheVersion}.png");
            if (File.Exists(pngPath) && new FileInfo(pngPath).Length > 0)
                return pngPath;

            string packPath = isCharging
                ? "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_max_charging.png"
                : "pack://application:,,,/ShowAllBatteries;component/Assets/Devices/airpods_max.png";

            Stream? resStream = null;
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri(packPath, UriKind.Absolute));
                resStream = info?.Stream;
            }
            catch
            {
                resStream = null;
            }

            if (resStream == null)
            {
                string fileFallback = Path.Combine(
                    AppContext.BaseDirectory,
                    "Assets",
                    "Devices",
                    isCharging ? "airpods_max_charging.png" : "airpods_max.png");
                if (!File.Exists(fileFallback))
                    return null;
                resStream = File.OpenRead(fileFallback);
            }

            using (resStream)
            {
                var decoder = new PngBitmapDecoder(resStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

                int width = converted.PixelWidth;
                int height = converted.PixelHeight;
                int stride = width * 4;
                byte[] pixels = new byte[height * stride];
                converted.CopyPixels(pixels, stride, 0);

                ApplyAnodizedColorGradeBgra(pixels, grade);

                var graded = BitmapSource.Create(width, height, frame.DpiX, frame.DpiY, PixelFormats.Bgra32, null, pixels, stride);
                graded.Freeze();
                SaveBitmapAsPngAtomic(graded, pngPath);
            }

            return pngPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Re-grades the studio-lit neutral Silver AirPods Max render (BGRA32) into a target Apple colorway while
    /// preserving original alpha edges, subtle metallic specular contrast, and dark acoustic vents.
    /// </summary>
    private static void ApplyAnodizedColorGradeBgra(byte[] pixels, ColorGrade grade)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a == 0) continue;

            byte bIn = pixels[i];
            byte gIn = pixels[i + 1];
            byte rIn = pixels[i + 2];

            // Studio Silver render is nearly achromatic; perceptual luminance captures the full 3D lighting
            float lum = (0.299f * rIn + 0.587f * gIn + 0.114f * bIn) / 255f;

            // Preserve very dark acoustic slits & chrome arm shadows so contrast stays razor crisp
            if (lum < 0.08f)
            {
                float factor = lum / 0.08f;
                pixels[i]     = (byte)Math.Clamp((int)(grade.Shadow.B * factor), 0, 255);
                pixels[i + 1] = (byte)Math.Clamp((int)(grade.Shadow.G * factor), 0, 255);
                pixels[i + 2] = (byte)Math.Clamp((int)(grade.Shadow.R * factor), 0, 255);
                continue;
            }

            // Apply gentle gamma shaping per colorway (darker anodized finishes sit deeper in midtones)
            float t = MathF.Pow(Math.Clamp(lum, 0f, 1f), grade.Gamma);

            float r, g, b;
            if (t < 0.55f)
            {
                float u = t / 0.55f;
                r = Lerp(grade.Shadow.R, grade.Midtone.R, u);
                g = Lerp(grade.Shadow.G, grade.Midtone.G, u);
                b = Lerp(grade.Shadow.B, grade.Midtone.B, u);
            }
            else
            {
                float u = (t - 0.55f) / 0.45f;
                r = Lerp(grade.Midtone.R, grade.Highlight.R, u);
                g = Lerp(grade.Midtone.G, grade.Highlight.G, u);
                b = Lerp(grade.Midtone.B, grade.Highlight.B, u);
            }

            // Subtle specular lift on the brightest metallic reflections (keeps anodized aluminum sheen)
            if (lum > 0.92f)
            {
                float spec = (lum - 0.92f) / 0.08f * 0.24f;
                r = Lerp(r, 245f, spec);
                g = Lerp(g, 247f, spec);
                b = Lerp(b, 250f, spec);
            }

            pixels[i]     = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
            pixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
            pixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
        }
    }

    private static void SaveBitmapAsPngAtomic(BitmapSource bitmap, string targetPath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        string tmpPath = targetPath + $".{Environment.ProcessId}.tmp";
        using (var fs = File.Create(tmpPath))
        {
            encoder.Save(fs);
        }
        File.Move(tmpPath, targetPath, overwrite: true);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static string ComputeShortHash(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }
}
