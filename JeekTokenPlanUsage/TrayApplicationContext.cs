using System.Globalization;
using System.Runtime.InteropServices;
using JeekTokenPlanUsage.Resources;
using JeekTools;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace JeekTokenPlanUsage;

public sealed partial class TrayApplicationContext : ApplicationContext, IMcpUsageSource
{
    // Allowed base polling intervals (minutes), shared across all providers.
    // Claude's fallback path may consume quota at the shorter end; 1 minute is
    // offered for users who accept that cost in exchange for fresher data. The
    // upper bound stays low: idle pause already covers the away case, so a
    // stale number adds nothing useful during active use.
    private static readonly int[] AllowedPollMinutes = { 1, 2, 3, 5, 10 };

    // After a successful Claude poll whose returned reset time is already in
    // the past, poll again at this cadence until the API rolls over to a new
    // window. Claude-only; Codex / Cursor don't need this.
    private static readonly TimeSpan ClaudeFastPollAfterReset = TimeSpan.FromSeconds(10);

    // While Claude usage is actively increasing, keep a short burst of faster
    // polls so the tray catches up without permanently raising fallback cost.
    private static readonly TimeSpan ClaudeActivePollInterval = TimeSpan.FromMinutes(2);
    private const int ClaudeActivePollFollowUps = 2;

    // Timer-driven Claude/Codex polls pause while the user is away; manual
    // refresh still bypasses this so the menu stays responsive.
    private static readonly TimeSpan IdlePause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(30);

    // Poll just after an upcoming reset instead of waiting a full base interval.
    private static readonly TimeSpan ClaudeResetPollBuffer = TimeSpan.FromSeconds(5);

    // Cap on exponential backoff during sustained errors. Shared by Claude and
    // Codex so a flapping network/API can't push the next attempt out forever.
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    private readonly ClaudeUsageProvider _claude = new();
    private readonly CodexUsageProvider _codex = new();
    private readonly CursorUsageProvider _cursor = new();
    private readonly AntigravityUsageProvider _antigravity = new();
    private readonly GrokUsageProvider _grok = new();

    // Stable GUIDs for every tray icon. Required so Windows 11's drag-to-reorder
    // can tell our icons apart — without NIF_GUID the shell uses (exe path +
    // position) as its persistence key, which is ambiguous when multiple icons
    // come from the same process. See TrayIcon.cs for details.
    private static readonly Guid AnchorGuid = new("3d71bbf6-953d-4a9e-adf4-4f0b3aa9913d");
    private static readonly Guid ClaudePrimaryGuid = new("d2ced3b6-8934-4dd8-84c7-df5a2c577a7a");
    private static readonly Guid ClaudeSecondaryGuid = new("bf0f5b5e-8163-41fa-ac2c-a7f6b6170148");
    private static readonly Guid CodexPrimaryGuid = new("3de345d0-48fd-4539-be26-d355a6c02b21");
    private static readonly Guid CodexSecondaryGuid = new("1d7bd7f9-da62-4c65-8127-a198d80fbe96");
    private static readonly Guid CursorPrimaryGuid = new("34c0a3e5-d659-4612-bfb0-8c9470d65304");
    private static readonly Guid CursorSecondaryGuid = new("39ce63d9-34ad-4ccc-85ee-4a97070cc2aa");
    private static readonly Guid AntigravityGemini5hGuid = new("6c4d9e1a-2f8b-4a53-9d1e-7a3b5c8f2104");
    private static readonly Guid AntigravityGeminiWeeklyGuid = new("7d5e0f2b-3a9c-4b64-ae2f-8b4c6d9a3215");
    private static readonly Guid AntigravityThirdParty5hGuid = new("8e6f1a3c-4b0d-4c75-bf3a-9c5d7e0b4326");
    private static readonly Guid AntigravityThirdPartyWeeklyGuid = new("9f7a2b4d-5c1e-4d86-c04b-ad6e8f1c5437");
    private static readonly Guid GrokPrimaryGuid = new("a8e4f2c1-7b3d-4e9a-9c1f-2d6b8a5e0f41");
    private static readonly Color AnchorFrameColor = Color.FromArgb(100, 100, 100);

    private readonly ProviderIcons _claudeIcons;
    private readonly ProviderIcons _codexIcons;
    private readonly ProviderIcons _cursorIcons;
    private readonly ProviderIcons _antigravityIcons;
    private readonly ProviderIcons _grokIcons;

    private readonly WinTimer _claudeTimer;
    private readonly WinTimer _codexTimer;
    private readonly WinTimer _cursorTimer;
    private readonly WinTimer _antigravityTimer;
    private readonly WinTimer _grokTimer;

    private readonly AppSettings _settings;
    private readonly TrayIcon _anchor;
    private Icon? _anchorIcon;
    private readonly DetailsForm _detailsForm;
    private readonly TaskbarWidget _taskbarWidget;
    private readonly SystemChangeListener _systemChangeListener;
    private readonly SynchronizationContext? _uiContext;
    private AboutForm? _aboutForm;
    private SettingsForm? _settingsForm;

    // Track when each provider was last polled, so a wake/unlock event can skip
    // providers whose data is still fresh (within one base poll interval). This
    // keeps rapid lock/unlock cycles from firing a request per event.
    private DateTimeOffset _claudeLastPollAt = DateTimeOffset.MinValue;
    private DateTimeOffset _codexLastPollAt = DateTimeOffset.MinValue;
    private DateTimeOffset _cursorLastPollAt = DateTimeOffset.MinValue;
    private DateTimeOffset _antigravityLastPollAt = DateTimeOffset.MinValue;
    private DateTimeOffset _grokLastPollAt = DateTimeOffset.MinValue;

    private UsageSnapshot? _claudeSnap;
    private UsageSnapshot? _codexSnap;
    private UsageSnapshot? _cursorSnap;
    private UsageSnapshot? _antigravitySnap;
    private UsageSnapshot? _grokSnap;

    private int _baseIntervalMs;
    private int _claudeRetryCount;
    private int _claudeFastPollsRemaining;
    private string _claudeAuthCredentialSignature = string.Empty;
    private string _codexAuthCredentialSignature = string.Empty;
    private string _antigravityAuthCredentialSignature = string.Empty;
    private string _grokAuthCredentialSignature = string.Empty;
    private UsageSnapshot? _claudeLastSuccessfulSnap;

    private bool _claudeBusy;
    private bool _claudeAuthPaused;
    private bool _claudeAuthNotified;
    private bool _claudeIdlePaused;
    private bool _codexBusy;
    private bool _codexAuthPaused;
    private bool _codexAuthNotified;
    private bool _codexIdlePaused;
    private int _codexRetryCount;
    private bool _cursorBusy;
    private bool _antigravityBusy;
    private bool _antigravityAuthPaused;
    private bool _antigravityAuthNotified;
    private bool _antigravityIdlePaused;
    private int _antigravityRetryCount;
    private bool _grokBusy;
    private bool _grokAuthPaused;
    private bool _grokAuthNotified;
    private bool _grokIdlePaused;
    private int _grokRetryCount;
    private bool _disposed;
    private bool _paused;

    // Menu items kept as fields so they can be re-localized in place when the
    // user switches language without rebuilding (and re-wiring) the menu.
    // Not readonly: BuildMenu assigns them, which the compiler can't see as
    // a constructor-only init even though it's only called from the ctor.
    private ToolStripMenuItem _pauseItem = null!;
    private ToolStripMenuItem _refreshItem = null!;
    private ToolStripMenuItem _settingsItem = null!;
    internal bool IsDarkTheme => Application.IsDarkModeEnabled;
    internal string CurrentThemeSetting => _settings.Theme;
    internal SettingsForm? ActiveSettingsForm => _settingsForm;

    private ToolStripMenuItem _openLogItem = null!;
    private ToolStripMenuItem _checkUpdateItem = null!;
    private ToolStripMenuItem _aboutItem = null!;
    private ToolStripMenuItem _exitItem = null!;

    private readonly WinTimer _updateTimer;
    private readonly WinTimer _settingsReloadTimer;
    private FileSystemWatcher? _settingsWatcher;
    private int _settingsReloadCount;
    private bool _updateInProgress;
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan UpdateInitialDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettingsReloadDelay = TimeSpan.FromSeconds(10);

