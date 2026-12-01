using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Modeless single-instance Settings dialog consolidating all application
/// preferences (General, Providers & icons, Network & storage) into a single
/// sidebar-navigated window. Replaces the old sprawling tray submenus,
/// DisplaySettingsForm, and ProxyForm.
internal sealed class SettingsForm : Form
{
    public const string GeneralPageId = "general";
    public const string ProvidersPageId = "providers";
    public const string NetworkPageId = "network";

    private static readonly string[] ProxyProtocols = { "socks5", "http" };

    internal sealed record IconOption(
        string Id,
        string Label,
        Color FrameColor,
        bool Checked);

    internal sealed record ProviderRowConfig(
        string ProviderId,
        string DisplayName,
        bool Enabled,
        IReadOnlyList<IconOption> Icons);

    internal sealed record ProviderRowResult(
        string ProviderId,
        bool Enabled,
        IReadOnlyList<string> SelectedIcons);

    internal sealed record SettingsSnapshot(
        bool RunAtStartup,
        bool EnableThresholdNotifications,
        bool ShowTaskbarWidget,
        bool AutoUpdate,
        bool DisableMirrorDownload,
        int PollMinutes,
        IReadOnlyList<int> AllowedPollMinutes,
        string Theme,
        string Language,
        IReadOnlyList<ProviderRowConfig> Providers,
        ProxyMode ProxyMode,
        string ProxyProtocol,
        string ProxyHost,
        int ProxyPort,
        SettingsStorageMode StorageMode,
        string CustomStorageRoot,
        Func<SettingsStorageMode, string?, string> PreviewConfigRoot);

    internal sealed record SettingsDialogResult(
        bool RunAtStartup,
        bool EnableThresholdNotifications,
        bool ShowTaskbarWidget,
        bool AutoUpdate,
        bool DisableMirrorDownload,
        int PollMinutes,
        string Theme,
        string Language,
        IReadOnlyList<ProviderRowResult> Providers,
        ProxyMode ProxyMode,
        string ProxyProtocol,
        string ProxyHost,
        int ProxyPort,
        SettingsStorageMode StorageMode,
        string CustomStorageRoot);

    private sealed record ChoiceItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record IconControl(string Id, CheckBox Box);

    private sealed record RowControls(
        string ProviderId,
        CheckBox EnableBox,
        ArrowButtonControl MoveUpButton,
        ArrowButtonControl MoveDownButton,
        IReadOnlyList<IconControl> Icons);

    /// Compact borderless up/down chevron button for reordering provider rows.
    private sealed class ArrowButtonControl : Control
    {
        private readonly bool _isUp;
        private bool _hovered;
        private Color _bg;
        private Color _hoverBg;
        private Color _fg;
        private Color _disabledFg;

