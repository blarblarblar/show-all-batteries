using System.Runtime.InteropServices;

namespace ShowAllBatteries.Services;

/// <summary>
/// Detects fullscreen apps/games, presentation mode, Windows Quiet Time / Focus Assist,
/// and lock screen state via Win32 <c>SHQueryUserNotificationState</c> so popups never
/// interrupt immersive sessions.
/// </summary>
public sealed class UserNotificationStateService
{
    public enum QueryUserNotificationState
    {
        NotPresent = 1,
        Busy = 2,
        RunningD3dFullScreen = 3,
        PresentationMode = 4,
        AcceptsNotifications = 5,
        QuietTime = 6,
        App = 7
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QueryUserNotificationState pquns);

    private readonly Func<bool>? _suppressOverride;

    public UserNotificationStateService(Func<bool>? suppressOverride = null)
    {
        _suppressOverride = suppressOverride;
    }

    public bool ShouldSuppressNotifications()
    {
        if (_suppressOverride != null)
        {
            return _suppressOverride();
        }

        try
        {
            int hr = SHQueryUserNotificationState(out var state);
            if (hr != 0)
            {
                return false;
            }

            return state is QueryUserNotificationState.NotPresent
                or QueryUserNotificationState.Busy
                or QueryUserNotificationState.RunningD3dFullScreen
                or QueryUserNotificationState.PresentationMode
                or QueryUserNotificationState.QuietTime;
        }
        catch
        {
            return false;
        }
    }
}
