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
    private const double EdgeMarginRight = 14;
    private const double EdgeMarginBottom = 10;
    private const double StackSpacing = 4;

    private readonly List<LowBatteryNoticeWindow> _activeNotices = new();
    private readonly Action<DeviceInfo>? _onInspectDevice;

    public bool IsEnabled { get; set; } = true;
    public bool HasActiveNotices => _activeNotices.Count > 0;

    public LowBatteryNoticeManager(Action<DeviceInfo>? onInspectDevice)
    {
        _onInspectDevice = onInspectDevice;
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

        var win = new LowBatteryNoticeWindow(alert, _onInspectDevice, playSound);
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

    public void DismissForDevice(DeviceInfo device)
    {
        string key = DeviceMonitorService.CanonicalDeviceKey(device);
        var match = _activeNotices.FirstOrDefault(w =>
            w.DeviceCanonicalKey.Equals(key, StringComparison.OrdinalIgnoreCase));
        match?.DismissAnimated();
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
            double h = win.ActualHeight > 0 ? win.ActualHeight : 148;

            win.Left = workArea.Right - w - EdgeMarginRight;
            win.Top = currentBottom - h;
            currentBottom = win.Top - StackSpacing;
        }
    }
}