    public TrayApplicationContext()
    {
        _settings = AppSettings.Load();
        _paused = _settings.Paused;
        AppProxy.Configure(_settings);
        _baseIntervalMs = ClampPollMinutes(_settings.PollMinutes) * 60_000;

        ContextMenuStrip menu = BuildMenu();

        // Frame colors echo the brand icons: Claude = orange, Codex = blue, Cursor = monochrome dark;
        // the shorter window uses the brighter shade, the longer one the deeper shade.
        Func<bool> notifyEnabled = () => _settings.EnableThresholdNotifications;
        Action onLeftClick = HandleLeftClick;
        Func<string, string, bool> fallbackNotify = ShowFallbackNotification;

        _claudeIcons = new ProviderIcons(
            "Claude",
            new[]
            {
                new IconSlotSpec(ProviderIconIds.Claude5h, new WindowSpec(Color.FromArgb(255, 146, 48), "5h", LongDate: false), ClaudePrimaryGuid, static s => s.FiveHour),
                new IconSlotSpec(ProviderIconIds.Claude7d, new WindowSpec(Color.FromArgb(198, 93, 20), Strings.Tray_WeeklyLabel, LongDate: true), ClaudeSecondaryGuid, static s => s.Weekly),
            },
            menu,
            notifyEnabled,
            onLeftClick,
            fallbackNotify
        );
        _codexIcons = new ProviderIcons(
            "Codex",
            new[]
            {
                new IconSlotSpec(ProviderIconIds.Codex5h, new WindowSpec(Color.FromArgb(64, 140, 255), "5h", LongDate: false), CodexPrimaryGuid, static s => s.FiveHour),
                new IconSlotSpec(ProviderIconIds.Codex7d, new WindowSpec(Color.FromArgb(30, 85, 200), Strings.Tray_WeeklyLabel, LongDate: true), CodexSecondaryGuid, static s => s.Weekly),
            },
            menu,
            notifyEnabled,
            onLeftClick,
            fallbackNotify
        );
        // Cursor's brand mark is monochrome with a slight cool cast; we use a light
        // and a deep cool slate. Avoid going near pure black — it disappears on
        // dark taskbars. Both pools reset on the monthly billing cycle, so both
        // use the long (MM-dd) date format.
        _cursorIcons = new ProviderIcons(
            "Cursor",
            new[]
            {
                new IconSlotSpec(ProviderIconIds.CursorAuto, new WindowSpec(Color.FromArgb(170, 175, 190), "Auto", LongDate: true), CursorPrimaryGuid, static s => s.FiveHour),
                new IconSlotSpec(ProviderIconIds.CursorApi, new WindowSpec(Color.FromArgb(85, 95, 120), "API", LongDate: true), CursorSecondaryGuid, static s => s.Weekly),
            },
            menu,
            notifyEnabled,
            onLeftClick,
            fallbackNotify
        );
        // Antigravity exposes 4 distinct quota buckets across two model groups:
        // Gemini (bright / deep emerald green) and Claude & GPT (bright / deep rose),
        // keeping Antigravity clearly distinct from Grok's purple as well as Claude/Codex/Cursor.
        _antigravityIcons = new ProviderIcons(
            "Antigravity",
            new[]
            {
                new IconSlotSpec(ProviderIconIds.AntigravityGemini5h, new WindowSpec(Color.FromArgb(46, 204, 118), "Gemini 5h", LongDate: false), AntigravityGemini5hGuid, static s => FindWindowMetric(s, "gemini_5h")),
                new IconSlotSpec(ProviderIconIds.AntigravityGemini7d, new WindowSpec(Color.FromArgb(26, 146, 82), "Gemini " + Strings.Tray_WeeklyLabel, LongDate: true), AntigravityGeminiWeeklyGuid, static s => FindWindowMetric(s, "gemini_weekly")),
                new IconSlotSpec(ProviderIconIds.AntigravityClaudeGpt5h, new WindowSpec(Color.FromArgb(236, 92, 152), "Claude/GPT 5h", LongDate: false), AntigravityThirdParty5hGuid, static s => FindWindowMetric(s, "claude_and_gpt_5h")),
                new IconSlotSpec(ProviderIconIds.AntigravityClaudeGpt7d, new WindowSpec(Color.FromArgb(190, 56, 114), "Claude/GPT " + Strings.Tray_WeeklyLabel, LongDate: true), AntigravityThirdPartyWeeklyGuid, static s => FindWindowMetric(s, "claude_and_gpt_weekly")),
            },
            menu,
            notifyEnabled,
            onLeftClick,
            fallbackNotify
        );
        // Grok / xAI has a single unified weekly quota pool.
        _grokIcons = new ProviderIcons(
            "Grok",
            new[]
            {
                new IconSlotSpec(ProviderIconIds.Grok7d, new WindowSpec(Color.FromArgb(160, 120, 255), "7d", LongDate: true), GrokPrimaryGuid, static s => s.FiveHour),
            },
            menu,
            notifyEnabled,
            onLeftClick,
            fallbackNotify
        );

        _anchorIcon = IconRenderer.Render(AnchorFrameColor, null, isError: true, placeholder: "T");
        _anchor = new TrayIcon(AnchorGuid, menu)
        {
            Icon = _anchorIcon,
            Text = "JeekTokenPlanUsage",
            LeftClick = onLeftClick,
        };

        // The form is reused across opens; UpdateRows rebuilds the rows each
        // time so the panel can render only the providers the user has enabled.
        _detailsForm = new DetailsForm();

        _taskbarWidget = new TaskbarWidget(
            menu, onLeftClick, OnWidgetOffsetChanged, _settings.TaskbarWidgetOffset);

        // Repaint theme/display-aware surfaces as soon as Windows broadcasts changes.
        _systemChangeListener = new SystemChangeListener(OnSystemThemeChanged, OnDisplayMetricsChanged);

        // Force a refresh on resume / unlock. The poll timer pauses while the user
        // is away, and a WinForms Timer doesn't fire while the system sleeps — so
        // when the user comes back overnight, the tray could otherwise show data
        // hours stale until the next 30s idle-check tick happens to land. These
        // events bypass the idle gate so the icon is current as soon as the user
        // is back at the machine.
        _uiContext = SynchronizationContext.Current;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        ApplyAllProviderIcons();
        UpdateAnchor();
        _taskbarWidget.Visible = _settings.ShowTaskbarWidget;

        _claudeTimer = new WinTimer { Interval = _baseIntervalMs };
        _claudeTimer.Tick += async (_, _) => await RefreshClaudeAsync();

        _codexTimer = new WinTimer { Interval = _baseIntervalMs };
        _codexTimer.Tick += async (_, _) => await RefreshCodexAsync();

        _cursorTimer = new WinTimer { Interval = _baseIntervalMs };
        _cursorTimer.Tick += async (_, _) => await RefreshCursorAsync();

        _antigravityTimer = new WinTimer { Interval = _baseIntervalMs };
        _antigravityTimer.Tick += async (_, _) => await RefreshAntigravityAsync();

        _grokTimer = new WinTimer { Interval = _baseIntervalMs };
        _grokTimer.Tick += async (_, _) => await RefreshGrokAsync();

        _settingsReloadTimer = new WinTimer { Interval = (int)SettingsReloadDelay.TotalMilliseconds };
        _settingsReloadTimer.Tick += (_, _) =>
        {
            _settingsReloadTimer.Stop();
            ReloadSettingsFromDisk();
        };
        StartSettingsWatcher();
        ApplyTimers();

        _pauseItem.Checked = _paused;
        _pauseItem.Click += (_, _) => SetPaused(!_paused);
        _refreshItem.Enabled = !_paused;
        _checkUpdateItem.Enabled = !_paused;
        ApplyPausedVisuals();

        if (!_paused)
        {
            if (_settings.ShowClaude)
                _ = RefreshClaudeAsync(force: true);
            if (_settings.ShowCodex)
                _ = RefreshCodexAsync(force: true);
            if (_settings.ShowCursor)
                _ = RefreshCursorAsync();
            if (_settings.ShowAntigravity)
                _ = RefreshAntigravityAsync(force: true);
            if (_settings.ShowGrok)
                _ = RefreshGrokAsync(force: true);
        }

        _settingsItem.Click += (_, _) => ShowSettings();

        _updateTimer = new WinTimer { Interval = (int)UpdateCheckInterval.TotalMilliseconds };
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(manual: false);
        if (_settings.AutoUpdate && !_paused)
            _updateTimer.Start();

        // Defer the initial check briefly so we don't compete with the first
        // poll for network attention, and so a transient startup outage doesn't
        // immediately log a false negative.
        var initialDelayTimer = new WinTimer { Interval = (int)UpdateInitialDelay.TotalMilliseconds };
        initialDelayTimer.Tick += async (s, _) =>
        {
            ((WinTimer)s!).Stop();
            ((WinTimer)s!).Dispose();
            if (!_disposed && _settings.AutoUpdate && !_paused)
                await CheckForUpdatesAsync(manual: false);
        };
        initialDelayTimer.Start();

        // Two named-pipe MCP surfaces, never merged: the debug one (Debug
        // builds only) exposes the object graph, the product one exposes app
        // features to a user's agent. bin\JeekTokenPlanUsageMcp.exe adapts
        // stdio to these pipes.
        DebugMcpServer.Start(this, _uiContext);
        ProductMcpServer.Start(this);
    }

    private void ShowAbout() => ShowAboutDialog();

    internal void ShowSettings(string? initialPage = null) =>
        ShowSettingsAt(Cursor.Position, initialPage);

    internal void ShowSettingsAt(Point anchorPoint, string? initialPage = null)
    {
        if (_disposed)
            return;
        if (_settingsForm is { IsDisposed: false })
        {
            if (!string.IsNullOrWhiteSpace(initialPage))
                _settingsForm.SelectPage(initialPage);
            WindowActivation.ShowAndActivate(_settingsForm, anchorPoint);
            return;
        }

        _settingsForm = new SettingsForm(
            BuildSettingsSnapshot(),
            result => _ = ApplySettingsAsync(result),
            initialPage);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        WindowActivation.ShowAndActivate(_settingsForm, anchorPoint);
    }

    internal SettingsForm.SettingsSnapshot BuildSettingsSnapshot() => new(
        RunAtStartup: _settings.RunAtStartup,
        EnableThresholdNotifications: _settings.EnableThresholdNotifications,
        ShowTaskbarWidget: _settings.ShowTaskbarWidget,
        AutoUpdate: _settings.AutoUpdate,
        DisableMirrorDownload: _settings.DisableMirrorDownload,
        PollMinutes: ClampPollMinutes(_settings.PollMinutes),
        AllowedPollMinutes: AllowedPollMinutes,
        Theme: _settings.Theme,
        Language: _settings.Language,
        Providers: BuildProviderRows(),
        ProxyMode: _settings.ProxyMode,
        ProxyProtocol: _settings.ProxyProtocol,
        ProxyHost: _settings.ProxyHost,
        ProxyPort: _settings.ProxyPort,
        StorageMode: _settings.StorageMode,
        CustomStorageRoot: _settings.CustomStorageRoot,
        PreviewConfigRoot: _settings.PreviewConfigRoot);

    internal IReadOnlyList<SettingsForm.ProviderRowConfig> BuildProviderRows()
    {
        IReadOnlyList<string> order = ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder);
        var list = new List<SettingsForm.ProviderRowConfig>(order.Count);
        foreach (string id in order)
        {
            list.Add(id switch
            {
                "claude" => BuildRow("claude", "Claude", _claudeIcons, new[] { Strings.IconLabel_Session, Strings.IconLabel_Weekly }),
                "codex" => BuildRow("codex", "Codex", _codexIcons, new[] { Strings.IconLabel_Session, Strings.IconLabel_Weekly }),
                "cursor" => BuildRow("cursor", "Cursor", _cursorIcons, new[] { Strings.IconLabel_CursorAuto, Strings.IconLabel_CursorApi }),
                "antigravity" => BuildRow("antigravity", "Antigravity", _antigravityIcons, new[]
                {
                    Strings.IconLabel_Gemini5h,
                    Strings.IconLabel_GeminiWeekly,
                    Strings.IconLabel_ClaudeGpt5h,
                    Strings.IconLabel_ClaudeGptWeekly,
                }),
                "grok" => BuildRow("grok", "Grok", _grokIcons, new[] { Strings.IconLabel_Weekly }),
                _ => throw new ArgumentException($"Unknown provider: {id}"),
            });
        }
        return list;

