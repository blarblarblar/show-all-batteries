using System.IO;
using System.Text.Json;

namespace ShowAllBatteries.Services;

/// <summary>
/// Persists learned hardware identity details (PID, Logitech extendedModel, Apple BLE color byte, colorway, SKU)
/// per physical device key under %LOCALAPPDATA%\ShowAllBatteries\device_identities.json.
/// This ensures devices remember their manufacturer color across reconnects, reboots, and transport switches
/// (e.g. AirPods Max reconnecting before the next BLE color beacon, or MX Master 4 switching Bolt &lt;-&gt; Bluetooth).
/// </summary>
public sealed class DeviceIdentityStore
{
    public sealed class PersistedDeviceIdentity
    {
        public ushort? VendorId { get; set; }
        public ushort? ProductId { get; set; }
        public ushort? AppleBleModelId { get; set; }
        public byte? AppleColorByte { get; set; }
        public byte? LogiExtendedModel { get; set; }
        public string? ColorName { get; set; }
        public string? ModelCode { get; set; }
        public string? IconVariantKey { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }

    private static readonly Lazy<DeviceIdentityStore> InstanceLazy = new(() => new DeviceIdentityStore());
    public static DeviceIdentityStore Instance => InstanceLazy.Value;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly string _filePath;
    private Dictionary<string, PersistedDeviceIdentity> _entries = new(StringComparer.OrdinalIgnoreCase);

    private DeviceIdentityStore()
        : this(customFilePath: null)
    {
    }

    internal DeviceIdentityStore(string? customFilePath)
    {
        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            _filePath = customFilePath;
        }
        else
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShowAllBatteries");
            _filePath = Path.Combine(dir, "device_identities.json");
        }
        LoadFromDisk();
    }

    public IReadOnlyDictionary<string, PersistedDeviceIdentity> GetRecentEntries(TimeSpan maxAge, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        DateTime cutoff = now - maxAge;
        lock (_sync)
        {
            var result = new Dictionary<string, PersistedDeviceIdentity>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, entry) in _entries)
            {
                if (entry.LastSeenUtc >= cutoff)
                {
                    result[key] = Clone(entry);
                }
            }
            return result;
        }
    }

    public PersistedDeviceIdentity? TryGet(params string?[] keys)
    {
        lock (_sync)
        {
            foreach (var key in keys)
            {
                if (!string.IsNullOrWhiteSpace(key) && _entries.TryGetValue(key, out var found))
                {
                    return Clone(found);
                }
            }
            return null;
        }
    }

    public void Remember(string primaryKey, PersistedDeviceIdentity update, string? secondaryKey = null)
    {
        if (string.IsNullOrWhiteSpace(primaryKey)) return;

        bool changed = false;
        lock (_sync)
        {
            changed |= MergeKey(primaryKey, update);
            if (!string.IsNullOrWhiteSpace(secondaryKey)
                && !secondaryKey.Equals(primaryKey, StringComparison.OrdinalIgnoreCase))
            {
                changed |= MergeKey(secondaryKey, update);
            }

            if (changed)
            {
                SaveToDiskLocked();
            }
        }
    }

    private bool MergeKey(string key, PersistedDeviceIdentity incoming)
    {
        if (!_entries.TryGetValue(key, out var existing))
        {
            existing = new PersistedDeviceIdentity();
            _entries[key] = existing;
        }

        bool changed = false;
        if (incoming.VendorId.HasValue && existing.VendorId != incoming.VendorId) { existing.VendorId = incoming.VendorId; changed = true; }
        if (incoming.ProductId.HasValue && existing.ProductId != incoming.ProductId) { existing.ProductId = incoming.ProductId; changed = true; }
        if (incoming.AppleBleModelId.HasValue && existing.AppleBleModelId != incoming.AppleBleModelId) { existing.AppleBleModelId = incoming.AppleBleModelId; changed = true; }
        if (incoming.AppleColorByte.HasValue && existing.AppleColorByte != incoming.AppleColorByte) { existing.AppleColorByte = incoming.AppleColorByte; changed = true; }
        if (incoming.LogiExtendedModel.HasValue && existing.LogiExtendedModel != incoming.LogiExtendedModel) { existing.LogiExtendedModel = incoming.LogiExtendedModel; changed = true; }
        if (!string.IsNullOrWhiteSpace(incoming.ColorName) && existing.ColorName != incoming.ColorName) { existing.ColorName = incoming.ColorName; changed = true; }
        if (!string.IsNullOrWhiteSpace(incoming.ModelCode) && existing.ModelCode != incoming.ModelCode) { existing.ModelCode = incoming.ModelCode; changed = true; }
        if (!string.IsNullOrWhiteSpace(incoming.IconVariantKey) && existing.IconVariantKey != incoming.IconVariantKey) { existing.IconVariantKey = incoming.IconVariantKey; changed = true; }

        if (changed)
        {
            existing.LastSeenUtc = DateTime.UtcNow;
        }
        return changed;
    }

    private static PersistedDeviceIdentity Clone(PersistedDeviceIdentity src) => new()
    {
        VendorId = src.VendorId,
        ProductId = src.ProductId,
        AppleBleModelId = src.AppleBleModelId,
        AppleColorByte = src.AppleColorByte,
        LogiExtendedModel = src.LogiExtendedModel,
        ColorName = src.ColorName,
        ModelCode = src.ModelCode,
        IconVariantKey = src.IconVariantKey,
        LastSeenUtc = src.LastSeenUtc
    };

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            string json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, PersistedDeviceIdentity>>(json, JsonOptions);
            if (parsed != null)
            {
                _entries = new Dictionary<string, PersistedDeviceIdentity>(parsed, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // Start cleanly if file is unreadable
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // Non-fatal persistence error
        }
    }
}
