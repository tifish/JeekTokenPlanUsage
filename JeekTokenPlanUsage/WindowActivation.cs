using System.Runtime.InteropServices;

namespace JeekTokenPlanUsage;

/// Ensures dialogs opened from the system tray or taskbar widget always appear
/// on the monitor the user is actively interacting with and rise to the
/// foreground, even when Windows' foreground lock or a closing ContextMenuStrip
/// would otherwise leave Form.Show()/Form.Activate() buried behind another app.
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

    public static Point ComputeCenteredLocation(Rectangle workingArea, Size formSize)
    {
        int x = workingArea.Left + (workingArea.Width - formSize.Width) / 2;
        int y = workingArea.Top + (workingArea.Height - formSize.Height) / 2;

        x = formSize.Width <= workingArea.Width
            ? Math.Clamp(x, workingArea.Left, workingArea.Right - formSize.Width)
            : workingArea.Left;
        y = formSize.Height <= workingArea.Height
            ? Math.Clamp(y, workingArea.Top, workingArea.Bottom - formSize.Height)
            : workingArea.Top;

        return new Point(x, y);
    }

    public static bool NeedsRepositionToScreen(Rectangle formBounds, Rectangle targetWorkingArea)
    {
        if (formBounds.Width <= 0 || formBounds.Height <= 0)
            return true;

        Rectangle visible = Rectangle.Intersect(formBounds, targetWorkingArea);
        if (visible.IsEmpty)
            return true;

        int minWidth = Math.Max(1, Math.Min(formBounds.Width, targetWorkingArea.Width) / 2);
        int minHeight = Math.Max(1, Math.Min(formBounds.Height, targetWorkingArea.Height) / 2);
        return visible.Width < minWidth || visible.Height < minHeight;
    }

    public static void ShowAndActivate(Form form, Point anchorPoint)
    {
        if (form.IsDisposed)
            return;

        Rectangle targetArea = Screen.FromPoint(anchorPoint).WorkingArea;

        if (!form.Visible)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = ComputeCenteredLocation(targetArea, form.Size);
            Size sizeBeforeShow = form.Size;
            form.Show();

            // If Show() placed the window on a monitor with a different DPI and
            // AutoScaleMode.Dpi resized it, re-center with the post-DPI bounds.
            if (form.Size != sizeBeforeShow || NeedsRepositionToScreen(form.Bounds, targetArea))
                form.Location = ComputeCenteredLocation(targetArea, form.Size);
        }
        else
        {
            RestoreIfMinimized(form);
            if (NeedsRepositionToScreen(form.Bounds, targetArea))
                form.Location = ComputeCenteredLocation(targetArea, form.Size);
        }

        BringToForeground(form);

        // When invoked from a ContextMenuStrip item click, the menu popup may finish
        // dismissing after Click returns and nudge foreground back to the previous app.
        // Re-assert foreground once on the next message-loop turn if it was lost.
        if (form.IsHandleCreated && !form.IsDisposed)
        {
            form.BeginInvoke(() =>
            {
                if (!form.IsDisposed && form.Visible && GetForegroundWindow() != form.Handle)
                    BringToForeground(form);
            });
        }
    }

    public static bool BringToForeground(Form form)
    {
        if (form.IsDisposed)
            return false;

        if (!form.Visible)
            form.Show();

        RestoreIfMinimized(form);

        IntPtr hwnd = form.Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        ShowWindow(hwnd, SW_SHOW);
        ForceForeground(hwnd);

        // If Windows' foreground lock or UIPI (for example, an elevated foreground
        // window) prevented SetForegroundWindow from lifting us above other normal
        // windows, briefly promote to HWND_TOPMOST then immediately return to
        // HWND_NOTOPMOST so the dialog lands at the top of normal windows without
        // staying permanently always-on-top.
        if (!form.TopMost && (GetForegroundWindow() != hwnd || IsOccludedByNormalWindow(hwnd)))
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            ForceForeground(hwnd);
        }

        form.Activate();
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

    public static bool IsForeground(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    public static bool IsVisibleAndRestored(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd);

    public static bool IsOccludedByNormalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT targetRect))
            return false;

        var target = Rectangle.FromLTRB(targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom);
        if (target.Width <= 0 || target.Height <= 0)
            return false;

        for (IntPtr prev = GetWindow(hwnd, GW_HWNDPREV); prev != IntPtr.Zero; prev = GetWindow(prev, GW_HWNDPREV))
        {
            if (!IsWindowVisible(prev) || IsIconic(prev))
                continue;

            if (IsCloaked(prev))
                continue;

            long exStyle = GetWindowLongPtr(prev, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TOPMOST) != 0)
                continue;

            if (!GetWindowRect(prev, out RECT prevRect))
                continue;

            var other = Rectangle.FromLTRB(prevRect.Left, prevRect.Top, prevRect.Right, prevRect.Bottom);
            if (other.Width <= 0 || other.Height <= 0)
                continue;

            if (target.IntersectsWith(other))
                return true;
        }

        return false;
    }

    private static void RestoreIfMinimized(Form form)
    {
        if (form.IsDisposed)
            return;

        IntPtr hwnd = form.Handle;
        if (form.WindowState == FormWindowState.Minimized || IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
            form.WindowState = FormWindowState.Normal;
        }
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