        public ArrowButtonControl(bool isUp)
        {
            _isUp = isUp;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint
                | ControlStyles.Selectable,
                true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public void PerformClick()
        {
            if (Enabled)
                OnClick(EventArgs.Empty);
        }

        public void ConfigureColors(Color bg, Color hoverBg, Color fg, Color disabledFg)
        {
            _bg = bg;
            _hoverBg = hoverBg;
            _fg = fg;
            _disabledFg = disabledFg;
            BackColor = bg;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
                _hovered = false;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (Enabled)
            {
                _hovered = true;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Space or Keys.Enter)
            {
                PerformClick();
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(_bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            if (Enabled && _hovered)
            {
                using GraphicsPath path = RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 4f * scale);
                using var hoverBrush = new SolidBrush(_hoverBg);
                g.FillPath(hoverBrush, path);
            }

            float cx = Width / 2f;
            float cy = Height / 2f;
            float dx = 3.5f * scale;
            float dy = 2.0f * scale;
            PointF[] pts = _isUp
                ? new[] { new PointF(cx - dx, cy + dy), new PointF(cx, cy - dy), new PointF(cx + dx, cy + dy) }
                : new[] { new PointF(cx - dx, cy - dy), new PointF(cx, cy + dy), new PointF(cx + dx, cy - dy) };

            using var pen = new Pen(Enabled ? _fg : _disabledFg, Math.Max(1.4f, 1.5f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, pts);
        }
    }

    private const int WM_SETREDRAW = 0x000B;
    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_ERASE = 0x0004;
    private const uint RDW_ALLCHILDREN = 0x0080;
    private const uint RDW_UPDATENOW = 0x0100;
    private const uint RDW_FRAME = 0x0400;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel() => DoubleBuffered = true;
    }

    private sealed class BufferedTableLayoutPanel : TableLayoutPanel
    {
        public BufferedTableLayoutPanel() => DoubleBuffered = true;
    }

    /// Unified toggle chip representing a single tray icon option: combines the
    /// icon's frame color indicator (circular dot + tinted active pill) and its
    /// checked state into one clean control instead of placing a colored square
    /// next to a native checkbox square. Inherits from CheckBox so keyboard,
    /// accessibility, and Debug MCP inspection continue to work natively.
    internal sealed class IconToggleChip : CheckBox
    {
        private bool _hovered;
        private bool _pressed;

        public Color FrameColor { get; }

        public IconToggleChip(Color frameColor)
        {
            FrameColor = frameColor;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw,
                true);
            AutoSize = false;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
        }

        public Size MeasurePreferredSize(Font font, int dpi)
        {
            float scale = Math.Max(1f, dpi / 96f);
            int padLeft = (int)Math.Round(10f * scale);
            int dotSize = (int)Math.Round(8f * scale);
            int dotGap = (int)Math.Round(7f * scale);
            int checkGap = (int)Math.Round(8f * scale);
            int checkWidth = (int)Math.Round(10f * scale);
            int padRight = (int)Math.Round(10f * scale);

            Size textSize = TextRenderer.MeasureText(
                Text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            int width = padLeft + dotSize + dotGap + textSize.Width + (int)Math.Ceiling(4f * scale) + checkGap + checkWidth + padRight;
            int height = Math.Max((int)Math.Round(26f * scale), textSize.Height + (int)Math.Round(10f * scale));
            return new Size(width, height);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                _hovered = false;
                _pressed = false;
            }
            Invalidate();
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (Enabled)
            {
                _hovered = true;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            _pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            base.OnMouseDown(mevent);
            if (Enabled && mevent.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            base.OnMouseUp(mevent);
            if (_pressed)
            {
                _pressed = false;
                Invalidate();
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            bool dark = Application.IsDarkModeEnabled;
            Color canvas = Parent?.BackColor ?? SystemColors.Window;
            g.Clear(canvas);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            float borderInset = 0.75f * scale;
            RectangleF pillRect = new(
                borderInset,
                borderInset,
                Math.Max(2f, Width - borderInset * 2f),
                Math.Max(2f, Height - borderInset * 2f));
            float radius = 6f * scale;

            Color accent = AdjustAccentForContrast(FrameColor, dark);

            Color fillColor;
            Color borderColor;
            float borderWidth;
            Color dotColor;
            bool drawDotRim;
            Color textColor;
            Color checkColor;
            bool showCheck = Checked;

            if (!Enabled)
            {
                fillColor = Checked ? Blend(canvas, FrameColor, dark ? 0.06f : 0.05f) : canvas;
                borderColor = dark ? Color.FromArgb(50, 50, 56) : Color.FromArgb(228, 230, 235);
                borderWidth = 1f * scale;
                dotColor = Color.FromArgb(dark ? 95 : 105, FrameColor);
                drawDotRim = false;
                textColor = dark ? Color.FromArgb(112, 114, 122) : Color.FromArgb(165, 170, 178);
                checkColor = textColor;
            }
            else if (Checked)
            {
                float tintAlpha = dark
                    ? (_pressed ? 0.28f : _hovered ? 0.24f : 0.17f)
                    : (_pressed ? 0.21f : _hovered ? 0.17f : 0.11f);
                fillColor = Blend(canvas, accent, tintAlpha);
                borderColor = Blend(canvas, accent, _hovered ? 0.92f : 0.74f);
                borderWidth = 1.25f * scale;
                dotColor = FrameColor;
                drawDotRim = true;
                textColor = SystemColors.ControlText;
                checkColor = accent;
            }
            else
            {
                fillColor = _pressed
                    ? (dark ? Color.FromArgb(52, 52, 59) : Color.FromArgb(232, 236, 242))
                    : _hovered
                        ? (dark ? Color.FromArgb(44, 44, 50) : Color.FromArgb(241, 243, 247))
                        : canvas;
                borderColor = _hovered
                    ? (dark ? Color.FromArgb(98, 98, 110) : Color.FromArgb(168, 175, 186))
                    : (dark ? Color.FromArgb(64, 64, 72) : Color.FromArgb(210, 214, 222));
                borderWidth = 1f * scale;
                dotColor = Color.FromArgb(_hovered ? 235 : 195, FrameColor);
                drawDotRim = true;
                textColor = _hovered
                    ? SystemColors.ControlText
                    : (dark ? Color.FromArgb(172, 174, 182) : Color.FromArgb(92, 98, 108));
                checkColor = accent;
            }

            using (GraphicsPath pillPath = RoundedRect(pillRect, radius))
            {
                if (fillColor != canvas)
                {
                    using var fillBrush = new SolidBrush(fillColor);
                    g.FillPath(fillBrush, pillPath);
                }

                using var borderPen = new Pen(borderColor, borderWidth);
                g.DrawPath(borderPen, pillPath);
            }

            if (Enabled && Focused && ShowFocusCues)
            {
                float focusInset = 2.5f * scale;
                RectangleF focusRect = new(
                    focusInset,
                    focusInset,
                    Math.Max(2f, Width - focusInset * 2f),
                    Math.Max(2f, Height - focusInset * 2f));
                Color focusColor = dark ? Color.FromArgb(96, 165, 250) : Color.FromArgb(37, 99, 235);
                using GraphicsPath focusPath = RoundedRect(focusRect, Math.Max(2f, radius - 1.5f * scale));
                using var focusPen = new Pen(focusColor, 1.25f * scale);
                g.DrawPath(focusPen, focusPath);
            }

            // Left circular color indicator dot (distinct from checkbox squares)
            float padLeft = 10f * scale;
            float dotSize = 8f * scale;
            float dotY = (Height - dotSize) / 2f;
            RectangleF dotRect = new(padLeft, dotY, dotSize, dotSize);
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, dotRect);
            }
            if (drawDotRim)
            {
                using var rimPen = new Pen(Color.FromArgb(dark ? 60 : 45, dark ? Color.White : Color.Black), Math.Max(1f, 0.9f * scale));
                g.DrawEllipse(rimPen, dotRect);
            }

            // Right checkmark when checked (space always reserved so label never jumps)
            float padRight = 10f * scale;
            float checkWidth = 10f * scale;
            float checkLeft = Width - padRight - checkWidth;
            if (showCheck)
            {
                float cy = Height / 2f;
                PointF[] checkPts =
                {
                    new(checkLeft + 0.5f * scale, cy + 0.2f * scale),
                    new(checkLeft + 3.7f * scale, cy + 3.4f * scale),
                    new(checkLeft + 9.5f * scale, cy - 3.2f * scale),
                };
                using var checkPen = new Pen(checkColor, Math.Max(1.5f, 1.65f * scale))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                g.DrawLines(checkPen, checkPts);
            }

            // Label text between dot and checkmark
            int textLeft = (int)Math.Round(padLeft + dotSize + 7f * scale);
            int textRight = (int)Math.Round(checkLeft - 6f * scale);
            Rectangle textRect = new(textLeft, 0, Math.Max(4, textRight - textLeft), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private static Color AdjustAccentForContrast(Color c, bool dark)
        {
            float lum = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
            if (dark && lum < 0.48f)
                return Blend(c, Color.White, 0.32f);
            if (!dark && lum > 0.58f)
                return Blend(c, Color.Black, 0.28f);
            return c;
        }

        private static Color Blend(Color background, Color foreground, float alpha)
        {
            float inv = 1f - alpha;
            int r = Math.Clamp((int)Math.Round(background.R * inv + foreground.R * alpha), 0, 255);
            int g = Math.Clamp((int)Math.Round(background.G * inv + foreground.G * alpha), 0, 255);
            int b = Math.Clamp((int)Math.Round(background.B * inv + foreground.B * alpha), 0, 255);
            return Color.FromArgb(255, r, g, b);
        }
    }

    private sealed record NavEntry(string Id, NavItemControl Button, Panel Page);

    /// Borderless, DPI-aware sidebar nav button with rounded active/hover pill
    /// and accent bar. Avoids WinForms FlatStyle.Flat button borders in Dark Mode.
    private sealed class NavItemControl : Control
    {
        private bool _active;
        private bool _hovered;
        private Color _sidebarBg;
        private Color _activeBg;
        private Color _hoverBg;
        private Color _accent;
        private Color _activeFg;
        private Color _inactiveFg;
        private Font _regularFont = null!;
        private Font _activeFont = null!;

        public NavItemControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint
                | ControlStyles.Selectable,
                true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public void PerformClick() => OnClick(EventArgs.Empty);

        public void ConfigureAppearance(
            bool active,
            Color sidebarBg,
            Color activeBg,
            Color hoverBg,
            Color accent,
            Color activeFg,
            Color inactiveFg,
            Font regularFont,
            Font activeFont)
        {
            _active = active;
            _sidebarBg = sidebarBg;
            _activeBg = activeBg;
            _hoverBg = hoverBg;
            _accent = accent;
            _activeFg = activeFg;
            _inactiveFg = inactiveFg;
            _regularFont = regularFont;
            _activeFont = activeFont;
            BackColor = sidebarBg;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Space or Keys.Enter)
            {
                PerformClick();
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(_sidebarBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            RectangleF pillRect = new(0, 0, Width - 1, Height - 1);
            if (_active || _hovered)
            {
                using GraphicsPath path = RoundedRect(pillRect, 6f * scale);
                using var bgBrush = new SolidBrush(_active ? _activeBg : _hoverBg);
                g.FillPath(bgBrush, path);
            }

            if (_active)
            {
                float barW = Math.Max(3f, 3f * scale);
                float barPadY = 7f * scale;
                RectangleF barRect = new(2f * scale, barPadY, barW, Math.Max(4f, Height - barPadY * 2f));
                using GraphicsPath barPath = RoundedRect(barRect, barW / 2f);
                using var accentBrush = new SolidBrush(_accent);
                g.FillPath(accentBrush, barPath);
            }

            Rectangle textRect = new((int)Math.Round(12f * scale), 0, Width - (int)Math.Round(18f * scale), Height);
            TextRenderer.DrawText(
                g,
                Text,
                _active ? _activeFont : _regularFont,
                textRect,
                _active ? _activeFg : _inactiveFg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    private readonly Action<SettingsDialogResult> _onApply;
    private readonly Func<SettingsStorageMode, string?, string> _previewConfigRoot;
    private readonly List<RowControls> _providerRows = new();
    private readonly List<NavEntry> _navEntries = new();
    private readonly List<Label> _mutedLabels = new();
    private readonly List<Panel> _dividers = new();

    private readonly Font _sectionTitleFont;
    private readonly Font _subHeaderFont;
    private readonly Font _navFont;
    private readonly Font _navActiveFont;

    private readonly Panel _sidebarPanel;
    private readonly Panel _contentHost;
    private readonly Panel _footerPanel;

    // General page controls
    private readonly CheckBox _runAtStartupBox;
    private readonly CheckBox _enableNotificationsBox;
    private readonly CheckBox _showTaskbarWidgetBox;
    private readonly CheckBox _autoUpdateBox;
    private readonly CheckBox _disableMirrorDownloadBox;
    private readonly ComboBox _pollIntervalCombo;
    private readonly ComboBox _themeCombo;
    private readonly ComboBox _languageCombo;

    // Providers page controls
    private readonly BufferedTableLayoutPanel _providersGrid;
    private readonly Button _hideAllIconsButton;
    private readonly Button _showAllIconsButton;

    // Network & storage page controls
    private readonly ComboBox _proxyModeCombo;
    private readonly ComboBox _proxyProtocolCombo;
    private readonly TextBox _proxyHostBox;
    private readonly NumericUpDown _proxyPortBox;
    private readonly Label _proxyProtocolLabel;
    private readonly Label _proxyHostLabel;
    private readonly Label _proxyPortLabel;
    private readonly ComboBox _storageModeCombo;
    private readonly TextBox _customStorageBox;
    private readonly Button _browseStorageButton;
    private readonly Label _customStorageLabel;
    private readonly Label _storageConfigPathValue;

    // Footer buttons
    private readonly Button _okButton;
    private readonly Button _cancelButton;

    private string _activePage = GeneralPageId;

    public string ActivePage => _activePage;

    public SettingsForm(
        SettingsSnapshot initial,
        Action<SettingsDialogResult> onApply,
        string? initialPage = null)
    {
        _onApply = onApply;
        _previewConfigRoot = initial.PreviewConfigRoot;

        Name = "SettingsDialog";
        Text = Strings.Settings_Title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ShowIcon = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.ControlText;

        _sectionTitleFont = new Font(Font.FontFamily, Font.Size + 2f, FontStyle.Bold);
        _subHeaderFont = new Font(Font, FontStyle.Bold);
        _navFont = new Font(Font, FontStyle.Regular);
        _navActiveFont = new Font(Font, FontStyle.Bold);

        // Build all three pages up front so every control exists in the visual
        // tree immediately (for stable sizing and Debug MCP inspection).
        (Panel generalPage,
            _runAtStartupBox,
            _enableNotificationsBox,
            _showTaskbarWidgetBox,
            _autoUpdateBox,
            _disableMirrorDownloadBox,
            _pollIntervalCombo,
            _themeCombo,
            _languageCombo) = BuildGeneralPage(initial);

        (Panel providersPage,
            _providersGrid,
            _hideAllIconsButton,
            _showAllIconsButton) = BuildProvidersPage(initial.Providers);

        (Panel networkPage,
            _proxyModeCombo,
            _proxyProtocolCombo,
            _proxyHostBox,
            _proxyPortBox,
            _proxyProtocolLabel,
            _proxyHostLabel,
            _proxyPortLabel,
            _storageModeCombo,
            _customStorageBox,
            _browseStorageButton,
            _customStorageLabel,
            _storageConfigPathValue) = BuildNetworkStoragePage(initial);

        int sidebarWidth = Sc(168);
        _sidebarPanel = new Panel
        {
            Name = "SidebarPanel",
            Dock = DockStyle.Left,
            Width = sidebarWidth,
            Padding = new Padding(Sc(10), Sc(14), Sc(10), Sc(14)),
        };

        var navStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        _sidebarPanel.Controls.Add(navStack);

        AddNavEntry(navStack, GeneralPageId, Strings.Settings_TabGeneral, generalPage, sidebarWidth - Sc(20));
        AddNavEntry(navStack, ProvidersPageId, Strings.Settings_TabProviders, providersPage, sidebarWidth - Sc(20));
        AddNavEntry(navStack, NetworkPageId, Strings.Settings_TabNetwork, networkPage, sidebarWidth - Sc(20));

        var sidebarDivider = new Panel
        {
            Dock = DockStyle.Left,
            Width = 1,
            Margin = new Padding(0),
        };
        _dividers.Add(sidebarDivider);

        _contentHost = new BufferedPanel
        {
            Name = "ContentHost",
            Dock = DockStyle.Fill,
            Padding = new Padding(Sc(20), Sc(16), Sc(20), Sc(14)),
        };
        _contentHost.Controls.Add(generalPage);
        _contentHost.Controls.Add(providersPage);
        _contentHost.Controls.Add(networkPage);

        var bodyPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        // Dock order: Fill first, then Left divider, then Left sidebar.
        bodyPanel.Controls.Add(_contentHost);
        bodyPanel.Controls.Add(sidebarDivider);
        bodyPanel.Controls.Add(_sidebarPanel);

        var footerDivider = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            Margin = new Padding(0),
        };
        _dividers.Add(footerDivider);

        _footerPanel = new Panel
        {
            Name = "FooterPanel",
            Dock = DockStyle.Bottom,
            Height = Sc(52),
            Padding = new Padding(Sc(16), Sc(10), Sc(18), Sc(10)),
        };

        var dialogButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        _okButton = new Button
        {
            Name = "OkButton",
            Text = Strings.DisplaySettings_Ok,
            AutoSize = true,
            MinimumSize = new Size(Sc(80), Sc(30)),
            Margin = new Padding(Sc(8), 0, 0, 0),
        };
        _okButton.Click += (_, _) => CommitAndClose();

        _cancelButton = new Button
        {
            Name = "CancelButton",
            Text = Strings.DisplaySettings_Cancel,
            AutoSize = true,
            MinimumSize = new Size(Sc(80), Sc(30)),
            Margin = new Padding(0),
        };
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        dialogButtons.Controls.Add(_okButton);
        dialogButtons.Controls.Add(_cancelButton);
        _footerPanel.Controls.Add(dialogButtons);

        // Add Fill first, then Bottom panels so DockLayout places footer at bottom.
        Controls.Add(bodyPanel);
        Controls.Add(footerDivider);
        Controls.Add(_footerPanel);

        AcceptButton = _okButton;
        CancelButton = _cancelButton;

        UpdateProxyControlStates();
        UpdateStorageControlStates();
        SelectPage(initialPage ?? GeneralPageId);

        // Size once to comfortably fit the largest page so switching categories
        // never makes the dialog resize or jump. Measure each page's inner
        // auto-sized TableLayoutPanel directly because the page host itself has
        // AutoSize = false (Dock = Fill).
        int maxContentWidth = Sc(490);
        int maxContentHeight = Sc(350);
        foreach (NavEntry entry in _navEntries)
        {
            Control measureTarget = entry.Page.Controls.Count > 0 ? entry.Page.Controls[0] : entry.Page;
            Size pref = measureTarget.GetPreferredSize(Size.Empty);
            maxContentWidth = Math.Max(maxContentWidth, pref.Width);
            maxContentHeight = Math.Max(maxContentHeight, pref.Height);
        }

        int clientW = sidebarWidth + 1 + maxContentWidth + _contentHost.Padding.Horizontal + Sc(8);
        int clientH = maxContentHeight + _contentHost.Padding.Vertical + 1 + _footerPanel.Height + Sc(6);
        ClientSize = new Size(clientW, clientH);

        NotifyThemeChanged();
    }

    private bool _handlesWarmed;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_handlesWarmed || IsDisposed)
            return;
        _handlesWarmed = true;
        // Pre-create child HWNDs for inactive pages right after the first paint
        // so switching to Providers & icons or Network & storage never stalls on
        // deferred CreateWindowEx / dark-mode theme initialization.
        BeginInvoke(WarmInactivePageHandles);
    }

    private void WarmInactivePageHandles()
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        foreach (NavEntry entry in _navEntries)
        {
            if (entry.Page.Visible)
                continue;
            ForceCreateHandles(entry.Page);
        }
    }

    private static void ForceCreateHandles(Control control)
    {
        if (!control.IsHandleCreated)
            _ = control.Handle;
        foreach (Control child in control.Controls)
            ForceCreateHandles(child);
    }

    public void SelectPage(string pageId)
    {
        string target = pageId.Trim().ToLowerInvariant();
        if (_navEntries.All(e => !string.Equals(e.Id, target, StringComparison.Ordinal)))
            target = GeneralPageId;

        bool alreadyShown = string.Equals(_activePage, target, StringComparison.Ordinal)
            && _navEntries.Any(e => string.Equals(e.Id, target, StringComparison.Ordinal) && e.Page.Visible);
        if (alreadyShown)
            return;

        _activePage = target;
        bool freezeRedraw = _contentHost.IsHandleCreated && Visible;
        if (freezeRedraw)
            SendMessage(_contentHost.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

        _contentHost.SuspendLayout();
        try
        {
            foreach (NavEntry entry in _navEntries)
            {
                bool shouldShow = string.Equals(entry.Id, target, StringComparison.Ordinal);
                if (entry.Page.Visible != shouldShow)
                    entry.Page.Visible = shouldShow;
            }
        }
        finally
        {
            _contentHost.ResumeLayout(true);
        }

        ApplyNavColors();

        if (freezeRedraw)
        {
            SendMessage(_contentHost.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(
                _contentHost.Handle,
                IntPtr.Zero,
                IntPtr.Zero,
                RDW_ERASE | RDW_FRAME | RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
    }

    public void NotifyThemeChanged()
    {
        bool dark = Application.IsDarkModeEnabled;
        Color canvas = SystemColors.Window;
        Color sidebar = dark ? Color.FromArgb(24, 24, 26) : Color.FromArgb(245, 246, 248);
        Color footer = dark ? Color.FromArgb(27, 27, 29) : Color.FromArgb(248, 249, 250);
        Color divider = dark ? Color.FromArgb(56, 56, 60) : Color.FromArgb(224, 226, 230);
        Color text = SystemColors.ControlText;
        Color muted = dark ? Color.FromArgb(165, 165, 172) : Color.FromArgb(100, 106, 115);

        BackColor = canvas;
        ForeColor = text;
        _sidebarPanel.BackColor = sidebar;
        _contentHost.BackColor = canvas;
        _footerPanel.BackColor = footer;

        foreach (NavEntry entry in _navEntries)
            entry.Page.BackColor = canvas;

        foreach (Panel line in _dividers)
            line.BackColor = divider;

        foreach (Label label in _mutedLabels)
            label.ForeColor = muted;

        Color arrowHover = dark ? Color.FromArgb(52, 52, 58) : Color.FromArgb(228, 232, 238);
        Color arrowFg = dark ? Color.FromArgb(215, 215, 222) : Color.FromArgb(65, 70, 80);
        Color arrowDisabled = dark ? Color.FromArgb(85, 85, 92) : Color.FromArgb(190, 195, 202);
        foreach (RowControls row in _providerRows)
        {
            row.MoveUpButton.ConfigureColors(canvas, arrowHover, arrowFg, arrowDisabled);
            row.MoveDownButton.ConfigureColors(canvas, arrowHover, arrowFg, arrowDisabled);
        }

        ApplyNavColors();
        Invalidate(true);
    }

    internal Bitmap RenderToBitmap()
    {
        _ = Handle;
        PerformLayout();
        int width = Math.Max(1, Width);
        int height = Math.Max(1, Height);
        var bmp = new Bitmap(width, height);
        DrawToBitmap(bmp, new Rectangle(0, 0, width, height));
        return bmp;
    }

    internal SettingsDialogResult CaptureResult()
    {
        var providers = new List<ProviderRowResult>(_providerRows.Count);
        foreach (RowControls row in _providerRows)
        {
            var icons = new List<string>(row.Icons.Count);
            foreach (IconControl icon in row.Icons)
            {
                if (icon.Box.Checked)
                    icons.Add(icon.Id);
            }
            providers.Add(new ProviderRowResult(row.ProviderId, row.EnableBox.Checked, icons));
        }

        return new SettingsDialogResult(
            RunAtStartup: _runAtStartupBox.Checked,
            EnableThresholdNotifications: _enableNotificationsBox.Checked,
            ShowTaskbarWidget: _showTaskbarWidgetBox.Checked,
            AutoUpdate: _autoUpdateBox.Checked,
            DisableMirrorDownload: _disableMirrorDownloadBox.Checked,
            PollMinutes: SelectedValue(_pollIntervalCombo, 5),
            Theme: SelectedValue(_themeCombo, "system"),
            Language: SelectedValue(_languageCombo, ""),
            Providers: providers,
            ProxyMode: SelectedValue(_proxyModeCombo, ProxyMode.System),
            ProxyProtocol: (_proxyProtocolCombo.SelectedItem as string) ?? "socks5",
            ProxyHost: _proxyHostBox.Text.Trim(),
            ProxyPort: (int)_proxyPortBox.Value,
            StorageMode: SelectedValue(_storageModeCombo, SettingsStorageMode.AppData),
            CustomStorageRoot: _customStorageBox.Text.Trim());
    }

    internal string? ValidateInput()
    {
        if (SelectedValue(_proxyModeCombo, ProxyMode.System) == ProxyMode.Custom
            && string.IsNullOrWhiteSpace(_proxyHostBox.Text))
        {
            return Strings.Settings_ProxyHostRequired;
        }

        if (SelectedValue(_storageModeCombo, SettingsStorageMode.AppData) == SettingsStorageMode.Custom
            && string.IsNullOrWhiteSpace(_customStorageBox.Text))
        {
            return Strings.Settings_CustomStorageRequired;
        }

        return null;
    }

    private void CommitAndClose()
    {
        string? error = ValidateInput();
        if (error is not null)
        {
            SelectPage(NetworkPageId);
            if (SelectedValue(_proxyModeCombo, ProxyMode.System) == ProxyMode.Custom
                && string.IsNullOrWhiteSpace(_proxyHostBox.Text))
                _proxyHostBox.Focus();
            else
                _customStorageBox.Focus();

            MessageBox.Show(this, error, Strings.Settings_Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SettingsDialogResult result = CaptureResult();
        DialogResult = DialogResult.OK;
        _onApply(result);
        Close();
    }

    private (
        Panel Page,
        CheckBox RunAtStartup,
        CheckBox EnableNotifications,
        CheckBox ShowTaskbarWidget,
        CheckBox AutoUpdate,
        CheckBox DisableMirrorDownload,
        ComboBox PollInterval,
        ComboBox Theme,
        ComboBox Language)
        BuildGeneralPage(SettingsSnapshot initial)
    {
        var page = CreatePageHost("Page_general");
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        AddPageHeader(layout, 0, Strings.Settings_TabGeneral, Strings.Settings_GeneralDescription);

        // Behavior & updates checkboxes
        var checkPanel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, Sc(14)),
            Padding = new Padding(0),
        };
        checkPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        CheckBox runAtStartup = MakeCheckBox("RunAtStartup", Strings.Menu_RunAtStartup, initial.RunAtStartup);
        CheckBox enableNotifications = MakeCheckBox("EnableNotifications", Strings.Menu_EnableNotifications, initial.EnableThresholdNotifications);
        CheckBox showTaskbarWidget = MakeCheckBox("ShowTaskbarWidget", Strings.Menu_ShowTaskbarWidget, initial.ShowTaskbarWidget);
        CheckBox autoUpdate = MakeCheckBox("AutoUpdate", Strings.Menu_AutoUpdate, initial.AutoUpdate);
        CheckBox disableMirror = MakeCheckBox("DisableMirrorDownload", Strings.Settings_DisableMirrorDownload, initial.DisableMirrorDownload);

        checkPanel.Controls.Add(runAtStartup, 0, 0);
        checkPanel.Controls.Add(enableNotifications, 0, 1);
        checkPanel.Controls.Add(showTaskbarWidget, 0, 2);
        checkPanel.Controls.Add(autoUpdate, 0, 3);
        checkPanel.Controls.Add(disableMirror, 0, 4);
        layout.Controls.Add(checkPanel, 0, 2);

        Panel divider = CreateHorizontalDivider(new Padding(0, 0, 0, Sc(14)));
        layout.Controls.Add(divider, 0, 3);

        // Polling, Theme, Language dropdown grid
        var comboGrid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        comboGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        comboGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var pollCombo = CreateChoiceCombo(
            "PollInterval",
            initial.AllowedPollMinutes.Select(m => new ChoiceItem<int>(m, FormatMinutes(m))).ToList(),
            initial.PollMinutes);

        var themeCombo = CreateChoiceCombo(
            "Theme",
            new[]
            {
                new ChoiceItem<string>("system", Strings.Theme_System),
                new ChoiceItem<string>("light", Strings.Theme_Light),
                new ChoiceItem<string>("dark", Strings.Theme_Dark),
            },
            initial.Theme);

        var languageCombo = CreateChoiceCombo(
            "Language",
            new[]
            {
                new ChoiceItem<string>("", Strings.Menu_LanguageAuto),
                new ChoiceItem<string>("zh-CN", "简体中文"),
                new ChoiceItem<string>("en", "English"),
            },
            initial.Language);

        AddFormRow(comboGrid, 0, Strings.Menu_RefreshInterval, pollCombo);
        AddFormRow(comboGrid, 1, Strings.Menu_Theme, themeCombo);
        AddFormRow(comboGrid, 2, Strings.Menu_Language, languageCombo, lastRow: true);

        layout.Controls.Add(comboGrid, 0, 4);
        page.Controls.Add(layout);

        return (page, runAtStartup, enableNotifications, showTaskbarWidget, autoUpdate, disableMirror, pollCombo, themeCombo, languageCombo);
    }

    private (Panel Page, BufferedTableLayoutPanel Grid, Button HideAll, Button ShowAll) BuildProvidersPage(IReadOnlyList<ProviderRowConfig> rows)
    {
        var page = CreatePageHost("Page_providers");
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        AddPageHeader(layout, 0, Strings.DisplaySettings_Title, Strings.DisplaySettings_Description);

        var grid = new BufferedTableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            Margin = new Padding(0, 0, 0, Sc(12)),
            Padding = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // MoveUp
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // MoveDown
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // Provider
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // Icon col 1
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // Icon col 2

        var providerHeader = new Label
        {
            Text = Strings.DisplaySettings_ProviderColumn,
            Font = _subHeaderFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(Sc(2), 0, Sc(18), Sc(6)),
        };
        var iconsHeader = new Label
        {
            Text = Strings.DisplaySettings_IconsColumn,
            Font = _subHeaderFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(Sc(2), 0, 0, Sc(6)),
        };
        grid.Controls.Add(providerHeader, 2, 0);
        grid.Controls.Add(iconsHeader, 3, 0);
        grid.SetColumnSpan(iconsHeader, 2);

        Panel headerDivider = CreateHorizontalDivider(new Padding(0, 0, 0, Sc(10)));
        grid.Controls.Add(headerDivider, 0, 1);
        grid.SetColumnSpan(headerDivider, 5);

        int arrowSize = Sc(20);
        int subRowGap = Sc(5);
        int providerRowGap = Sc(10);
        int colGap = Sc(8);
        var allChips = new List<IconToggleChip>();
        int uniformChipWidth = Sc(130);
        int uniformChipHeight = Sc(26);

        int rowIndex = 2;
        for (int rIdx = 0; rIdx < rows.Count; rIdx++)
        {
            ProviderRowConfig row = rows[rIdx];
            string providerId = row.ProviderId;
            int subRows = Math.Max(1, (row.Icons.Count + 1) / 2);
            int firstSubRowBottom = subRows > 1 ? subRowGap : providerRowGap;

            var moveUp = new ArrowButtonControl(isUp: true)
            {
                Name = $"MoveUp_{providerId}",
                Size = new Size(arrowSize, arrowSize),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, Sc(2), firstSubRowBottom),
                Enabled = rIdx > 0,
            };
            var moveDown = new ArrowButtonControl(isUp: false)
            {
                Name = $"MoveDown_{providerId}",
                Size = new Size(arrowSize, arrowSize),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, Sc(8), firstSubRowBottom),
                Enabled = rIdx < rows.Count - 1,
            };
            moveUp.Click += (_, _) => MoveProvider(providerId, -1);
            moveDown.Click += (_, _) => MoveProvider(providerId, +1);

            var enableBox = new CheckBox
            {
                Name = $"Enable_{providerId}",
                Text = row.DisplayName,
                Checked = row.Enabled,
                UseMnemonic = false,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, Sc(18), firstSubRowBottom),
            };
            grid.Controls.Add(moveUp, 0, rowIndex);
            grid.Controls.Add(moveDown, 1, rowIndex);
            grid.Controls.Add(enableBox, 2, rowIndex);

            var iconControls = new List<IconControl>(row.Icons.Count);

            for (int i = 0; i < row.Icons.Count; i++)
            {
                IconOption option = row.Icons[i];
                int col = 3 + (i % 2);
                int subRow = rowIndex + (i / 2);
                bool isLastSubRow = (i / 2) == subRows - 1;
                Padding cellMargin = new(
                    0,
                    0,
                    (i % 2) == 0 ? colGap : 0,
                    isLastSubRow ? providerRowGap : subRowGap);

                var chip = new IconToggleChip(option.FrameColor)
                {
                    Name = $"Icon_{providerId}_{option.Id}",
                    Text = option.Label,
                    Checked = option.Checked,
                    Enabled = row.Enabled,
                    Anchor = AnchorStyles.Left,
                    Margin = cellMargin,
                };

                Size pref = chip.MeasurePreferredSize(Font, DeviceDpi);
                uniformChipWidth = Math.Max(uniformChipWidth, pref.Width);
                uniformChipHeight = Math.Max(uniformChipHeight, pref.Height);
                allChips.Add(chip);

                grid.Controls.Add(chip, col, subRow);
                iconControls.Add(new IconControl(option.Id, chip));
            }

            enableBox.CheckedChanged += (_, _) =>
            {
                bool enabled = enableBox.Checked;
                foreach (IconControl icon in iconControls)
                    icon.Box.Enabled = enabled;
            };

            _providerRows.Add(new RowControls(providerId, enableBox, moveUp, moveDown, iconControls));
            rowIndex += subRows;
        }

        // Apply uniform chip dimensions across both icon columns so the 2-column
        // grid aligns crisply across all provider rows.
        Size uniformChipSize = new(uniformChipWidth, uniformChipHeight);
        foreach (IconToggleChip chip in allChips)
        {
            chip.Size = uniformChipSize;
            chip.MinimumSize = uniformChipSize;
        }

        layout.Controls.Add(grid, 0, 2);

        var quickActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        var hideAll = new Button
        {
            Name = "HideAllIcons",
            Text = Strings.DisplaySettings_HideAllIcons,
            AutoSize = true,
            MinimumSize = new Size(0, Sc(28)),
            Margin = new Padding(0, 0, Sc(8), 0),
        };
        hideAll.Click += (_, _) => SetEnabledProviderIconsChecked(false);

        var showAll = new Button
        {
            Name = "ShowAllIcons",
            Text = Strings.DisplaySettings_ShowAllIcons,
            AutoSize = true,
            MinimumSize = new Size(0, Sc(28)),
            Margin = new Padding(0),
        };
        showAll.Click += (_, _) => SetEnabledProviderIconsChecked(true);

        quickActions.Controls.Add(hideAll);
        quickActions.Controls.Add(showAll);
        layout.Controls.Add(quickActions, 0, 3);

        page.Controls.Add(layout);
        return (page, grid, hideAll, showAll);
    }

    private void MoveProvider(string providerId, int delta)
    {
        int index = _providerRows.FindIndex(r => string.Equals(r.ProviderId, providerId, StringComparison.Ordinal));
        int nextIndex = index + delta;
        if (index < 0 || nextIndex < 0 || nextIndex >= _providerRows.Count)
            return;

        (_providerRows[index], _providerRows[nextIndex]) = (_providerRows[nextIndex], _providerRows[index]);
        RelayoutProviderRows();
    }

    private void RelayoutProviderRows()
    {
        bool freezeRedraw = _providersGrid.IsHandleCreated && _providersGrid.Visible;
        if (freezeRedraw)
            SendMessage(_providersGrid.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

        _providersGrid.SuspendLayout();
        try
        {
            int rowIndex = 2;
            for (int rIdx = 0; rIdx < _providerRows.Count; rIdx++)
            {
                RowControls row = _providerRows[rIdx];
                row.MoveUpButton.Enabled = rIdx > 0;
                row.MoveDownButton.Enabled = rIdx < _providerRows.Count - 1;

                _providersGrid.SetCellPosition(row.MoveUpButton, new TableLayoutPanelCellPosition(0, rowIndex));
                _providersGrid.SetCellPosition(row.MoveDownButton, new TableLayoutPanelCellPosition(1, rowIndex));
                _providersGrid.SetCellPosition(row.EnableBox, new TableLayoutPanelCellPosition(2, rowIndex));

                int subRows = Math.Max(1, (row.Icons.Count + 1) / 2);
                for (int i = 0; i < row.Icons.Count; i++)
                {
                    int col = 3 + (i % 2);
                    int subRow = rowIndex + (i / 2);
                    _providersGrid.SetCellPosition(row.Icons[i].Box, new TableLayoutPanelCellPosition(col, subRow));
                }

                rowIndex += subRows;
            }
        }
        finally
        {
            _providersGrid.ResumeLayout(true);
        }

        if (freezeRedraw)
        {
            SendMessage(_providersGrid.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(
                _providersGrid.Handle,
                IntPtr.Zero,
                IntPtr.Zero,
                RDW_ERASE | RDW_FRAME | RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
        else
        {
            _providersGrid.Invalidate();
        }
    }

    private (
        Panel Page,
        ComboBox ProxyModeCombo,
        ComboBox ProxyProtocolCombo,
        TextBox ProxyHostBox,
        NumericUpDown ProxyPortBox,
        Label ProxyProtocolLabel,
        Label ProxyHostLabel,
        Label ProxyPortLabel,
        ComboBox StorageModeCombo,
        TextBox CustomStorageBox,
        Button BrowseStorageButton,
        Label CustomStorageLabel,
        Label StorageConfigPathValue)
        BuildNetworkStoragePage(SettingsSnapshot initial)
    {
        var page = CreatePageHost("Page_network");
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // Proxy section
        AddPageHeader(layout, 0, Strings.Settings_NetworkSection, Strings.Settings_NetworkDescription);

        var proxyGrid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, Sc(16)),
            Padding = new Padding(0),
        };
        proxyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        proxyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var proxyModeCombo = CreateChoiceCombo(
            "ProxyMode",
            new[]
            {
                new ChoiceItem<ProxyMode>(ProxyMode.Direct, Strings.Menu_ProxyDirect),
                new ChoiceItem<ProxyMode>(ProxyMode.System, Strings.Menu_ProxySystem),
                new ChoiceItem<ProxyMode>(ProxyMode.Custom, Strings.Menu_ProxyCustom),
            },
            initial.ProxyMode);
        proxyModeCombo.SelectedIndexChanged += (_, _) => UpdateProxyControlStates();

        var protocolCombo = new ComboBox
        {
            Name = "ProxyProtocol",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = Sc(92),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, Sc(12), 0),
        };
        protocolCombo.Items.AddRange(ProxyProtocols);
        string normalizedProto = initial.ProxyProtocol?.Trim().ToLowerInvariant() ?? "socks5";
        protocolCombo.SelectedItem = Array.IndexOf(ProxyProtocols, normalizedProto) >= 0 ? normalizedProto : "socks5";

        var hostBox = new TextBox
        {
            Name = "ProxyHost",
            Text = initial.ProxyHost,
            Width = Sc(140),
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, Sc(12), 0),
        };

        var portBox = new NumericUpDown
        {
            Name = "ProxyPort",
            Minimum = 1,
            Maximum = 65535,
            Value = Math.Clamp(initial.ProxyPort, 1, 65535),
            Width = Sc(76),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
        };

        var protocolLabel = new Label
        {
            Text = CleanLabel(Strings.Proxy_Protocol),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Sc(4), Sc(14), Sc(8)),
        };
        var hostLabel = new Label
        {
            Text = CleanLabel(Strings.Proxy_Host),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Sc(4), Sc(14), 0),
        };
        var portLabel = new Label
        {
            Text = CleanLabel(Strings.Proxy_Port),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Sc(4), Sc(6), 0),
        };

        var hostPortRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        hostPortRow.Controls.Add(hostBox);
        hostPortRow.Controls.Add(portLabel);
        hostPortRow.Controls.Add(portBox);

        AddFormRow(proxyGrid, 0, Strings.Settings_ProxyMode, proxyModeCombo);
        proxyGrid.Controls.Add(protocolLabel, 0, 1);
        proxyGrid.Controls.Add(protocolCombo, 1, 1);
        proxyGrid.Controls.Add(hostLabel, 0, 2);
        proxyGrid.Controls.Add(hostPortRow, 1, 2);

        layout.Controls.Add(proxyGrid, 0, 2);

        Panel divider = CreateHorizontalDivider(new Padding(0, 0, 0, Sc(14)));
        layout.Controls.Add(divider, 0, 3);

        // Storage section
        AddPageHeader(layout, 4, Strings.Settings_StorageSection, Strings.Settings_StorageDescription);

        var storageGrid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        storageGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        storageGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var storageModeCombo = CreateChoiceCombo(
            "StorageMode",
            new[]
            {
                new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.AppData, Strings.Menu_StorageAppData),
                new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.Portable, Strings.Menu_StoragePortable),
                new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.Custom, Strings.Menu_StorageCustom),
            },
            initial.StorageMode);
        storageModeCombo.SelectedIndexChanged += (_, _) => UpdateStorageControlStates();

