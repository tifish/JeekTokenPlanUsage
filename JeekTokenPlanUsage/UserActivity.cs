using System.Runtime.InteropServices;

namespace JeekTokenPlanUsage;

internal enum AwayReason
{
    None,
    WorkstationLocked,
    FullscreenApp,
    Idle,
}

internal static class UserActivity
{
    private const int QunsBusy = 2;
    private const int QunsRunningD3DFullScreen = 3;

    public static bool IsAway(TimeSpan idleAfter) =>
        GetAwayReason(idleAfter) != AwayReason.None;

    public static AwayReason GetAwayReason(TimeSpan idleAfter)
    {
        if (IsWorkstationLocked())
            return AwayReason.WorkstationLocked;
        if (IsFullscreenAppActive())
            return AwayReason.FullscreenApp;
        if (idleAfter > TimeSpan.Zero && GetIdleTime() >= idleAfter)
            return AwayReason.Idle;
        return AwayReason.None;
    }

    public static string DescribeAwayReason(AwayReason reason) => reason switch
    {
        AwayReason.WorkstationLocked => "workstation is locked",
        AwayReason.FullscreenApp => "fullscreen app or game is active",
        AwayReason.Idle => "user is idle",
        _ => "active",
    };

    public static bool IsFullscreenAppActive() =>
        TryGetNotificationState(out int state) && IsFullscreenNotificationState(state);

    internal static bool IsFullscreenNotificationState(int state) =>
        state == QunsBusy || state == QunsRunningD3DFullScreen;

    internal static bool TryGetNotificationState(out int state)
    {
        try
        {
            return SHQueryUserNotificationState(out state) == 0;
        }
        catch
        {
            state = 0;
            return false;
        }
    }

    private static TimeSpan GetIdleTime()
    {
        var info = new LastInputInfo
        {
            Size = (uint)Marshal.SizeOf<LastInputInfo>(),
        };

        if (!GetLastInputInfo(ref info))
            return TimeSpan.Zero;

        uint elapsedMs = unchecked(GetTickCount() - info.LastInputTick);
        return TimeSpan.FromMilliseconds(elapsedMs);
    }

    private static bool IsWorkstationLocked()
    {
        IntPtr desktop = OpenInputDesktop(0, false, 0);
        if (desktop == IntPtr.Zero)
            return true;

        CloseDesktop(desktop);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint LastInputTick;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);
}
