using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace JeekTokenPlanUsage;

/// Borderless Avalonia popup menu triggered by right-clicking any tray icon or
/// the taskbar widget. Styled to match Fluent dark/light themes cleanly.
internal sealed class TrayContextMenu : Window
{
    internal sealed class MenuEntry
    {
        public string Text { get; set; } = string.Empty;
        public bool IsSeparator { get; init; }
        public bool IsChecked { get; set; }
        public bool IsEnabled { get; set; } = true;
        public Action? OnClick { get; init; }
    }

    private readonly List<MenuEntry> _entries;
    private readonly StackPanel _itemsPanel;
    private readonly Border _frame;
    private DateTime _shownUtc = DateTime.MinValue;

    public TrayContextMenu(List<MenuEntry> entries)
    {
        _entries = entries;

        Name = "TrayContextMenu";
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        _itemsPanel = new StackPanel { Spacing = 2, MinWidth = 188 };
        _frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = _itemsPanel,
        };
        Content = _frame;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
        };

        Deactivated += (_, _) =>
        {
            if (IsVisible && (DateTime.UtcNow - _shownUtc).TotalMilliseconds >= 150)
                Hide();
        };
    }

    public void ShowAt(int cursorX, int cursorY)
    {
        Rebuild();
        _shownUtc = DateTime.UtcNow;

        PixelPoint cursor = new(cursorX, cursorY);
        Screen? screen = Screens.ScreenFromPoint(cursor) ?? Screens.Primary;
        PixelRect work = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);

        Position = new PixelPoint(
            Math.Clamp(cursorX, work.X + 4, Math.Max(work.X + 4, work.Right - 220)),
            Math.Clamp(cursorY - 260, work.Y + 4, Math.Max(work.Y + 4, work.Bottom - 260)));

        Show();
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible)
                return;
            double scale = RenderScaling;
            int w = Math.Max(180, (int)Math.Ceiling(Bounds.Width * scale));
            int h = Math.Max(40, (int)Math.Ceiling(Bounds.Height * scale));
            int x = cursorX;
            if (x + w > work.Right - 4)
                x = cursorX - w;
            x = Math.Clamp(x, work.X + 4, Math.Max(work.X + 4, work.Right - w - 4));

            int y = cursorY - h;
            if (y < work.Y + 4)
                y = cursorY;
            y = Math.Clamp(y, work.Y + 4, Math.Max(work.Y + 4, work.Bottom - h - 4));

            Position = new PixelPoint(x, y);
            WindowActivation.BringToForeground(this);
        }, DispatcherPriority.Loaded);
    }

    private void Rebuild()
    {
        bool dark = SystemTheme.IsDarkTheme;
        Color bg = dark ? Color.FromRgb(42, 42, 46) : Color.FromRgb(250, 250, 252);
        Color border = dark ? Color.FromRgb(68, 68, 74) : Color.FromRgb(210, 214, 222);
        Color fg = dark ? Color.FromRgb(240, 240, 244) : Color.FromRgb(26, 28, 34);
        Color disabledFg = dark ? Color.FromRgb(118, 120, 128) : Color.FromRgb(155, 160, 170);
        Color sepColor = dark ? Color.FromRgb(62, 62, 68) : Color.FromRgb(224, 227, 233);
        Color hoverBg = dark ? Color.FromRgb(58, 58, 66) : Color.FromRgb(234, 238, 246);

        _frame.Background = new SolidColorBrush(bg);
        _frame.BorderBrush = new SolidColorBrush(border);

        _itemsPanel.Children.Clear();
        foreach (MenuEntry entry in _entries)
        {
            if (entry.IsSeparator)
            {
                _itemsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(8, 3),
                    Background = new SolidColorBrush(sepColor),
                });
                continue;
            }

            var checkBlock = new TextBlock
            {
                Text = entry.IsChecked ? "✓" : string.Empty,
                Width = 16,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(entry.IsEnabled ? fg : disabledFg),
            };
            var labelBlock = new TextBlock
            {
                Text = entry.Text,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(entry.IsEnabled ? fg : disabledFg),
            };

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { checkBlock, labelBlock },
            };

            var itemBorder = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 6, 14, 6),
                Background = Brushes.Transparent,
                Child = row,
                IsEnabled = entry.IsEnabled,
                Cursor = entry.IsEnabled ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
            };

            if (entry.IsEnabled)
            {
                var hoverBrush = new SolidColorBrush(hoverBg);
                itemBorder.PointerEntered += (_, _) => itemBorder.Background = hoverBrush;
                itemBorder.PointerExited += (_, _) => itemBorder.Background = Brushes.Transparent;
                itemBorder.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(itemBorder).Properties.IsLeftButtonPressed)
                        return;
                    Hide();
                    entry.OnClick?.Invoke();
                };
            }

            _itemsPanel.Children.Add(itemBorder);
        }
    }
}
