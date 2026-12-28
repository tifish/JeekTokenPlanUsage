using System.Runtime.InteropServices;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace JeekTokenPlanUsage;

/// A small usage widget that lives *on* the taskbar (next to the tray clock),
/// showing a labeled progress bar + percentage for each enabled provider window.
/// Embeds a layered child window into Shell_TrayWnd via SetParent and paints
/// with SkiaSharp + UpdateLayeredWindow (zero System.Drawing / WinForms).
internal sealed class TaskbarWidget : IDisposable
{
    public sealed record Cell(string Label, Color LabelColor, Color Accent, double? Percent, bool IsError, DateTimeOffset? ResetsAt);
    public sealed record Column(Cell Primary, Cell? Secondary);

    private const int Pad = 5;
    private const int DividerW = 3;
    private const int DividerGap = 8;
    private const int LabelGap = 3;
    private const int BarW = 40;
    private const int BarH = 7;
    private const int BarPctGap = 3;
    private const int PctRemainGap = 10;
    private const int ColGap = 11;
    private const int SepTitleGap = 7;
    private const int RowGap = 5;
    private const int FontPx = 12;

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TOPMOST = 0x00000008;

    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    private const int ULW_ALPHA = 0x02;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;

    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;
    private const int WM_DPICHANGED_BEFOREPARENT = 0x02E2;
    private const int WM_DPICHANGED_AFTERPARENT = 0x02E3;
    private const int MK_LBUTTON = 0x0001;

    private const int DragThresholdDip = 3;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly SKTypeface RegularTypeface =
        SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;
    private static readonly SKTypeface BoldTypeface =
        SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")]
    private static extern int ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hWnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    private static readonly int WM_TASKBARCREATED = (int)RegisterWindowMessageW("TaskbarCreated");

    private readonly Action<int, int>? _onRightClick;
    private readonly Action _onLeftClick;
    private readonly Action<int> _onOffsetChanged;
    private readonly NativeMessageWindow _window;
    private readonly DispatcherTimer _repositionTimer;

    private IReadOnlyList<Column> _columns = Array.Empty<Column>();
    private bool _visible;
    private bool _embedded;
    private bool _disposed;
    private double _scale = 1.0;
    private string _lastRemainSig = string.Empty;
    private bool _lastDark = true;

    private int _offset;
    private int _width;
    private int _height;

    private IntPtr _dibDc;
    private IntPtr _dibBitmap;
    private IntPtr _dibOldBitmap;
    private IntPtr _dibBits;
    private int _dibWidth;
    private int _dibHeight;

    private bool _dragging;
    private bool _dragMoved;
    private int _dragStartCursorX;
    private int _dragStartOffset;

