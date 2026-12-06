using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Modeless single-instance Avalonia Settings window consolidating all
/// application preferences (General, Providers & icons, Network & storage)
/// into a sidebar-navigated Fluent dialog.
internal sealed class SettingsWindow : Window
{
    public const string GeneralPageId = "general";
    public const string ProvidersPageId = "providers";
    public const string NetworkPageId = "network";

    private static readonly string[] ProxyProtocols = ["socks5", "http"];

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

    private sealed class IconChipControl : ToggleButton
    {
        public string IconId { get; }
        public Color FrameColor { get; }

        private readonly Border _chipBorder;
        private readonly Ellipse _dot;
        private readonly TextBlock _label;
        private readonly TextBlock _check;

        public IconChipControl(string iconId, string label, Color frameColor, bool isChecked)
        {
            IconId = iconId;
            FrameColor = frameColor;
            IsChecked = isChecked;
            Padding = new Thickness(0);
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            Cursor = new Cursor(StandardCursorType.Hand);

            _dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(frameColor),
                VerticalAlignment = VerticalAlignment.Center,
            };

            _label = new TextBlock
            {
                Text = label,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _check = new TextBlock
            {
                Text = "✓",
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Width = 12,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _chipBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(9, 5),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { _dot, _label, _check },
                },
            };

