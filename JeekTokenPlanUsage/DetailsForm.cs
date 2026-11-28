using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Borderless popup styled after T3 Code's Usage -> Limits card view:
/// per-provider sections with rounded window cards showing remaining %,
/// even-pace tick bars, pace icons, and refill countdown pills.
internal sealed class DetailsForm : Form
{
    public sealed record WindowItem(
        string Label,
        bool LongDate,
        UsageMetric Metric);

    public sealed record ProviderSection(
        string ProviderId,
        string ProviderName,
        Color AccentColor,
        IReadOnlyList<WindowItem> Windows,
        string? Error);

    private sealed record HoverRegion(Rectangle Bounds, string Tooltip);

    // Layout metrics in DIPs (scaled by DeviceDpi / 96.0).
    private const int PanelWidthDip = 436;
    private const int OuterPadDip = 14;
    private const int SectionGapDip = 14;
    private const int HeaderHeightDip = 22;
    private const int HeaderToCardGapDip = 6;
    private const int CardGapDip = 7;
    private const int CardPadXDip = 13;
    private const int CardPadYDip = 10;
    private const int CardHeightDip = 60;
    private const int StatusCardHeightDip = 40;
    private const int CardRadiusDip = 8;
    private const int LeftColWidthDip = 146;
    private const int ColGapDip = 14;
    private const int BarHeightDip = 30;
    private const int BarRadiusDip = 6;

    private readonly Panel _canvas;
    private readonly ToolTip _toolTip;
    private readonly List<HoverRegion> _hoverRegions = new();
    private IReadOnlyList<ProviderSection> _sections = Array.Empty<ProviderSection>();
    private DateTime _lastHideUtc = DateTime.MinValue;
    private DateTime _shownUtc = DateTime.MinValue;
    private int _contentHeightPx;
    private int _scrollY;
    private string? _activeTooltip;

    private LowLevelMouseProc? _hookProc;
    private IntPtr _hookId = IntPtr.Zero;

    public DetailsForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        DoubleBuffered = true;