    public TaskbarWidget(
        Action<int, int>? onRightClick,
        Action onLeftClick,
        Action<int> onOffsetChanged,
        int initialOffset)
    {
        _onRightClick = onRightClick;
        _onLeftClick = onLeftClick;
        _onOffsetChanged = onOffsetChanged;
        _offset = Math.Max(0, initialOffset);

        _window = new NativeMessageWindow(
            "JeekTaskbarWidget",
            HandleMessage,
            style: WS_POPUP,
            exStyle: WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

        _repositionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _repositionTimer.Tick += (_, _) => OnTick();
    }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            if (value) _repositionTimer.Start();
            else
            {
                _repositionTimer.Stop();
                ReleaseCachedDib();
            }
            RefreshVisual();
        }
    }

    public void Update(IReadOnlyList<Column> columns)
    {
        _columns = columns;
        if (_visible) RefreshVisual();
    }

    public void SetOffset(int offset)
    {
        _offset = Math.Max(0, offset);
        if (_visible) Position();
    }

    public void NotifyThemeChanged()
    {
        if (_visible) RefreshVisual();
    }

    public void NotifyDisplayChanged()
    {
        if (_visible) RefreshVisual();
    }

    private int Sc(int dip) => (int)Math.Round(dip * _scale);

    private static int TaskbarHeight()
    {
        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        if (taskbar != IntPtr.Zero && GetWindowRect(taskbar, out RECT tb))
        {
            int h = tb.Bottom - tb.Top;
            if (h > 0) return h;
        }
        return 48;
    }

    private void RefreshVisual()
    {
        if (!_visible || _columns.Count == 0)
        {
            ShowWindow(_window.Handle, SW_HIDE);
            return;
        }

        EnsureEmbedded();
        Render();
        Position();
        ShowWindow(_window.Handle, SW_SHOWNA);
    }

    private void OnTick()
    {
        if (_dragging || !_visible || _columns.Count == 0)
            return;

        bool layoutChanged = TaskbarHeight() != _height;
        if (layoutChanged || RemainingSignature() != _lastRemainSig || SystemTheme.TaskbarDark != _lastDark)
        {
            Render();
            Position();
            return;
        }

        Position();
    }

    private static string RemainText(Cell c) =>
        !c.IsError && c.ResetsAt is DateTimeOffset r
            ? UsageFormatting.FormatRemainingShort(r - DateTimeOffset.Now)
            : string.Empty;

    private static string PctText(Cell c) =>
        c.IsError ? "ERR"
        : c.Percent is double p ? $"{(int)Math.Round(p)}%"
        : "--";

    private static int Ceil(float v) => (int)Math.Ceiling(v);

    private string RemainingSignature()
    {
        var sb = new System.Text.StringBuilder();
        foreach (Column c in _columns)
            sb.Append(RemainText(c.Primary)).Append('|').Append(c.Secondary is null ? string.Empty : RemainText(c.Secondary)).Append(';');
        return sb.ToString();
    }

    private void EnsureEmbedded()
    {
        if (_embedded) return;
        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero)
        {
            IntPtr ex = GetWindowLongPtr(_window.Handle, GWL_EXSTYLE);
            SetWindowLongPtr(_window.Handle, GWL_EXSTYLE, (IntPtr)((long)ex | WS_EX_TOPMOST));
            return;
        }

        IntPtr style = GetWindowLongPtr(_window.Handle, GWL_STYLE);
        long ns = ((long)style & ~0x80000000L) | WS_CHILD | WS_CLIPSIBLINGS;
        SetWindowLongPtr(_window.Handle, GWL_STYLE, (IntPtr)ns);
        SetParent(_window.Handle, taskbar);
        _embedded = true;
    }

    private void Position()
    {
        if (_width == 0 || _height == 0) return;
        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !GetWindowRect(taskbar, out RECT tb)) return;

        int trayLeft = tb.Right;
        IntPtr tray = FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out RECT tr))
            trayLeft = tr.Left;

        int offsetPx = Sc(_offset);
        int y = Math.Max(tb.Top, tb.Bottom - _height);

        if (_embedded)
        {
            int x = trayLeft - tb.Left - _width - offsetPx;
            MoveWindow(_window.Handle, x, y - tb.Top, _width, _height, false);
        }
        else
        {
            int x = trayLeft - _width - offsetPx;
            MoveWindow(_window.Handle, x, y, _width, _height, false);
            SetWindowPos(_window.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);

    private void Render()
    {
        int taskbarH = TaskbarHeight();
        _scale = Math.Clamp(taskbarH / 48.0, 0.5, 4.0);
        bool dark = SystemTheme.TaskbarDark;
        _lastDark = dark;

        SKColor bgColor = dark ? new SKColor(32, 32, 32, 255) : new SKColor(243, 243, 243, 255);
        SKColor trackColor = dark ? new SKColor(72, 72, 72, 255) : new SKColor(205, 205, 205, 255);
        SKColor textColor = dark ? new SKColor(240, 240, 240, 255) : new SKColor(28, 28, 32, 255);
        SKColor mutedColor = dark ? new SKColor(168, 168, 174, 255) : new SKColor(102, 106, 116, 255);
        SKColor warnColor = dark ? new SKColor(255, 214, 10, 255) : new SKColor(196, 120, 0, 255);
        SKColor errorColor = dark ? new SKColor(255, 110, 110, 255) : new SKColor(200, 44, 44, 255);
        SKColor sepColor = dark ? new SKColor(70, 70, 76, 255) : new SKColor(210, 212, 218, 255);

        float fontPx = Sc(FontPx);
        using var font = new SKFont(RegularTypeface, fontPx) { Edging = SKFontEdging.SubpixelAntialias };
        using var boldFont = new SKFont(BoldTypeface, fontPx) { Edging = SKFontEdging.SubpixelAntialias };

        int n = _columns.Count;
        int[] colLabelW = new int[n], colPctW = new int[n], colRemainW = new int[n];
        for (int ci = 0; ci < n; ci++)
        {
            Column c = _columns[ci];
            colLabelW[ci] = Ceil(Math.Max(
                font.MeasureText(c.Primary.Label),
                c.Secondary is null ? 0f : font.MeasureText(c.Secondary.Label))) + Sc(2);
            colPctW[ci] = Ceil(Math.Max(
                boldFont.MeasureText(PctText(c.Primary)),
                c.Secondary is null ? 0f : boldFont.MeasureText(PctText(c.Secondary)))) + Sc(2);
            float r = Math.Max(
                font.MeasureText(RemainText(c.Primary)),
                c.Secondary is null ? 0f : font.MeasureText(RemainText(c.Secondary)));
            colRemainW[ci] = r > 0 ? Ceil(r) + Sc(2) : 0;
        }

        int barW = Sc(BarW), barH = Sc(BarH), labelGap = Sc(LabelGap), barPctGap = Sc(BarPctGap);
        int colGap = Sc(ColGap), pad = Sc(Pad), rowGap = Sc(RowGap);
        int contentX = pad + Sc(DividerW) + Sc(DividerGap);

        int[] colCellW = new int[n];
        int totalCells = 0;
        for (int ci = 0; ci < n; ci++)
        {
            int prg = colRemainW[ci] > 0 ? Sc(PctRemainGap) : 0;
            colCellW[ci] = colLabelW[ci] + labelGap + barW + barPctGap + colPctW[ci] + prg + colRemainW[ci];
            totalCells += colCellW[ci];
        }

        _height = taskbarH;
        int rowH = Math.Max(1, (_height - 2 * pad - rowGap) / 2);
        _width = contentX + totalCells + colGap * (n - 1) + pad;

        var info = new SKImageInfo(_width, _height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (!EnsureDib(_width, _height))
            return;

        using (var surface = SKSurface.Create(info, _dibBits, _width * 4))
        {
            if (surface is null)
                return;
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(bgColor);

            using (var divPaint = new SKPaint { Color = trackColor, Style = SKPaintStyle.Fill })
            {
                int divTop = Sc(4), divBottom = _height - Sc(4);
                canvas.DrawRect(pad, divTop, Sc(DividerW), divBottom - divTop, divPaint);
            }

            int row1 = pad;
            int row2 = pad + rowH + rowGap;
            int sepTop = Sc(4), sepBottom = _height - Sc(4);
            int curX = contentX;

            for (int ci = 0; ci < n; ci++)
            {
                if (ci > 0)
                {
                    int sepX = curX - Sc(SepTitleGap);
                    using var sepPaint = new SKPaint { Color = sepColor, StrokeWidth = 1f };
                    canvas.DrawLine(sepX, sepTop, sepX, sepBottom, sepPaint);
                }

                Column col = _columns[ci];
                DrawCell(canvas, col.Primary, curX, row1, rowH, colLabelW[ci], barW, barH, labelGap, barPctGap, colPctW[ci], colRemainW[ci],
                    font, boldFont, trackColor, textColor, mutedColor, warnColor, errorColor);

                if (col.Secondary is not null)
                {
                    DrawCell(canvas, col.Secondary, curX, row2, rowH, colLabelW[ci], barW, barH, labelGap, barPctGap, colPctW[ci], colRemainW[ci],
                        font, boldFont, trackColor, textColor, mutedColor, warnColor, errorColor);
                }

                curX += colCellW[ci] + colGap;
            }

            canvas.Flush();
        }

        _lastRemainSig = RemainingSignature();
        PresentCachedDib();
    }

    private void DrawCell(
        SKCanvas canvas,
        Cell cell,
        int x,
        int y,
        int rowH,
        int labelW,
        int barW,
        int barH,
        int labelGap,
        int barPctGap,
        int pctW,
        int remainW,
        SKFont font,
        SKFont boldFont,
        SKColor trackColor,
        SKColor textColor,
        SKColor mutedColor,
        SKColor warnColor,
        SKColor errorColor)
    {
        SKFontMetrics fm = font.Metrics;
        float baseline = y + (rowH - (fm.Descent + fm.Ascent)) / 2f;

        using (var labelPaint = new SKPaint { IsAntialias = true, Color = ToSk(cell.LabelColor) })
            canvas.DrawText(cell.Label, x, baseline, SKTextAlign.Left, font, labelPaint);

        int bx = x + labelW + labelGap;
        int by = y + (rowH - barH) / 2;
        float radius = Math.Max(1.5f, barH / 2f);

        using (var trackPaint = new SKPaint { IsAntialias = true, Color = trackColor, Style = SKPaintStyle.Fill })
            canvas.DrawRoundRect(new SKRect(bx, by, bx + barW, by + barH), radius, radius, trackPaint);

        if (!cell.IsError && cell.Percent is double pct && pct > 0)
        {
            float fillW = Math.Clamp((float)(barW * (pct / 100.0)), 0f, barW);
            using var fillPaint = new SKPaint { IsAntialias = true, Color = ToSk(cell.Accent), Style = SKPaintStyle.Fill };
            canvas.DrawRoundRect(new SKRect(bx, by, bx + fillW, by + barH), radius, radius, fillPaint);
        }

        int px = bx + barW + barPctGap;
        string pctStr = PctText(cell);
        SKColor pctColor = cell.IsError ? errorColor
            : cell.Percent is double p && p <= 20 ? warnColor
            : textColor;
        using (var pctPaint = new SKPaint { IsAntialias = true, Color = pctColor })
            canvas.DrawText(pctStr, px, baseline, SKTextAlign.Left, boldFont, pctPaint);

        if (remainW > 0)
        {
            string rem = RemainText(cell);
            if (!string.IsNullOrEmpty(rem))
            {
                int rx = px + pctW + Sc(PctRemainGap);
                using var remPaint = new SKPaint { IsAntialias = true, Color = mutedColor };
                canvas.DrawText(rem, rx, baseline, SKTextAlign.Left, font, remPaint);
            }
        }
    }

    private bool EnsureDib(int width, int height)
    {
        if (_dibDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero && _dibBits != IntPtr.Zero
            && _dibWidth == width && _dibHeight == height)
        {
            return true;
        }

        ReleaseCachedDib();

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return false;

        try
        {
            IntPtr memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                return false;

            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };

            IntPtr hBitmap = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                if (hBitmap != IntPtr.Zero)
                    DeleteObject(hBitmap);
                DeleteDC(memDc);
                return false;
            }

            _dibDc = memDc;
            _dibBitmap = hBitmap;
            _dibOldBitmap = SelectObject(memDc, hBitmap);
            _dibBits = bits;
            _dibWidth = width;
            _dibHeight = height;
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseCachedDib()
    {
        if (_dibDc != IntPtr.Zero && _dibOldBitmap != IntPtr.Zero)
            SelectObject(_dibDc, _dibOldBitmap);
        if (_dibBitmap != IntPtr.Zero)
            DeleteObject(_dibBitmap);
        if (_dibDc != IntPtr.Zero)
            DeleteDC(_dibDc);

        _dibDc = IntPtr.Zero;
        _dibBitmap = IntPtr.Zero;
        _dibOldBitmap = IntPtr.Zero;
        _dibBits = IntPtr.Zero;
        _dibWidth = 0;
        _dibHeight = 0;
    }

    private void PresentCachedDib()
    {
        if (_dibDc == IntPtr.Zero || _dibWidth <= 0 || _dibHeight <= 0)
            return;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return;

        try
        {
            var size = new SIZE { cx = _dibWidth, cy = _dibHeight };
            var src = new POINT { X = 0, Y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA,
            };
            UpdateLayeredWindow(_window.Handle, screenDc, IntPtr.Zero, ref size, _dibDc, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private IntPtr? HandleMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TASKBARCREATED)
        {
            _embedded = false;
            if (_visible)
                RefreshVisual();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WM_LBUTTONDOWN:
            {
                (int cx, _) = NativeMessageWindow.GetCursorPosition();
                _dragging = true;
                _dragMoved = false;
                _dragStartCursorX = cx;
                _dragStartOffset = _offset;
                SetCapture(_window.Handle);
                return IntPtr.Zero;
            }
            case WM_MOUSEMOVE:
            {
                if (_dragging && ((long)wParam & MK_LBUTTON) != 0)
                {
                    (int cx, _) = NativeMessageWindow.GetCursorPosition();
                    int deltaPx = _dragStartCursorX - cx;
                    if (!_dragMoved && Math.Abs(deltaPx) >= Sc(DragThresholdDip))
                        _dragMoved = true;
                    if (_dragMoved)
                    {
                        int nextOffset = Math.Max(0, _dragStartOffset + (int)Math.Round(deltaPx / _scale));
                        if (nextOffset != _offset)
                        {
                            _offset = nextOffset;
                            Position();
                        }
                    }
                }
                return IntPtr.Zero;
            }
            case WM_LBUTTONUP:
            {
                if (_dragging)
                {
                    _dragging = false;
                    ReleaseCapture();
                    if (_dragMoved)
                        _onOffsetChanged(_offset);
                    else
                        _onLeftClick();
                }
                return IntPtr.Zero;
            }
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
            {
                (int cx, int cy) = NativeMessageWindow.GetCursorPosition();
                _onRightClick?.Invoke(cx, cy);
                return IntPtr.Zero;
            }
            case WM_DISPLAYCHANGE:
            case WM_DPICHANGED:
            case WM_DPICHANGED_BEFOREPARENT:
            case WM_DPICHANGED_AFTERPARENT:
            {
                if (_visible)
                    RefreshVisual();
                return IntPtr.Zero;
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _repositionTimer.Stop();
        ReleaseCachedDib();
        _window.Dispose();
    }
}
