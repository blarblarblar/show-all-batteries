using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ShowAllBatteries.Services;

/// <summary>
/// Keeps Windows 11's cached <c>IconSnapshot</c> PNG under
/// <c>HKCU\Control Panel\NotifyIconSettings\&lt;id&gt;</c> synchronized with this application's
/// active tray icon when running under proxy/restricted tray hosts (such as Muelle) that read
/// Explorer's registry snapshot rather than live <c>HICON</c> handles.
/// Strictly matches only subkeys belonging to the current running executable, caches the matched
/// subkey name(s) after the first scan so subsequent live updates open a single key directly in
/// &lt;0.1 ms, and runs asynchronously off the UI thread with latest-wins coalescing.
/// </summary>
public static class NotifyIconSnapshotSync
{
    private const string NotifyIconSettingsPath = @"Control Panel\NotifyIconSettings";
    private const uint KF_FLAG_DEFAULT = 0x00000000;

    private static readonly object QueueGate = new();
    private static byte[]? _pendingPngBytes;
    private static bool _workerRunning;
    private static string[]? _cachedMatchingSubKeys;

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnectionW(
        string lpLocalName,
        StringBuilder lpRemoteName,
        ref int lpnLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    /// <summary>
    /// Enqueues a non-blocking, latest-wins background sync of our own <c>IconSnapshot</c> PNG
    /// so startup, theme switches, and battery bucket transitions add 0 ms to the UI thread.
    /// </summary>
    public static void SyncOwnIconSnapshotAsync(byte[] pngBytes)
    {
        if (pngBytes == null || pngBytes.Length < 8)
            return;

        lock (QueueGate)
        {
            _pendingPngBytes = pngBytes;
            if (_workerRunning) return;
            _workerRunning = true;
        }

        _ = Task.Run(DrainQueue);
    }

    private static void DrainQueue()
    {
        while (true)
        {
            byte[]? next;
            lock (QueueGate)
            {
                next = _pendingPngBytes;
                _pendingPngBytes = null;
                if (next == null)
                {
                    _workerRunning = false;
                    return;
                }
            }

            try
            {
                SyncOwnIconSnapshot(next);
            }
            catch
            {
                // Never propagate background registry errors
            }
        }
    }

    /// <summary>
    /// Synchronously updates <c>IconSnapshot</c> (32x32 PNG bytes) on any <c>NotifyIconSettings</c>
    /// subkey matching this process's executable path. Skips writing when bytes are already identical.
    /// Returns the number of matching subkeys updated.
    /// </summary>
    public static int SyncOwnIconSnapshot(byte[] pngBytes, string? processPathOverride = null)
    {
        if (pngBytes == null || pngBytes.Length < 8)
            return 0;

        bool useCache = processPathOverride == null;
        string[]? subKeys = useCache ? Volatile.Read(ref _cachedMatchingSubKeys) : null;

        if (subKeys != null && subKeys.Length > 0)
        {
            int fastUpdated = TryWriteCachedSubKeys(subKeys, pngBytes, out bool cacheStillValid);
            if (cacheStillValid)
            {
                return fastUpdated;
            }
        }

        string? selfPath = processPathOverride ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(selfPath))
            return 0;

        var selfCandidates = BuildNormalizedSelfPathCandidates(selfPath);
        if (selfCandidates.Count == 0)
            return 0;

        var discovered = new List<string>(2);
        int updated = 0;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsPath, writable: false);
            if (root == null) return 0;

