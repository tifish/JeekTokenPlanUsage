using System.Runtime.InteropServices;
using Avalonia.Media;
using SkiaSharp;

namespace JeekTokenPlanUsage;

/// Owned Win32 HICON handle produced by <see cref="IconRenderer"/>.
public sealed class NativeIcon : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private IntPtr _handle;

    public NativeIcon(IntPtr handle)
    {
        _handle = handle;
    }

    public IntPtr Handle => _handle;

    public void Dispose()
    {
        IntPtr h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero)
            DestroyIcon(h);
    }
}

/// Renders a tray icon as a colored rounded badge whose border color identifies
/// the provider + window, with a large white remaining-quota percentage number.
/// When remaining quota is low (<= 20%) the number turns amber as a warning.
/// Uses SkiaSharp + Win32 CreateIconIndirect (zero System.Drawing dependency).
public static class IconRenderer
{
    private const int Size = 48;
    private const int LowRemainingWarnThreshold = 20;
    private const float FrameThickness = 5f;

    private static readonly SKColor NumberBackground = new(0, 0, 0, 255);
    private static readonly SKColor White = new(255, 255, 255, 255);
    private static readonly SKColor WarnAmber = new(255, 214, 10, 255);
    private static readonly SKColor PauseBadgeBackground = new(0, 0, 0, 230);
    private static readonly SKColor PauseBadgeFrame = new(255, 255, 255, 210);

    private const float GlyphEm = 64f;
    private static readonly SKRect NumberArea = new(6, 6, Size - 6, Size - 6);
    private static readonly SKTypeface BoldTypeface =
        SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;
    private static readonly float NumberScale = ComputeReferenceScale();

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, IntPtr lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    /// Formats a remaining-quota percentage for the tray badge and determines
    /// whether the low-remaining amber warning applies.
    internal static (string Text, bool IsWarn) FormatRemainingBadge(
        double? remainingPercent,
        bool isError,
        string placeholder = "--")
    {
        if (isError || remainingPercent is null)
            return (placeholder, false);

        int value = Math.Clamp((int)Math.Round(remainingPercent.Value), 0, 100);
        return (value.ToString(), value <= LowRemainingWarnThreshold);
    }

    /// Builds a Win32 HICON whose colored frame identifies the provider/window;
    /// the interior is dark and the remaining-quota percentage is drawn white
    /// (or amber when <= 20% remains). Caller owns the returned NativeIcon.
    public static NativeIcon Render(
        Color frameColor,
        double? remainingPercent,
        bool isError,
        string placeholder = "--",
        bool isPaused = false)
    {
        (string text, bool isWarn) = FormatRemainingBadge(remainingPercent, isError, placeholder);
        SKColor textColor = isWarn ? WarnAmber : White;
        SKColor skFrame = new(frameColor.R, frameColor.G, frameColor.B, frameColor.A);

        var info = new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmp = new SKBitmap(info);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            DrawNumberBackground(canvas);
            DrawFrame(canvas, skFrame);
            DrawNumber(canvas, text, textColor);
            if (isPaused)
                DrawPauseBadge(canvas);
            canvas.Flush();
        }

        return CreateNativeIcon(bmp);
    }

    private static void DrawNumberBackground(SKCanvas canvas)
    {
        float inset = FrameThickness;
        var rect = new SKRect(inset, inset, Size - inset, Size - inset);
        float radius = Size * 0.16f;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = NumberBackground,
        };
        canvas.DrawRoundRect(rect, radius, radius, paint);
    }

    private static void DrawFrame(SKCanvas canvas, SKColor color)
    {
        float inset = FrameThickness / 2f;
        var rect = new SKRect(inset, inset, Size - inset, Size - inset);
        float radius = Size * 0.22f;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = FrameThickness,
            StrokeJoin = SKStrokeJoin.Round,
            Color = color,
        };
        canvas.DrawRoundRect(rect, radius, radius, paint);
    }

    private static void DrawPauseBadge(SKCanvas canvas)
    {
        const float badgeSize = 18f;
        float left = Size - badgeSize - 2f;
        float top = 2f;
        float cx = left + badgeSize / 2f;
        float cy = top + badgeSize / 2f;
        float r = badgeSize / 2f;

        using (var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = PauseBadgeBackground })
            canvas.DrawCircle(cx, cy, r, fill);
        using (var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, Color = PauseBadgeFrame })
            canvas.DrawCircle(cx, cy, r, stroke);

        const float barWidth = 3.3f;
        const float barHeight = 9.8f;
        const float gap = 3.2f;
        float x = left + (badgeSize - barWidth * 2f - gap) / 2f;
        float y = top + (badgeSize - barHeight) / 2f;
        using var barPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = White };
        canvas.DrawRoundRect(new SKRect(x, y, x + barWidth, y + barHeight), 1.3f, 1.3f, barPaint);
        canvas.DrawRoundRect(new SKRect(x + barWidth + gap, y, x + barWidth * 2f + gap, y + barHeight), 1.3f, 1.3f, barPaint);
    }

    private static void DrawNumber(SKCanvas canvas, string text, SKColor color)
    {
        using var font = new SKFont(BoldTypeface, GlyphEm) { Edging = SKFontEdging.Antialias };
        using SKPath? path = font.GetTextPath(text, new SKPoint(0, 0));
        if (path is null)
            return;

        SKRect b = path.TightBounds;
        if (b.Width <= 0 || b.Height <= 0)
            return;

        float scale = NumberScale;
        if (b.Width * scale > NumberArea.Width)
            scale = NumberArea.Width / b.Width;

        float dx = NumberArea.Left + (NumberArea.Width - b.Width * scale) / 2f;
        float dy = NumberArea.Top + (NumberArea.Height - b.Height * scale) / 2f;

        canvas.Save();
        canvas.Translate(dx, dy);
        canvas.Scale(scale, scale);
        canvas.Translate(-b.Left, -b.Top);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    private static float ComputeReferenceScale()
    {
        using var font = new SKFont(BoldTypeface, GlyphEm);
        using SKPath? path = font.GetTextPath("88", new SKPoint(0, 0));
        if (path is null)
            return 0.5f;
        SKRect b = path.TightBounds;
        if (b.Width <= 0 || b.Height <= 0)
            return 0.5f;
        return Math.Min(NumberArea.Width / b.Width, NumberArea.Height / b.Height);
    }

    private static unsafe NativeIcon CreateNativeIcon(SKBitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;

        var bmi = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // top-down DIB matching Skia's row order
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };

        IntPtr hColor = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero || bits == IntPtr.Zero)
            throw new InvalidOperationException("CreateDIBSection failed while creating tray icon.");

        IntPtr hMask = IntPtr.Zero;
        try
        {
            long byteCount = (long)w * h * 4;
            Buffer.MemoryCopy((void*)bmp.GetPixels(), (void*)bits, byteCount, byteCount);

            hMask = CreateBitmap(w, h, 1, 1, IntPtr.Zero);
            var iconInfo = new ICONINFO
            {
                fIcon = true,
                hbmColor = hColor,
                hbmMask = hMask,
            };

            IntPtr hIcon = CreateIconIndirect(ref iconInfo);
            if (hIcon == IntPtr.Zero)
                throw new InvalidOperationException("CreateIconIndirect failed while creating tray icon.");
            return new NativeIcon(hIcon);
        }
        finally
        {
            if (hMask != IntPtr.Zero)
                DeleteObject(hMask);
            DeleteObject(hColor);
        }
    }
}
