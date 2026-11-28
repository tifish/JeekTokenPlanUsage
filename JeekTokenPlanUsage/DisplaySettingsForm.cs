using System.Drawing.Drawing2D;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Modeless single-instance dialog combining provider visibility and per-provider
/// tray icon selection. Replaces the old five provider menu toggles and the
/// global None / Single / Double icon display mode.
internal sealed class DisplaySettingsForm : Form
{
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

    private sealed record IconControl(string Id, CheckBox Box);

    private sealed record RowControls(
        string ProviderId,
        CheckBox EnableBox,
        IReadOnlyList<IconControl> Icons);

    private readonly Action<IReadOnlyList<ProviderRowResult>> _onApply;
    private readonly List<RowControls> _rows = new();
    private readonly List<Bitmap> _swatches = new();
    private readonly Font _headerFont;
    private readonly Label _descriptionLabel;
    private readonly Label _providerHeaderLabel;
    private readonly Label _iconsHeaderLabel;
    private readonly Panel _headerDivider;
    private readonly Button _hideAllButton;
    private readonly Button _showAllButton;
    private readonly Button _okButton;
    private readonly Button _cancelButton;

    public DisplaySettingsForm(
        IReadOnlyList<ProviderRowConfig> rows,
        Action<IReadOnlyList<ProviderRowResult>> onApply)
    {
        _onApply = onApply;

        Name = "DisplaySettingsDialog";
        Text = Strings.DisplaySettings_Title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ShowIcon = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.ControlText;

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _descriptionLabel = new Label
        {
            Text = Strings.DisplaySettings_Description,
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 14),
        };
        root.Controls.Add(_descriptionLabel, 0, 0);

        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _headerFont = new Font(Font, FontStyle.Bold);