            Content = _chipBorder;
            IsCheckedChanged += (_, _) => UpdateVisuals();
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsEnabledProperty)
                    UpdateVisuals();
            };

            UpdateVisuals();
        }

        public void UpdateVisuals()
        {
            bool dark = SystemTheme.IsDarkTheme;
            bool checkedState = IsChecked == true;
            bool enabled = IsEnabled;

            _check.Opacity = checkedState ? 1.0 : 0.0;

            if (!enabled)
            {
                _chipBorder.Background = Brushes.Transparent;
                _chipBorder.BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(56, 56, 64) : Color.FromRgb(220, 224, 232));
                _dot.Opacity = 0.38;
                _label.Opacity = 0.42;
                _check.Opacity = checkedState ? 0.42 : 0.0;
                return;
            }

            _dot.Opacity = checkedState ? 1.0 : 0.72;
            _label.Opacity = checkedState ? 1.0 : 0.76;

            if (checkedState)
            {
                _chipBorder.Background = new SolidColorBrush(Color.FromArgb(dark ? (byte)42 : (byte)28, FrameColor.R, FrameColor.G, FrameColor.B));
                _chipBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(dark ? (byte)190 : (byte)170, FrameColor.R, FrameColor.G, FrameColor.B));
                _check.Foreground = new SolidColorBrush(FrameColor);
            }
            else
            {
                _chipBorder.Background = new SolidColorBrush(dark ? Color.FromRgb(38, 38, 44) : Color.FromRgb(248, 249, 252));
                _chipBorder.BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(68, 68, 78) : Color.FromRgb(208, 214, 224));
            }
        }
    }

    private sealed class ProviderRowState
    {
        public required string ProviderId { get; init; }
        public required Border Card { get; init; }
        public required CheckBox EnableBox { get; init; }
        public required Button MoveUpButton { get; init; }
        public required Button MoveDownButton { get; init; }
        public required List<IconChipControl> Chips { get; init; }
    }

    private readonly SettingsSnapshot _snapshot;
    private readonly Action<SettingsDialogResult> _onApply;

    private readonly Dictionary<string, Button> _navButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Control> _pages = new(StringComparer.Ordinal);
    private readonly List<ProviderRowState> _providerRows = new();

    private readonly CheckBox _runAtStartup;
    private readonly CheckBox _enableNotifications;
    private readonly CheckBox _showTaskbarWidget;
    private readonly CheckBox _autoUpdate;
    private readonly CheckBox _disableMirror;
    private readonly ComboBox _pollInterval;
    private readonly ComboBox _themeCombo;
    private readonly ComboBox _languageCombo;

    private readonly StackPanel _providersListPanel;

    private readonly ComboBox _proxyMode;
    private readonly ComboBox _proxyProtocol;
    private readonly TextBox _proxyHost;
    private readonly NumericUpDown _proxyPort;
    private readonly ComboBox _storageMode;
    private readonly TextBox _customStorageRoot;
    private readonly Button _browseStorage;
    private readonly TextBlock _storageConfigPath;
    private readonly TextBlock _validationText;
    private readonly Border _sidebarBorder;
    private readonly Border _footerBorder;

    private string _activePage = GeneralPageId;

    public SettingsWindow(
        SettingsSnapshot snapshot,
        Action<SettingsDialogResult> onApply,
        string? initialPage = null)
    {
        _snapshot = snapshot;
        _onApply = onApply;

        Name = "SettingsWindow";
        Title = Strings.Settings_Title;
        Width = 720;
        Height = 520;
        MinWidth = 660;
        MinHeight = 460;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = AboutWindow.LoadAppIcon();

        // Sidebar navigation
        var sidebarStack = new StackPanel
        {
            Margin = new Thickness(10, 14),
            Spacing = 4,
        };
        sidebarStack.Children.Add(BuildNavButton(GeneralPageId, Strings.Settings_TabGeneral));
        sidebarStack.Children.Add(BuildNavButton(ProvidersPageId, Strings.Settings_TabProviders));
        sidebarStack.Children.Add(BuildNavButton(NetworkPageId, Strings.Settings_TabNetwork));

        _sidebarBorder = new Border
        {
            Width = 172,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebarStack,
        };

        // General page
        _runAtStartup = new CheckBox { Name = "RunAtStartup", Content = Strings.Menu_RunAtStartup, IsChecked = snapshot.RunAtStartup };
        _enableNotifications = new CheckBox { Name = "EnableNotifications", Content = Strings.Menu_EnableNotifications, IsChecked = snapshot.EnableThresholdNotifications };
        _showTaskbarWidget = new CheckBox { Name = "ShowTaskbarWidget", Content = Strings.Menu_ShowTaskbarWidget, IsChecked = snapshot.ShowTaskbarWidget };
        _autoUpdate = new CheckBox { Name = "AutoUpdate", Content = Strings.Menu_AutoUpdate, IsChecked = snapshot.AutoUpdate };
        _disableMirror = new CheckBox { Name = "DisableMirrorDownload", Content = Strings.Settings_DisableMirrorDownload, IsChecked = snapshot.DisableMirrorDownload };

        _pollInterval = new ComboBox { Name = "PollInterval", MinWidth = 190 };
        foreach (int mins in snapshot.AllowedPollMinutes)
            _pollInterval.Items.Add(new ChoiceItem<int>(mins, string.Format(Strings.Interval_MinutesFormat, mins)));
        _pollInterval.SelectedIndex = Math.Max(0, snapshot.AllowedPollMinutes.ToList().IndexOf(snapshot.PollMinutes));

        _themeCombo = new ComboBox { Name = "Theme", MinWidth = 190 };
        var themeChoices = new[]
        {
            new ChoiceItem<string>("system", Strings.Theme_System),
            new ChoiceItem<string>("light", Strings.Theme_Light),
            new ChoiceItem<string>("dark", Strings.Theme_Dark),
        };
        foreach (var item in themeChoices)
            _themeCombo.Items.Add(item);
        _themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(themeChoices, c => c.Value == snapshot.Theme));

        _languageCombo = new ComboBox { Name = "Language", MinWidth = 190 };
        var langChoices = new[]
        {
            new ChoiceItem<string>("", Strings.Menu_LanguageAuto),
            new ChoiceItem<string>("zh-CN", "简体中文"),
            new ChoiceItem<string>("en", "English"),
        };
        foreach (var item in langChoices)
            _languageCombo.Items.Add(item);
        _languageCombo.SelectedIndex = Math.Max(0, Array.FindIndex(langChoices, c => string.Equals(c.Value, snapshot.Language, StringComparison.OrdinalIgnoreCase)));

        Control generalPage = BuildGeneralPage();

        // Providers page
        _providersListPanel = new StackPanel { Spacing = 8 };
        Control providersPage = BuildProvidersPage(snapshot);

        // Network & Storage page
        _proxyMode = new ComboBox { Name = "ProxyMode", MinWidth = 210 };
        var proxyModes = new[]
        {
            new ChoiceItem<ProxyMode>(ProxyMode.Direct, Strings.Menu_ProxyDirect),
            new ChoiceItem<ProxyMode>(ProxyMode.System, Strings.Menu_ProxySystem),
            new ChoiceItem<ProxyMode>(ProxyMode.Custom, Strings.Menu_ProxyCustom),
        };
        foreach (var item in proxyModes)
            _proxyMode.Items.Add(item);
        _proxyMode.SelectedIndex = Math.Max(0, Array.FindIndex(proxyModes, c => c.Value == snapshot.ProxyMode));

        _proxyProtocol = new ComboBox { Name = "ProxyProtocol", MinWidth = 210 };
        foreach (string proto in ProxyProtocols)
            _proxyProtocol.Items.Add(proto);
        _proxyProtocol.SelectedIndex = Math.Max(0, Array.FindIndex(ProxyProtocols, p => string.Equals(p, snapshot.ProxyProtocol, StringComparison.OrdinalIgnoreCase)));

        _proxyHost = new TextBox { Name = "ProxyHost", Text = snapshot.ProxyHost, MinWidth = 210 };
        _proxyPort = new NumericUpDown
        {
            Name = "ProxyPort",
            Minimum = 1,
            Maximum = 65535,
            Increment = 1,
            FormatString = "0",
            Value = Math.Clamp(snapshot.ProxyPort, 1, 65535),
            MinWidth = 120,
        };

        _storageMode = new ComboBox { Name = "StorageMode", MinWidth = 210 };
        var storageModes = new[]
        {
            new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.AppData, Strings.Menu_StorageAppData),
            new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.Portable, Strings.Menu_StoragePortable),
            new ChoiceItem<SettingsStorageMode>(SettingsStorageMode.Custom, Strings.Menu_StorageCustom),
        };
        foreach (var item in storageModes)
            _storageMode.Items.Add(item);
        _storageMode.SelectedIndex = Math.Max(0, Array.FindIndex(storageModes, c => c.Value == snapshot.StorageMode));

        _customStorageRoot = new TextBox { Name = "CustomStorageRoot", Text = snapshot.CustomStorageRoot };
        _browseStorage = new Button { Name = "BrowseStorageFolder", Content = Strings.Settings_Browse, MinWidth = 84 };
        _storageConfigPath = new TextBlock
        {
            Name = "StorageConfigPath",
            FontSize = 12,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap,
        };

        Control networkPage = BuildNetworkPage();

        _pages[GeneralPageId] = generalPage;
        _pages[ProvidersPageId] = providersPage;
        _pages[NetworkPageId] = networkPage;

        var pageHost = new Grid();
        foreach (Control page in _pages.Values)
            pageHost.Children.Add(page);

        var bodyGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
        };
        Grid.SetColumn(_sidebarBorder, 0);
        Grid.SetColumn(pageHost, 1);
        bodyGrid.Children.Add(_sidebarBorder);
        bodyGrid.Children.Add(pageHost);

        // Footer with validation message + OK / Cancel
        _validationText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(235, 87, 87)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };

        var okButton = new Button
        {
            Name = "SettingsOk",
            Content = Strings.DisplaySettings_Ok,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            Classes = { "accent" },
        };
        okButton.Click += (_, _) => CommitAndClose();

        var cancelButton = new Button
        {
            Name = "SettingsCancel",
            Content = Strings.DisplaySettings_Cancel,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true,
        };
        cancelButton.Click += (_, _) => Close();

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = new Thickness(16, 10),
        };
        Grid.SetColumn(_validationText, 0);
        Grid.SetColumn(okButton, 1);
        Grid.SetColumn(cancelButton, 2);
        okButton.Margin = new Thickness(10, 0, 8, 0);
        footerGrid.Children.Add(_validationText);
        footerGrid.Children.Add(okButton);
        footerGrid.Children.Add(cancelButton);

        _footerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerGrid,
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        Grid.SetRow(bodyGrid, 0);
        Grid.SetRow(_footerBorder, 1);
        root.Children.Add(bodyGrid);
        root.Children.Add(_footerBorder);

        Content = root;

        _proxyMode.SelectionChanged += (_, _) => UpdateProxyControlsState();
        _storageMode.SelectionChanged += (_, _) => UpdateStorageControlsState();
        _customStorageRoot.TextChanged += (_, _) => UpdateStoragePreview();
        _browseStorage.Click += async (_, _) => await BrowseStorageFolderAsync();

        UpdateProxyControlsState();
        UpdateStorageControlsState();
        SelectPage(NormalizePageId(initialPage));
        NotifyThemeChanged();
    }

    public string ActivePage => _activePage;

    public void SelectPage(string pageId)
    {
        string normalized = NormalizePageId(pageId);
        _activePage = normalized;
        foreach ((string id, Control page) in _pages)
            page.IsVisible = id == normalized;
        UpdateSidebarVisuals();
    }

    public void NotifyThemeChanged()
    {
        bool dark = SystemTheme.IsDarkTheme;
        Color divider = dark ? Color.FromRgb(54, 54, 62) : Color.FromRgb(224, 228, 236);
        Color sidebarBg = dark ? Color.FromRgb(28, 28, 33) : Color.FromRgb(245, 246, 250);
        Color cardBg = dark ? Color.FromRgb(34, 34, 40) : Color.FromRgb(252, 252, 254);

        _sidebarBorder.Background = new SolidColorBrush(sidebarBg);
        _sidebarBorder.BorderBrush = new SolidColorBrush(divider);
        _footerBorder.BorderBrush = new SolidColorBrush(divider);

        foreach (ProviderRowState row in _providerRows)
        {
            row.Card.Background = new SolidColorBrush(cardBg);
            row.Card.BorderBrush = new SolidColorBrush(divider);
            foreach (IconChipControl chip in row.Chips)
                chip.UpdateVisuals();
        }

        UpdateSidebarVisuals();
    }

    private Button BuildNavButton(string pageId, string label)
    {
        var btn = new Button
        {
            Name = $"Nav_{pageId}",
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 9),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        btn.Click += (_, _) => SelectPage(pageId);
        _navButtons[pageId] = btn;
        return btn;
    }

    private void UpdateSidebarVisuals()
    {
        bool dark = SystemTheme.IsDarkTheme;
        IBrush activeBg = new SolidColorBrush(dark ? Color.FromRgb(52, 54, 64) : Color.FromRgb(228, 234, 246));
        foreach ((string id, Button btn) in _navButtons)
        {
            bool active = id == _activePage;
            btn.Background = active ? activeBg : Brushes.Transparent;
            btn.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    private Control BuildGeneralPage()
    {
        var panel = new StackPanel
        {
            Name = "Page_general",
            Margin = new Thickness(22, 18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Settings_TabGeneral, FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Settings_GeneralDescription, FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Spacing = 8,
                    Margin = new Thickness(0, 4, 0, 6),
                    Children =
                    {
                        _runAtStartup,
                        _enableNotifications,
                        _showTaskbarWidget,
                        _autoUpdate,
                        _disableMirror,
                    },
                },
                BuildFormRow(Strings.Menu_RefreshInterval, _pollInterval),
                BuildFormRow(Strings.Menu_Theme, _themeCombo),
                BuildFormRow(Strings.Menu_Language, _languageCombo),
            },
        };

        return new ScrollViewer { Content = panel };
    }

    private Control BuildProvidersPage(SettingsSnapshot snapshot)
    {
        foreach (ProviderRowConfig rowCfg in snapshot.Providers)
            _providerRows.Add(CreateProviderRow(rowCfg));
        RebuildProvidersVisualOrder();

        var hideAll = new Button { Name = "HideAllIcons", Content = Strings.DisplaySettings_HideAllIcons };
        hideAll.Click += (_, _) => SetAllIconChips(false);

        var showAll = new Button { Name = "ShowAllIcons", Content = Strings.DisplaySettings_ShowAllIcons };
        showAll.Click += (_, _) => SetAllIconChips(true);

        var bulkBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { showAll, hideAll },
        };

        var panel = new StackPanel
        {
            Name = "Page_providers",
            Margin = new Thickness(22, 18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Settings_TabProviders, FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.DisplaySettings_Description, FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap },
                bulkBar,
                _providersListPanel,
            },
        };

        return new ScrollViewer { Content = panel };
    }

    private ProviderRowState CreateProviderRow(ProviderRowConfig config)
    {
        var enableBox = new CheckBox
        {
            Name = $"Enable_{config.ProviderId}",
            Content = config.DisplayName,
            IsChecked = config.Enabled,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var moveUp = new Button
        {
            Name = $"MoveUp_{config.ProviderId}",
            Content = "▲",
            FontSize = 10,
            Padding = new Thickness(6, 3),
            MinWidth = 26,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        var moveDown = new Button
        {
            Name = $"MoveDown_{config.ProviderId}",
            Content = "▼",
            FontSize = 10,
            Padding = new Thickness(6, 3),
            MinWidth = 26,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        var chipsPanel = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        var chips = new List<IconChipControl>(config.Icons.Count);
        foreach (IconOption icon in config.Icons)
        {
            var chip = new IconChipControl(icon.Id, icon.Label, icon.FrameColor, icon.Checked)
            {
                Name = $"Icon_{config.ProviderId}_{icon.Id}",
                IsEnabled = config.Enabled,
            };
            chips.Add(chip);
            chipsPanel.Children.Add(chip);
        }

        enableBox.IsCheckedChanged += (_, _) =>
        {
            bool enabled = enableBox.IsChecked == true;
            foreach (IconChipControl chip in chips)
                chip.IsEnabled = enabled;
        };

        var topGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
        };
        Grid.SetColumn(enableBox, 0);
        Grid.SetColumn(moveUp, 1);
        Grid.SetColumn(moveDown, 2);
        moveUp.Margin = new Thickness(0, 0, 4, 0);
        topGrid.Children.Add(enableBox);
        topGrid.Children.Add(moveUp);
        topGrid.Children.Add(moveDown);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { topGrid, chipsPanel },
            },
        };

        var state = new ProviderRowState
        {
            ProviderId = config.ProviderId,
            Card = card,
            EnableBox = enableBox,
            MoveUpButton = moveUp,
            MoveDownButton = moveDown,
            Chips = chips,
        };

        moveUp.Click += (_, _) => MoveProviderRow(state, -1);
        moveDown.Click += (_, _) => MoveProviderRow(state, +1);
        return state;
    }

    private void MoveProviderRow(ProviderRowState row, int delta)
    {
        int index = _providerRows.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _providerRows.Count)
            return;
        (_providerRows[index], _providerRows[target]) = (_providerRows[target], _providerRows[index]);
        RebuildProvidersVisualOrder();
    }

    private void RebuildProvidersVisualOrder()
    {
        _providersListPanel.Children.Clear();
        for (int i = 0; i < _providerRows.Count; i++)
        {
            ProviderRowState row = _providerRows[i];
            row.MoveUpButton.IsEnabled = i > 0;
            row.MoveDownButton.IsEnabled = i < _providerRows.Count - 1;
            _providersListPanel.Children.Add(row.Card);
        }
    }

    private void SetAllIconChips(bool check)
    {
        foreach (ProviderRowState row in _providerRows)
        {
            foreach (IconChipControl chip in row.Chips)
                chip.IsChecked = check;
        }
    }

    private Control BuildNetworkPage()
    {
        var customRootGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto"),
        };
        Grid.SetColumn(_customStorageRoot, 0);
        Grid.SetColumn(_browseStorage, 2);
        customRootGrid.Children.Add(_customStorageRoot);
        customRootGrid.Children.Add(_browseStorage);

        var panel = new StackPanel
        {
            Name = "Page_network",
            Margin = new Thickness(22, 18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Settings_NetworkSection, FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Settings_NetworkDescription, FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap },
                BuildFormRow(Strings.Settings_ProxyMode, _proxyMode),
                BuildFormRow(Strings.Proxy_Protocol, _proxyProtocol),
                BuildFormRow(Strings.Proxy_Host, _proxyHost),
                BuildFormRow(Strings.Proxy_Port, _proxyPort),
                new Border { Height = 8 },
                new TextBlock { Text = Strings.Settings_StorageSection, FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Settings_StorageDescription, FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap },
                BuildFormRow(Strings.Settings_StorageMode, _storageMode),
                BuildFormRow(Strings.Settings_StorageFolder, customRootGrid),
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = Strings.Settings_StorageConfigPathLabel, FontSize = 12, FontWeight = FontWeight.Medium },
                        _storageConfigPath,
                    },
                },
            },
        };

        return new ScrollViewer { Content = panel };
    }

    private static Grid BuildFormRow(string label, Control field)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("156,*"),
        };
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        Grid.SetColumn(text, 0);
        Grid.SetColumn(field, 1);
        grid.Children.Add(text);
        grid.Children.Add(field);
        return grid;
    }

    private ProxyMode SelectedProxyMode =>
        (_proxyMode.SelectedItem as ChoiceItem<ProxyMode>)?.Value ?? ProxyMode.System;

    private SettingsStorageMode SelectedStorageMode =>
        (_storageMode.SelectedItem as ChoiceItem<SettingsStorageMode>)?.Value ?? SettingsStorageMode.AppData;

    private void UpdateProxyControlsState()
    {
        bool custom = SelectedProxyMode == ProxyMode.Custom;
        _proxyProtocol.IsEnabled = custom;
        _proxyHost.IsEnabled = custom;
        _proxyPort.IsEnabled = custom;
    }

    private void UpdateStorageControlsState()
    {
        bool custom = SelectedStorageMode == SettingsStorageMode.Custom;
        _customStorageRoot.IsEnabled = custom;
        _browseStorage.IsEnabled = custom;
        UpdateStoragePreview();
    }

    private void UpdateStoragePreview()
    {
        SettingsStorageMode mode = SelectedStorageMode;
        string? custom = mode == SettingsStorageMode.Custom ? _customStorageRoot.Text : null;
        try
        {
            _storageConfigPath.Text = _snapshot.PreviewConfigRoot(mode, custom);
        }
        catch
        {
            _storageConfigPath.Text = "";
        }
    }

    private async Task BrowseStorageFolderAsync()
    {
        try
        {
            var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Strings.Storage_SelectCustomFolder,
                AllowMultiple = false,
            });
            string? path = result.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _customStorageRoot.Text = path;
                UpdateStoragePreview();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Folder picker failed: {ex.Message}");
        }
    }

    private bool Validate(out string error)
    {
        if (SelectedProxyMode == ProxyMode.Custom && string.IsNullOrWhiteSpace(_proxyHost.Text))
        {
            error = Strings.Settings_ProxyHostRequired;
            SelectPage(NetworkPageId);
            return false;
        }

        if (SelectedStorageMode == SettingsStorageMode.Custom && string.IsNullOrWhiteSpace(_customStorageRoot.Text))
        {
            error = Strings.Settings_CustomStorageRequired;
            SelectPage(NetworkPageId);
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal SettingsDialogResult CaptureResult()
    {
        var providers = new List<ProviderRowResult>(_providerRows.Count);
        foreach (ProviderRowState row in _providerRows)
        {
            var selected = row.Chips
                .Where(static c => c.IsChecked == true)
                .Select(static c => c.IconId)
                .ToArray();
            providers.Add(new ProviderRowResult(row.ProviderId, row.EnableBox.IsChecked == true, selected));
        }

        int pollMinutes = (_pollInterval.SelectedItem as ChoiceItem<int>)?.Value ?? _snapshot.PollMinutes;
        string theme = (_themeCombo.SelectedItem as ChoiceItem<string>)?.Value ?? _snapshot.Theme;
        string language = (_languageCombo.SelectedItem as ChoiceItem<string>)?.Value ?? _snapshot.Language;
        string proxyProtocol = (_proxyProtocol.SelectedItem as string) ?? _snapshot.ProxyProtocol;
        int proxyPort = (int)Math.Clamp((double)(_proxyPort.Value ?? _snapshot.ProxyPort), 1, 65535);

        return new SettingsDialogResult(
            RunAtStartup: _runAtStartup.IsChecked == true,
            EnableThresholdNotifications: _enableNotifications.IsChecked == true,
            ShowTaskbarWidget: _showTaskbarWidget.IsChecked == true,
            AutoUpdate: _autoUpdate.IsChecked == true,
            DisableMirrorDownload: _disableMirror.IsChecked == true,
            PollMinutes: pollMinutes,
            Theme: theme,
            Language: language,
            Providers: providers,
            ProxyMode: SelectedProxyMode,
            ProxyProtocol: proxyProtocol,
            ProxyHost: (_proxyHost.Text ?? string.Empty).Trim(),
            ProxyPort: proxyPort,
            StorageMode: SelectedStorageMode,
            CustomStorageRoot: (_customStorageRoot.Text ?? string.Empty).Trim());
    }

    private void CommitAndClose()
    {
        if (!Validate(out string error))
        {
            _validationText.Text = error;
            return;
        }

        _validationText.Text = string.Empty;
        SettingsDialogResult result = CaptureResult();
        Close();
        _onApply(result);
    }

    private static string NormalizePageId(string? pageId) =>
        pageId?.Trim().ToLowerInvariant() switch
        {
            ProvidersPageId => ProvidersPageId,
            NetworkPageId => NetworkPageId,
            _ => GeneralPageId,
        };
}
