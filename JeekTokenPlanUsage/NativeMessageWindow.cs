using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace JeekTokenPlanUsage;

/// Lightweight Win32 window wrapper replacing WinForms NativeWindow.
/// Safe for Native AOT: uses a single pinned static WndProc delegate and
/// registers one window class per process.
internal sealed class NativeMessageWindow : IDisposable
{
    private const string WindowClassName = "JeekTokenPlanUsageNativeMsgWindow";

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static readonly WndProcDelegate SharedWndProc = StaticWndProc;
    private static readonly ConcurrentDictionary<IntPtr, NativeMessageWindow> Windows = new();
    private static readonly object ClassLock = new();
    private static bool _classRegistered;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out POINT lpPoint);

    public static (int X, int Y) GetCursorPosition() =>
        GetCursorPos(out POINT p) ? (p.X, p.Y) : (0, 0);

    private readonly Func<int, IntPtr, IntPtr, IntPtr?> _handler;
    private bool _disposed;

    public IntPtr Handle { get; private set; }

    public NativeMessageWindow(
        string caption,
        Func<int, IntPtr, IntPtr, IntPtr?> handler,
        uint style = 0,
        uint exStyle = 0,
        int x = 0,
        int y = 0,
        int width = 0,
        int height = 0)
    {
        _handler = handler;
        EnsureClassRegistered();

        IntPtr hInstance = GetModuleHandleW(null);
        IntPtr hwnd = CreateWindowExW(
            exStyle,
            WindowClassName,
            caption,
            style,
            x,
            y,
            width,
            height,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateWindowExW failed for '{caption}'.");

        Handle = hwnd;
        Windows[hwnd] = this;
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered)
            return;

        lock (ClassLock)
        {
            if (_classRegistered)
                return;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(SharedWndProc),
                hInstance = GetModuleHandleW(null),
                lpszClassName = WindowClassName,
            };

            if (RegisterClassExW(ref wc) == 0)
            {
                int err = Marshal.GetLastWin32Error();
                // 1410 = ERROR_CLASS_ALREADY_EXISTS
                if (err != 1410)
                    throw new Win32Exception(err, "RegisterClassExW failed.");
            }

            _classRegistered = true;
        }
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Windows.TryGetValue(hWnd, out NativeMessageWindow? window))
        {
            try
            {
                IntPtr? result = window._handler((int)msg, wParam, lParam);
                if (result.HasValue)
                    return result.Value;
            }
            catch (Exception ex)
            {
                Log.Warn($"NativeMessageWindow WndProc error (msg=0x{msg:X}): {ex.Message}");
            }
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        IntPtr hwnd = Handle;
        Handle = IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            Windows.TryRemove(hwnd, out _);
            DestroyWindow(hwnd);
        }
    }
}