        var customStorageLabel = new Label
        {
            Text = CleanLabel(Strings.Settings_StorageFolder),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Sc(4), Sc(14), Sc(8)),
        };

        var customFolderRow = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, Sc(8)),
            Padding = new Padding(0),
        };
        customFolderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        customFolderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var customStorageBox = new TextBox
        {
            Name = "CustomStorageRoot",
            Text = initial.CustomStorageRoot,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, Sc(8), 0),
        };
        customStorageBox.TextChanged += (_, _) => UpdateStoragePreview();

        var browseButton = new Button
        {
            Name = "BrowseStorageFolder",
            Text = Strings.Settings_Browse,
            AutoSize = true,
            MinimumSize = new Size(Sc(74), Sc(25)),
            Margin = new Padding(0),
        };
        browseButton.Click += (_, _) => BrowseCustomStorageFolder();

        customFolderRow.Controls.Add(customStorageBox, 0, 0);
        customFolderRow.Controls.Add(browseButton, 1, 0);

        var configPathLabel = new Label
        {
            Text = CleanLabel(Strings.Settings_StorageConfigPathLabel),
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, Sc(2), Sc(14), 0),
        };
        _mutedLabels.Add(configPathLabel);

        var configPathValue = new Label
        {
            Name = "StorageConfigPath",
            AutoSize = true,
            MaximumSize = new Size(Sc(420), 0),
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, Sc(2), 0, 0),
            UseMnemonic = false,
        };
        _mutedLabels.Add(configPathValue);

        AddFormRow(storageGrid, 0, Strings.Settings_StorageMode, storageModeCombo);
        storageGrid.Controls.Add(customStorageLabel, 0, 1);
        storageGrid.Controls.Add(customFolderRow, 1, 1);
        storageGrid.Controls.Add(configPathLabel, 0, 2);
        storageGrid.Controls.Add(configPathValue, 1, 2);

        layout.Controls.Add(storageGrid, 0, 6);
        page.Controls.Add(layout);

        return (
            page,
            proxyModeCombo,
            protocolCombo,
            hostBox,
            portBox,
            protocolLabel,
            hostLabel,
            portLabel,
            storageModeCombo,
            customStorageBox,
            browseButton,
            customStorageLabel,
            configPathValue);
    }

    private void BrowseCustomStorageFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = Strings.Storage_SelectCustomFolder,
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_customStorageBox.Text.Trim())
                ? _customStorageBox.Text.Trim()
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _customStorageBox.Text = dialog.SelectedPath;
            SelectChoiceValue(_storageModeCombo, SettingsStorageMode.Custom);
            UpdateStorageControlStates();
        }
    }

    private void UpdateProxyControlStates()
    {
        bool isCustom = SelectedValue(_proxyModeCombo, ProxyMode.System) == ProxyMode.Custom;
        _proxyProtocolCombo.Enabled = isCustom;
        _proxyHostBox.Enabled = isCustom;
        _proxyPortBox.Enabled = isCustom;
        _proxyProtocolLabel.Enabled = isCustom;
        _proxyHostLabel.Enabled = isCustom;
        _proxyPortLabel.Enabled = isCustom;
    }

    private void UpdateStorageControlStates()
    {
        bool isCustom = SelectedValue(_storageModeCombo, SettingsStorageMode.AppData) == SettingsStorageMode.Custom;
        _customStorageBox.Enabled = isCustom;
        _browseStorageButton.Enabled = isCustom;
        _customStorageLabel.Enabled = isCustom;
        UpdateStoragePreview();
    }

    private void UpdateStoragePreview()
    {
        SettingsStorageMode mode = SelectedValue(_storageModeCombo, SettingsStorageMode.AppData);
        string customRoot = _customStorageBox.Text.Trim();
        if (mode == SettingsStorageMode.Custom && string.IsNullOrWhiteSpace(customRoot))
        {
            _storageConfigPathValue.Text = "—";
            return;
        }

        try
        {
            _storageConfigPathValue.Text = _previewConfigRoot(mode, customRoot);
        }
        catch
        {
            _storageConfigPathValue.Text = "—";
        }
    }

    private void AddNavEntry(FlowLayoutPanel host, string id, string label, Panel page, int width)
    {
        var button = new NavItemControl
        {
            Name = $"Nav_{id}",
            Text = label,
            Width = width,
            Height = Sc(34),
            Margin = new Padding(0, 0, 0, Sc(4)),
        };
        button.Click += (_, _) => SelectPage(id);
        host.Controls.Add(button);

        _navEntries.Add(new NavEntry(id, button, page));
    }

    private void ApplyNavColors()
    {
        bool dark = Application.IsDarkModeEnabled;
        Color sidebarBg = dark ? Color.FromArgb(24, 24, 26) : Color.FromArgb(245, 246, 248);
        Color activeBg = dark ? Color.FromArgb(46, 46, 52) : Color.FromArgb(228, 234, 243);
        Color hoverBg = dark ? Color.FromArgb(36, 36, 41) : Color.FromArgb(236, 239, 244);
        Color accent = dark ? Color.FromArgb(96, 165, 250) : Color.FromArgb(37, 99, 235);
        Color activeFg = SystemColors.ControlText;
        Color inactiveFg = dark ? Color.FromArgb(196, 198, 206) : Color.FromArgb(65, 70, 80);

        foreach (NavEntry entry in _navEntries)
        {
            bool active = string.Equals(entry.Id, _activePage, StringComparison.Ordinal);
            entry.Button.ConfigureAppearance(
                active,
                sidebarBg,
                activeBg,
                hoverBg,
                accent,
                activeFg,
                inactiveFg,
                _navFont,
                _navActiveFont);
        }
    }

    private void AddPageHeader(TableLayoutPanel layout, int startRow, string title, string description)
    {
        var titleLabel = new Label
        {
            Text = title,
            Font = _sectionTitleFont,
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, Sc(4)),
        };
        var descLabel = new Label
        {
            Text = description,
            AutoSize = true,
            MaximumSize = new Size(Sc(460), 0),
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, Sc(14)),
        };
        _mutedLabels.Add(descLabel);

        layout.Controls.Add(titleLabel, 0, startRow);
        layout.Controls.Add(descLabel, 0, startRow + 1);
    }

    private Panel CreatePageHost(string name) => new BufferedPanel
    {
        Name = name,
        Dock = DockStyle.Fill,
        Margin = new Padding(0),
        Padding = new Padding(0),
        Visible = false,
    };

    private Panel CreateHorizontalDivider(Padding margin)
    {
        var divider = new Panel
        {
            Height = 1,
            Dock = DockStyle.Fill,
            Margin = margin,
        };
        _dividers.Add(divider);
        return divider;
    }

    private CheckBox MakeCheckBox(string name, string text, bool isChecked) => new()
    {
        Name = name,
        Text = text,
        Checked = isChecked,
        UseMnemonic = false,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, Sc(2), 0, Sc(6)),
    };

    private void AddFormRow(TableLayoutPanel grid, int rowIndex, string labelText, Control control, bool lastRow = false)
    {
        var label = new Label
        {
            Text = CleanLabel(labelText),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Sc(4), Sc(14), lastRow ? 0 : Sc(8)),
            UseMnemonic = false,
        };
        control.Margin = new Padding(0, 0, 0, lastRow ? 0 : Sc(8));
        grid.Controls.Add(label, 0, rowIndex);
        grid.Controls.Add(control, 1, rowIndex);
    }

    private static string CleanLabel(string text) => text.TrimEnd(':', '：');

    private ComboBox CreateChoiceCombo<T>(string name, IReadOnlyList<ChoiceItem<T>> items, T selectedValue)
    {
        var combo = new ComboBox
        {
            Name = name,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = Sc(200),
            Anchor = AnchorStyles.Left,
        };
        foreach (ChoiceItem<T> item in items)
            combo.Items.Add(item);
        SelectChoiceValue(combo, selectedValue);
        return combo;
    }

    private static void SelectChoiceValue<T>(ComboBox combo, T value)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ChoiceItem<T> item && EqualityComparer<T>.Default.Equals(item.Value, value))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private static T SelectedValue<T>(ComboBox combo, T fallback) =>
        combo.SelectedItem is ChoiceItem<T> item ? item.Value : fallback;

    private static string FormatMinutes(int minutes) =>
        minutes < 60
            ? string.Format(Strings.Interval_MinutesFormat, minutes)
            : string.Format(Strings.Interval_HoursFormat, minutes / 60);

    private void SetEnabledProviderIconsChecked(bool isChecked)
    {
        foreach (RowControls row in _providerRows)
        {
            if (!row.EnableBox.Checked)
                continue;
            foreach (IconControl icon in row.Icons)
                icon.Box.Checked = isChecked;
        }
    }

    private int Sc(int dip) => (int)Math.Round(dip * (DeviceDpi / 96f));

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sectionTitleFont.Dispose();
            _subHeaderFont.Dispose();
            _navFont.Dispose();
            _navActiveFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