        _toolTip = new ToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 250,
            ReshowDelay = 100,
            ShowAlways = true,
        };

        _canvas = new BufferedPanel { Dock = DockStyle.Fill };
        _canvas.Paint += OnCanvasPaint;
        _canvas.MouseMove += OnCanvasMouseMove;
        _canvas.MouseLeave += (_, _) => ClearTooltip();
        _canvas.MouseWheel += OnCanvasMouseWheel;
        Controls.Add(_canvas);

        ApplyThemeColors();

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Hide();
        };
    }

    internal IReadOnlyList<ProviderSection> CurrentSections => _sections;

    public bool WasRecentlyHidden(int withinMs = 250) =>
        (DateTime.UtcNow - _lastHideUtc).TotalMilliseconds < withinMs;

    public void NotifyThemeChanged()
    {
        ApplyThemeColors();
        _canvas.Invalidate();
    }

    public void UpdateSections(IReadOnlyList<ProviderSection> sections)
    {
        _sections = sections;
        ResizeForContent();
        _canvas.Invalidate();
    }

    public void ShowAt(Point cursor, IReadOnlyList<ProviderSection> sections)
    {
        Rectangle screen = Screen.FromPoint(cursor).WorkingArea;

        // Place on target monitor before measuring DPI-scaled layout.
        Location = cursor;
        _ = Handle;
        _scrollY = 0;
        _sections = sections;
        Size target = ComputeFormSize(screen.Height);
        Size = target;

        int x = cursor.X - target.Width / 2;
        x = Math.Clamp(x, screen.Left + 8, screen.Right - target.Width - 8);
        int y = cursor.Y - target.Height - 8;
        if (y < screen.Top + 8)
            y = cursor.Y + 24;
        y = Math.Clamp(y, screen.Top + 8, screen.Bottom - target.Height - 8);

        Location = new Point(x, y);
        _shownUtc = DateTime.UtcNow;
        Show();
        ForceForeground();
        InstallMouseHook();
        _canvas.Invalidate();
    }

    /// Renders the current sections into an offscreen bitmap (used by Debug MCP probes).
    internal Bitmap RenderToBitmap(DateTimeOffset? nowOverride = null)
    {
        float scale = ScaleFactor();
        int width = Math.Max(1, Sc(PanelWidthDip, scale));
        int height = Math.Max(1, MeasureContentHeight(scale));
        var bmp = new Bitmap(width, height);
        using Graphics g = Graphics.FromImage(bmp);
        PaintContent(g, width, height, 0, nowOverride ?? DateTimeOffset.UtcNow, collectHover: false);
        return bmp;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            _lastHideUtc = DateTime.UtcNow;
            ClearTooltip();
            UninstallMouseHook();
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Complement WH_MOUSE_LL: clicking an elevated window (blocked by UIPI from a
        // medium-IL mouse hook) or switching apps via Alt+Tab still deactivates the form.
        // The short grace window prevents an immediate shell focus-steal on tray click
        // from dismissing the popup before the user sees it.
        if (Visible && (DateTime.UtcNow - _shownUtc).TotalMilliseconds >= 250)
            Hide();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ResizeForContent();
        _canvas.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UninstallMouseHook();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ApplyThemeColors()
    {
        Palette p = CurrentPalette();
        BackColor = p.Canvas;
        ForeColor = p.Foreground;
        _canvas.BackColor = p.Canvas;
    }

    private float ScaleFactor() => Math.Clamp(DeviceDpi / 96f, 1f, 3f);

    private static int Sc(int dip, float scale) => (int)Math.Round(dip * scale);

    private void ResizeForContent()
    {
        Rectangle screen = Screen.FromControl(this).WorkingArea;
        Size next = ComputeFormSize(screen.Height);
        if (Size != next)
            Size = next;
        ClampScroll();
    }

    private Size ComputeFormSize(int screenWorkingHeight)
    {
        float scale = ScaleFactor();
        _contentHeightPx = MeasureContentHeight(scale);
        int maxH = Math.Max(Sc(220, scale), (int)(screenWorkingHeight * 0.72));
        int w = Sc(PanelWidthDip, scale);
        int h = Math.Min(_contentHeightPx, maxH);
        return new Size(w, Math.Max(h, Sc(72, scale)));
    }

    private int MeasureContentHeight(float scale)
    {
        int pad = Sc(OuterPadDip, scale);
        int sectionGap = Sc(SectionGapDip, scale);
        int headerH = Sc(HeaderHeightDip, scale);
        int headerGap = Sc(HeaderToCardGapDip, scale);
        int cardGap = Sc(CardGapDip, scale);
        int cardH = Sc(CardHeightDip, scale);
        int statusH = Sc(StatusCardHeightDip, scale);

        if (_sections.Count == 0)
            return pad * 2 + statusH;

        int y = pad;
        for (int i = 0; i < _sections.Count; i++)
        {
            if (i > 0)
                y += sectionGap;
            y += headerH + headerGap;
            ProviderSection s = _sections[i];
            if (s.Error is not null || s.Windows.Count == 0)
            {
                y += statusH;
            }
            else
            {
                y += s.Windows.Count * cardH + Math.Max(0, s.Windows.Count - 1) * cardGap;
            }
        }
        return y + pad;
    }

    private void OnCanvasPaint(object? sender, PaintEventArgs e)
    {
        PaintContent(e.Graphics, _canvas.ClientSize.Width, _canvas.ClientSize.Height, _scrollY, DateTimeOffset.UtcNow, collectHover: true);
    }

    private void PaintContent(
        Graphics g,
        int width,
        int height,
        int scrollY,
        DateTimeOffset now,
        bool collectHover)
    {
        float scale = ScaleFactor();
        Palette pal = CurrentPalette();

        g.Clear(pal.Canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (collectHover)
            _hoverRegions.Clear();

        int pad = Sc(OuterPadDip, scale);
        int sectionGap = Sc(SectionGapDip, scale);
        int headerH = Sc(HeaderHeightDip, scale);
        int headerGap = Sc(HeaderToCardGapDip, scale);
        int cardGap = Sc(CardGapDip, scale);
        int cardH = Sc(CardHeightDip, scale);
        int statusH = Sc(StatusCardHeightDip, scale);
        int cardRadius = Sc(CardRadiusDip, scale);
        bool hasScrollbar = _contentHeightPx > height;
        int scrollbarReserve = hasScrollbar ? Sc(8, scale) : 0;
        int contentW = width - pad * 2 - scrollbarReserve;

        // Use pixel units so layout stays consistent across DPI levels.
        using var fHeader = new Font("Segoe UI Semibold", 13f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fLabel = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fBigPct = new Font("Segoe UI", 22f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fUnit = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fPill = new Font("Segoe UI", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fStatus = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);

        int y = pad - scrollY;
        for (int si = 0; si < _sections.Count; si++)
        {
            if (si > 0)
                y += sectionGap;

            ProviderSection section = _sections[si];
            Color accent = ResolveProviderAccent(section.ProviderId, section.AccentColor, pal.IsDark);

            // Provider section header: small rounded badge + title.
            int badgeSize = Sc(14, scale);
            int badgeY = y + (headerH - badgeSize) / 2;
            using (var badgeBrush = new SolidBrush(accent))
                FillRoundedRect(g, badgeBrush, new RectangleF(pad, badgeY, badgeSize, badgeSize), Sc(4, scale));
            DrawProviderGlyph(g, section.ProviderName, new RectangleF(pad, badgeY, badgeSize, badgeSize), pal.IsDark);

            using (var titleBrush = new SolidBrush(pal.Foreground))
            using (var fmt = LeftMiddleFormat())
            {
                g.DrawString(
                    section.ProviderName,
                    fHeader,
                    titleBrush,
                    new RectangleF(pad + badgeSize + Sc(8, scale), y, contentW - badgeSize - Sc(8, scale), headerH),
                    fmt);
            }

            y += headerH + headerGap;

            if (section.Error is not null || section.Windows.Count == 0)
            {
                var cardRect = new Rectangle(pad, y, contentW, statusH);
                bool isErr = section.Error is not null;
                DrawCardFrame(g, cardRect, cardRadius, pal.CardBackground, isErr ? pal.ErrorBorder : pal.CardBorder);

                if (isErr)
                {
                    int stripW = Sc(3, scale);
                    using var errStrip = new SolidBrush(pal.ErrorText);
                    FillRoundedRect(g, errStrip, new RectangleF(cardRect.X + Sc(6, scale), cardRect.Y + Sc(8, scale), stripW, cardRect.Height - Sc(16, scale)), stripW / 2f);
                }

                string text = section.Error ?? Strings.Tray_NoData;
                using var statusBrush = new SolidBrush(isErr ? pal.ErrorText : pal.Muted);
                using var fmt = LeftMiddleFormat(ellipsis: true);
                int textX = cardRect.X + Sc(isErr ? 16 : CardPadXDip, scale);
                g.DrawString(text, fStatus, statusBrush, new RectangleF(textX, cardRect.Y, cardRect.Right - textX - Sc(CardPadXDip, scale), cardRect.Height), fmt);

                if (collectHover && isErr)
                    _hoverRegions.Add(new HoverRegion(cardRect, text));

                y += statusH;
                continue;
            }

            for (int wi = 0; wi < section.Windows.Count; wi++)
            {
                if (wi > 0)
                    y += cardGap;

                WindowItem item = section.Windows[wi];
                var cardRect = new Rectangle(pad, y, contentW, cardH);
                DrawWindowCard(
                    g,
                    cardRect,
                    cardRadius,
                    accent,
                    item,
                    now,
                    scale,
                    pal,
                    fLabel,
                    fBigPct,
                    fUnit,
                    fPill,
                    collectHover);
                y += cardH;
            }
        }

        // Slim custom scrollbar when overflowing.
        if (hasScrollbar && _contentHeightPx > 0)
        {
            int trackX = width - Sc(6, scale);
            int trackTop = Sc(6, scale);
            int trackH = height - Sc(12, scale);
            int thumbH = Math.Max(Sc(24, scale), (int)(trackH * ((double)height / _contentHeightPx)));
            int maxScroll = Math.Max(1, _contentHeightPx - height);
            int thumbY = trackTop + (int)((trackH - thumbH) * ((double)scrollY / maxScroll));
            using var thumbBrush = new SolidBrush(pal.ScrollbarThumb);
            FillRoundedRect(g, thumbBrush, new RectangleF(trackX, thumbY, Sc(3, scale), thumbH), Sc(2, scale));
        }

        // Crisp 1px outer popup border.
        using var borderPen = new Pen(pal.PopupBorder, 1f);
        g.DrawRectangle(borderPen, 0, 0, width - 1, height - 1);
    }

    private void DrawWindowCard(
        Graphics g,
        Rectangle cardRect,
        int cardRadius,
        Color accent,
        WindowItem item,
        DateTimeOffset now,
        float scale,
        Palette pal,
        Font fLabel,
        Font fBigPct,
        Font fUnit,
        Font fPill,
        bool collectHover)
    {
        DrawCardFrame(g, cardRect, cardRadius, pal.CardBackground, pal.CardBorder);

        int padX = Sc(CardPadXDip, scale);
        int padY = Sc(CardPadYDip, scale);
        int leftW = Sc(LeftColWidthDip, scale);
        int colGap = Sc(ColGapDip, scale);

        int remaining = UsageFormatting.RemainingPercent(item.Metric.Utilization);
        int? timeLeft = UsageFormatting.PaceRemainingPercent(item.Metric, now);
        LimitPace? pace = UsageFormatting.PaceOf(item.Metric, now);

        // Left column: window title on top, big "XX% left" + pace icon below.
        int leftX = cardRect.X + padX;
        int labelH = Sc(16, scale);
        using (var labelBrush = new SolidBrush(pal.Muted))
        using (var fmt = LeftMiddleFormat(ellipsis: true))
        {
            g.DrawString(item.Label, fLabel, labelBrush, new RectangleF(leftX, cardRect.Y + padY - Sc(1, scale), leftW, labelH), fmt);
        }

        string pctText = $"{remaining}%";
        int metricTop = cardRect.Y + padY + labelH;
        int metricH = cardRect.Bottom - padY - metricTop + Sc(2, scale);
        Color pctColor = remaining <= 20 ? pal.WarnText : pal.Foreground;

        float pctWidth;
        using (var meas = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
        {
            pctWidth = g.MeasureString(pctText, fBigPct, PointF.Empty, meas).Width;
            using var pctBrush = new SolidBrush(pctColor);
            using var fmt = LeftMiddleFormat();
            g.DrawString(pctText, fBigPct, pctBrush, new RectangleF(leftX, metricTop, pctWidth + Sc(4, scale), metricH), fmt);
        }

        string leftWord = Strings.Panel_Left;
        float unitX = leftX + pctWidth + Sc(5, scale);
        float unitWidth;
        using (var meas = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
        {
            unitWidth = g.MeasureString(leftWord, fUnit, PointF.Empty, meas).Width;
            using var unitBrush = new SolidBrush(pal.Muted);
            using var fmt = LeftMiddleFormat();
            g.DrawString(leftWord, fUnit, unitBrush, new RectangleF(unitX, metricTop + Sc(3, scale), unitWidth + Sc(4, scale), metricH - Sc(3, scale)), fmt);
        }

        if (pace is LimitPace p)
        {
            int iconSize = Sc(13, scale);
            float iconX = unitX + unitWidth + Sc(6, scale);
            float iconY = metricTop + (metricH - iconSize) / 2f + Sc(2, scale);
            if (iconX + iconSize <= leftX + leftW + Sc(6, scale))
                DrawPaceIcon(g, p, new RectangleF(iconX, iconY, iconSize, iconSize), pal);
        }

        // Right column: T3 Code rounded progress bar with pace gap + tick + refill pill.
        int barX = leftX + leftW + colGap;
        int barW = Math.Max(Sc(60, scale), cardRect.Right - padX - barX);
        int barH = Sc(BarHeightDip, scale);
        int barY = cardRect.Y + (cardRect.Height - barH) / 2;
        int barRadius = Sc(BarRadiusDip, scale);
        var barRect = new RectangleF(barX, barY, barW, barH);

        float? tickX = null;
        if (timeLeft is int tl)
        {
            float margin = Sc(3, scale);
            tickX = Math.Clamp(barX + barW * (tl / 100f), barX + margin, barX + barW - margin);
        }

        // Clip both track and fill around the pace tick gap (mirrors T3 Code's clipPath gap).
        GraphicsState saved = g.Save();
        if (tickX is float tx)
        {
            float halfGap = Sc(3, scale);
            using var clipRegion = new Region(new RectangleF(barX - 1, barY - 1, barW + 2, barH + 2));
            clipRegion.Exclude(new RectangleF(tx - halfGap, barY - 2, halfGap * 2, barH + 4));
            g.SetClip(clipRegion, CombineMode.Intersect);
        }

        using (var trackBrush = new SolidBrush(pal.Track))
            FillRoundedRect(g, trackBrush, barRect, barRadius);

        if (remaining > 0)
        {
            float fillW = Math.Max(barRadius * 2f, barW * (remaining / 100f));
            fillW = Math.Min(fillW, barW);
            using GraphicsPath outerClip = CreateRoundedRectPath(barRect, barRadius);
            g.SetClip(outerClip, CombineMode.Intersect);
            Color fillColor = Color.FromArgb(pal.IsDark ? 105 : 95, accent);
            using var fillBrush = new SolidBrush(fillColor);
            FillRoundedRect(g, fillBrush, new RectangleF(barX, barY, fillW, barH), barRadius);
        }

        g.Restore(saved);

        // Draw crisp vertical even-pace tick centered in the gap.
        if (tickX is float tickPos)
        {
            float tickW = Math.Max(2f, 2f * scale);
            float tickInset = Sc(2, scale);
            using var tickBrush = new SolidBrush(pal.PaceTick);
            FillRoundedRect(
                g,
                tickBrush,
                new RectangleF(tickPos - tickW / 2f, barY + tickInset, tickW, barH - tickInset * 2f),
                tickW / 2f);
        }

        // Refill countdown pill pinned right inside the bar (matches T3 Code's `↻ 2h 15m` pill).
        string pillText = UsageFormatting.FormatRefillPill(item.Metric.ResetsAt, now);
        if (!string.IsNullOrEmpty(pillText))
        {
            using var meas = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
            SizeF textSize = g.MeasureString(pillText, fPill, PointF.Empty, meas);
            float pillPadX = Sc(6, scale);
            float pillH = Math.Min(barH - Sc(8, scale), textSize.Height + Sc(4, scale));
            float pillW = Math.Min(barW - Sc(10, scale), textSize.Width + pillPadX * 2);
            float pillX = barRect.Right - pillW - Sc(5, scale);
            float pillY = barY + (barH - pillH) / 2f;
            var pillRect = new RectangleF(pillX, pillY, pillW, pillH);

            using (var pillBg = new SolidBrush(pal.PillBackground))
                FillRoundedRect(g, pillBg, pillRect, Sc(4, scale));
            using (var pillBrush = new SolidBrush(pal.Foreground))
            using (var fmt = CenterMiddleFormat())
                g.DrawString(pillText, fPill, pillBrush, pillRect, fmt);
        }

        if (collectHover)
        {
            string tip = BuildWindowTooltip(item, remaining, timeLeft, pace, now);
            _hoverRegions.Add(new HoverRegion(cardRect, tip));
        }
    }

    private static string BuildWindowTooltip(
        WindowItem item,
        int remaining,
        int? timeLeft,
        LimitPace? pace,
        DateTimeOffset now)
    {
        var lines = new List<string>(4);
        if (timeLeft is int tl)
        {
            lines.Add(string.Format(Strings.Panel_TooltipLeftWithPace, remaining, tl));
            lines.Add(Strings.Panel_TooltipEvenPaceHint);
        }
        else
        {
            lines.Add(string.Format(Strings.Panel_TooltipLeftOnly, remaining));
        }

        if (pace is LimitPace p)
        {
            lines.Add(p switch
            {
                LimitPace.Ahead => Strings.Panel_PaceAhead,
                LimitPace.Under => Strings.Panel_PaceUnder,
                _ => Strings.Panel_PaceOn,
            });
        }

        if (UsageFormatting.FormatResetParts(item.Metric.ResetsAt, item.LongDate, now) is { } reset)
            lines.Add(string.Format(Strings.Panel_TooltipResets, reset.Absolute, reset.Remaining));

        return string.Join(Environment.NewLine, lines);
    }

    private static void DrawPaceIcon(Graphics g, LimitPace pace, RectangleF r, Palette pal)
    {
        Color color = pace switch
        {
            LimitPace.Ahead => pal.WarnText,
            LimitPace.Under => pal.GoodText,
            _ => pal.Muted,
        };
        float stroke = Math.Max(1.4f, r.Width / 9f);
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        if (pace == LimitPace.Ahead)
        {
            // TrendingUp icon (matches lucide TrendingUpIcon).
            PointF p1 = new(r.Left + r.Width * 0.12f, r.Top + r.Height * 0.74f);
            PointF p2 = new(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.44f);
            PointF p3 = new(r.Left + r.Width * 0.60f, r.Top + r.Height * 0.60f);
            PointF p4 = new(r.Left + r.Width * 0.88f, r.Top + r.Height * 0.28f);
            g.DrawLines(pen, new[] { p1, p2, p3, p4 });
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.64f, r.Top + r.Height * 0.28f),
                p4,
                new PointF(r.Left + r.Width * 0.88f, r.Top + r.Height * 0.52f),
            });
        }
        else if (pace == LimitPace.Under)
        {
            // TrendingDown icon (matches lucide TrendingDownIcon).
            PointF p1 = new(r.Left + r.Width * 0.12f, r.Top + r.Height * 0.28f);
            PointF p2 = new(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.58f);
            PointF p3 = new(r.Left + r.Width * 0.60f, r.Top + r.Height * 0.42f);
            PointF p4 = new(r.Left + r.Width * 0.88f, r.Top + r.Height * 0.74f);
            g.DrawLines(pen, new[] { p1, p2, p3, p4 });
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.64f, r.Top + r.Height * 0.74f),
                p4,
                new PointF(r.Left + r.Width * 0.88f, r.Top + r.Height * 0.50f),
            });
        }
        else
        {
            // Gauge icon (matches lucide GaugeIcon).
            RectangleF arcRect = new(r.Left + r.Width * 0.12f, r.Top + r.Height * 0.18f, r.Width * 0.76f, r.Height * 0.76f);
            g.DrawArc(pen, arcRect, 150, 240);
            PointF center = new(r.Left + r.Width * 0.50f, r.Top + r.Height * 0.60f);
            PointF needle = new(r.Left + r.Width * 0.72f, r.Top + r.Height * 0.38f);
            g.DrawLine(pen, center, needle);
        }
    }

    private static void DrawProviderGlyph(Graphics g, string providerName, RectangleF badge, bool dark)
    {
        if (string.IsNullOrEmpty(providerName))
            return;
        string initial = providerName[..1].ToUpperInvariant();
        using var font = new Font("Segoe UI", badge.Height * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(dark ? Color.FromArgb(245, 255, 255, 255) : Color.White);
        using var fmt = CenterMiddleFormat();
        g.DrawString(initial, font, brush, badge, fmt);
    }

    internal static Color ResolveProviderAccent(string providerId, Color fallback, bool dark) =>
        providerId switch
        {
            // Distinct provider accents across dark and light surfaces.
            "claude" => Color.FromArgb(217, 119, 87),     // #d97757
            "codex" => dark ? Color.FromArgb(110, 168, 255) : Color.FromArgb(42, 116, 228),
            "cursor" => Color.FromArgb(139, 139, 139),    // #8b8b8b
            "antigravity" => dark ? Color.FromArgb(46, 204, 118) : Color.FromArgb(22, 158, 88),
            "grok" => Color.FromArgb(156, 120, 245),
            _ => fallback,
        };

    private static void DrawCardFrame(Graphics g, Rectangle rect, int radius, Color fill, Color border)
    {
        var rf = new RectangleF(rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
        using GraphicsPath path = CreateRoundedRectPath(rf, radius);
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        using (var pen = new Pen(border, 1f))
            g.DrawPath(pen, path);
    }

    private static void FillRoundedRect(Graphics g, Brush brush, RectangleF rect, float radius)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
            return;
        float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.5f)
        {
            g.FillRectangle(brush, rect);
            return;
        }
        using GraphicsPath path = CreateRoundedRectPath(rect, r);
        g.FillPath(brush, path);
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF r, float radius)
    {
        float d = Math.Max(0.1f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static StringFormat LeftMiddleFormat(bool ellipsis = false) =>
        new(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
        };

    private static StringFormat CenterMiddleFormat() =>
        new(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };

    private void OnCanvasMouseMove(object? sender, MouseEventArgs e)
    {
        foreach (HoverRegion region in _hoverRegions)
        {
            if (region.Bounds.Contains(e.Location))
            {
                if (!string.Equals(_activeTooltip, region.Tooltip, StringComparison.Ordinal))
                {
                    _activeTooltip = region.Tooltip;
                    _toolTip.SetToolTip(_canvas, region.Tooltip);
                }
                return;
            }
        }
        ClearTooltip();
    }

    private void ClearTooltip()
    {
        if (_activeTooltip is null)
            return;
        _activeTooltip = null;
        _toolTip.SetToolTip(_canvas, string.Empty);
    }

    private void OnCanvasMouseWheel(object? sender, MouseEventArgs e)
    {
        if (_contentHeightPx <= _canvas.ClientSize.Height)
            return;
        int step = Sc(36, ScaleFactor());
        _scrollY -= Math.Sign(e.Delta) * step;
        ClampScroll();
        _canvas.Invalidate();
    }

    private void ClampScroll()
    {
        int maxScroll = Math.Max(0, _contentHeightPx - _canvas.ClientSize.Height);
        _scrollY = Math.Clamp(_scrollY, 0, maxScroll);
    }

    private static Palette CurrentPalette()
    {
        bool dark = Application.IsDarkModeEnabled;
        if (dark)
        {
            return new Palette(
                IsDark: true,
                Canvas: Color.FromArgb(24, 24, 27),
                CardBackground: Color.FromArgb(31, 31, 35),
                CardBorder: Color.FromArgb(52, 52, 60),
                PopupBorder: Color.FromArgb(63, 63, 72),
                Track: Color.FromArgb(46, 46, 54),
                Foreground: Color.FromArgb(244, 244, 245),
                Muted: Color.FromArgb(161, 161, 170),
                PaceTick: Color.FromArgb(244, 244, 245),
                PillBackground: Color.FromArgb(220, 20, 20, 24),
                WarnText: Color.FromArgb(250, 204, 21),
                GoodText: Color.FromArgb(74, 222, 128),
                ErrorText: Color.FromArgb(248, 113, 113),
                ErrorBorder: Color.FromArgb(127, 45, 45),
                ScrollbarThumb: Color.FromArgb(90, 161, 161, 170));
        }

        return new Palette(
            IsDark: false,
            Canvas: Color.FromArgb(255, 255, 255),
            CardBackground: Color.FromArgb(250, 250, 251),
            CardBorder: Color.FromArgb(228, 228, 231),
            PopupBorder: Color.FromArgb(212, 212, 216),
            Track: Color.FromArgb(232, 232, 236),
            Foreground: Color.FromArgb(24, 24, 27),
            Muted: Color.FromArgb(113, 113, 122),
            PaceTick: Color.FromArgb(24, 24, 27),
            PillBackground: Color.FromArgb(228, 255, 255, 255),
            WarnText: Color.FromArgb(180, 115, 0),
            GoodText: Color.FromArgb(22, 140, 68),
            ErrorText: Color.FromArgb(200, 38, 38),
            ErrorBorder: Color.FromArgb(242, 184, 184),
            ScrollbarThumb: Color.FromArgb(90, 113, 113, 122));
    }

    private readonly record struct Palette(
        bool IsDark,
        Color Canvas,
        Color CardBackground,
        Color CardBorder,
        Color PopupBorder,
        Color Track,
        Color Foreground,
        Color Muted,
        Color PaceTick,
        Color PillBackground,
        Color WarnText,
        Color GoodText,
        Color ErrorText,
        Color ErrorBorder,
        Color ScrollbarThumb);

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    private void InstallMouseHook()
    {
        if (_hookId != IntPtr.Zero)
            return;
        _hookProc = OnMouseHook;
        _hookId = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandleW(null), 0);
    }

    private void UninstallMouseHook()
    {
        if (_hookId == IntPtr.Zero)
            return;
        UnhookWindowsHookEx(_hookId);
        _hookId = IntPtr.Zero;
        _hookProc = null;
    }

    private IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN ||
                msg == WM_MBUTTONDOWN || msg == WM_NCLBUTTONDOWN)
            {
                MSLLHOOKSTRUCT data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (!Bounds.Contains(data.pt.X, data.pt.Y))
                    BeginInvoke(new Action(Hide));
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private void ForceForeground()
    {
        IntPtr fore = GetForegroundWindow();
        if (fore == Handle)
            return;

        uint foreThread = GetWindowThreadProcessId(fore, out _);
        uint currentThread = GetCurrentThreadId();
        if (foreThread == 0 || foreThread == currentThread)
        {
            SetForegroundWindow(Handle);
            return;
        }

        AttachThreadInput(foreThread, currentThread, true);
        try { SetForegroundWindow(Handle); }
        finally { AttachThreadInput(foreThread, currentThread, false); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_NCLBUTTONDOWN = 0x00A1;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
