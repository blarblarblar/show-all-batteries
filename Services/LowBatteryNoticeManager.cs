using System.Windows;
using ShowAllBatteries.Controls;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Manages floating bottom-right on-screen low-battery notices, handling vertical stacking,
/// deduplication per device (replacing an open gentle notice if escalated to critical),
/// and clean shutdown.
/// </summary>
public sealed class LowBatteryNoticeManager
{
    private const double EdgeMarginRight = 16;
    private const double EdgeMarginBottom = 16;
    private const double StackSpacing = 8;

    private readonly List<LowBatteryNoticeWindow> _activeNotices = new();
    private readonly Action<DeviceInfo>? _onInspectDevice;
    private readonly Action<DeviceInfo, TimeSpan>? _onSnoozeProlongedNudge;
    private readonly Action<DeviceInfo>? _onMuteProlongedNudgeDevice;

    public bool IsEnabled { get; set; } = true;
    public bool HasActiveNotices => _activeNotices.Count > 0;
    internal IReadOnlyList<LowBatteryNoticeWindow> ActiveNotices => _activeNotices;

    public LowBatteryNoticeManager(
        Action<DeviceInfo>? onInspectDevice,
        Action<DeviceInfo, TimeSpan>? onSnoozeProlongedNudge = null,
        Action<DeviceInfo>? onMuteProlongedNudgeDevice = null)
    {
        _onInspectDevice = onInspectDevice;
        _onSnoozeProlongedNudge = onSnoozeProlongedNudge;
        _onMuteProlongedNudgeDevice = onMuteProlongedNudgeDevice;
    }

    public LowBatteryNoticeWindow? ShowNotice(LowBatteryAlert alert, bool playSound = true, bool ignoreEnabledFlag = false)
    {
        if (!ignoreEnabledFlag && !IsEnabled)
            return null;

        string key = DeviceMonitorService.CanonicalDeviceKey(alert.Device);

        // Replace any currently visible notice for the same device cleanly
        var existing = _activeNotices.FirstOrDefault(w =>
            w.DeviceCanonicalKey.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            _activeNotices.Remove(existing);
            existing.DismissImmediately();
        }

        var win = new LowBatteryNoticeWindow(
            alert,
            _onInspectDevice,
            playSound,
            _onSnoozeProlongedNudge,
            _onMuteProlongedNudgeDevice);
        win.Closed += (_, _) =>
        {
            _activeNotices.Remove(win);
            RepositionAll();
        };
        win.SizeChanged += (_, _) => RepositionAll();

        _activeNotices.Add(win);
        win.Show();
        RepositionAll();
        return win;
    }

    public void DismissForDevice(DeviceInfo device, LowBatteryAlertSeverity? onlySeverity = null)
    {
        DismissForDeviceKey(DeviceMonitorService.CanonicalDeviceKey(device), onlySeverity);
    }

    public void DismissForDeviceKey(string canonicalDeviceKey, LowBatteryAlertSeverity? onlySeverity = null)
    {
        if (string.IsNullOrWhiteSpace(canonicalDeviceKey))
            return;

        string key = canonicalDeviceKey.Trim();
        var match = _activeNotices.FirstOrDefault(w =>
            w.DeviceCanonicalKey.Equals(key, StringComparison.OrdinalIgnoreCase) &&
            (!onlySeverity.HasValue || w.Alert.Severity == onlySeverity.Value));
        match?.DismissAnimated();
    }

    public void DismissLowBatteryForDevice(DeviceInfo device)
    {
        string key = DeviceMonitorService.CanonicalDeviceKey(device);
        var match = _activeNotices.FirstOrDefault(w =>
            w.DeviceCanonicalKey.Equals(key, StringComparison.OrdinalIgnoreCase) &&
            w.Alert.Severity is LowBatteryAlertSeverity.Gentle or LowBatteryAlertSeverity.Critical);
        match?.DismissAnimated();
    }

    public void DismissBySeverity(LowBatteryAlertSeverity severity)
    {
        foreach (var win in _activeNotices.Where(w => w.Alert.Severity == severity).ToList())
        {
            win.DismissAnimated();
        }
    }

    public void ApplyThemeToActiveNotices()
    {
        foreach (var win in _activeNotices)
        {
            win.ApplyThemeBackdrop();
        }
    }

    public void RefreshDeviceNames()
    {
        foreach (var win in _activeNotices)
        {
            win.RefreshDeviceName();
        }
    }

    public void CloseAll()
    {
        foreach (var win in _activeNotices.ToList())
        {
            win.DismissImmediately();
        }
        _activeNotices.Clear();
    }

    private void RepositionAll()
    {
        Rect workArea = SystemParameters.WorkArea;
        double currentBottom = workArea.Bottom - EdgeMarginBottom;

        foreach (var win in _activeNotices)
        {
            double w = win.ActualWidth > 0 ? win.ActualWidth : win.Width;
            double h = win.ActualHeight > 0 ? win.ActualHeight : 68;

            win.Left = workArea.Right - w - EdgeMarginRight;
            win.Top = currentBottom - h;
            currentBottom = win.Top - StackSpacing;
        }
    }
}
