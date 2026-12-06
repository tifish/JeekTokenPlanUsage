using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace JeekTokenPlanUsage;

/// Ensures Avalonia windows opened from the system tray or taskbar widget always
/// appear on the monitor the user is interacting with and rise to the foreground.
internal static class WindowActivation
{
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const uint GW_HWNDPREV = 3;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const int DWMWA_CLOAKED = 14;

    public static PixelPoint ComputeCenteredLocation(PixelRect workingArea, PixelSize windowSize)
    {
        int x = workingArea.X + (workingArea.Width - windowSize.Width) / 2;
        int y = workingArea.Y + (workingArea.Height - windowSize.Height) / 2;

        x = windowSize.Width <= workingArea.Width
            ? Math.Clamp(x, workingArea.X, workingArea.Right - windowSize.Width)
            : workingArea.X;
        y = windowSize.Height <= workingArea.Height
            ? Math.Clamp(y, workingArea.Y, workingArea.Bottom - windowSize.Height)
            : workingArea.Y;

        return new PixelPoint(x, y);
    }

    public static PixelRect GetWorkingAreaAt(Window window, PixelPoint point)
    {
        Screen? screen = window.Screens.ScreenFromPoint(point) ?? window.Screens.Primary;
        return screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
    }

    public static void ShowAndActivate(Window window, PixelPoint anchorPoint)
    {
        PixelRect targetArea = GetWorkingAreaAt(window, anchorPoint);

        if (!window.IsVisible)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            double scaling = window.Screens.ScreenFromPoint(anchorPoint)?.Scaling ?? 1.0;
            int estW = Math.Max(200, (int)Math.Round((double.IsNaN(window.Width) ? 480 : window.Width) * scaling));
            int estH = Math.Max(140, (int)Math.Round((double.IsNaN(window.Height) ? 360 : window.Height) * scaling));
            window.Position = ComputeCenteredLocation(targetArea, new PixelSize(estW, estH));
            window.Show();

            Dispatcher.UIThread.Post(() =>
            {
                if (!window.IsVisible)
                    return;
                double s = window.RenderScaling;
                var actual = new PixelSize(
                    Math.Max(1, (int)Math.Round(window.Bounds.Width * s)),
                    Math.Max(1, (int)Math.Round(window.Bounds.Height * s)));
                if (actual.Width > 1 && actual.Height > 1)
                    window.Position = ComputeCenteredLocation(targetArea, actual);
                BringToForeground(window);
            }, DispatcherPriority.Loaded);
        }
        else
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            BringToForeground(window);
        }
    }

    public static bool BringToForeground(Window window)
    {
        if (!window.IsVisible)
            window.Show();

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;

        IntPtr hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero)
        {
            window.Activate();
            return false;
        }

        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        else
            ShowWindow(hwnd, SW_SHOW);

        ForceForeground(hwnd);

        if (!window.Topmost && (GetForegroundWindow() != hwnd || IsOccludedByNormalWindow(hwnd)))
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            ForceForeground(hwnd);
        }

        window.Activate();
        return GetForegroundWindow() == hwnd;
    }

    public static bool ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        IntPtr fore = GetForegroundWindow();
        if (fore == hwnd)
            return true;

        BringWindowToTop(hwnd);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd)
            return true;

        uint foreThread = fore != IntPtr.Zero ? GetWindowThreadProcessId(fore, out _) : 0;
        uint currentThread = GetCurrentThreadId();
        if (foreThread == 0 || foreThread == currentThread)
            return GetForegroundWindow() == hwnd;

        bool attached = AttachThreadInput(foreThread, currentThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            SetFocus(hwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(foreThread, currentThread, false);
        }

        return GetForegroundWindow() == hwnd;
    }

    public static bool IsOccludedByNormalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT targetRect))
            return false;

        var target = new PixelRect(targetRect.Left, targetRect.Top, targetRect.Right - targetRect.Left, targetRect.Bottom - targetRect.Top);
        if (target.Width <= 0 || target.Height <= 0)
            return false;

        for (IntPtr prev = GetWindow(hwnd, GW_HWNDPREV); prev != IntPtr.Zero; prev = GetWindow(prev, GW_HWNDPREV))
        {
            if (!IsWindowVisible(prev) || IsIconic(prev) || IsCloaked(prev))
                continue;

            long exStyle = GetWindowLongPtr(prev, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TOPMOST) != 0)
                continue;

            if (!GetWindowRect(prev, out RECT prevRect))
                continue;

            var other = new PixelRect(prevRect.Left, prevRect.Top, prevRect.Right - prevRect.Left, prevRect.Bottom - prevRect.Top);
            if (other.Width <= 0 || other.Height <= 0)
                continue;

            if (target.Intersects(other))
                return true;
        }

        return false;
    }

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
}
