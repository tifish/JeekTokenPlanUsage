using System.Runtime.InteropServices;

namespace JeekTokenPlanUsage;

/// Tray icon backed by direct Shell_NotifyIcon P/Invoke so each icon carries a
/// stable NIF_GUID (preserving Windows 11 drag-to-reorder across multiple icons
/// from the same executable). Uses <see cref="NativeMessageWindow"/> and
/// <see cref="NativeIcon"/> — zero WinForms or System.Drawing dependency.
internal sealed class TrayIcon : IDisposable
{
    private const int WM_TRAYMESSAGE = 0x0400 + 1024;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = 0x0400;

    private const int NIM_ADD = 0x0;
    private const int NIM_MODIFY = 0x1;
    private const int NIM_DELETE = 0x2;
    private const int NIM_SETVERSION = 0x4;

    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_INFO = 0x10;
    private const uint NIF_GUID = 0x20;
    private const uint NIF_SHOWTIP = 0x80;

    private const uint NIIF_WARNING = 0x2;
    private const uint NIIF_RESPECT_QUIET_TIME = 0x80;

    private const uint NOTIFYICON_VERSION_4 = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CopyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly int WM_TASKBARCREATED = (int)RegisterWindowMessageW("TaskbarCreated");

    private readonly Guid _guid;
    private readonly Action<int, int>? _onRightClick;
    private readonly NativeMessageWindow _window;
    private readonly uint _uid = 1;

    private IntPtr _hIcon;
    private string _text = string.Empty;
    private bool _visible;
    private bool _added;
    private bool _addFailureLogged;
    private bool _disposed;

    public TrayIcon(Guid guid, Action<int, int>? onRightClick)
    {
        _guid = AppInstance.TrayGuid(guid);
        _onRightClick = onRightClick;
        _window = new NativeMessageWindow("JeekTrayIcon", HandleMessage);
    }

    public NativeIcon? Icon
    {
        set
        {
            IntPtr previous = ReplaceIconHandle(value);
            try
            {
                if (_added)
                    RefreshRegistration();
                else if (_visible)
                    Add();
            }
            finally
            {
                DestroyIconHandle(previous);
            }
        }
    }

    public string CurrentText => _text;

    public string Text
    {
        set
        {
            SetText(value);
            if (_added)
                RefreshRegistration();
            else if (_visible)
                Add();
        }
    }

    public void SetIconAndText(NativeIcon? icon, string text)
    {
        IntPtr previous = ReplaceIconHandle(icon);
        try
        {
            SetText(text);
            if (_added)
                RefreshRegistration();
            else if (_visible)
                Add();
        }
        finally
        {
            DestroyIconHandle(previous);
        }
    }

    private void SetText(string? text)
    {
        string v = text ?? string.Empty;
        if (v.Length > 127) v = v[..127];
        _text = v;
    }

    private IntPtr ReplaceIconHandle(NativeIcon? icon)
    {
        IntPtr next = IntPtr.Zero;
        if (icon is not null && icon.Handle != IntPtr.Zero)
        {
            next = CopyIcon(icon.Handle);
            if (next == IntPtr.Zero)
                return IntPtr.Zero;
        }

        IntPtr previous = _hIcon;
        _hIcon = next;
        return previous;
    }

    private static void DestroyIconHandle(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero)
            DestroyIcon(hIcon);
    }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value)
            {
                if (value && !_added) Add();
                return;
            }
            _visible = value;
            if (value) Add();
            else Remove();
        }
    }

    private NOTIFYICONDATAW BuildData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _window.Handle,
        uID = _uid,
        uFlags = flags,
        uCallbackMessage = WM_TRAYMESSAGE,
        hIcon = _hIcon,
        szTip = _text,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
        guidItem = _guid,
    };

    private void Add()
    {
        var data = BuildData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_GUID | NIF_SHOWTIP);
        if (!Shell_NotifyIconW(NIM_ADD, ref data))
        {
            var del = BuildData(NIF_GUID);
            Shell_NotifyIconW(NIM_DELETE, ref del);
            if (!Shell_NotifyIconW(NIM_ADD, ref data))
            {
                int err = Marshal.GetLastWin32Error();
                if (!_addFailureLogged)
                {
                    _addFailureLogged = true;
                    Log.Warn($"TrayIcon Shell_NotifyIconW(NIM_ADD) failed for {_guid}: win32={err}");
                }
                return;
            }
        }
        _added = true;
        _addFailureLogged = false;

        var ver = BuildData(NIF_GUID);
        ver.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref ver);
    }

    private void RefreshRegistration()
    {
        Remove();
        if (_visible)
            Add();
    }

    public bool ShowNotification(string title, string message)
    {
        if (!_added) return false;
        string t = title ?? string.Empty;
        if (t.Length > 63) t = t[..63];
        string m = message ?? string.Empty;
        if (m.Length > 255) m = m[..255];

        var data = BuildData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_INFO | NIF_GUID | NIF_SHOWTIP);
        data.szInfoTitle = t;
        data.szInfo = m;
        data.dwInfoFlags = NIIF_WARNING | NIIF_RESPECT_QUIET_TIME;
        return Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private void Remove()
    {
        if (!_added) return;
        var data = BuildData(NIF_GUID);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _added = false;
    }

    public Action? LeftClick { get; set; }

    private IntPtr? HandleMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAYMESSAGE)
        {
            int trayMsg = (int)((long)lParam & 0xFFFF);
            switch (trayMsg)
            {
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowMenu();
                    break;
                case NIN_SELECT:
                    LeftClick?.Invoke();
                    break;
            }
        }
        else if (msg == WM_TASKBARCREATED)
        {
            if (_visible)
            {
                _added = false;
                Add();
            }
        }

        return null;
    }

    private void ShowMenu()
    {
        if (_onRightClick is null) return;
        SetForegroundWindow(_window.Handle);
        (int x, int y) = NativeMessageWindow.GetCursorPosition();
        _onRightClick(x, y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Remove();
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        _window.Dispose();
    }
}
