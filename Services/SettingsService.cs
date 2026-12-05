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

    public bool Save(AppSettings settings)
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
