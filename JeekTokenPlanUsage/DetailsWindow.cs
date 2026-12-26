using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Borderless Avalonia popup styled after T3 Code's Usage -> Limits card view:
/// per-provider sections with rounded window cards showing remaining %,
/// even-pace tick bars, pace icons, and refill countdown pills.
internal sealed class DetailsWindow : Window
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

    private sealed record Palette(
        bool IsDark,
        Color Canvas,
        Color PopupBorder,
        Color CardBackground,
        Color CardBorder,
        Color Foreground,
        Color Muted,
        Color Track,
        Color PaceTick,
        Color PillBackground,
        Color WarnText,
        Color GoodText,
        Color ErrorText,
        Color ErrorBorder);

    private const double PanelWidth = 436;

    private readonly Border _outerBorder;
    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _sectionsHost;

    private IReadOnlyList<ProviderSection> _sections = Array.Empty<ProviderSection>();
    private DateTime _lastHideUtc = DateTime.MinValue;
    private DateTime _shownUtc = DateTime.MinValue;

    public DetailsWindow()
    {
        Name = "DetailsWindow";
        Title = "JeekTokenPlanUsage";
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        _sectionsHost = new StackPanel
        {
            Spacing = 14,
            Margin = new Thickness(14),
        };

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _sectionsHost,
        };

        _outerBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _scrollViewer,
        };

        Content = _outerBorder;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HidePopup();
            }
        };

        Deactivated += (_, _) =>
        {
            if (IsVisible && (DateTime.UtcNow - _shownUtc).TotalMilliseconds >= 250)
                HidePopup();
        };

        RebuildVisuals(DateTimeOffset.UtcNow);
    }

    internal IReadOnlyList<ProviderSection> CurrentSections => _sections;

    public event Action? PopupHidden;

    public bool WasRecentlyHidden(int withinMs = 250) =>
        (DateTime.UtcNow - _lastHideUtc).TotalMilliseconds < withinMs;

    public void HidePopup()
    {
        if (!IsVisible)
            return;
        _lastHideUtc = DateTime.UtcNow;
        Hide();
        _sectionsHost.Children.Clear();
        _sections = Array.Empty<ProviderSection>();
        PopupHidden?.Invoke();
    }

    public void NotifyThemeChanged()
    {
        if (!IsVisible)
            return;
        RebuildVisuals(DateTimeOffset.UtcNow);
    }

    public void UpdateSections(IReadOnlyList<ProviderSection> sections)
    {
        if (!IsVisible)
            return;
        _sections = sections;
        RebuildVisuals(DateTimeOffset.UtcNow);
    }

    public void ShowAt(PixelPoint cursor, IReadOnlyList<ProviderSection> sections)
    {
        _sections = sections;
        Screen? screen = Screens.ScreenFromPoint(cursor) ?? Screens.Primary;
        PixelRect work = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        double scaling = screen?.Scaling ?? 1.0;

        _scrollViewer.MaxHeight = Math.Max(220, (work.Height / scaling) * 0.72);
        RebuildVisuals(DateTimeOffset.UtcNow);
        _scrollViewer.Offset = new Vector(0, 0);

        int estW = (int)Math.Ceiling(PanelWidth * scaling);
        int estH = (int)Math.Ceiling(Math.Min(MeasureEstimatedHeight(), _scrollViewer.MaxHeight) * scaling);
        Position = ComputePopupPosition(cursor, work, estW, estH);

        _shownUtc = DateTime.UtcNow;
        Show();
        WindowActivation.BringToForeground(this);

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible)
                return;
            double s = RenderScaling;
            int actualW = Math.Max(1, (int)Math.Ceiling(Bounds.Width * s));
            int actualH = Math.Max(1, (int)Math.Ceiling(Bounds.Height * s));
            Position = ComputePopupPosition(cursor, work, actualW, actualH);
            WindowActivation.BringToForeground(this);
        }, DispatcherPriority.Loaded);
    }

    private static PixelPoint ComputePopupPosition(PixelPoint cursor, PixelRect work, int width, int height)
    {
        int x = cursor.X - width / 2;
        x = Math.Clamp(x, work.X + 8, Math.Max(work.X + 8, work.Right - width - 8));
        int y = cursor.Y - height - 8;
        if (y < work.Y + 8)
            y = cursor.Y + 24;
        y = Math.Clamp(y, work.Y + 8, Math.Max(work.Y + 8, work.Bottom - height - 8));
        return new PixelPoint(x, y);
    }

    private double MeasureEstimatedHeight()
    {
        if (_sections.Count == 0)
            return 68;
        double h = 28;
        for (int i = 0; i < _sections.Count; i++)
        {
            if (i > 0) h += 14;
            h += 28;
            ProviderSection s = _sections[i];
            if (s.Error is not null || s.Windows.Count == 0)
                h += 42;
            else
                h += s.Windows.Count * 62 + Math.Max(0, s.Windows.Count - 1) * 7;
        }
        return h;
    }

    internal static Color ResolveProviderAccent(string providerId, Color fallback, bool dark) =>
        providerId switch
        {
            "claude" => Color.FromRgb(217, 119, 87),
            "codex" => dark ? Color.FromRgb(110, 168, 255) : Color.FromRgb(42, 116, 228),
            "antigravity" => dark ? Color.FromRgb(46, 204, 118) : Color.FromRgb(22, 158, 88),
            "grok" => Color.FromRgb(156, 120, 245),
            _ => fallback,
        };

    private static Palette CurrentPalette()
    {
        bool dark = SystemTheme.IsDarkTheme;
        if (dark)
        {
            return new Palette(
                IsDark: true,
                Canvas: Color.FromRgb(24, 24, 27),
                PopupBorder: Color.FromRgb(54, 54, 62),
                CardBackground: Color.FromRgb(32, 32, 37),
                CardBorder: Color.FromRgb(48, 48, 56),
                Foreground: Color.FromRgb(244, 244, 246),
                Muted: Color.FromRgb(158, 160, 170),
                Track: Color.FromRgb(46, 46, 54),
                PaceTick: Color.FromRgb(228, 228, 236),
                PillBackground: Color.FromArgb(200, 22, 22, 26),
                WarnText: Color.FromRgb(255, 198, 56),
                GoodText: Color.FromRgb(74, 222, 128),
                ErrorText: Color.FromRgb(248, 113, 113),
                ErrorBorder: Color.FromRgb(110, 48, 50));
        }

        return new Palette(
            IsDark: false,
            Canvas: Color.FromRgb(248, 249, 251),
            PopupBorder: Color.FromRgb(208, 212, 220),
            CardBackground: Color.FromRgb(255, 255, 255),
            CardBorder: Color.FromRgb(226, 230, 238),
            Foreground: Color.FromRgb(24, 26, 32),
            Muted: Color.FromRgb(106, 112, 124),
            Track: Color.FromRgb(234, 236, 242),
            PaceTick: Color.FromRgb(64, 68, 80),
            PillBackground: Color.FromArgb(215, 255, 255, 255),
            WarnText: Color.FromRgb(196, 118, 0),
            GoodText: Color.FromRgb(22, 152, 74),
            ErrorText: Color.FromRgb(210, 48, 48),
            ErrorBorder: Color.FromRgb(236, 176, 176));
    }

    private void RebuildVisuals(DateTimeOffset now)
    {
        Palette pal = CurrentPalette();
        _outerBorder.Background = new SolidColorBrush(pal.Canvas);
        _outerBorder.BorderBrush = new SolidColorBrush(pal.PopupBorder);

        _sectionsHost.Children.Clear();

        if (_sections.Count == 0)
        {
            _sectionsHost.Children.Add(BuildStatusCard(Strings.Tray_NoData, isError: false, pal));
            return;
        }

        foreach (ProviderSection section in _sections)
        {
            Color accent = ResolveProviderAccent(section.ProviderId, section.AccentColor, pal.IsDark);
            var sectionStack = new StackPanel { Spacing = 6 };

            // Provider header row: colored initial badge + name
            var badge = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(accent),
                Child = new TextBlock
                {
                    Text = string.IsNullOrEmpty(section.ProviderName) ? "?" : section.ProviderName[..1].ToUpperInvariant(),
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    badge,
                    new TextBlock
                    {
                        Text = section.ProviderName,
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(pal.Foreground),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
            sectionStack.Children.Add(headerRow);

            if (section.Error is not null || section.Windows.Count == 0)
            {
                sectionStack.Children.Add(BuildStatusCard(section.Error ?? Strings.Tray_NoData, section.Error is not null, pal));
            }
            else
            {
                var cardsStack = new StackPanel { Spacing = 7 };
                foreach (WindowItem item in section.Windows)
                    cardsStack.Children.Add(BuildWindowCard(accent, item, now, pal));
                sectionStack.Children.Add(cardsStack);
            }

            _sectionsHost.Children.Add(sectionStack);
        }
    }

    private static Control BuildStatusCard(string text, bool isError, Palette pal)
    {
        var grid = new Grid
        {
            ColumnDefinitions = isError ? new ColumnDefinitions("Auto,*") : new ColumnDefinitions("*"),
        };

        if (isError)
        {
            var strip = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 2, 10, 2),
                Background = new SolidColorBrush(pal.ErrorText),
            };
            grid.Children.Add(strip);
        }

        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = new SolidColorBrush(isError ? pal.ErrorText : pal.Muted),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (isError)
            Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var card = new Border
        {
            MinHeight = 40,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(pal.CardBackground),
            BorderBrush = new SolidColorBrush(isError ? pal.ErrorBorder : pal.CardBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(isError ? 8 : 13, 8, 13, 8),
            Child = grid,
        };

        if (isError)
            ToolTip.SetTip(card, text);

        return card;
    }

    private static Control BuildWindowCard(Color accent, WindowItem item, DateTimeOffset now, Palette pal)
    {
        int remaining = UsageFormatting.RemainingPercent(item.Metric.Utilization);
        int? timeLeft = UsageFormatting.PaceRemainingPercent(item.Metric, now);
        LimitPace? pace = UsageFormatting.PaceOf(item.Metric, now);

        var leftStack = new StackPanel
        {
            Width = 146,
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };

        leftStack.Children.Add(new TextBlock
        {
            Text = item.Label,
            FontSize = 12,
            Foreground = new SolidColorBrush(pal.Muted),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var metricRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        metricRow.Children.Add(new TextBlock
        {
            Text = $"{remaining}%",
            FontSize = 21,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(remaining <= 20 ? pal.WarnText : pal.Foreground),
            VerticalAlignment = VerticalAlignment.Bottom,
        });

        metricRow.Children.Add(new TextBlock
        {
            Text = Strings.Panel_Left,
            FontSize = 12,
            Foreground = new SolidColorBrush(pal.Muted),
            Margin = new Thickness(0, 0, 0, 3),
            VerticalAlignment = VerticalAlignment.Bottom,
        });

        if (pace is LimitPace p)
            metricRow.Children.Add(BuildPaceIcon(p, pal));

        leftStack.Children.Add(metricRow);

        string pillText = UsageFormatting.FormatRefillPill(item.Metric.ResetsAt, now);
        var bar = new UsagePaceBarControl(remaining, timeLeft, accent, pal, pillText)
        {
            Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,14,*"),
        };
        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(bar, 2);
        rowGrid.Children.Add(leftStack);
        rowGrid.Children.Add(bar);

        var card = new Border
        {
            MinHeight = 60,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(pal.CardBackground),
            BorderBrush = new SolidColorBrush(pal.CardBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 9),
            Child = rowGrid,
        };

        ToolTip.SetTip(card, BuildWindowTooltip(item, remaining, timeLeft, pace, now));
        return card;
    }

    private static Control BuildPaceIcon(LimitPace pace, Palette pal)
    {
        Color color = pace switch
        {
            LimitPace.Ahead => pal.WarnText,
            LimitPace.Under => pal.GoodText,
            _ => pal.Muted,
        };

        string geometry = pace switch
        {
            LimitPace.Ahead => "M 1.5,10.5 L 5.5,6 L 8,8.5 L 12.5,3.5 M 9,3.5 L 12.5,3.5 L 12.5,7",
            LimitPace.Under => "M 1.5,3.5 L 5.5,8 L 8,5.5 L 12.5,10.5 M 9,10.5 L 12.5,10.5 L 12.5,7",
            _ => "M 2,10.5 A 5.5,5.5 0 1 1 12,10.5 M 7,8.5 L 10,5.5",
        };

        return new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(geometry),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Margin = new Thickness(2, 0, 0, 3),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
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

    /// Custom Avalonia control rendering the rounded remaining-quota bar with
    /// an even-pace tick gap, vertical tick line, and right-aligned refill pill.
    private sealed class UsagePaceBarControl : Control
    {
        private readonly int _remaining;
        private readonly int? _timeLeft;
        private readonly Color _accent;
        private readonly Palette _pal;
        private readonly string _pillText;

        public UsagePaceBarControl(int remaining, int? timeLeft, Color accent, Palette pal, string pillText)
        {
            _remaining = Math.Clamp(remaining, 0, 100);
            _timeLeft = timeLeft;
            _accent = accent;
            _pal = pal;
            _pillText = pillText;
        }

        public override void Render(DrawingContext context)
        {
            double w = Bounds.Width;
            double h = Bounds.Height;
            if (w <= 2 || h <= 2)
                return;

            const double radius = 6.0;
            var fullRect = new Rect(0, 0, w, h);
            double? tickX = _timeLeft is int tl
                ? Math.Clamp(w * (tl / 100.0), 4.0, w - 4.0)
                : null;

            Color fillColor = Color.FromArgb((byte)(_pal.IsDark ? 115 : 98), _accent.R, _accent.G, _accent.B);
            var trackBrush = new SolidColorBrush(_pal.Track);
            var fillBrush = new SolidColorBrush(fillColor);

            void DrawBar()
            {
                context.DrawRectangle(trackBrush, null, fullRect, radius, radius);
                if (_remaining > 0)
                {
                    double fillW = Math.Min(w, Math.Max(radius * 2, w * (_remaining / 100.0)));
                    using (context.PushClip(new RoundedRect(fullRect, radius)))
                        context.DrawRectangle(fillBrush, null, new Rect(0, 0, fillW, h), radius, radius);
                }
            }

            if (tickX is double tx)
            {
                const double halfGap = 3.0;
                double leftW = Math.Max(0, tx - halfGap);
                double rightX = Math.Min(w, tx + halfGap);

                if (leftW > 0)
                {
                    using (context.PushClip(new Rect(0, 0, leftW, h)))
                        DrawBar();
                }
                if (rightX < w)
                {
                    using (context.PushClip(new Rect(rightX, 0, w - rightX, h)))
                        DrawBar();
                }

                // Crisp vertical even-pace tick centered in the gap.
                var tickBrush = new SolidColorBrush(_pal.PaceTick);
                context.DrawRectangle(tickBrush, null, new Rect(tx - 1.0, 2.0, 2.0, Math.Max(2, h - 4.0)), 1.0, 1.0);
            }
            else
            {
                DrawBar();
            }

            if (!string.IsNullOrEmpty(_pillText))
            {
                var ft = new FormattedText(
                    _pillText,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    11,
                    new SolidColorBrush(_pal.Foreground));

                double pillH = Math.Min(h - 8, ft.Height + 4);
                double pillW = Math.Min(w - 10, ft.Width + 12);
                double pillX = w - pillW - 5;
                double pillY = (h - pillH) / 2.0;

                context.DrawRectangle(new SolidColorBrush(_pal.PillBackground), null, new Rect(pillX, pillY, pillW, pillH), 4, 4);
                context.DrawText(ft, new Point(pillX + (pillW - ft.Width) / 2.0, pillY + (pillH - ft.Height) / 2.0));
            }
        }
    }
}
