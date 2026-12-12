using System.IO;
using System.Text.Json;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Loads and persists <see cref="AppSettings"/> as lightweight JSON under %LocalAppData%\ShowAllBatteries\settings.json.
/// Never throws on missing or malformed config files.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _saveGate = new();
    private AppSettings? _pendingSave;
    private Task _saveWorkerTask = Task.CompletedTask;

    public string SettingsFilePath { get; }

    public SettingsService(string? customFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            SettingsFilePath = customFilePath;
        }
        else
        {
            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShowAllBatteries");
            SettingsFilePath = Path.Combine(appDataDir, "settings.json");
        }
    }

    public AppSettings Load()
    {
        Flush();
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return AppSettings.CreateDefaults();
            }

            string json = File.ReadAllText(SettingsFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return (loaded ?? AppSettings.CreateDefaults()).Normalize();
        }
        catch
        {
            return AppSettings.CreateDefaults();
        }
    }

    /// <summary>
    /// Enqueues a non-blocking, latest-wins atomic disk write off the UI thread so UI toggles
    /// never stall on filesystem or antivirus scans. Call <see cref="Flush"/> on shutdown.
    /// </summary>
    public void SaveAsync(AppSettings settings)
    {
        var snapshot = settings.Clone().Normalize();
        lock (_saveGate)
        {
            _pendingSave = snapshot;
            if (_saveWorkerTask.IsCompleted)
            {
                _saveWorkerTask = Task.Run(DrainSaveQueue);
            }
        }
    }

    /// <summary>
    /// Waits for any queued background settings save to finish committing atomically to disk.
    /// </summary>
    public void Flush()
    {
        Task worker;
        lock (_saveGate)
        {
            worker = _saveWorkerTask;
        }
        if (!worker.IsCompleted)
        {
            try { worker.GetAwaiter().GetResult(); } catch { }
        }
    }

    private void DrainSaveQueue()
    {
        while (true)
        {
            AppSettings? next;
            lock (_saveGate)
            {
                next = _pendingSave;
                _pendingSave = null;
                if (next == null) return;
            }

            SaveImmediate(next);
        }
    }

    public bool Save(AppSettings settings)
    {
        Flush();
        return SaveImmediate(settings);
    }

    private bool SaveImmediate(AppSettings settings)
    {
        try
        {
            settings.Normalize();
            string? dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                string json = JsonSerializer.Serialize(settings, JsonOptions);
                File.WriteAllText(SettingsFilePath, json);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
