using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace JeekTokenPlanUsage;

/// Minimal Windows ConPTY (Pseudo Console) runner plus a lightweight VT100 screen
/// buffer so interactive TUI slash commands (e.g. `agy` -> `/usage`) can be driven
/// headlessly without flashing a console window and read back as clean screen lines.
internal sealed class ConPtySession : IDisposable
{
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint STARTF_USESHOWWINDOW = 0x00000001;
    private const short SW_HIDE = 0;

    private readonly IntPtr _hpc;
    private readonly SafeFileHandle _inWriteHandle;
    private readonly SafeFileHandle _outReadHandle;
    private readonly IntPtr _processHandle;
    private readonly IntPtr _threadHandle;
    private readonly FileStream _writer;
    private readonly FileStream _reader;
    private readonly VtScreenBuffer _screen;
    private readonly object _screenLock = new();
    private readonly CancellationTokenSource _readCts = new();
    private readonly Task _readTask;
    private DateTimeOffset _lastOutputUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    private ConPtySession(
        IntPtr hpc,
        SafeFileHandle inWriteHandle,
        SafeFileHandle outReadHandle,
        IntPtr processHandle,
        IntPtr threadHandle,
        short cols,
        short rows)
    {
        _hpc = hpc;
        _inWriteHandle = inWriteHandle;
        _outReadHandle = outReadHandle;
        _processHandle = processHandle;
        _threadHandle = threadHandle;
        _writer = new FileStream(_inWriteHandle, FileAccess.Write, 4096, isAsync: false);
        _reader = new FileStream(_outReadHandle, FileAccess.Read, 4096, isAsync: false);
        _screen = new VtScreenBuffer(cols, rows);
        _readTask = Task.Run(ReadLoop);
    }

    public bool HasExited =>
        _processHandle == IntPtr.Zero || WaitForSingleObject(_processHandle, 0) == 0;

    public DateTimeOffset LastOutputUtc
    {
        get { lock (_screenLock) return _lastOutputUtc; }
    }

    public string GetScreenText()
    {
        lock (_screenLock)
            return _screen.GetText();
    }

    public static ConPtySession Start(
        string commandLine,
        string? workingDirectory = null,
        short cols = 140,
        short rows = 80,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = false };
        if (!CreatePipe(out SafeFileHandle inRead, out SafeFileHandle inWrite, ref sa, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe (stdin) failed");
        if (!CreatePipe(out SafeFileHandle outRead, out SafeFileHandle outWrite, ref sa, 0))
        {
            inRead.Dispose();
            inWrite.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe (stdout) failed");
        }

        IntPtr hpc = IntPtr.Zero;
        IntPtr attrList = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;
        try
        {
            var size = new COORD { X = cols, Y = rows };
            int hr = CreatePseudoConsole(size, inRead, outWrite, 0, out hpc);
            if (hr != 0)
                throw new Win32Exception(hr, $"CreatePseudoConsole failed (0x{hr:X8})");

            // ConPTY duplicates these ends; close our copies so EOF propagates when the child exits.
            inRead.Dispose();
            outWrite.Dispose();

            IntPtr listSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
            attrList = Marshal.AllocHGlobal(listSize);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref listSize))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed");

            if (!UpdateProcThreadAttribute(
                attrList,
                0,
                (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                hpc,
                (IntPtr)IntPtr.Size,
                IntPtr.Zero,
                IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed");
            }

            if (environment is not null)
                envBlock = AllocateUnicodeEnvironmentBlock(environment);

            var si = new STARTUPINFOEX();
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            si.StartupInfo.dwFlags = STARTF_USESHOWWINDOW;
            si.StartupInfo.wShowWindow = SW_HIDE;
            si.lpAttributeList = attrList;

            bool ok = CreateProcessW(
                null,
                new StringBuilder(commandLine),
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                envBlock,
                workingDirectory,
                ref si,
                out PROCESS_INFORMATION pi);

            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessW failed");

            return new ConPtySession(hpc, inWrite, outRead, pi.hProcess, pi.hThread, cols, rows);
        }
        catch
        {
            if (hpc != IntPtr.Zero) ClosePseudoConsole(hpc);
            inRead.Dispose();
            inWrite.Dispose();
            outRead.Dispose();
            outWrite.Dispose();
            throw;
        }
        finally
        {
            if (envBlock != IntPtr.Zero)
                Marshal.FreeHGlobal(envBlock);
            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }
        }
    }

