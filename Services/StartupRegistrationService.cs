using Microsoft.Win32;

namespace ShowAllBatteries.Services;

/// <summary>
/// Manages launching Show All Batteries silently into the system tray at Windows sign-in
/// via the current user's HKCU\Software\Microsoft\Windows\CurrentVersion\Run registry key.
/// </summary>
public sealed class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ShowAllBatteries";

    private readonly string _executablePath;

    public StartupRegistrationService(string? executablePath = null)
    {
        _executablePath = !string.IsNullOrWhiteSpace(executablePath)
            ? executablePath
            : (Environment.ProcessPath ?? string.Empty);
    }

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key == null) return false;
            var val = key.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public bool SetEnabled(bool enabled, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null)
            {
                errorMessage = "Unable to open Windows startup registry key.";
                return false;
            }

            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(_executablePath))
                {
                    errorMessage = "Could not determine application executable path.";
                    return false;
                }

                string command = $"\"{_executablePath}\" --startup";
                key.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else
            {
                if (key.GetValue(ValueName) != null)
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