        SettingsForm.ProviderRowConfig BuildRow(
            string id,
            string displayName,
            ProviderIcons icons,
            IReadOnlyList<string> labels)
        {
            IReadOnlyList<string> selected = _settings.GetProviderIcons(id);
            var options = new List<SettingsForm.IconOption>(icons.SlotCount);
            for (int i = 0; i < icons.SlotCount; i++)
            {
                IconSlotSpec slot = icons.GetSlotSpec(i);
                options.Add(new SettingsForm.IconOption(
                    slot.Id,
                    labels[i],
                    slot.Spec.Bg,
                    selected.Contains(slot.Id, StringComparer.Ordinal)));
            }
            return new SettingsForm.ProviderRowConfig(
                id,
                displayName,
                _settings.IsProviderEnabled(id),
                options);
        }
    }

    private async Task ApplySettingsAsync(SettingsForm.SettingsDialogResult result)
    {
        if (_disposed)
            return;

        bool prevClaude = _settings.ShowClaude;
        bool prevCodex = _settings.ShowCodex;
        bool prevCursor = _settings.ShowCursor;
        bool prevAntigravity = _settings.ShowAntigravity;
        bool prevGrok = _settings.ShowGrok;

        string prevTheme = _settings.Theme;
        string prevLanguage = _settings.Language;
        int prevPollMinutes = _settings.PollMinutes;
        bool proxyChanged = _settings.ProxyMode != result.ProxyMode
            || !string.Equals(_settings.ProxyProtocol, result.ProxyProtocol, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_settings.ProxyHost, result.ProxyHost, StringComparison.OrdinalIgnoreCase)
            || _settings.ProxyPort != result.ProxyPort;

        if (_settings.RunAtStartup != result.RunAtStartup)
            _settings.RunAtStartup = result.RunAtStartup;

        _settings.EnableThresholdNotifications = result.EnableThresholdNotifications;
        _settings.ShowTaskbarWidget = result.ShowTaskbarWidget;
        _settings.AutoUpdate = result.AutoUpdate;
        _settings.DisableMirrorDownload = result.DisableMirrorDownload;
        _settings.PollMinutes = ClampPollMinutes(result.PollMinutes);
        _settings.Theme = AppSettings.NormalizeTheme(result.Theme);
        _settings.Language = result.Language;

        _settings.ProviderOrder = ProviderIconIds.NormalizeProviderOrder(result.Providers.Select(static r => r.ProviderId));
        foreach (SettingsForm.ProviderRowResult row in result.Providers)
        {
            _settings.SetProviderEnabled(row.ProviderId, row.Enabled);
            _settings.SetProviderIcons(row.ProviderId, row.SelectedIcons);
        }

        _settings.ProxyMode = result.ProxyMode;
        _settings.ProxyProtocol = ParseProxyProtocol(result.ProxyProtocol);
        if (!string.IsNullOrWhiteSpace(result.ProxyHost))
            _settings.ProxyHost = result.ProxyHost.Trim();
        _settings.ProxyPort = Math.Clamp(result.ProxyPort, 1, 65535);

        _settings.Save();

        if (prevClaude && !_settings.ShowClaude)
            ResetClaudeAuthState();
        if (prevCodex && !_settings.ShowCodex)
            ResetCodexAuthState();
        if (prevAntigravity && !_settings.ShowAntigravity)
            ResetAntigravityAuthState();
        if (prevGrok && !_settings.ShowGrok)
            ResetGrokAuthState();

        if (_settings.PollMinutes != prevPollMinutes)
            ApplyPollInterval(_settings.PollMinutes);

        if (!string.Equals(prevTheme, _settings.Theme, StringComparison.Ordinal))
            OnSystemThemeChanged();

        bool languageChanged = !string.Equals(prevLanguage, _settings.Language, StringComparison.Ordinal);
        if (languageChanged)
        {
            ApplyUiCulture(_settings.Language);
            RelocalizeMenu();
        }

        _taskbarWidget.Visible = _settings.ShowTaskbarWidget;
        if (_settings.AutoUpdate && !_paused)
            _updateTimer.Start();
        else
            _updateTimer.Stop();

        ApplyAllProviderIcons();
        ApplyTimers();
        UpdateAnchor();
        UpdateWidget();
        RefreshDetailsIfVisible();

        // Storage changes require the non-modal GUI confirmation flow so the
        // user can decide whether to move existing Config files.
        string oldRoot = Path.GetFullPath(_settings.RoamingConfigDirectory);
        string? customRoot = result.StorageMode == SettingsStorageMode.Custom ? result.CustomStorageRoot : null;
        string newRoot = Path.GetFullPath(_settings.PreviewConfigRoot(result.StorageMode, customRoot));
        if (!string.Equals(oldRoot, newRoot, StringComparison.OrdinalIgnoreCase))
            SwitchStorageMode(result.StorageMode, customRoot);

        if (_paused)
            return;

        if (proxyChanged)
        {
            await RefreshAllAsync(forceClaude: true, forceCodex: true, forceAntigravity: true, forceGrok: true);
            return;
        }

        var tasks = new List<Task>();
        if (!prevClaude && _settings.ShowClaude)
            tasks.Add(RefreshClaudeAsync(force: true));
        if (!prevCodex && _settings.ShowCodex)
            tasks.Add(RefreshCodexAsync(force: true));
        if (!prevCursor && _settings.ShowCursor)
            tasks.Add(RefreshCursorAsync());
        if (!prevAntigravity && _settings.ShowAntigravity)
            tasks.Add(RefreshAntigravityAsync(force: true));
        if (!prevGrok && _settings.ShowGrok)
            tasks.Add(RefreshGrokAsync(force: true));

        if (tasks.Count > 0)
            await Task.WhenAll(tasks);
        else if (languageChanged)
            await RefreshAllAsync();
    }

    private static void OpenLogFile()
    {
        // Touch the file first so the shell-launched editor opens an existing
        // file rather than prompting "create new?". Any failure here just falls
        // through to ShellExecute, which will surface the real reason.
        string path = Log.FilePath;
        try
        {
            if (!File.Exists(path))
                Log.Info("Log file opened from tray menu");
        }
        catch { }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "JeekTokenPlanUsage",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnWidgetOffsetChanged(int offset)
    {
        _settings.TaskbarWidgetOffset = offset;
        _settings.Save();
    }

    private void StartSettingsWatcher()
    {
        _settingsReloadTimer.Stop();
        _settingsWatcher?.Dispose();
        _settingsWatcher = null;

        try
        {
            Directory.CreateDirectory(_settings.RoamingConfigDirectory);
            var watcher = new FileSystemWatcher(_settings.RoamingConfigDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName
                    | NotifyFilters.DirectoryName
                    | NotifyFilters.LastWrite
                    | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnSettingsDirectoryChanged;
            watcher.Created += OnSettingsDirectoryChanged;
            watcher.Deleted += OnSettingsDirectoryChanged;
            watcher.Renamed += OnSettingsDirectoryChanged;
            _settingsWatcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Warn($"Settings watcher could not start: {ex.Message}");
        }
    }

    private void OnSettingsDirectoryChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed)
            return;

        // Compare paths on the UI thread, including the old name of an atomic rename.
        // Do not suppress events based on time: another instance may save immediately
        // after us. Content comparison at reload avoids applying our own writes twice.
        _uiContext?.Post(_ =>
        {
            if (_disposed || !ReferenceEquals(sender, _settingsWatcher))
                return;
            string expected = _settings.RoamingSettingsPath;
            if (!string.Equals(e.FullPath, expected, StringComparison.OrdinalIgnoreCase)
                && !(e is RenamedEventArgs renamed
                    && string.Equals(renamed.OldFullPath, expected, StringComparison.OrdinalIgnoreCase)))
                return;
            _settingsReloadTimer.Stop();
            _settingsReloadTimer.Start();
        }, null);
    }

    private void ReloadSettingsFromDisk()
    {
        if (_disposed)
            return;

        string previousLanguage = _settings.Language;
        try
        {
            if (!_settings.ReloadRoamingFromDisk())
                return;
            _settingsReloadCount++;
            ApplySettingsFromDisk(previousLanguage);
            Log.Info($"Settings reloaded from {_settings.RoamingSettingsPath}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Settings reload failed: {ex.Message}");
        }
    }

    private void ApplySettingsFromDisk(string previousLanguage)
    {
        _paused = _settings.Paused;
        _baseIntervalMs = ClampPollMinutes(_settings.PollMinutes) * 60_000;
        _claudeRetryCount = 0;
        _claudeFastPollsRemaining = 0;
        _codexRetryCount = 0;
        _antigravityRetryCount = 0;
        _grokRetryCount = 0;
        _claudeTimer.Interval = _baseIntervalMs;
        _codexTimer.Interval = _baseIntervalMs;
        _cursorTimer.Interval = _baseIntervalMs;
        _antigravityTimer.Interval = _baseIntervalMs;
        _grokTimer.Interval = _baseIntervalMs;

        _pauseItem.Checked = _paused;
        _refreshItem.Enabled = !_paused;
        _checkUpdateItem.Enabled = !_paused;
        _taskbarWidget.Visible = _settings.ShowTaskbarWidget;

        OnSystemThemeChanged();
        if (!string.Equals(previousLanguage, _settings.Language, StringComparison.Ordinal))
        {
            ApplyUiCulture(_settings.Language);
            RelocalizeMenu();
        }

        ApplyAllProviderIcons();
        ApplyPausedVisuals();
        ApplyTimers();
        if (_settings.AutoUpdate && !_paused)
            _updateTimer.Start();
        else
            _updateTimer.Stop();
        UpdateAnchor();
        UpdateWidget();
        RefreshDetailsIfVisible();

        if (!_paused)
            _ = RefreshAllAsync(forceClaude: true, forceCodex: true, forceAntigravity: true, forceGrok: true);
    }

    // Fired (on the UI thread) when Windows broadcasts a light/dark switch. Repaint
    // the theme-aware surfaces at once; the tray icons are re-rendered on the next
    // poll and the context menu re-themes when next shown.
    private void OnSystemThemeChanged()
    {
        if (_disposed)
            return;
        // Re-applying System color mode re-maps SystemColors (Window/ControlText/…)
        // to the new theme — they're otherwise frozen at their startup values — and
        // lets WinForms re-theme its controls/menus. Then repaint our surfaces.
        SystemTheme.Apply(_settings.Theme);
        foreach (Form form in Application.OpenForms)
        {
            form.BackColor = SystemColors.Window;
            form.ForeColor = SystemColors.ControlText;
            form.Invalidate(true);
        }
        _detailsForm.NotifyThemeChanged();
        _settingsForm?.NotifyThemeChanged();
        _taskbarWidget.NotifyThemeChanged();
    }

    // SystemEvents fires on a worker thread; marshal back to the UI thread before
    // touching timers, snapshots, or HttpClient state.
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            PostForceRefresh("system resume");
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock
            || e.Reason == SessionSwitchReason.ConsoleConnect
            || e.Reason == SessionSwitchReason.RemoteConnect)
            PostForceRefresh($"session {e.Reason}");
    }

    private void PostForceRefresh(string reason)
    {
        if (_disposed || _paused)
            return;
        _uiContext?.Post(_ =>
        {
            if (_disposed)
                return;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            TimeSpan window = TimeSpan.FromMilliseconds(_baseIntervalMs);

            bool refreshClaude = _settings.ShowClaude && now - _claudeLastPollAt >= window;
            bool refreshCodex = _settings.ShowCodex && now - _codexLastPollAt >= window;
            bool refreshCursor = _settings.ShowCursor && now - _cursorLastPollAt >= window;
            bool refreshAntigravity = _settings.ShowAntigravity && now - _antigravityLastPollAt >= window;
            bool refreshGrok = _settings.ShowGrok && now - _grokLastPollAt >= window;

            if (!refreshClaude && !refreshCodex && !refreshCursor && !refreshAntigravity && !refreshGrok)
            {
                Log.Info($"Skipping refresh on {reason}; all providers polled within base interval");
                return;
            }

            Log.Info(
                $"Forcing refresh on {reason} (claude={refreshClaude}, codex={refreshCodex}, cursor={refreshCursor}, antigravity={refreshAntigravity}, grok={refreshGrok})");
            if (refreshClaude)
                _ = RefreshClaudeAsync(force: true);
            if (refreshCodex)
                _ = RefreshCodexAsync(force: true);
            if (refreshCursor)
                _ = RefreshCursorAsync();
            if (refreshAntigravity)
                _ = RefreshAntigravityAsync(force: true);
            if (refreshGrok)
                _ = RefreshGrokAsync(force: true);
        }, null);
    }

    private void OnDisplayMetricsChanged()
    {
        if (_disposed)
            return;
        _taskbarWidget.NotifyDisplayChanged();
    }

    private void ApplyAllProviderIcons()
    {
        foreach (string id in ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder))
        {
            switch (id)
            {
                case "claude": ApplyProviderIcons("claude", _claudeIcons); break;
                case "codex": ApplyProviderIcons("codex", _codexIcons); break;
                case "cursor": ApplyProviderIcons("cursor", _cursorIcons); break;
                case "antigravity": ApplyProviderIcons("antigravity", _antigravityIcons); break;
                case "grok": ApplyProviderIcons("grok", _grokIcons); break;
            }
        }
    }

    private void ApplyProviderIcons(string provider, ProviderIcons icons) =>
        icons.ApplyIcons(_settings.GetEffectiveProviderIcons(provider));

    private void UpdateAnchor()
    {
        bool anyIcon = _claudeIcons.HasVisibleIcon
            || _codexIcons.HasVisibleIcon
            || _cursorIcons.HasVisibleIcon
            || _antigravityIcons.HasVisibleIcon
            || _grokIcons.HasVisibleIcon;
        _anchor.Visible = !anyIcon;
    }

    private bool ShowFallbackNotification(string title, string body)
    {
        if (_anchor.Visible && _anchor.ShowNotification(title, body))
            return true;
        if (_claudeIcons.ShowNotification(title, body))
            return true;
        if (_codexIcons.ShowNotification(title, body))
            return true;
        if (_cursorIcons.ShowNotification(title, body))
            return true;
        if (_antigravityIcons.ShowNotification(title, body))
            return true;
        if (_grokIcons.ShowNotification(title, body))
            return true;
        return false;
    }

    private void ApplyTimers()
    {
        // While paused the app does nothing — keep every poll timer stopped
        // regardless of which providers are enabled. Resuming calls back in here.
        if (_paused)
        {
            _claudeTimer.Stop();
            _codexTimer.Stop();
            _cursorTimer.Stop();
            _antigravityTimer.Stop();
            _grokTimer.Stop();
            return;
        }

        if (_settings.ShowClaude)
            _claudeTimer.Start();
        else
            _claudeTimer.Stop();

        if (_settings.ShowCodex)
            _codexTimer.Start();
        else
            _codexTimer.Stop();

        if (_settings.ShowCursor)
            _cursorTimer.Start();
        else
            _cursorTimer.Stop();

        if (_settings.ShowAntigravity)
            _antigravityTimer.Start();
        else
            _antigravityTimer.Stop();

        if (_settings.ShowGrok)
            _grokTimer.Start();
        else
            _grokTimer.Stop();
    }

    // Toggle the global pause. While paused the app performs no work: every poll
    // timer and the update timer are stopped, and all refresh entry points
    // (manual, left-click, resume/unlock) short-circuit. Resuming restarts the
    // timers and forces an immediate refresh so the tray catches up at once.
    private void SetPaused(bool paused)
    {
        if (_paused == paused)
            return;
        _paused = paused;
        _settings.Paused = paused;
        _settings.Save();

        _pauseItem.Checked = paused;
        _refreshItem.Enabled = !paused;
        _checkUpdateItem.Enabled = !paused;
        ApplyPausedVisuals();

        ApplyTimers(); // paused-aware: stops every timer while paused, restarts otherwise
        if (paused)
        {
            _updateTimer.Stop();
            Log.Info("Monitoring paused by user");
        }
        else
        {
            if (_settings.AutoUpdate)
                _updateTimer.Start();
            Log.Info("Monitoring resumed by user");
            _ = RefreshAllAsync(forceClaude: true, forceCodex: true, forceAntigravity: true, forceGrok: true);
        }
    }

    // Reflect the paused state on the tray surfaces, so a frozen icon reads as
    // intentionally paused rather than merely stale.
    private void ApplyPausedVisuals()
    {
        _claudeIcons.SetPaused(_paused);
        _codexIcons.SetPaused(_paused);
        _cursorIcons.SetPaused(_paused);
        _antigravityIcons.SetPaused(_paused);
        _grokIcons.SetPaused(_paused);
        Icon rendered = IconRenderer.Render(
            AnchorFrameColor,
            null,
            isError: true,
            placeholder: "T",
            isPaused: _paused);
        _anchor.SetIconAndText(
            rendered,
            _paused
                ? "JeekTokenPlanUsage" + Strings.Tray_PausedSuffix
                : "JeekTokenPlanUsage");
        _anchorIcon?.Dispose();
        _anchorIcon = rendered;
    }

    private void ApplyPollInterval(int minutes)
    {
        _baseIntervalMs = minutes * 60_000;
        _claudeRetryCount = 0;
        _claudeFastPollsRemaining = 0;
        _codexRetryCount = 0;
        _antigravityRetryCount = 0;
        _grokRetryCount = 0;
        _claudeTimer.Interval = _baseIntervalMs;
        _codexTimer.Interval = _baseIntervalMs;
        _cursorTimer.Interval = _baseIntervalMs;
        _antigravityTimer.Interval = _baseIntervalMs;
        _grokTimer.Interval = _baseIntervalMs;
    }

    private void SetTheme(string theme)
    {
        if (theme is not ("system" or "light" or "dark"))
            throw new ArgumentException("Theme must be system, light or dark.");
        _settings.Theme = theme;
        _settings.Save();
        OnSystemThemeChanged();
    }

    private void SetLanguage(string code)
    {
        if (code == _settings.Language)
            return;
        _settings.Language = code;
        _settings.Save();

        ApplyUiCulture(code);

        RelocalizeMenu();
        // Tray tooltip text is rebuilt from Strings.* on next refresh tick;
        // trigger one now so the change is immediately visible.
        _ = RefreshAllAsync();
    }

    private static void ApplyUiCulture(string code)
    {
        try
        {
            var culture = string.IsNullOrEmpty(code)
                ? Program.SystemUiCulture
                : CultureInfo.GetCultureInfo(code);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException) { }
    }

    private void RelocalizeMenu()
    {
        _pauseItem.Text = Strings.Menu_Pause;
        _refreshItem.Text = Strings.Menu_RefreshNow;
        _settingsItem.Text = Strings.Menu_Settings;
        _openLogItem.Text = Strings.Menu_OpenLog;
        _checkUpdateItem.Text = Strings.Menu_CheckForUpdates;
        _aboutItem.Text = Strings.Menu_About;
        _exitItem.Text = Strings.Menu_Exit;

        // Re-render the paused marker in the new language. When not paused this
        // is a no-op suffix; the metric text itself is refreshed by the caller.
        ApplyPausedVisuals();
    }

    private ContextMenuStrip BuildMenu()
    {
        // Drive menu colors from the live system theme (covers the menu and all its
        // submenus) so a runtime light/dark switch is reflected on the next open.
        ToolStripManager.Renderer = new ThemedMenuRenderer();

        var menu = new ContextMenuStrip();

        _pauseItem = new ToolStripMenuItem(Strings.Menu_Pause);

        _refreshItem = new ToolStripMenuItem(Strings.Menu_RefreshNow);
        _refreshItem.Click += async (_, _) => await RefreshAllAsync(forceClaude: true, forceCodex: true, forceAntigravity: true, forceGrok: true);

        _settingsItem = new ToolStripMenuItem(Strings.Menu_Settings);

        _openLogItem = new ToolStripMenuItem(Strings.Menu_OpenLog);
        _openLogItem.Click += (_, _) => OpenLogFile();

        _checkUpdateItem = new ToolStripMenuItem(Strings.Menu_CheckForUpdates);
        _checkUpdateItem.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);

        _aboutItem = new ToolStripMenuItem(Strings.Menu_About);
        _aboutItem.Click += (_, _) => ShowAbout();

        _exitItem = new ToolStripMenuItem(Strings.Menu_Exit);
        _exitItem.Click += (_, _) => ExitThread();

        menu.Items.Add(_pauseItem);
        menu.Items.Add(_refreshItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_checkUpdateItem);
        menu.Items.Add(_openLogItem);
        menu.Items.Add(_aboutItem);
        menu.Items.Add(_exitItem);

        return menu;
    }

    private async Task RefreshAllAsync(
        bool forceClaude = false,
        bool forceCodex = false,
        bool forceAntigravity = false,
        bool forceGrok = false)
    {
        var tasks = new List<Task>();
        if (_settings.ShowClaude)
            tasks.Add(RefreshClaudeAsync(forceClaude));
        if (_settings.ShowCodex)
            tasks.Add(RefreshCodexAsync(forceCodex));
        if (_settings.ShowCursor)
            tasks.Add(RefreshCursorAsync());
        if (_settings.ShowAntigravity)
            tasks.Add(RefreshAntigravityAsync(forceAntigravity));
        if (_settings.ShowGrok)
            tasks.Add(RefreshGrokAsync(forceGrok));
        await Task.WhenAll(tasks);
    }

    Task<McpUsageState> IMcpUsageSource.GetUsageAsync(string? provider, bool refresh, CancellationToken ct) =>
        InvokeOnUiThreadAsync(() => GetMcpUsageAsync(provider, refresh), ct);

    Task<McpUiState> IMcpUsageSource.GetUiStateAsync(CancellationToken ct) =>
        InvokeOnUiThreadAsync(() => Task.FromResult(BuildMcpUiState()), ct);

    Task<McpUiActionResult> IMcpUsageSource.InvokeUiActionAsync(McpUiActionRequest request, CancellationToken ct) =>
        InvokeOnUiThreadAsync(() => InvokeMcpUiActionAsync(request), ct);

    private async Task<McpUsageState> GetMcpUsageAsync(string? provider, bool refresh)
    {
        string? normalizedProvider = NormalizeMcpProvider(provider);
        if (refresh)
            await RefreshForMcpAsync(normalizedProvider);
        return BuildMcpUsageState(normalizedProvider);
    }

    private async Task RefreshForMcpAsync(string? provider)
    {
        switch (provider)
        {
            case null:
                await Task.WhenAll(
                    RefreshClaudeAsync(force: true),
                    RefreshCodexAsync(force: true),
                    RefreshCursorAsync(),
                    RefreshAntigravityAsync(force: true),
                    RefreshGrokAsync(force: true));
                break;

            case "claude":
                await RefreshClaudeAsync(force: true);
                break;

            case "codex":
                await RefreshCodexAsync(force: true);
                break;

            case "cursor":
                await RefreshCursorAsync();
                break;

            case "antigravity":
                await RefreshAntigravityAsync(force: true);
                break;

            case "grok":
                await RefreshGrokAsync(force: true);
                break;
        }
    }

    private McpUsageState BuildMcpUsageState(string? provider)
    {
        var providers = new List<McpProviderState>(5);
        foreach (string id in ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder))
        {
            switch (id)
            {
                case "claude": AddProvider("claude", "Claude", _settings.ShowClaude, _claudeLastPollAt, _claudeSnap); break;
                case "codex": AddProvider("codex", "Codex", _settings.ShowCodex, _codexLastPollAt, _codexSnap); break;
                case "cursor": AddProvider("cursor", "Cursor", _settings.ShowCursor, _cursorLastPollAt, _cursorSnap); break;
                case "antigravity": AddProvider("antigravity", "Antigravity", _settings.ShowAntigravity, _antigravityLastPollAt, _antigravitySnap); break;
                case "grok": AddProvider("grok", "Grok", _settings.ShowGrok, _grokLastPollAt, _grokSnap); break;
            }
        }
        return new McpUsageState(DateTimeOffset.UtcNow, _paused, providers);

        void AddProvider(
            string id,
            string name,
            bool enabled,
            DateTimeOffset lastPollAt,
            UsageSnapshot? snapshot)
        {
            if (provider is not null && !provider.Equals(id, StringComparison.Ordinal))
                return;

            providers.Add(new McpProviderState(
                id,
                name,
                enabled,
                lastPollAt == DateTimeOffset.MinValue ? null : lastPollAt,
                snapshot?.Timestamp,
                snapshot?.Error,
                snapshot?.ErrorKind?.ToString().ToLowerInvariant(),
                BuildMcpWindows(id, snapshot)));
        }
    }

    private static IReadOnlyList<McpUsageWindow> BuildMcpWindows(string provider, UsageSnapshot? snapshot)
    {
        if (snapshot?.Windows is { Count: > 0 } richWindows)
        {
            return richWindows
                .Select(static w => new McpUsageWindow(
                    w.Id,
                    w.Label,
                    w.Metric.Utilization,
                    w.Metric.ResetsAt,
                    UsageFormatting.RemainingPercent(w.Metric.Utilization),
                    w.Metric.WindowDurationMinutes))
                .ToArray();
        }

        static McpUsageWindow Make(string id, string label, UsageMetric? m) =>
            new(
                id,
                label,
                m?.Utilization,
                m?.ResetsAt,
                m is null ? null : UsageFormatting.RemainingPercent(m.Utilization),
                m?.WindowDurationMinutes);

        return provider switch
        {
            "cursor" => new[]
            {
                Make("auto", "Auto", snapshot?.FiveHour),
                Make("api", "API", snapshot?.Weekly),
            },
            "grok" => new[]
            {
                Make("weekly", "7d", snapshot?.FiveHour),
                Make("monthly", "Mo", snapshot?.Weekly),
            },
            _ => new[]
            {
                Make("five_hour", "5h", snapshot?.FiveHour),
                Make("weekly", "Weekly", snapshot?.Weekly),
            },
        };
    }

    private static string? NormalizeMcpProvider(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return null;

        string normalized = provider.Trim().ToLowerInvariant();
        return normalized is "claude" or "codex" or "cursor" or "antigravity" or "grok"
            ? normalized
            : throw new ArgumentException($"Unknown provider: {provider}");
    }

    private async Task<McpUiActionResult> InvokeMcpUiActionAsync(McpUiActionRequest request)
    {
        string action = request.Action.Trim().ToLowerInvariant();
        string message;

        switch (action)
        {
            case "refresh":
                await RefreshForMcpAsync(NormalizeMcpProvider(request.Provider));
                message = "Refresh requested.";
                break;

            case "set_paused":
                SetPaused(RequireBool(request.Paused, "paused"));
                message = $"Paused set to {_paused.ToString().ToLowerInvariant()}.";
                break;

            case "set_provider_enabled":
                await SetProviderEnabledForMcpAsync(
                    NormalizeMcpProvider(RequireString(request.Provider, "provider"))!,
                    RequireBool(request.Enabled, "enabled"));
                message = $"Provider {request.Provider} enabled set to {request.Enabled!.Value.ToString().ToLowerInvariant()}.";
                break;

            case "set_provider_icons":
            {
                string provider = NormalizeMcpProvider(RequireString(request.Provider, "provider"))!;
                IReadOnlyList<string> icons = request.Icons
                    ?? throw new ArgumentException("Missing icons array.");
                SetProviderIconsForMcp(provider, icons);
                IReadOnlyList<string> applied = _settings.GetProviderIcons(provider);
                message = applied.Count == 0
                    ? $"Provider {provider} tray icons hidden."
                    : $"Provider {provider} tray icons set to {string.Join(", ", applied)}.";
                break;
            }

            case "set_provider_order":
            {
                IReadOnlyList<string> providers = request.Providers
                    ?? throw new ArgumentException("Missing providers array.");
                SetProviderOrderForMcp(providers);
                message = $"Provider order set to {string.Join(", ", _settings.ProviderOrder)}.";
                break;
            }

            case "show_settings":
                ShowSettings(request.Mode);
                message = "Settings dialog shown.";
                break;

            case "show_display_settings":
                ShowSettings(SettingsForm.ProvidersPageId);
                message = "Settings dialog shown (providers).";
                break;

            case "set_poll_interval":
                SetPollIntervalForMcp(RequireInt(request.Minutes, "minutes"));
                message = $"Poll interval set to {_settings.PollMinutes} minutes.";
                break;

            case "set_theme":
                SetTheme(RequireString(request.Mode, "mode"));
                message = $"Theme set to {_settings.Theme}.";
                break;

            case "set_language":
                SetLanguage(request.Language ?? "");
                message = string.IsNullOrEmpty(_settings.Language)
                    ? "Language set to system default."
                    : $"Language set to {_settings.Language}.";
                break;

            case "set_threshold_notifications":
                _settings.EnableThresholdNotifications = RequireBool(request.Enabled, "enabled");
                _settings.Save();
                message = $"Threshold notifications set to {_settings.EnableThresholdNotifications.ToString().ToLowerInvariant()}.";
                break;

            case "set_taskbar_widget":
                SetTaskbarWidgetForMcp(request.Visible, request.Offset);
                message = $"Taskbar widget visible={_settings.ShowTaskbarWidget.ToString().ToLowerInvariant()}, offset={_settings.TaskbarWidgetOffset}.";
                break;

            case "set_startup":
                _settings.RunAtStartup = RequireBool(request.Enabled, "enabled");
                message = $"Run at startup set to {_settings.RunAtStartup.ToString().ToLowerInvariant()}.";
                break;

            case "set_auto_update":
                SetAutoUpdateForMcp(RequireBool(request.Enabled, "enabled"));
                message = $"Auto update set to {_settings.AutoUpdate.ToString().ToLowerInvariant()}.";
                break;

            case "set_disable_mirror_download":
                _settings.DisableMirrorDownload = RequireBool(request.Enabled, "enabled");
                _settings.Save();
                message = $"Disable mirror download set to {_settings.DisableMirrorDownload.ToString().ToLowerInvariant()}.";
                break;

            case "set_proxy":
                await SetProxyForMcpAsync(request);
                message = $"Proxy set to {FormatProxyMode(_settings.ProxyMode)}.";
                break;

            case "set_storage":
                if (UserOperationBusy) throw new InvalidOperationException("Finish the current operation in the GUI first.");
                SetStorageForMcp(request);
                message = _operation!.Message;
                break;

            case "show_details":
                ShowDetailsForMcp();
                message = "Details popup shown.";
                break;

            case "hide_details":
                _detailsForm.Hide();
                message = "Details popup hidden.";
                break;

            case "toggle_details":
                if (_detailsForm.Visible)
                {
                    _detailsForm.Hide();
                    message = "Details popup hidden.";
                }
                else
                {
                    ShowDetailsForMcp();
                    message = "Details popup shown.";
                }
                break;

            case "open_log":
                OpenLogFile();
                message = $"Log opened: {Log.FilePath}";
                break;

            case "check_update":
                if (UserOperationBusy) throw new InvalidOperationException("Finish the current operation in the GUI first.");
                _ = CheckForUpdatesAsync(manual: true);
                message = _operation!.Message;
                break;

            case "show_about":
                ShowAboutForMcp();
                message = "About window shown.";
                break;

            case "exit_app":
                ScheduleExitForMcp();
                message = "Application exit scheduled.";
                break;

            default:
                throw new ArgumentException($"Unknown UI action: {request.Action}");
        }

        return new McpUiActionResult(DateTimeOffset.UtcNow, action, true, message, BuildMcpUiState(),
            action is "set_storage" or "check_update" ? _operation?.Status ?? "completed" : "completed",
            action is "set_storage" or "check_update" ? _operation?.Id : null);
    }

    private McpUiState BuildMcpUiState() => new(
        DateTimeOffset.UtcNow,
        _detailsForm.Visible,
        _settingsForm is { Visible: true },
        _anchor.Visible,
        Log.FilePath,
        _operation,
        new McpUiSettings(
            _paused,
            _settings.RunAtStartup,
            _settings.ShowClaude,
            _settings.ShowCodex,
            _settings.ShowCursor,
            _settings.ShowAntigravity,
            _settings.ShowGrok,
            ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder),
            BuildMcpProviderIcons(),
            _settings.PollMinutes,
            _settings.Language,
            _settings.Theme,
            _settings.EnableThresholdNotifications,
            _settings.ShowTaskbarWidget,
            _settings.TaskbarWidgetOffset,
            _settings.AutoUpdate,
            _settings.DisableMirrorDownload,
            FormatProxyMode(_settings.ProxyMode),
            _settings.ProxyProtocol,
            _settings.ProxyHost,
            _settings.ProxyPort,
            FormatStorageMode(_settings.StorageMode),
            _settings.CustomStorageRoot,
            _settings.RoamingConfigDirectory,
            _settings.RoamingSettingsPath),
        new McpUiAllowedValues(
            ProviderIconIds.AllProviders,
            BuildMcpProviderIconOptions(),
            AllowedPollMinutes,
            new[] { "", "zh-CN", "en" },
            new[] { "system", "light", "dark" },
            new[] { "direct", "system", "custom" },
            new[] { "socks5", "http" },
            new[] { "appData", "portable", "custom" },
            new[]
            {
                "refresh",
                "set_paused",
                "set_provider_enabled",
                "set_provider_icons",
                "set_provider_order",
                "show_settings",
                "set_poll_interval",
                "set_language",
                "set_theme",
                "set_threshold_notifications",
                "set_taskbar_widget",
                "set_startup",
                "set_auto_update",
                "set_disable_mirror_download",
                "set_proxy",
                "set_storage",
                "show_details",
                "hide_details",
                "toggle_details",
                "open_log",
                "check_update",
                "show_about",
                "exit_app",
            }));

    private IReadOnlyDictionary<string, IReadOnlyList<string>> BuildMcpProviderIcons() =>
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["claude"] = _settings.ClaudeIcons.ToArray(),
            ["codex"] = _settings.CodexIcons.ToArray(),
            ["cursor"] = _settings.CursorIcons.ToArray(),
            ["antigravity"] = _settings.AntigravityIcons.ToArray(),
            ["grok"] = _settings.GrokIcons.ToArray(),
        };

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildMcpProviderIconOptions() =>
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["claude"] = ProviderIconIds.OptionsFor("claude"),
            ["codex"] = ProviderIconIds.OptionsFor("codex"),
            ["cursor"] = ProviderIconIds.OptionsFor("cursor"),
            ["antigravity"] = ProviderIconIds.OptionsFor("antigravity"),
            ["grok"] = ProviderIconIds.OptionsFor("grok"),
        };

    private async Task SetProviderEnabledForMcpAsync(string provider, bool enabled)
    {
        if (_settings.IsProviderEnabled(provider) == enabled)
            return;

        _settings.SetProviderEnabled(provider, enabled);
        _settings.Save();
        ApplyAllProviderIcons();
        if (!enabled)
        {
            switch (provider)
            {
                case "claude": ResetClaudeAuthState(); break;
                case "codex": ResetCodexAuthState(); break;
                case "antigravity": ResetAntigravityAuthState(); break;
                case "grok": ResetGrokAuthState(); break;
            }
        }
        ApplyTimers();
        UpdateAnchor();
        UpdateWidget();
        RefreshDetailsIfVisible();
        if (!enabled || _paused)
            return;

        switch (provider)
        {
            case "claude": await RefreshClaudeAsync(force: true); break;
            case "codex": await RefreshCodexAsync(force: true); break;
            case "cursor": await RefreshCursorAsync(); break;
            case "antigravity": await RefreshAntigravityAsync(force: true); break;
            case "grok": await RefreshGrokAsync(force: true); break;
        }
    }

    private void SetProviderIconsForMcp(string provider, IReadOnlyList<string> icons)
    {
        List<string> parsed = ProviderIconIds.ParseStrict(provider, icons);
        _settings.SetProviderIcons(provider, parsed);
        _settings.Save();
        ApplyAllProviderIcons();
        UpdateAnchor();
    }

    private void SetProviderOrderForMcp(IReadOnlyList<string> providers)
    {
        _settings.ProviderOrder = ProviderIconIds.ParseStrictProviderOrder(providers);
        _settings.Save();
        ApplyAllProviderIcons();
        UpdateWidget();
        RefreshDetailsIfVisible();
    }

    private void SetPollIntervalForMcp(int minutes)
    {
        if (Array.IndexOf(AllowedPollMinutes, minutes) < 0)
            throw new ArgumentException($"Unsupported poll interval: {minutes}");

        _settings.PollMinutes = minutes;
        _settings.Save();
        ApplyPollInterval(minutes);
    }

    private void SetTaskbarWidgetForMcp(bool? visible, int? offset)
    {
        if (visible is not null)
            _settings.ShowTaskbarWidget = visible.Value;
        if (offset is not null)
        {
            _settings.TaskbarWidgetOffset = offset.Value;
            _taskbarWidget.SetOffset(offset.Value);
        }
        _settings.Save();
        _taskbarWidget.Visible = _settings.ShowTaskbarWidget;
        if (_settings.ShowTaskbarWidget)
            UpdateWidget();
    }

    private void SetAutoUpdateForMcp(bool enabled)
    {
        _settings.AutoUpdate = enabled;
        _settings.Save();
        if (enabled && !_paused)
            _updateTimer.Start();
        else
            _updateTimer.Stop();
    }

    private async Task SetProxyForMcpAsync(McpUiActionRequest request)
    {
        if (request.Mode is not null)
            _settings.ProxyMode = ParseProxyMode(request.Mode);
        if (request.Protocol is not null)
            _settings.ProxyProtocol = ParseProxyProtocol(request.Protocol);
        if (request.Host is not null)
            _settings.ProxyHost = string.IsNullOrWhiteSpace(request.Host)
                ? throw new ArgumentException("Proxy host cannot be empty.")
                : request.Host.Trim();
        if (request.Port is not null)
            _settings.ProxyPort = request.Port is > 0 and <= 65535
                ? request.Port.Value
                : throw new ArgumentException($"Invalid proxy port: {request.Port}");

        _settings.Save();
        await RefreshAllAsync(forceClaude: true, forceCodex: true, forceAntigravity: true, forceGrok: true);
    }

    private void SetStorageForMcp(McpUiActionRequest request)
    {
        SettingsStorageMode mode = ParseStorageMode(RequireString(request.Mode, "mode"));
        SwitchStorageMode(mode, request.CustomRoot);
    }

    private void ShowDetailsForMcp()
    {
        IReadOnlyList<DetailsForm.ProviderSection> sections = BuildDetailsSections();
        if (sections.Count == 0)
            throw new InvalidOperationException("No providers are visible.");
        _detailsForm.ShowAt(Cursor.Position, sections);
    }

    private void ShowAboutForMcp() => ShowAboutDialog();

    private void ShowAboutDialog()
    {
        if (_disposed)
            return;
        if (_aboutForm is { IsDisposed: false })
        {
            WindowActivation.ShowAndActivate(_aboutForm, Cursor.Position);
            return;
        }

        _aboutForm = new AboutForm();
        _aboutForm.FormClosed += (_, _) => _aboutForm = null;
        WindowActivation.ShowAndActivate(_aboutForm, Cursor.Position);
    }

    private void ScheduleExitForMcp()
    {
        Task.Run(async () =>
        {
            await Task.Delay(500);
            _uiContext?.Post(_ =>
            {
                if (!_disposed)
                    ExitThread();
            }, null);
        });
    }

    private static bool RequireBool(bool? value, string name) =>
        value ?? throw new ArgumentException($"Missing {name}.");

    private static int RequireInt(int? value, string name) =>
        value ?? throw new ArgumentException($"Missing {name}.");

    private static string RequireString(string? value, string name) =>
        value is null ? throw new ArgumentException($"Missing {name}.") : value;

    private static ProxyMode ParseProxyMode(string mode) =>
        mode.Trim().ToLowerInvariant() switch
        {
            "direct" => ProxyMode.Direct,
            "system" => ProxyMode.System,
            "custom" => ProxyMode.Custom,
            _ => throw new ArgumentException($"Unsupported proxy mode: {mode}"),
        };

    private static SettingsStorageMode ParseStorageMode(string mode) =>
        mode.Trim().ToLowerInvariant() switch
        {
            "appdata" or "app_data" or "app-data" => SettingsStorageMode.AppData,
            "portable" => SettingsStorageMode.Portable,
            "custom" => SettingsStorageMode.Custom,
            _ => throw new ArgumentException($"Unsupported storage mode: {mode}"),
        };

    private static string ParseProxyProtocol(string protocol) =>
        protocol.Trim().ToLowerInvariant() switch
        {
            "socks" or "socks5" => "socks5",
            "http" or "https" => "http",
            _ => throw new ArgumentException($"Unsupported proxy protocol: {protocol}"),
        };

    private static string FormatProxyMode(ProxyMode mode) => mode switch
    {
        ProxyMode.Direct => "direct",
        ProxyMode.System => "system",
        ProxyMode.Custom => "custom",
        _ => mode.ToString(),
    };

    private static string FormatStorageMode(SettingsStorageMode mode) => mode switch
    {
        SettingsStorageMode.AppData => "appData",
        SettingsStorageMode.Portable => "portable",
        SettingsStorageMode.Custom => "custom",
        _ => mode.ToString(),
    };

    private Task<T> InvokeOnUiThreadAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<T>(ct);

        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
            return action();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiContext.Post(async _ =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }

            try
            {
                tcs.TrySetResult(await action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, null);

        return tcs.Task.WaitAsync(ct);
    }

    private async Task RefreshClaudeAsync(bool force = false)
    {
        if (_claudeBusy || _disposed || _paused)
            return;
        _claudeBusy = true;
        try
        {
            AwayReason awayReason = force ? AwayReason.None : UserActivity.GetAwayReason(IdlePause);
            if (awayReason != AwayReason.None)
            {
                if (!_claudeIdlePaused)
                {
                    _claudeIdlePaused = true;
                    Log.Info($"Claude polling paused while {UserActivity.DescribeAwayReason(awayReason)}");
                }

                _claudeTimer.Interval = ToTimerInterval(IdleCheckInterval);
                return;
            }

            if (_claudeIdlePaused)
            {
                _claudeIdlePaused = false;
                Log.Info("Claude polling resumed after user activity");
            }

            if (_claudeAuthPaused && !force)
            {
                string signature = await Task.Run(ClaudeUsageProvider.CredentialWatchSignature);
                if (signature == _claudeAuthCredentialSignature)
                {
                    _claudeTimer.Interval = _baseIntervalMs;
                    return;
                }

                Log.Info("Claude credential signature changed; resuming auth polling");
                _claudeAuthPaused = false;
            }

            UsageSnapshot snap = await _claude.GetUsageAsync(CancellationToken.None);
            if (_disposed)
                return;
            _claudeLastPollAt = DateTimeOffset.UtcNow;
            _claudeSnap = snap;
            _claudeIcons.Update(snap);
            RefreshDetailsIfVisible();

            if (snap.ErrorKind == UsageErrorKind.Auth)
            {
                _claudeAuthPaused = true;
                _claudeRetryCount = 0;
                _claudeFastPollsRemaining = 0;
                _claudeAuthCredentialSignature = await Task.Run(ClaudeUsageProvider.CredentialWatchSignature);
                _claudeTimer.Interval = _baseIntervalMs;
                Log.Warn("Claude auth polling paused until credentials change");
                NotifyClaudeAuthErrorOnce();
            }
            else
            {
                ResetClaudeAuthState();
                // Setting Interval restarts the countdown — exactly what we want for
                // adapting cadence (backoff on error, fast-poll right after reset).
                _claudeTimer.Interval = NextClaudeIntervalMs(snap);
            }
        }
        finally
        {
            _claudeBusy = false;
        }
    }

    private int NextClaudeIntervalMs(UsageSnapshot snap)
    {
        if (snap.Error is not null)
        {
            _claudeRetryCount++;
            _claudeFastPollsRemaining = 0;
            // 2^(retry-1), capped to avoid shifting past int width.
            int shift = Math.Min(_claudeRetryCount - 1, 16);
            long ms = (long)_baseIntervalMs * (1L << shift);
            long cap = (long)MaxBackoff.TotalMilliseconds;
            return (int)Math.Min(ms, cap);
        }

        _claudeRetryCount = 0;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan? resetDelay = EarliestClaudeResetDelay(snap, now);
        if (resetDelay is { } due && due <= TimeSpan.Zero)
            return ToTimerInterval(ClaudeFastPollAfterReset);

        bool usageIncreased = ClaudeUsageIncreased(_claudeLastSuccessfulSnap, snap);
        _claudeLastSuccessfulSnap = snap;

        if (usageIncreased)
            _claudeFastPollsRemaining = ClaudeActivePollFollowUps + 1;
        else if (_claudeFastPollsRemaining > 0)
            _claudeFastPollsRemaining--;

        int interval = _claudeFastPollsRemaining > 0
            ? Math.Min(_baseIntervalMs, ToTimerInterval(ClaudeActivePollInterval))
            : _baseIntervalMs;

        if (resetDelay is { } upcoming
            && upcoming + ClaudeResetPollBuffer < TimeSpan.FromMilliseconds(interval))
            return ToTimerInterval(upcoming + ClaudeResetPollBuffer);

        return interval;
    }

    private static TimeSpan? EarliestClaudeResetDelay(UsageSnapshot snap, DateTimeOffset now)
    {
        TimeSpan? earliest = null;
        Add(snap.FiveHour?.ResetsAt);
        Add(snap.Weekly?.ResetsAt);
        return earliest;

        void Add(DateTimeOffset? reset)
        {
            if (reset is null)
                return;

            TimeSpan delay = reset.Value - now;
            if (earliest is null || delay < earliest.Value)
                earliest = delay;
        }
    }

    private static bool ClaudeUsageIncreased(UsageSnapshot? previous, UsageSnapshot current) =>
        previous is not null
        && (MetricIncreased(previous.FiveHour, current.FiveHour)
            || MetricIncreased(previous.Weekly, current.Weekly));

    private static bool MetricIncreased(UsageMetric? previous, UsageMetric? current) =>
        previous is not null
        && current is not null
        && current.Utilization > previous.Utilization + 0.05;

    private static int ToTimerInterval(TimeSpan interval)
    {
        long ms = (long)Math.Ceiling(interval.TotalMilliseconds);
        if (ms < 1)
            return 1;
        return ms > int.MaxValue ? int.MaxValue : (int)ms;
    }

    private void NotifyClaudeAuthErrorOnce()
    {
        if (_claudeAuthNotified)
            return;

        _claudeAuthNotified = true;
        bool shown = _claudeIcons.ShowNotification(Strings.Claude_AuthRequiredTitle, Strings.Claude_AuthRequiredBody);
        if (!shown)
            shown = _anchor.ShowNotification(Strings.Claude_AuthRequiredTitle, Strings.Claude_AuthRequiredBody);

        if (!shown)
            Log.Warn("Claude auth notification was not shown because no tray icon was available");
    }

    private void ResetClaudeAuthState()
    {
        _claudeAuthPaused = false;
        _claudeAuthNotified = false;
        _claudeAuthCredentialSignature = string.Empty;
    }

    private async Task RefreshCodexAsync(bool force = false)
    {
        if (_codexBusy || _disposed || _paused)
            return;
        _codexBusy = true;
        try
        {
            AwayReason awayReason = force ? AwayReason.None : UserActivity.GetAwayReason(IdlePause);
            if (awayReason != AwayReason.None)
            {
                if (!_codexIdlePaused)
                {
                    _codexIdlePaused = true;
                    Log.Info($"Codex polling paused while {UserActivity.DescribeAwayReason(awayReason)}");
                }

                _codexTimer.Interval = ToTimerInterval(IdleCheckInterval);
                return;
            }

            if (_codexIdlePaused)
            {
                _codexIdlePaused = false;
                Log.Info("Codex polling resumed after user activity");
            }

            if (_codexAuthPaused && !force)
            {
                string signature = await Task.Run(CodexUsageProvider.CredentialWatchSignature);
                if (signature == _codexAuthCredentialSignature)
                {
                    _codexTimer.Interval = _baseIntervalMs;
                    return;
                }

                Log.Info("Codex credential signature changed; resuming auth polling");
                _codexAuthPaused = false;
            }

            UsageSnapshot snap = await _codex.GetUsageAsync(CancellationToken.None);
            if (_disposed)
                return;
            _codexLastPollAt = DateTimeOffset.UtcNow;
            _codexSnap = snap;
            _codexIcons.Update(snap);
            RefreshDetailsIfVisible();

            if (snap.ErrorKind == UsageErrorKind.Auth)
            {
                _codexAuthPaused = true;
                _codexRetryCount = 0;
                _codexAuthCredentialSignature = await Task.Run(CodexUsageProvider.CredentialWatchSignature);
                _codexTimer.Interval = _baseIntervalMs;
                Log.Warn("Codex auth polling paused until credentials change");
                NotifyCodexAuthErrorOnce();
            }
            else
            {
                ResetCodexAuthState();
                _codexTimer.Interval = NextCodexIntervalMs(snap);
            }
        }
        finally
        {
            _codexBusy = false;
        }
    }

    // Codex doesn't expose reset times the way Claude does, so the only signal
    // we adapt on is success/failure: back off geometrically while errors persist
    // (curl DNS / TLS / Cloudflare hiccups) so the log isn't flooded, and snap
    // back to the user-chosen interval the moment a poll succeeds.
    private int NextCodexIntervalMs(UsageSnapshot snap)
    {
        if (snap.Error is not null)
        {
            _codexRetryCount++;
            int shift = Math.Min(_codexRetryCount - 1, 16);
            long ms = (long)_baseIntervalMs * (1L << shift);
            long cap = (long)MaxBackoff.TotalMilliseconds;
            return (int)Math.Min(ms, cap);
        }

        _codexRetryCount = 0;
        return _baseIntervalMs;
    }

    private void NotifyCodexAuthErrorOnce()
    {
        if (_codexAuthNotified)
            return;

        _codexAuthNotified = true;
        bool shown = _codexIcons.ShowNotification(Strings.Codex_AuthRequiredTitle, Strings.Codex_AuthRequiredBody);
        if (!shown)
            shown = _anchor.ShowNotification(Strings.Codex_AuthRequiredTitle, Strings.Codex_AuthRequiredBody);

        if (!shown)
            Log.Warn("Codex auth notification was not shown because no tray icon was available");
    }

    private void ResetCodexAuthState()
    {
        _codexAuthPaused = false;
        _codexAuthNotified = false;
        _codexAuthCredentialSignature = string.Empty;
    }

    private async Task RefreshCursorAsync()
    {
        if (_cursorBusy || _disposed || _paused)
            return;
        _cursorBusy = true;
        try
        {
            UsageSnapshot snap = await _cursor.GetUsageAsync(CancellationToken.None);
            if (_disposed)
                return;
            _cursorLastPollAt = DateTimeOffset.UtcNow;
            _cursorSnap = snap;
            _cursorIcons.Update(snap);
            RefreshDetailsIfVisible();
        }
        finally
        {
            _cursorBusy = false;
        }
    }

    private async Task RefreshAntigravityAsync(bool force = false)
    {
        if (_antigravityBusy || _disposed || _paused)
            return;
        _antigravityBusy = true;
        try
        {
            AwayReason awayReason = force ? AwayReason.None : UserActivity.GetAwayReason(IdlePause);
            if (awayReason != AwayReason.None)
            {
                if (!_antigravityIdlePaused)
                {
                    _antigravityIdlePaused = true;
                    Log.Info($"Antigravity polling paused while {UserActivity.DescribeAwayReason(awayReason)}");
                }

                _antigravityTimer.Interval = ToTimerInterval(IdleCheckInterval);
                return;
            }

            if (_antigravityIdlePaused)
            {
                _antigravityIdlePaused = false;
                Log.Info("Antigravity polling resumed after user activity");
            }

            if (_antigravityAuthPaused && !force)
            {
                string signature = await Task.Run(AntigravityUsageProvider.CredentialWatchSignature);
                if (signature == _antigravityAuthCredentialSignature)
                {
                    _antigravityTimer.Interval = _baseIntervalMs;
                    return;
                }

                Log.Info("Antigravity credential signature changed; resuming auth polling");
                _antigravityAuthPaused = false;
            }

            UsageSnapshot snap = await _antigravity.GetUsageAsync(CancellationToken.None);
            if (_disposed)
                return;
            _antigravityLastPollAt = DateTimeOffset.UtcNow;
            _antigravitySnap = snap;
            _antigravityIcons.Update(snap);
            RefreshDetailsIfVisible();

            if (snap.ErrorKind == UsageErrorKind.Auth)
            {
                _antigravityAuthPaused = true;
                _antigravityRetryCount = 0;
                _antigravityAuthCredentialSignature = await Task.Run(AntigravityUsageProvider.CredentialWatchSignature);
                _antigravityTimer.Interval = _baseIntervalMs;
                Log.Warn("Antigravity auth polling paused until credentials change");
                NotifyAntigravityAuthErrorOnce();
            }
            else
            {
                ResetAntigravityAuthState();
                _antigravityTimer.Interval = NextAntigravityIntervalMs(snap);
            }
        }
        finally
        {
            _antigravityBusy = false;
        }
    }

    private int NextAntigravityIntervalMs(UsageSnapshot snap)
    {
        if (snap.Error is not null)
        {
            _antigravityRetryCount++;
            int shift = Math.Min(_antigravityRetryCount - 1, 16);
            long ms = (long)_baseIntervalMs * (1L << shift);
            long cap = (long)MaxBackoff.TotalMilliseconds;
            return (int)Math.Min(ms, cap);
        }

        _antigravityRetryCount = 0;
        return _baseIntervalMs;
    }

    private void NotifyAntigravityAuthErrorOnce()
    {
        if (_antigravityAuthNotified)
            return;

        _antigravityAuthNotified = true;
        bool shown = _antigravityIcons.ShowNotification(
            Strings.Antigravity_AuthRequiredTitle,
            Strings.Antigravity_AuthRequiredBody);
        if (!shown)
            shown = _anchor.ShowNotification(
                Strings.Antigravity_AuthRequiredTitle,
                Strings.Antigravity_AuthRequiredBody);

        if (!shown)
            Log.Warn("Antigravity auth notification was not shown because no tray icon was available");
    }

    private void ResetAntigravityAuthState()
    {
        _antigravityAuthPaused = false;
        _antigravityAuthNotified = false;
        _antigravityAuthCredentialSignature = string.Empty;
    }

    private async Task RefreshGrokAsync(bool force = false)
    {
        if (_grokBusy || _disposed || _paused)
            return;
        _grokBusy = true;
        try
        {
            AwayReason awayReason = force ? AwayReason.None : UserActivity.GetAwayReason(IdlePause);
            if (awayReason != AwayReason.None)
            {
                if (!_grokIdlePaused)
                {
                    _grokIdlePaused = true;
                    Log.Info($"Grok polling paused while {UserActivity.DescribeAwayReason(awayReason)}");
                }

                _grokTimer.Interval = ToTimerInterval(IdleCheckInterval);
                return;
            }

            if (_grokIdlePaused)
            {
                _grokIdlePaused = false;
                Log.Info("Grok polling resumed after user activity");
            }

            if (_grokAuthPaused && !force)
            {
                string signature = await Task.Run(GrokUsageProvider.CredentialWatchSignature);
                if (signature == _grokAuthCredentialSignature)
                {
                    _grokTimer.Interval = _baseIntervalMs;
                    return;
                }

                Log.Info("Grok credential signature changed; resuming auth polling");
                _grokAuthPaused = false;
            }

            UsageSnapshot snap = await _grok.GetUsageAsync(CancellationToken.None);
            if (_disposed)
                return;
            _grokLastPollAt = DateTimeOffset.UtcNow;
            _grokSnap = snap;
            _grokIcons.Update(snap);
            UpdateAnchor();
            RefreshDetailsIfVisible();

            if (snap.ErrorKind == UsageErrorKind.Auth)
            {
                _grokAuthPaused = true;
                _grokRetryCount = 0;
                _grokAuthCredentialSignature = await Task.Run(GrokUsageProvider.CredentialWatchSignature);
                _grokTimer.Interval = _baseIntervalMs;
                Log.Warn("Grok auth polling paused until credentials change");
                NotifyGrokAuthErrorOnce();
            }
            else
            {
                ResetGrokAuthState();
                _grokTimer.Interval = NextGrokIntervalMs(snap);
            }
        }
        finally
        {
            _grokBusy = false;
        }
    }

    private int NextGrokIntervalMs(UsageSnapshot snap)
    {
        if (snap.Error is not null)
        {
            _grokRetryCount++;
            int shift = Math.Min(_grokRetryCount - 1, 16);
            long ms = (long)_baseIntervalMs * (1L << shift);
            long cap = (long)MaxBackoff.TotalMilliseconds;
            return (int)Math.Min(ms, cap);
        }

        _grokRetryCount = 0;
        return _baseIntervalMs;
    }

    private void NotifyGrokAuthErrorOnce()
    {
        if (_grokAuthNotified)
            return;

        _grokAuthNotified = true;
        bool shown = _grokIcons.ShowNotification(Strings.Grok_AuthRequiredTitle, Strings.Grok_AuthRequiredBody);
        if (!shown)
            shown = _anchor.ShowNotification(Strings.Grok_AuthRequiredTitle, Strings.Grok_AuthRequiredBody);

        if (!shown)
            Log.Warn("Grok auth notification was not shown because no tray icon was available");
    }

    private void ResetGrokAuthState()
    {
        _grokAuthPaused = false;
        _grokAuthNotified = false;
        _grokAuthCredentialSignature = string.Empty;
    }

    private void ShowUpdateToast(string title, string body)
    {
        // Route the toast through whichever icon is currently visible.
        if (_anchor.Visible && _anchor.ShowNotification(title, body))
            return;
        if (_settings.ShowClaude && _claudeIcons.ShowNotification(title, body))
            return;
        if (_settings.ShowCodex && _codexIcons.ShowNotification(title, body))
            return;
        if (_settings.ShowCursor && _cursorIcons.ShowNotification(title, body))
            return;
        if (_settings.ShowAntigravity && _antigravityIcons.ShowNotification(title, body))
            return;
        if (_settings.ShowGrok && _grokIcons.ShowNotification(title, body))
            return;
        Log.Warn("AutoUpdate toast had no visible tray icon to surface through");
    }

    private void HandleLeftClick()
    {
        if (_disposed)
            return;
        if (_detailsForm.Visible)
        {
            _detailsForm.Hide();
            return;
        }
        // After a hook-driven hide (clicking the icon while the popup is open),
        // the icon's NIN_SELECT arrives next. Without this guard we'd reopen
        // immediately and make the icon feel un-toggleable.
        if (_detailsForm.WasRecentlyHidden())
            return;

        IReadOnlyList<DetailsForm.ProviderSection> sections = BuildDetailsSections();
        if (sections.Count == 0)
            return; // All providers hidden — nothing to show; right-click for menu.

        _detailsForm.ShowAt(Cursor.Position, sections);
        bool forceClaude = _settings.ShowClaude && IsSnapshotMissing(_claudeSnap);
        bool forceCodex = _settings.ShowCodex && IsSnapshotMissing(_codexSnap);
        bool forceAntigravity = _settings.ShowAntigravity && IsSnapshotMissing(_antigravitySnap);
        bool forceGrok = _settings.ShowGrok && IsSnapshotMissing(_grokSnap);
        _ = RefreshAllAsync(forceClaude, forceCodex, forceAntigravity, forceGrok);
    }

    private static bool IsSnapshotMissing(UsageSnapshot? snap) =>
        snap is null || snap.Error is not null;

    private void RefreshDetailsIfVisible()
    {
        if (_detailsForm is { Visible: true })
            _detailsForm.UpdateSections(BuildDetailsSections());
        UpdateWidget();
    }

    private void UpdateWidget()
    {
        if (!_settings.ShowTaskbarWidget)
            return;
        _taskbarWidget.Update(BuildWidgetColumns());
    }

    private IReadOnlyList<TaskbarWidget.Column> BuildWidgetColumns()
    {
        var list = new List<TaskbarWidget.Column>(6);
        foreach (string id in ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder))
        {
            switch (id)
            {
                case "claude" when _settings.ShowClaude: AddWidgetColumns(list, _claudeIcons, _claudeSnap); break;
                case "codex" when _settings.ShowCodex: AddWidgetColumns(list, _codexIcons, _codexSnap); break;
                case "cursor" when _settings.ShowCursor: AddWidgetColumns(list, _cursorIcons, _cursorSnap); break;
                case "antigravity" when _settings.ShowAntigravity: AddWidgetColumns(list, _antigravityIcons, _antigravitySnap); break;
                case "grok" when _settings.ShowGrok: AddWidgetColumns(list, _grokIcons, _grokSnap); break;
            }
        }
        return list;
    }

    private static void AddWidgetColumns(
        List<TaskbarWidget.Column> list,
        ProviderIcons icons,
        UsageSnapshot? snap)
    {
        for (int i = 0; i < icons.SlotCount; i += 2)
        {
            IconSlotSpec primary = icons.GetSlotSpec(i);
            IconSlotSpec? secondary = i + 1 < icons.SlotCount ? icons.GetSlotSpec(i + 1) : null;
            Color labelColor = primary.Spec.Bg;
            UsageMetric? primaryMetric = snap is null || snap.Error is not null ? null : primary.Selector(snap);
            UsageMetric? secondaryMetric = secondary is null || snap is null || snap.Error is not null
                ? null
                : secondary.Selector(snap);
            list.Add(new TaskbarWidget.Column(
                BuildCell(primary.Spec, labelColor, primaryMetric, snap?.Error),
                secondary is null ? null : BuildCell(secondary.Spec, labelColor, secondaryMetric, snap?.Error)));
        }
    }

    private static UsageMetric? FindWindowMetric(UsageSnapshot snap, string windowId)
    {
        if (snap.Windows is { Count: > 0 } windows)
        {
            foreach (UsageWindow w in windows)
            {
                if (string.Equals(w.Id, windowId, StringComparison.OrdinalIgnoreCase))
                    return w.Metric;
            }
        }
        return null;
    }

    private static TaskbarWidget.Cell BuildCell(
        WindowSpec spec, Color labelColor, UsageMetric? metric, string? error) =>
        new(
            Label: spec.Label,
            LabelColor: labelColor,
            Accent: spec.Bg,
            Percent: error is null && metric is not null
                ? UsageFormatting.RemainingPercentExact(metric.Utilization)
                : null,
            IsError: error is not null,
            ResetsAt: error is null ? metric?.ResetsAt : null);

    private IReadOnlyList<DetailsForm.ProviderSection> BuildDetailsSections()
    {
        var list = new List<DetailsForm.ProviderSection>(5);
        foreach (string id in ProviderIconIds.NormalizeProviderOrder(_settings.ProviderOrder))
        {
            switch (id)
            {
                case "claude" when _settings.ShowClaude: list.Add(BuildSection("claude", "Claude Code", _claudeIcons, _claudeSnap)); break;
                case "codex" when _settings.ShowCodex: list.Add(BuildSection("codex", "Codex", _codexIcons, _codexSnap)); break;
                case "cursor" when _settings.ShowCursor: list.Add(BuildSection("cursor", "Cursor", _cursorIcons, _cursorSnap)); break;
                case "antigravity" when _settings.ShowAntigravity: list.Add(BuildSection("antigravity", "Antigravity", _antigravityIcons, _antigravitySnap)); break;
                case "grok" when _settings.ShowGrok: list.Add(BuildSection("grok", "Grok", _grokIcons, _grokSnap)); break;
            }
        }
        return list;
    }

    private static DetailsForm.ProviderSection BuildSection(
        string id,
        string displayName,
        ProviderIcons icons,
        UsageSnapshot? snap)
    {
        if (snap is null)
            return new DetailsForm.ProviderSection(id, displayName, icons.AccentColor, Array.Empty<DetailsForm.WindowItem>(), null);

        if (snap.Error is not null)
            return new DetailsForm.ProviderSection(id, displayName, icons.AccentColor, Array.Empty<DetailsForm.WindowItem>(), snap.Error);

        var windows = new List<DetailsForm.WindowItem>();
        if (snap.Windows is { Count: > 0 } rich)
        {
            foreach (UsageWindow w in rich)
                windows.Add(new DetailsForm.WindowItem(w.Label, w.LongDate, w.Metric));
        }
        else
        {
            for (int i = 0; i < icons.SlotCount; i++)
            {
                IconSlotSpec slot = icons.GetSlotSpec(i);
                UsageMetric? metric = slot.Selector(snap);
                if (metric is not null)
                    windows.Add(new DetailsForm.WindowItem(slot.Spec.Label, slot.Spec.LongDate, metric));
            }
        }

        return new DetailsForm.ProviderSection(id, displayName, icons.AccentColor, windows, null);
    }

    private static int ClampPollMinutes(int minutes) =>
        Array.IndexOf(AllowedPollMinutes, minutes) >= 0 ? minutes : 5;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            DebugMcpServer.Stop();
            ProductMcpServer.Stop();
            _claudeTimer.Dispose();
            _codexTimer.Dispose();
            _cursorTimer.Dispose();
            _antigravityTimer.Dispose();
            _grokTimer.Dispose();
            _updateTimer.Dispose();
            _settingsReloadTimer.Dispose();
            _settingsWatcher?.Dispose();
            _claudeIcons.Dispose();
            _codexIcons.Dispose();
            _cursorIcons.Dispose();
            _antigravityIcons.Dispose();
            _grokIcons.Dispose();
            _anchor.Visible = false;
            _anchor.Dispose();
            _anchorIcon?.Dispose();
            _confirmationForm?.Close();
            _settingsForm?.Close();
            _aboutForm?.Dispose();
            _detailsForm.Dispose();
            _taskbarWidget.Dispose();
            _systemChangeListener.Dispose();
        }
        base.Dispose(disposing);
    }

    /// Per-window display metadata: background color, short label shown in tooltip,
    /// and whether the reset time needs a date prefix (long windows like weekly or
    /// monthly billing cycles) or can omit it (short windows like 5-hour).
    private sealed record WindowSpec(Color Bg, string Label, bool LongDate);

    private sealed record IconSlotSpec(
        string Id,
        WindowSpec Spec,
        Guid Guid,
        Func<UsageSnapshot, UsageMetric?> Selector);

    /// Hidden top-level window that listens for system theme and display changes.
    /// Windows broadcasts WM_SETTINGCHANGE("ImmersiveColorSet") (and WM_THEMECHANGED)
    /// to top-level windows only — our embedded taskbar widget is a child window and
    /// wouldn't reliably receive it, so we watch here and fan notifications out.
    /// The handle is created on the UI thread, so WndProc and callbacks run there.
    private sealed class SystemChangeListener : NativeWindow, IDisposable
    {
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_THEMECHANGED = 0x031A;
        private const int WM_DPICHANGED = 0x02E0;

        private readonly Action _onThemeChange;
        private readonly Action _onDisplayChange;

        public SystemChangeListener(Action onThemeChange, Action onDisplayChange)
        {
            _onThemeChange = onThemeChange;
            _onDisplayChange = onDisplayChange;
            CreateHandle(new CreateParams { Caption = "JeekSystemChangeWatcher" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_THEMECHANGED)
            {
                _onThemeChange();
            }
            else if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DPICHANGED)
            {
                _onDisplayChange();
            }
            else if (m.Msg == WM_SETTINGCHANGE)
            {
                string? area = m.LParam != IntPtr.Zero ? Marshal.PtrToStringUni(m.LParam) : null;
                if (area == "ImmersiveColorSet")
                    _onThemeChange();
                else
                    _onDisplayChange();
            }
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }

    /// Holds the tray icons for one provider's actual quota windows (1, 2, 4, ...),
    /// each independently toggleable via ApplyIcons.
    private sealed class ProviderIcons : IDisposable
    {
        private const int TooltipRemainingWidth = 7;

        private sealed class SlotState
        {
            public required IconSlotSpec Definition { get; init; }
            public required TrayIcon TrayIcon { get; init; }
            public WindowThresholdState Threshold { get; } = new();
            public Icon? CurrentIcon { get; set; }
            public bool Show { get; set; }
        }

        private readonly string _displayName;
        private readonly List<SlotState> _slots;
        private readonly Func<bool> _notifyEnabled;
        private readonly Func<string, string, bool> _fallbackNotify;
        private readonly int _tooltipWindowLabelWidth;
        private UsageSnapshot? _lastSnap;
        private bool _paused;

        public ProviderIcons(
            string displayName,
            IReadOnlyList<IconSlotSpec> slots,
            ContextMenuStrip menu,
            Func<bool> notifyEnabled,
            Action onLeftClick,
            Func<string, string, bool> fallbackNotify
        )
        {
            if (slots.Count == 0)
                throw new ArgumentException("Provider must declare at least one icon slot.", nameof(slots));

            _displayName = displayName;
            _notifyEnabled = notifyEnabled;
            _fallbackNotify = fallbackNotify;
            _tooltipWindowLabelWidth = slots.Max(static s => s.Spec.Label.Length);
            _slots = new List<SlotState>(slots.Count);

            foreach (IconSlotSpec def in slots)
            {
                Icon placeholder = IconRenderer.Render(def.Spec.Bg, null, isError: true);
                var tray = new TrayIcon(def.Guid, menu)
                {
                    Icon = placeholder,
                    Text = Strings.Tray_Loading,
                    LeftClick = onLeftClick,
                };
                _slots.Add(new SlotState
                {
                    Definition = def,
                    TrayIcon = tray,
                    CurrentIcon = placeholder,
                    Show = true,
                });
            }
        }

        public int SlotCount => _slots.Count;
        public Color AccentColor => _slots[0].Definition.Spec.Bg;
        public IconSlotSpec GetSlotSpec(int index) => _slots[index].Definition;
        public bool HasVisibleIcon => _slots.Any(static s => s.Show);

        public bool IsSlotVisible(string id)
        {
            SlotState? slot = _slots.FirstOrDefault(s => string.Equals(s.Definition.Id, id, StringComparison.Ordinal));
            return slot is not null && slot.TrayIcon.Visible;
        }

        public string? GetSlotTooltip(string id)
        {
            SlotState? slot = _slots.FirstOrDefault(s => string.Equals(s.Definition.Id, id, StringComparison.Ordinal));
            return slot?.TrayIcon.CurrentText;
        }

        private void SyncVisibility()
        {
            foreach (SlotState slot in _slots)
                slot.TrayIcon.Visible = slot.Show;
        }

        /// Applies per-slot visibility. Updates icon content for the active slots
        /// using the most recent snapshot (if any), then applies tray visibility.
        /// State first / visibility second ensures the shell never renders stale
        /// content when an icon becomes visible.
        public void ApplyIcons(IReadOnlyList<string> enabledIds)
        {
            var enabled = new HashSet<string>(enabledIds, StringComparer.Ordinal);
            foreach (SlotState slot in _slots)
                slot.Show = enabled.Contains(slot.Definition.Id);

            if (_lastSnap is not null)
                RenderState(_lastSnap);

            SyncVisibility();
        }

        public void Update(UsageSnapshot snap)
        {
            _lastSnap = snap;
            RenderState(snap);
            SyncVisibility();
        }

        // Re-render icons and tooltips to add/remove the paused marker. The
        // metric value stays frozen while paused; only the status overlay changes.
        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (_lastSnap is not null)
            {
                RenderState(_lastSnap);
            }
            else
            {
                string text = paused
                    ? Strings.Tray_Loading + Strings.Tray_PausedSuffix
                    : Strings.Tray_Loading;
                foreach (SlotState slot in _slots)
                    ApplyPlaceholderIcon(slot, text);
            }
        }

        public bool ShowNotification(string title, string message)
        {
            foreach (SlotState slot in _slots)
            {
                if (slot.Show && slot.TrayIcon.ShowNotification(title, message))
                    return true;
            }
            return false;
        }

        private void RenderState(UsageSnapshot snap)
        {
            bool error = snap.Error is not null;
            List<SlotState> visible = _slots.Where(static s => s.Show).ToList();

            if (visible.Count == 0)
            {
                if (!error)
                {
                    foreach (SlotState slot in _slots)
                    {
                        UsageMetric? metric = slot.Definition.Selector(snap);
                        if (metric is not null)
                            CheckThresholds(null, slot.Definition.Spec, metric, slot.Threshold);
                    }
                }
                return;
            }

            // When a 2-window provider displays only one icon, show both windows
            // on two tooltip lines so hovering still gives the full provider picture.
            if (visible.Count == 1 && _slots.Count == 2)
            {
                SlotState active = visible[0];
                UsageMetric? m0 = _slots[0].Definition.Selector(snap);
                UsageMetric? m1 = _slots[1].Definition.Selector(snap);
                bool omitSecond = ReferenceEquals(active, _slots[0]) && !error && m0 is not null && m1 is null;
                string tooltip = omitSecond
                    ? TruncateLine(BuildLine(_slots[0].Definition.Spec, m0, error, snap.Error))
                    : TruncateLine(BuildLine(_slots[0].Definition.Spec, m0, error, snap.Error))
                        + "\r\n"
                        + TruncateLine(BuildLine(_slots[1].Definition.Spec, m1, error, snap.Error));

                ApplyTo(active, active.Definition.Selector(snap), error, snap.Error, tooltip);

                SlotState hidden = ReferenceEquals(active, _slots[0]) ? _slots[1] : _slots[0];
                UsageMetric? hiddenMetric = hidden.Definition.Selector(snap);
                if (!error && hiddenMetric is not null)
                    CheckThresholds(active.TrayIcon, hidden.Definition.Spec, hiddenMetric, hidden.Threshold);
                return;
            }

            TrayIcon primaryVisibleIcon = visible[0].TrayIcon;
            foreach (SlotState slot in _slots)
            {
                UsageMetric? metric = slot.Definition.Selector(snap);
                if (slot.Show)
                {
                    ApplyTo(slot, metric, error, snap.Error, BuildLine(slot.Definition.Spec, metric, error, snap.Error));
                }
                else if (!error && metric is not null)
                {
                    CheckThresholds(primaryVisibleIcon, slot.Definition.Spec, metric, slot.Threshold);
                }
            }
        }

        private string BuildLine(WindowSpec spec, UsageMetric? metric, bool error, string? errorText) =>
            error ? $"{PaddedTooltipLabel(spec)}: {errorText}"
            : metric is null ? $"{PaddedTooltipLabel(spec)}: {Strings.Tray_NoData}"
            : $"{PaddedTooltipLabel(spec)}: {UsageFormatting.RemainingPercentExact(metric.Utilization),5:0.#}% {Strings.Panel_Left} · {UsageFormatting.FormatResetAligned(metric.ResetsAt, spec.LongDate, TooltipRemainingWidth)}";

        private string PaddedTooltipLabel(WindowSpec spec) =>
            $"{_displayName} {spec.Label.PadRight(_tooltipWindowLabelWidth)}";

        private void ApplyTo(
            SlotState slot,
            UsageMetric? metric,
            bool error,
            string? errorText,
            string tooltip)
        {
            double? remaining = metric is null ? null : UsageFormatting.RemainingPercentExact(metric.Utilization);
            Icon rendered = IconRenderer.Render(
                slot.Definition.Spec.Bg,
                remaining,
                error || metric is null,
                isPaused: _paused);
            string text = Truncate(_paused ? tooltip + Strings.Tray_PausedSuffix : tooltip);
            ReplaceIconAndText(slot, rendered, text);

            if (!error && metric is not null)
                CheckThresholds(slot.TrayIcon, slot.Definition.Spec, metric, slot.Threshold);
        }

        private void ApplyPlaceholderIcon(SlotState slot, string text)
        {
            ReplaceIconAndText(
                slot,
                IconRenderer.Render(slot.Definition.Spec.Bg, null, isError: true, isPaused: _paused),
                text);
        }

        private static void ReplaceIconAndText(SlotState slot, Icon rendered, string text)
        {
            slot.TrayIcon.SetIconAndText(rendered, text);
            slot.CurrentIcon?.Dispose();
            slot.CurrentIcon = rendered;
        }

        // Each (window, threshold) fires at most once per cycle. Small reset
        // timestamp changes must not re-arm a notification.
        private void CheckThresholds(
            TrayIcon? target,
            WindowSpec spec,
            UsageMetric metric,
            WindowThresholdState state)
        {
            if (!state.ShouldNotify(metric, _notifyEnabled()))
                return;

            string body = string.Format(
                Strings.Notify_BodyFormat,
                _displayName,
                spec.Label,
                metric.Utilization.ToString("0.#"));
            bool shown = target?.ShowNotification(Strings.Notify_Title, body) ?? false;
            if (!shown)
                _fallbackNotify(Strings.Notify_Title, body);
            Log.Info($"Usage notification: {_displayName} {spec.Label}, threshold={state.LastNotifiedThreshold}, utilization={metric.Utilization:0.#}, resetsAt={metric.ResetsAt:O}");
        }

        // NIF_TIP allows up to 127 wchars (TrayIcon enforces the hard cap);
        // single-icon two-line tooltips need the headroom. Per-line truncation
        // keeps both lines visible when one is unusually long (e.g. error text).
        private static string Truncate(string s) => s.Length <= 127 ? s : s[..127];
        private static string TruncateLine(string s) => s.Length <= 60 ? s : s[..60];

        public void Dispose()
        {
            foreach (SlotState slot in _slots)
            {
                slot.TrayIcon.Visible = false;
                slot.TrayIcon.Dispose();
                slot.CurrentIcon?.Dispose();
                slot.CurrentIcon = null;
            }
        }
    }
}