    private static IntPtr AllocateUnicodeEnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var sb = new StringBuilder();
        foreach (KeyValuePair<string, string> kv in environment.OrderBy(static e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(kv.Key))
                continue;
            sb.Append(kv.Key).Append('=').Append(kv.Value ?? string.Empty).Append('\0');
        }
        sb.Append('\0');
        byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    public void SendText(string text)
    {
        if (_disposed)
            return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            _writer.Write(bytes, 0, bytes.Length);
            _writer.Flush();
        }
        catch { }
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[4096];
        Decoder decoder = Encoding.UTF8.GetDecoder();
        char[] chars = new char[4096];
        try
        {
            while (!_readCts.IsCancellationRequested)
            {
                int read = _reader.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;
                int charCount = decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
                if (charCount > 0)
                {
                    lock (_screenLock)
                    {
                        _screen.Feed(chars.AsSpan(0, charCount));
                        _lastOutputUtc = DateTimeOffset.UtcNow;
                    }
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _readCts.Cancel();

        try
        {
            if (_processHandle != IntPtr.Zero && !HasExited)
                TerminateProcess(_processHandle, 1);
        }
        catch { }

        try { if (_hpc != IntPtr.Zero) ClosePseudoConsole(_hpc); } catch { }
        try { _writer.Dispose(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _inWriteHandle.Dispose(); } catch { }
        try { _outReadHandle.Dispose(); } catch { }
        try { _readTask.Wait(500); } catch { }
        try { if (_threadHandle != IntPtr.Zero) CloseHandle(_threadHandle); } catch { }
        try { if (_processHandle != IntPtr.Zero) CloseHandle(_processHandle); } catch { }
        _readCts.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(
        out SafeFileHandle hReadPipe,
        out SafeFileHandle hWritePipe,
        ref SECURITY_ATTRIBUTES lpPipeAttributes,
        int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(
        COORD size,
        SafeFileHandle hInput,
        SafeFileHandle hOutput,
        uint dwFlags,
        out IntPtr phPC);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}

/// Lightweight VT100/ANSI character cell grid that interprets cursor positioning,
/// line/screen erasures, and OSC/CSI sequences so full-screen TUI output resolves
/// cleanly into readable lines.
internal sealed class VtScreenBuffer
{
    private enum State { Normal, Esc, Csi, Osc, OscEsc }

    private readonly int _cols;
    private readonly int _rows;
    private readonly char[][] _cells;
    private int _row;
    private int _col;
    private State _state = State.Normal;
    private readonly StringBuilder _csi = new();

    public VtScreenBuffer(int cols, int rows)
    {
        _cols = Math.Max(20, cols);
        _rows = Math.Max(10, rows);
        _cells = new char[_rows][];
        for (int r = 0; r < _rows; r++)
        {
            _cells[r] = new char[_cols];
            Array.Fill(_cells[r], ' ');
        }
    }

    public void Feed(ReadOnlySpan<char> input)
    {
        foreach (char ch in input)
        {
            switch (_state)
            {
                case State.Normal:
                    HandleNormal(ch);
                    break;
                case State.Esc:
                    HandleEsc(ch);
                    break;
                case State.Csi:
                    HandleCsi(ch);
                    break;
                case State.Osc:
                    if (ch == '\x07')
                        _state = State.Normal;
                    else if (ch == '\x1b')
                        _state = State.OscEsc;
                    break;
                case State.OscEsc:
                    _state = ch == '\\' ? State.Normal : State.Osc;
                    break;
            }
        }
    }

    public string GetText()
    {
        var sb = new StringBuilder();
        for (int r = 0; r < _rows; r++)
        {
            string line = new string(_cells[r]).TrimEnd();
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private void HandleNormal(char ch)
    {
        switch (ch)
        {
            case '\x1b':
                _state = State.Esc;
                break;
            case '\r':
                _col = 0;
                break;
            case '\n':
                NewLine();
                break;
            case '\b':
                if (_col > 0) _col--;
                break;
            case '\t':
                _col = Math.Min(_cols - 1, ((_col / 8) + 1) * 8);
                break;
            default:
                if (ch >= ' ')
                {
                    if (_col >= _cols)
                    {
                        _col = 0;
                        NewLine();
                    }
                    _cells[_row][_col++] = ch;
                }
                break;
        }
    }

    private void HandleEsc(char ch)
    {
        switch (ch)
        {
            case '[':
                _csi.Clear();
                _state = State.Csi;
                break;
            case ']':
                _state = State.Osc;
                break;
            case 'c':
                ClearAll();
                _state = State.Normal;
                break;
            default:
                _state = State.Normal;
                break;
        }
    }

    private void HandleCsi(char ch)
    {
        if (ch >= '@' && ch <= '~')
        {
            ExecuteCsi(ch, _csi.ToString());
            _state = State.Normal;
        }
        else
        {
            _csi.Append(ch);
        }
    }

    private void ExecuteCsi(char final, string rawParams)
    {
        string clean = rawParams.TrimStart('?', '>', '!');
        int[] p = ParseParams(clean);
        int P(int index, int fallback) => index < p.Length && p[index] > 0 ? p[index] : fallback;

        switch (final)
        {
            case 'H':
            case 'f':
                _row = Math.Clamp(P(0, 1) - 1, 0, _rows - 1);
                _col = Math.Clamp(P(1, 1) - 1, 0, _cols - 1);
                break;
            case 'A':
                _row = Math.Max(0, _row - P(0, 1));
                break;
            case 'B':
                _row = Math.Min(_rows - 1, _row + P(0, 1));
                break;
            case 'C':
                _col = Math.Min(_cols - 1, _col + P(0, 1));
                break;
            case 'D':
                _col = Math.Max(0, _col - P(0, 1));
                break;
            case 'G':
                _col = Math.Clamp(P(0, 1) - 1, 0, _cols - 1);
                break;
            case 'd':
                _row = Math.Clamp(P(0, 1) - 1, 0, _rows - 1);
                break;
            case 'J':
                int modeJ = p.Length > 0 ? p[0] : 0;
                if (modeJ == 2 || modeJ == 3)
                    ClearAll();
                else if (modeJ == 0)
                    ClearFromCursor();
                else if (modeJ == 1)
                    ClearToCursor();
                break;
            case 'K':
                int modeK = p.Length > 0 ? p[0] : 0;
                if (modeK == 0)
                    Array.Fill(_cells[_row], ' ', _col, _cols - _col);
                else if (modeK == 1)
                    Array.Fill(_cells[_row], ' ', 0, Math.Min(_col + 1, _cols));
                else if (modeK == 2)
                    Array.Fill(_cells[_row], ' ');
                break;
            case 'X':
                int count = Math.Min(P(0, 1), _cols - _col);
                Array.Fill(_cells[_row], ' ', _col, count);
                break;
        }
    }

    private static int[] ParseParams(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return Array.Empty<int>();
        string[] parts = raw.Split(';');
        int[] result = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            int.TryParse(parts[i], out result[i]);
        return result;
    }

    private void NewLine()
    {
        if (_row < _rows - 1)
        {
            _row++;
            return;
        }
        char[] recycled = _cells[0];
        for (int r = 1; r < _rows; r++)
            _cells[r - 1] = _cells[r];
        Array.Fill(recycled, ' ');
        _cells[_rows - 1] = recycled;
    }

    private void ClearAll()
    {
        for (int r = 0; r < _rows; r++)
            Array.Fill(_cells[r], ' ');
        _row = 0;
        _col = 0;
    }

    private void ClearFromCursor()
    {
        Array.Fill(_cells[_row], ' ', _col, _cols - _col);
        for (int r = _row + 1; r < _rows; r++)
            Array.Fill(_cells[r], ' ');
    }

    private void ClearToCursor()
    {
        for (int r = 0; r < _row; r++)
            Array.Fill(_cells[r], ' ');
        Array.Fill(_cells[_row], ' ', 0, Math.Min(_col + 1, _cols));
    }
}