            foreach (string subKeyName in root.GetSubKeyNames())
            {
                bool matchesSelf = false;
                bool needsUpdate = false;

                try
                {
                    using var readKey = root.OpenSubKey(subKeyName, writable: false);
                    if (readKey == null) continue;

                    string? rawExe = readKey.GetValue("ExecutablePath") as string;
                    if (string.IsNullOrWhiteSpace(rawExe)) continue;

                    string? normalizedExe = NormalizeExecutablePath(rawExe);
                    if (normalizedExe == null || !selfCandidates.Contains(normalizedExe))
                        continue;

                    matchesSelf = true;
                    discovered.Add(subKeyName);

                    byte[]? existing = readKey.GetValue("IconSnapshot") as byte[];
                    needsUpdate = existing == null || !existing.AsSpan().SequenceEqual(pngBytes);
                }
                catch
                {
                    continue;
                }

                if (!matchesSelf || !needsUpdate)
                    continue;

                if (WriteIconSnapshot(subKeyName, pngBytes))
                {
                    updated++;
                }
            }
        }
        catch
        {
            // Never fail app startup or theme switching on registry issues
        }

        if (useCache && discovered.Count > 0)
        {
            Volatile.Write(ref _cachedMatchingSubKeys, discovered.ToArray());
        }

        return updated;
    }

    private static int TryWriteCachedSubKeys(string[] subKeys, byte[] pngBytes, out bool cacheStillValid)
    {
        int updated = 0;
        cacheStillValid = false;

        foreach (string subKeyName in subKeys)
        {
            try
            {
                using var readKey = Registry.CurrentUser.OpenSubKey($@"{NotifyIconSettingsPath}\{subKeyName}", writable: false);
                if (readKey == null) continue;

                cacheStillValid = true;
                byte[]? existing = readKey.GetValue("IconSnapshot") as byte[];
                if (existing != null && existing.AsSpan().SequenceEqual(pngBytes))
                    continue;

                if (WriteIconSnapshot(subKeyName, pngBytes))
                {
                    updated++;
                }
            }
            catch
            {
                // Ignore individual key read/write error
            }
        }

        return updated;
    }

    private static bool WriteIconSnapshot(string subKeyName, byte[] pngBytes)
    {
        try
        {
            using var writeKey = Registry.CurrentUser.OpenSubKey(
                $@"{NotifyIconSettingsPath}\{subKeyName}",
                writable: true);
            if (writeKey != null)
            {
                writeKey.SetValue("IconSnapshot", pngBytes, RegistryValueKind.Binary);
                return true;
            }
        }
        catch
        {
            // Best-effort sync; ignore restricted registry environments
        }
        return false;
    }

    internal static HashSet<string> BuildNormalizedSelfPathCandidates(string processPath)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? direct = NormalizeExecutablePath(processPath);
        if (!string.IsNullOrEmpty(direct))
        {
            set.Add(direct);
        }

        try
        {
            string full = Path.GetFullPath(processPath);
            string? normFull = NormalizeExecutablePath(full);
            if (!string.IsNullOrEmpty(normFull))
            {
                set.Add(normFull);
            }

            // If running from a mapped network drive (e.g. X:\dir\app.exe), also add its resolved
            // UNC path (\\server\share\dir\app.exe) because Explorer stores UNC paths in NotifyIconSettings.
            if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
            {
                string? unc = TryResolveMappedDriveToUnc(full);
                string? normUnc = unc != null ? NormalizeExecutablePath(unc) : null;
                if (!string.IsNullOrEmpty(normUnc))
                {
                    set.Add(normUnc);
                }
            }
        }
        catch
        {
            // Best-effort path canonicalization
        }

        return set;
    }

    internal static string? NormalizeExecutablePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        string path = rawPath.Trim();

        // Expand Known Folder GUID prefix used by Windows NotifyIconSettings (e.g. "{6D809377-...}\App\foo.exe")
        if (path.StartsWith('{'))
        {
            int closeIdx = path.IndexOf('}');
            if (closeIdx > 1 && Guid.TryParse(path.AsSpan(1, closeIdx - 1), out Guid folderGuid))
            {
                string? knownFolder = TryGetKnownFolderPath(folderGuid);
                if (!string.IsNullOrEmpty(knownFolder))
                {
                    string tail = path[(closeIdx + 1)..].TrimStart('\\', '/');
                    path = Path.Combine(knownFolder, tail);
                }
            }
        }

        path = path.Replace('/', '\\');

        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            path = @"\\" + path[8..];
        }
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        return path.ToLowerInvariant();
    }

    private static string? TryResolveMappedDriveToUnc(string fullPath)
    {
        try
        {
            string drive = fullPath[..2];
            int capacity = 512;
            var sb = new StringBuilder(capacity);
            int res = WNetGetConnectionW(drive, sb, ref capacity);
            if (res == 0 && sb.Length > 0)
            {
                string remoteRoot = sb.ToString().TrimEnd('\\');
                string remainder = fullPath[2..].TrimStart('\\');
                return string.IsNullOrEmpty(remainder) ? remoteRoot : $"{remoteRoot}\\{remainder}";
            }
        }
        catch
        {
            // Not a mapped drive or mpr unavailable
        }
        return null;
    }

    private static string? TryGetKnownFolderPath(Guid folderGuid)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            int hr = SHGetKnownFolderPath(ref folderGuid, KF_FLAG_DEFAULT, IntPtr.Zero, out ptr);
            if (hr == 0 && ptr != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(ptr);
            }
        }
        catch
        {
            // Ignore unknown folder GUIDs
        }
        finally
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }
        return null;
    }
}