        _providerHeaderLabel = new Label
        {
            Text = Strings.DisplaySettings_ProviderColumn,
            Font = _headerFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 0, 24, 6),
        };
        _iconsHeaderLabel = new Label
        {
            Text = Strings.DisplaySettings_IconsColumn,
            Font = _headerFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 0, 0, 6),
        };
        grid.Controls.Add(_providerHeaderLabel, 0, 0);
        grid.Controls.Add(_iconsHeaderLabel, 1, 0);
        grid.SetColumnSpan(_iconsHeaderLabel, 2);

        _headerDivider = new Panel
        {
            Height = 1,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.ControlDark,
            Margin = new Padding(0, 0, 0, 8),
        };
        grid.Controls.Add(_headerDivider, 0, 1);
        grid.SetColumnSpan(_headerDivider, 3);

        int swatchPx = Math.Max(14, (int)Math.Round(16 * (DeviceDpi / 96f)));
        int rowIndex = 2;
        foreach (ProviderRowConfig row in rows)
        {
            var enableBox = new CheckBox
            {
                Name = $"Enable_{row.ProviderId}",
                Text = row.DisplayName,
                Checked = row.Enabled,
                UseMnemonic = false,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 24, 6),
            };
            grid.Controls.Add(enableBox, 0, rowIndex);

            var iconControls = new List<IconControl>(row.Icons.Count);
            var enableSetters = new List<Action<bool>>(row.Icons.Count);

            int subRows = Math.Max(1, (row.Icons.Count + 1) / 2);
            for (int i = 0; i < row.Icons.Count; i++)
            {
                IconOption option = row.Icons[i];
                int col = 1 + (i % 2);
                int subRow = rowIndex + (i / 2);
                bool isLastSubRow = (i / 2) == subRows - 1;
                Padding cellMargin = new(
                    0,
                    3,
                    col == 1 ? 20 : 0,
                    isLastSubRow ? 7 : 3);

                (Control cell, CheckBox box, Action<bool> setEnabled) = CreateIconOptionCell(
                    $"Icon_{row.ProviderId}_{option.Id}",
                    option,
                    swatchPx,
                    cellMargin);
                setEnabled(row.Enabled);

                grid.Controls.Add(cell, col, subRow);
                iconControls.Add(new IconControl(option.Id, box));
                enableSetters.Add(setEnabled);
            }

            enableBox.CheckedChanged += (_, _) =>
            {
                bool enabled = enableBox.Checked;
                foreach (Action<bool> setter in enableSetters)
                    setter(enabled);
            };

            _rows.Add(new RowControls(row.ProviderId, enableBox, iconControls));
            rowIndex += subRows;
        }

        root.Controls.Add(grid, 0, 1);

        var footer = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 0),
            Padding = new Padding(0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var quickActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 20, 0),
            Padding = new Padding(0),
        };

        _hideAllButton = new Button
        {
            Name = "HideAllIcons",
            Text = Strings.DisplaySettings_HideAllIcons,
            AutoSize = true,
            MinimumSize = new Size(0, 28),
            Margin = new Padding(0, 0, 8, 0),
        };
        _hideAllButton.Click += (_, _) => SetEnabledProviderIconsChecked(false);

        _showAllButton = new Button
        {
            Name = "ShowAllIcons",
            Text = Strings.DisplaySettings_ShowAllIcons,
            AutoSize = true,
            MinimumSize = new Size(0, 28),
            Margin = new Padding(0),
        };
        _showAllButton.Click += (_, _) => SetEnabledProviderIconsChecked(true);

        quickActions.Controls.Add(_hideAllButton);
        quickActions.Controls.Add(_showAllButton);

        var dialogButtons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        _okButton = new Button
        {
            Name = "OkButton",
            Text = Strings.DisplaySettings_Ok,
            AutoSize = true,
            MinimumSize = new Size(76, 28),
            Margin = new Padding(8, 0, 0, 0),
        };
        _okButton.Click += (_, _) => CommitAndClose();

        _cancelButton = new Button
        {
            Name = "CancelButton",
            Text = Strings.DisplaySettings_Cancel,
            AutoSize = true,
            MinimumSize = new Size(76, 28),
            Margin = new Padding(0),
        };
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        dialogButtons.Controls.Add(_okButton);
        dialogButtons.Controls.Add(_cancelButton);

        footer.Controls.Add(quickActions, 0, 0);
        footer.Controls.Add(dialogButtons, 1, 0);
        root.Controls.Add(footer, 0, 2);

        Controls.Add(root);
        AcceptButton = _okButton;
        CancelButton = _cancelButton;
        NotifyThemeChanged();
    }

    public void NotifyThemeChanged()
    {
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.ControlText;
        _descriptionLabel.ForeColor = SystemColors.GrayText;
        _headerDivider.BackColor = SystemColors.ControlDark;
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

    internal IReadOnlyList<ProviderRowResult> CaptureResults()
    {
        var results = new List<ProviderRowResult>(_rows.Count);
        foreach (RowControls row in _rows)
        {
            var icons = new List<string>(row.Icons.Count);
            foreach (IconControl icon in row.Icons)
            {
                if (icon.Box.Checked)
                    icons.Add(icon.Id);
            }
            results.Add(new ProviderRowResult(row.ProviderId, row.EnableBox.Checked, icons));
        }
        return results;
    }

    private void SetEnabledProviderIconsChecked(bool isChecked)
    {
        foreach (RowControls row in _rows)
        {
            if (!row.EnableBox.Checked)
                continue;
            foreach (IconControl icon in row.Icons)
                icon.Box.Checked = isChecked;
        }
    }

    private void CommitAndClose()
    {
        IReadOnlyList<ProviderRowResult> results = CaptureResults();
        DialogResult = DialogResult.OK;
        _onApply(results);
        Close();
    }

    private (Control Cell, CheckBox CheckBox, Action<bool> SetEnabled) CreateIconOptionCell(
        string name,
        IconOption option,
        int swatchPx,
        Padding margin)
    {
        Bitmap activeSwatch = RenderSwatch(option.FrameColor, swatchPx, dimmed: false);
        Bitmap dimmedSwatch = RenderSwatch(option.FrameColor, swatchPx, dimmed: true);
        _swatches.Add(activeSwatch);
        _swatches.Add(dimmedSwatch);

        var cell = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            Margin = margin,
            Padding = new Padding(0),
        };

        var checkBox = new CheckBox
        {
            Name = name,
            Text = option.Label,
            Checked = option.Checked,
            UseMnemonic = false,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 0, 0),
        };

        var swatch = new PictureBox
        {
            Size = new Size(swatchPx, swatchPx),
            SizeMode = PictureBoxSizeMode.CenterImage,
            Image = activeSwatch,
            Margin = new Padding(0, 2, 5, 0),
            Cursor = Cursors.Hand,
        };
        swatch.Click += (_, _) =>
        {
            if (checkBox.Enabled)
                checkBox.Checked = !checkBox.Checked;
        };

        cell.Controls.Add(swatch);
        cell.Controls.Add(checkBox);

        void SetEnabled(bool enabled)
        {
            checkBox.Enabled = enabled;
            swatch.Image = enabled ? activeSwatch : dimmedSwatch;
            swatch.Cursor = enabled ? Cursors.Hand : Cursors.Default;
        }

        return (cell, checkBox, SetEnabled);
    }

    /// Renders a miniature icon badge matching IconRenderer's framed dark badge
    /// so each option doubles as a color legend for its tray icon.
    private static Bitmap RenderSwatch(Color frameColor, int size, bool dimmed)
    {
        var bmp = new Bitmap(size, size);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        int alpha = dimmed ? 95 : 255;
        float thickness = Math.Max(2f, size * 0.14f);
        float inset = thickness / 2f + 1f;
        float w = size - inset * 2f;
        float radius = Math.Max(2f, w * 0.22f);

        using GraphicsPath fillPath = RoundedRect(new RectangleF(inset, inset, w, w), radius);
        using var fillBrush = new SolidBrush(Color.FromArgb(dimmed ? 90 : 255, 0, 0, 0));
        g.FillPath(fillBrush, fillPath);

        using var pen = new Pen(Color.FromArgb(alpha, frameColor), thickness) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, fillPath);
        return bmp;
    }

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
            _headerFont.Dispose();
            foreach (Bitmap bmp in _swatches)
                bmp.Dispose();
            _swatches.Clear();
        }
        base.Dispose(disposing);
    }
}
