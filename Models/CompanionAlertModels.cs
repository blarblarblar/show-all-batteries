using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShowAllBatteries.Models;

/// <summary>
/// Represents a companion app or Windows notification source (e.g. Logi Options+, Razer Synapse,
/// Windows Bluetooth) that may emit duplicate battery/charging alerts alongside Show All Batteries.
/// </summary>
public sealed class CompanionAppAlertSource : INotifyPropertyChanged
{
    private bool _isMuted;
    private string? _statusMessage;

    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string CategoryLabel { get; init; } = "Companion App";
    public string Description { get; init; } = string.Empty;
    public string InAppGuidance { get; init; } = string.Empty;
    public IReadOnlyList<string> NotificationAppIds { get; init; } = Array.Empty<string>();
    public string? LaunchExecutablePath { get; init; }
    public bool IsPreviewSimulated { get; init; }

    public bool CanLaunchApp => !string.IsNullOrWhiteSpace(LaunchExecutablePath);

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted != value)
            {
                _isMuted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusBadgeText));
                OnPropertyChanged(nameof(ActionButtonText));
            }
        }
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        set
        {
            if (_statusMessage != value)
            {
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
    }

    public string StatusBadgeText => IsMuted ? "Windows Alerts Muted" : "May Show Duplicate Alerts";
    public string ActionButtonText => IsMuted ? "Re-enable" : "Mute Alerts";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
