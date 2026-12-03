using System.Diagnostics;
using JeekTools;
using Microsoft.Data.Sqlite;
using System.Text.Json.Nodes;

namespace JeekTokenPlanUsage;

/// Debug MCP surface: the McpHost standard tools over a live object graph so an
/// agent can read state, tweak settings, and call methods while debugging. The
/// code compiles in every configuration, but only Debug builds actually listen
/// (runtime gate rather than #if around the file, so Release builds can't rot).
/// Never merged with the product surface: `invoke` can call anything in the
/// process, which must stay unreachable from a user's agent.
internal static class DebugMcpServer
{
    private static readonly bool ListeningEnabled =
#if DEBUG
        true;
#else
        false;
#endif

    private static McpHost? _host;
    private static SynchronizationContext? _uiContext;

    public static void Start(TrayApplicationContext context, SynchronizationContext? uiContext)
    {
        if (_host is not null)
            return;

        _uiContext = uiContext;
        var graph = new ObjectGraph(new ObjectGraphOptions
        {
            ResolveRoot = name => name switch
            {
                "Context" => context,
                _ => throw new InvalidOperationException($"Unknown root '{name}'. Try: Context."),
            },
            RootNamesHelp = "Context",
            FindNamedChild = FindNamedChild,
        });

        var host = new McpHost(new McpHostOptions
        {
            ServerName = "jeek-token-plan-usage-debug",
            ServerTitle = "JeekTokenPlanUsage Debug Server",
            Graph = graph,
            GetVersion = () => $"{AutoUpdate.LocalBuild}",
            Enabled = ListeningEnabled,
            PipeName = AppInstance.DebugMcpPipeName,
            DefaultPort = 0,
            UiInvoker = InvokeOnUiAsync,
            Describe = () =>
                "JeekTokenPlanUsage debug server. Object-graph root: Context "
                + "(TrayApplicationContext; settings at Context._settings). "
                + $@"Pipe: \\.\pipe\{AppInstance.DebugMcpPipeName}.",
            ToolListProvider = DebugMcpContract.BuildToolList,
        });

        host.AddTool("probe_threshold_notifications", args =>
            Task.FromResult(ProbeThresholdNotifications(args)));
        host.AddTool("probe_dependencies", _ => Task.FromResult(ProbeDependencies()));
        host.AddTool("probe_adapter_installation", _ => Task.FromResult(ProbeAdapterInstallation()));
        host.AddTool("probe_cli_parsers", _ => Task.FromResult(ProbeCliParsers()));
        host.AddTool("probe_cli_isolation", _ => Task.FromResult(ProbeCliIsolation()));
        host.AddTool("probe_details_panel", args => InvokeOnUiAsync(() => ProbeDetailsPanel(context, args))
            .ContinueWith(task => (JsonObject)task.GetAwaiter().GetResult()!));
        host.AddTool("probe_settings_dialog", args => InvokeOnUiAsync(() => ProbeSettingsDialog(context, args))
            .ContinueWith(task => (JsonObject)task.GetAwaiter().GetResult()!));
        host.AddTool("probe_window_activation", _ => InvokeOnUiAsync(() => ProbeWindowActivation(context))
            .ContinueWith(task => (JsonObject)task.GetAwaiter().GetResult()!));
        host.AddTool("probe_startup_shortcut", _ => InvokeOnUiAsync(ProbeStartupShortcut)
            .ContinueWith(task => (JsonObject)task.GetAwaiter().GetResult()!));

        host.Start();
        _host = host;
        if (ListeningEnabled)
            Log.Info($@"Debug MCP listening on \\.\pipe\{host.PipeName}");
    }

    public static void Stop()
    {
        _host?.Stop();
        _host = null;
        _uiContext = null;
    }

    private static JsonObject ProbeCliParsers()
    {
        var now = new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

        // 1. Claude CLI control_response (get_usage)
        const string claudeJson = """
        {
          "type": "control_response",
          "response": {
            "subtype": "success",
            "request_id": "usage_1",
            "response": {
              "rate_limits_available": true,
              "rate_limits": {
                "five_hour": { "utilization": 42, "resets_at": "2026-11-27T17:30:00Z" },
                "seven_day": { "utilization": 18, "resets_at": "2026-12-02T00:00:00Z" },
                "model_scoped": [
                  { "display_name": "Sonnet", "utilization": 10, "resets_at": "2026-12-02T00:00:00Z" }
                ]
              }
            }
          }
        }
        """;
        UsageSnapshot claudeSnap = ClaudeUsageProvider.ParseControlUsageResponse(claudeJson);
        bool claudeOk = claudeSnap.Error is null
            && claudeSnap.FiveHour is { Utilization: 42, WindowDurationMinutes: 300 }
            && claudeSnap.Weekly is { Utilization: 18, WindowDurationMinutes: 10080 }
            && claudeSnap.Windows?.Count == 3;

        // 2. Codex CLI app-server JSON-RPC (account/rateLimits/read)
        long fiveHourReset = now.AddHours(3).ToUnixTimeSeconds();
        long weeklyReset = now.AddDays(4).ToUnixTimeSeconds();
        string codexJson = $$"""
        {
          "jsonrpc": "2.0",
          "id": 2,
          "result": {
            "rateLimitsByLimitId": {
              "codex": {
                "limitId": "codex",
                "planType": "pro",
                "primary": { "usedPercent": 35.5, "resetsAt": {{fiveHourReset}}, "windowDurationMins": 300 },
                "secondary": { "usedPercent": 64.0, "resetsAt": {{weeklyReset}}, "windowDurationMins": 10080 }
              }
            }
          }
        }
        """;
        UsageSnapshot codexSnap = CodexUsageProvider.ParseRateLimitsRpcResponse(codexJson);
        UsageSnapshot codexAuthErr = CodexUsageProvider.ParseRateLimitsRpcResponse(
            "{\"error\":{\"code\":-32600,\"message\":\"codex account authentication required to read rate limits\"},\"id\":2}");
        bool codexOk = codexSnap.Error is null
            && codexSnap.FiveHour is { Utilization: 35.5, WindowDurationMinutes: 300 }
            && codexSnap.Weekly is { Utilization: 64.0, WindowDurationMinutes: 10080 }
            && codexSnap.Windows?.Count == 2
            && codexAuthErr.ErrorKind == UsageErrorKind.Auth;

        // 3. Cursor Connect RPC (GetCurrentPeriodUsage)
        long cycleStart = now.AddDays(-10).ToUnixTimeMilliseconds();
        long cycleEnd = now.AddDays(20).ToUnixTimeMilliseconds();
        string cursorJson = $$"""
        {
          "billingCycleStart": "{{cycleStart}}",
          "billingCycleEnd": "{{cycleEnd}}",
          "planUsage": {
            "totalPercentUsed": 22.0,
            "autoPercentUsed": 12.5,
            "apiPercentUsed": 48.0
          }
        }
        """;
        UsageSnapshot cursorSnap = CursorUsageProvider.ParseConnectUsageResponse(cursorJson);
        bool cursorOk = cursorSnap.Error is null
            && cursorSnap.FiveHour is { Utilization: 12.5 }
            && cursorSnap.Weekly is { Utilization: 48.0 }
            && cursorSnap.FiveHour.WindowDurationMinutes is > 40000
            && cursorSnap.Windows?.Count == 2;

        // 4. Antigravity JSON (`agy usage --json` / `-p /usage --output-format json`) + ConPTY VT fallback
        const string agyHeadlessJson = """
        {
          "conversation_id": "",
          "status": "SUCCESS",
          "response": "Gemini Models\tWeekly Limit Remaining\t77%\t2026-12-03T07:01:55Z\n",
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    { "id": "gemini-weekly", "name": "Weekly Limit Remaining", "window": "weekly", "remaining_fraction": 0.75, "reset_time": "2026-12-04T10:05:33Z" },
                    { "id": "gemini-5h", "name": "Five Hour Limit Remaining", "window": "5h", "remaining_fraction": 0.80, "reset_time": "2026-11-27T18:05:33Z" }
                  ]
                },
                {
                  "name": "Claude and GPT models",
                  "buckets": [
                    { "id": "3p-weekly", "name": "Weekly Limit Remaining", "window": "weekly", "remaining_fraction": 1, "reset_time": "1970-01-01T00:00:00Z" },
                    { "id": "3p-5h", "name": "Five Hour Limit Remaining", "window": "5h", "remaining_fraction": 0.50, "reset_time": "2026-11-27T17:30:00Z" }
                  ]
                }
              ]
            }
          }
        }
        """;
        UsageSnapshot agyJsonSnap = AntigravityUsageProvider.ParsePrintJsonResponse(agyHeadlessJson, now);
        bool agyJsonOk = agyJsonSnap.Error is null
            && agyJsonSnap.Windows?.Count == 4
            && agyJsonSnap.Windows.Select(static w => w.Id).SequenceEqual(new[] { "gemini_weekly", "gemini_5h", "claude_and_gpt_weekly", "claude_and_gpt_5h" })
            && agyJsonSnap.Windows[2].Metric.ResetsAt is null
            && agyJsonSnap.FiveHour is { Utilization: 50.0, WindowDurationMinutes: 300 }
            && agyJsonSnap.FiveHour.ResetsAt is not null
            && agyJsonSnap.Weekly is { Utilization: 25.0, WindowDurationMinutes: 10080 }
            && agyJsonSnap.Weekly.ResetsAt is not null;

        // Also test response-text JSON payload with Title-Case group headers and same-line relative resets.
        const string agyResponseTextJson = """
        {
          "status": "SUCCESS",
          "response": "## Gemini Models\nWeekly Limit Remaining: 77% (resets in 4d 6h)\nFive Hour Limit Remaining: 83% (resets in 2h 15m)\n\n## Claude and GPT Models\nWeekly Limit Remaining: 90% (resets in 5d 1h)\n"
        }
        """;
        UsageSnapshot agyTextJsonSnap = AntigravityUsageProvider.ParsePrintJsonResponse(agyResponseTextJson, now);
        bool agyTextJsonOk = agyTextJsonSnap.Error is null
            && agyTextJsonSnap.Windows?.Count == 3
            && agyTextJsonSnap.FiveHour is { Utilization: 17.0, WindowDurationMinutes: 300 }
            && agyTextJsonSnap.FiveHour.ResetsAt == now.AddHours(2).AddMinutes(15)
            && agyTextJsonSnap.Weekly is { Utilization: 23.0, WindowDurationMinutes: 10080 }
            && agyTextJsonSnap.Weekly.ResetsAt == now.AddDays(4).AddHours(6);

        var vt = new VtScreenBuffer(120, 40);
        vt.Feed("\x1b[2J\x1b[1;1HModels & Quota\r\n\r\n" +
            "GEMINI MODELS\r\n" +
            "  Models within this group: Gemini Flash, Gemini Pro\r\n\r\n" +
            "  Weekly Limit Remaining\r\n" +
            "    [████████████████████] 62.50%\r\n" +
            "    Resets in 3d 4h\r\n\r\n" +
            "  Five Hour Limit Remaining\r\n" +
            "    [████████████████████████] 80.00%\r\n" +
            "    Resets in 2h 15m\r\n\r\n" +
            "CLAUDE AND GPT MODELS\r\n" +
            "  Models within this group: Claude Opus, Claude Sonnet, GPT-OSS\r\n\r\n" +
            "  Weekly Limit Remaining\r\n" +
            "    [██████████████████████████] 90.00%\r\n" +
            "    Quota available\r\n\r\n" +
            "  Five Hour Limit Remaining\r\n" +
            "    [██████████] 45.00%\r\n" +
            "    Resets in 1h 30m\r\n");
        UsageSnapshot agySnap = AntigravityUsageProvider.ParseUsageScreen(vt.GetText(), now);
        UsageSnapshot agyAuth = AntigravityUsageProvider.ParsePrintJsonResponse(
            "Authentication required. Please visit the URL to log in:\nhttps://accounts.google.com/o/oauth2/auth", now);
        UsageSnapshot agyUsageAuth = AntigravityUsageProvider.ParsePrintJsonResponse(
            "Error: Please sign in to view account usage. Launch the CLI without arguments to sign in.", now);
        bool agyOk = agyJsonOk
            && agyTextJsonOk
            && agySnap.Error is null
            && agySnap.Windows?.Count == 4
            && agySnap.FiveHour is { Utilization: 55.0, WindowDurationMinutes: 300 }
            && agySnap.FiveHour.ResetsAt == now.AddHours(1).AddMinutes(30)
            && agySnap.Weekly is { Utilization: 37.5, WindowDurationMinutes: 10080 }
            && agySnap.Weekly.ResetsAt == now.AddDays(3).AddHours(4)
            && agyAuth.ErrorKind == UsageErrorKind.Auth
            && agyUsageAuth.ErrorKind == UsageErrorKind.Auth;

        // 5. Grok CLI `grok agent stdio` `_x.ai/billing` JSON-RPC
        const string grokJson = """
        {
          "jsonrpc": "2.0",
          "id": 2,
          "result": {
            "config": {
              "creditUsagePercent": 23.0,
              "currentPeriod": {
                "type": "USAGE_PERIOD_TYPE_WEEKLY",
                "start": "2026-11-23T13:09:09.131537+00:00",
                "end": "2026-11-30T13:09:09.131537+00:00"
              },
              "billingPeriodStart": "2026-11-23T13:09:09.131537+00:00",
              "billingPeriodEnd": "2026-11-30T13:09:09.131537+00:00"
            },
            "subscription_tier": "SuperGrok Heavy"
          }
        }
        """;
        UsageSnapshot grokSnap = GrokUsageProvider.ParseBillingRpcResponse(grokJson);
        UsageSnapshot grokAuthErr = GrokUsageProvider.ParseBillingRpcResponse(
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{\"code\":-32000,\"message\":\"unauthorized: please login\"}}");
        bool grokOk = grokSnap.Error is null
            && grokSnap.FiveHour is { Utilization: 23.0, WindowDurationMinutes: 10080 }
            && grokSnap.Windows?.Count == 1
            && grokAuthErr.ErrorKind == UsageErrorKind.Auth;

        // 6. T3 Code pace math & remaining-quota tray badge formatting
        var aheadMetric = new UsageMetric(80, now.AddHours(4), 300);  // elapsed 20%, used 80% -> Ahead
        var onMetric = new UsageMetric(50, now.AddMinutes(150), 300); // elapsed 50%, used 50% -> On
        var underMetric = new UsageMetric(15, now.AddHours(1), 300);  // elapsed 80%, used 15% -> Under
        (string badge76Text, bool badge76Warn) = IconRenderer.FormatRemainingBadge(UsageFormatting.RemainingPercentExact(24), isError: false);
        (string badge20Text, bool badge20Warn) = IconRenderer.FormatRemainingBadge(UsageFormatting.RemainingPercentExact(80), isError: false);
        (string badge0Text, bool badge0Warn) = IconRenderer.FormatRemainingBadge(UsageFormatting.RemainingPercentExact(100), isError: false);
        (string badge100Text, bool badge100Warn) = IconRenderer.FormatRemainingBadge(UsageFormatting.RemainingPercentExact(0), isError: false);
        (string badgeErrText, bool badgeErrWarn) = IconRenderer.FormatRemainingBadge(null, isError: true);
        bool iconBadgeOk = badge76Text == "76" && !badge76Warn
            && badge20Text == "20" && badge20Warn
            && badge0Text == "0" && badge0Warn
            && badge100Text == "100" && !badge100Warn
            && badgeErrText == "--" && !badgeErrWarn;
        bool paceOk = UsageFormatting.RemainingPercent(42) == 58
            && UsageFormatting.PaceRemainingPercent(aheadMetric, now) == 80
            && UsageFormatting.PaceOf(aheadMetric, now) == LimitPace.Ahead
            && UsageFormatting.PaceOf(onMetric, now) == LimitPace.On
            && UsageFormatting.PaceOf(underMetric, now) == LimitPace.Under
            && iconBadgeOk;

        bool allOk = claudeOk && codexOk && cursorOk && agyOk && grokOk && paceOk;
        var data = new JsonObject
        {
            ["claudeOk"] = claudeOk,
            ["codexOk"] = codexOk,
            ["cursorOk"] = cursorOk,
            ["antigravityJsonOk"] = agyJsonOk,
            ["antigravityOk"] = agyOk,
            ["grokOk"] = grokOk,
            ["paceOk"] = paceOk,
            ["antigravityWindowCount"] = agySnap.Windows?.Count ?? 0,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !allOk,
        };
    }

    private static JsonObject ProbeCliIsolation()
    {
        string neutralDir = CliProcessHelper.GetNeutralWorkingDirectory();
        string emptyMcpPath = CliProcessHelper.GetEmptyMcpConfigPath();
        bool neutralDirOk = Directory.Exists(neutralDir)
            && !Directory.Exists(Path.Combine(neutralDir, ".git"))
            && !File.Exists(Path.Combine(neutralDir, ".mcp.json"));
        bool emptyMcpOk = File.Exists(emptyMcpPath)
            && File.ReadAllText(emptyMcpPath).Trim() == "{\"mcpServers\":{}}";

        static bool IsHiddenNeutral(ProcessStartInfo psi, string expectedDir) =>
            !psi.UseShellExecute
            && psi.CreateNoWindow
            && psi.WindowStyle == ProcessWindowStyle.Hidden
            && string.Equals(psi.WorkingDirectory, expectedDir, StringComparison.OrdinalIgnoreCase);

        ProcessStartInfo claudePsi = ClaudeUsageProvider.CreateWindowsStartInfo("claude.exe");
        var claudeArgs = claudePsi.ArgumentList.ToList();
        int mcpIdx = claudeArgs.IndexOf("--mcp-config");
        bool claudeOk = IsHiddenNeutral(claudePsi, neutralDir)
            && claudeArgs.Contains("--strict-mcp-config")
            && claudeArgs.Contains("--no-session-persistence")
            && mcpIdx >= 0 && mcpIdx + 1 < claudeArgs.Count
            && string.Equals(claudeArgs[mcpIdx + 1], emptyMcpPath, StringComparison.OrdinalIgnoreCase);

        ProcessStartInfo codexPsi = CodexUsageProvider.CreateStartInfo("codex.exe");
        var codexArgs = codexPsi.ArgumentList.ToList();
        int cIdx = codexArgs.IndexOf("-c");
        bool codexOk = IsHiddenNeutral(codexPsi, neutralDir)
            && cIdx >= 0 && cIdx + 1 < codexArgs.Count
            && codexArgs[cIdx + 1] == "features.plugins=false";

        ProcessStartInfo agyUsagePsi = AntigravityUsageProvider.CreateUsageStartInfo("agy.exe");
        var agyUsageArgs = agyUsagePsi.ArgumentList.ToList();
        ProcessStartInfo agyPsi = AntigravityUsageProvider.CreateHeadlessStartInfo("agy.exe");
        var agyHeadlessArgs = agyPsi.ArgumentList.ToList();
        Dictionary<string, string> agyConPtyEnv = AntigravityUsageProvider.BuildConPtyEnvironment();
        bool agyAutoUpdateDisabled =
            agyUsagePsi.Environment.TryGetValue("AGY_CLI_DISABLE_AUTO_UPDATE", out string? usageDisableAutoUpdate)
            && string.Equals(usageDisableAutoUpdate, "true", StringComparison.OrdinalIgnoreCase)
            && agyPsi.Environment.TryGetValue("AGY_CLI_DISABLE_AUTO_UPDATE", out string? headlessDisableAutoUpdate)
            && string.Equals(headlessDisableAutoUpdate, "true", StringComparison.OrdinalIgnoreCase)
            && agyConPtyEnv.TryGetValue("AGY_CLI_DISABLE_AUTO_UPDATE", out string? conPtyDisableAutoUpdate)
            && string.Equals(conPtyDisableAutoUpdate, "true", StringComparison.OrdinalIgnoreCase);
        bool agyOk = IsHiddenNeutral(agyUsagePsi, neutralDir)
            && agyUsageArgs.SequenceEqual(new[] { "usage", "--json" })
            && IsHiddenNeutral(agyPsi, neutralDir)
            && agyHeadlessArgs.SequenceEqual(new[] { "-p", "/usage", "--output-format", "json" })
            && agyAutoUpdateDisabled;

        ProcessStartInfo grokPsi = GrokUsageProvider.CreateStartInfo("grok.exe");
        bool grokOk = IsHiddenNeutral(grokPsi, neutralDir);

        bool fullscreenClassifyOk = UserActivity.IsFullscreenNotificationState(2)
            && UserActivity.IsFullscreenNotificationState(3)
            && !UserActivity.IsFullscreenNotificationState(1)
            && !UserActivity.IsFullscreenNotificationState(4)
            && !UserActivity.IsFullscreenNotificationState(5)
            && !UserActivity.IsFullscreenNotificationState(6)
            && !UserActivity.IsFullscreenNotificationState(7);

        bool qunsOk = UserActivity.TryGetNotificationState(out int liveQuns);
        AwayReason liveAway = UserActivity.GetAwayReason(TimeSpan.FromMinutes(5));

        bool allOk = neutralDirOk && emptyMcpOk && claudeOk && codexOk && agyOk && grokOk && fullscreenClassifyOk;
        var data = new JsonObject
        {
            ["neutralDir"] = neutralDir,
            ["neutralDirOk"] = neutralDirOk,
            ["emptyMcpPath"] = emptyMcpPath,
            ["emptyMcpOk"] = emptyMcpOk,
            ["claudeOk"] = claudeOk,
            ["codexOk"] = codexOk,
            ["antigravityOk"] = agyOk,
            ["antigravityAutoUpdateDisabled"] = agyAutoUpdateDisabled,
            ["grokOk"] = grokOk,
            ["fullscreenClassifyOk"] = fullscreenClassifyOk,
            ["liveQunsAvailable"] = qunsOk,
            ["liveQuns"] = liveQuns,
            ["liveAwayReason"] = liveAway.ToString(),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !allOk,
        };
    }

    private static JsonObject ProbeDetailsPanel(TrayApplicationContext context, JsonObject args)
    {
        bool save = args.TryGetPropertyValue("saveScreenshots", out JsonNode? n) && n?.GetValue<bool>() == true;
        var now = new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
        var sections = new List<DetailsForm.ProviderSection>
        {
            new("claude", "Claude Code", Color.FromArgb(217, 119, 87), new[]
            {
                new DetailsForm.WindowItem("Session", false, new UsageMetric(42, now.AddHours(2).AddMinutes(15), 300)),
                new DetailsForm.WindowItem("Weekly", true, new UsageMetric(24, now.AddDays(3).AddHours(6), 10080)),
            }, null),
            new("codex", "Codex", Color.FromArgb(64, 140, 255), new[]
            {
                new DetailsForm.WindowItem("Session", false, new UsageMetric(78, now.AddHours(3).AddMinutes(40), 300)),
                new DetailsForm.WindowItem("Weekly", true, new UsageMetric(35, now.AddDays(4).AddHours(12), 10080)),
            }, null),
            new("cursor", "Cursor", Color.FromArgb(139, 139, 139), new[]
            {
                new DetailsForm.WindowItem("Cursor Models", true, new UsageMetric(18, now.AddDays(19), 43200)),
                new DetailsForm.WindowItem("Other Models", true, new UsageMetric(62, now.AddDays(19), 43200)),
            }, null),
            new("antigravity", "Antigravity", Color.FromArgb(46, 204, 118), new[]
            {
                new DetailsForm.WindowItem("Gemini · 5h", false, new UsageMetric(20, now.AddHours(3), 300)),
                new DetailsForm.WindowItem("Gemini · Weekly", true, new UsageMetric(37.5, now.AddDays(3).AddHours(4), 10080)),
                new DetailsForm.WindowItem("Claude & GPT · 5h", false, new UsageMetric(55, now.AddHours(1).AddMinutes(30), 300)),
            }, null),
            new("grok", "Grok", Color.FromArgb(160, 120, 255), Array.Empty<DetailsForm.WindowItem>(), "Token invalid (401). Please re-login with 'grok login'."),
        };

        using var form = new DetailsForm();
        _ = form.Handle;
        form.UpdateSections(sections);

        int width;
        int height;
        string? darkPath = null;
        string? lightPath = null;
        string originalTheme = context.CurrentThemeSetting;

        try
        {
            SystemTheme.Apply("dark");
            form.NotifyThemeChanged();
            using Bitmap darkBmp = form.RenderToBitmap(now);
            width = darkBmp.Width;
            height = darkBmp.Height;
            if (save)
            {
                darkPath = Path.Combine(Path.GetTempPath(), "JeekDetailsPanelProbe_dark.png");
                darkBmp.Save(darkPath, System.Drawing.Imaging.ImageFormat.Png);
            }

            SystemTheme.Apply("light");
            form.NotifyThemeChanged();
            using Bitmap lightBmp = form.RenderToBitmap(now);
            if (save)
            {
                lightPath = Path.Combine(Path.GetTempPath(), "JeekDetailsPanelProbe_light.png");
                lightBmp.Save(lightPath, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        finally
        {
            SystemTheme.Apply(originalTheme);
        }

        static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var providerAccents = new JsonObject();
        foreach (DetailsForm.ProviderSection sec in sections)
        {
            providerAccents[sec.ProviderId] = new JsonObject
            {
                ["dark"] = ToHex(DetailsForm.ResolveProviderAccent(sec.ProviderId, sec.AccentColor, dark: true)),
                ["light"] = ToHex(DetailsForm.ResolveProviderAccent(sec.ProviderId, sec.AccentColor, dark: false)),
            };
        }

        SettingsForm.SettingsSnapshot settingsSnap = context.BuildSettingsSnapshot();
        var providerSlotColors = new JsonObject();
        foreach (SettingsForm.ProviderRowConfig row in settingsSnap.Providers)
        {
            var slotObj = new JsonObject();
            foreach (SettingsForm.IconOption opt in row.Icons)
                slotObj[opt.Id] = ToHex(opt.FrameColor);
            providerSlotColors[row.ProviderId] = slotObj;
        }

        bool ok = width > 300 && height > 400 && form.CurrentSections.Count == 5;
        var data = new JsonObject
        {
            ["ok"] = ok,
            ["sectionCount"] = form.CurrentSections.Count,
            ["width"] = width,
            ["height"] = height,
            ["darkScreenshot"] = darkPath,
            ["lightScreenshot"] = lightPath,
            ["providerAccents"] = providerAccents,
            ["providerSlotColors"] = providerSlotColors,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !ok,
        };
    }

    private static JsonObject ProbeSettingsDialog(TrayApplicationContext context, JsonObject args)
    {
        bool save = args.TryGetPropertyValue("saveScreenshots", out JsonNode? n) && n?.GetValue<bool>() == true;

        // 1. Verify legacy IconMode migration, aggregate Antigravity/Grok migration, and explicit empty-array preservation.
        AppSettings migratedSingle = AppSettings.FromRoamingJsonForProbe("{\"IconMode\":\"Single\"}");
        bool singleOk = migratedSingle.ClaudeIcons.SequenceEqual(new[] { "5h" })
            && migratedSingle.CodexIcons.SequenceEqual(new[] { "5h" })
            && migratedSingle.CursorIcons.SequenceEqual(new[] { "api" })
            && migratedSingle.AntigravityIcons.SequenceEqual(new[] { "gemini_5h" })
            && migratedSingle.GrokIcons.SequenceEqual(new[] { "7d" });

        AppSettings migratedNone = AppSettings.FromRoamingJsonForProbe("{\"IconMode\":\"None\"}");
        bool noneOk = ProviderIconIds.AllProviders.All(p => migratedNone.GetProviderIcons(p).Count == 0);

        AppSettings explicitEmpty = AppSettings.FromRoamingJsonForProbe(
            "{\"IconMode\":\"Double\",\"ClaudeIcons\":[],\"CursorIcons\":[\"auto\"],\"AntigravityIcons\":[\"5h\",\"7d\"],\"GrokIcons\":[\"7d\",\"mo\"],\"ProviderOrder\":[\"grok\",\"antigravity\",\"grok\",\"unknown\"]}");
        bool explicitOk = explicitEmpty.ClaudeIcons.Count == 0
            && explicitEmpty.CursorIcons.SequenceEqual(new[] { "auto" })
            && explicitEmpty.CodexIcons.SequenceEqual(new[] { "5h", "7d" })
            && explicitEmpty.AntigravityIcons.SequenceEqual(new[] { "gemini_5h", "gemini_7d", "claude_gpt_5h", "claude_gpt_7d" })
            && explicitEmpty.GrokIcons.SequenceEqual(new[] { "7d" })
            && explicitEmpty.ProviderOrder.SequenceEqual(new[] { "grok", "antigravity", "claude", "codex", "cursor" });

        // 2. Render isolated SettingsForm offscreen in dark and light themes across all pages and verify controls/validation.
        SettingsForm.SettingsSnapshot snapshot = context.BuildSettingsSnapshot();
        int width;
        int height;
        var screenshots = new JsonObject();
        string originalTheme = context.CurrentThemeSetting;

        static SettingsForm CreateOffscreenForm(SettingsForm.SettingsSnapshot snapshot)
        {
            var form = new SettingsForm(snapshot, _ => { })
            {
                StartPosition = FormStartPosition.Manual,
                ShowInTaskbar = false,
                Location = new Point(-32000, -32000),
            };
            form.Show();
            form.PerformLayout();
            return form;
        }

        void SavePages(SettingsForm form, string themeName)
        {
            if (!save)
                return;
            foreach (string page in new[] { SettingsForm.GeneralPageId, SettingsForm.ProvidersPageId, SettingsForm.NetworkPageId })
            {
                form.SelectPage(page);
                using Bitmap bmp = form.RenderToBitmap();
                string path = Path.Combine(Path.GetTempPath(), $"JeekSettingsProbe_{themeName}_{page}.png");
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                screenshots[$"{themeName}_{page}"] = path;
            }
            form.SelectPage(SettingsForm.GeneralPageId);
        }

        bool controlsOk = false;
        bool iconChipsOk = false;
        bool interactionOk = false;
        bool validationOk = false;
        double switchProvidersMs = -1;
        try
        {
            SystemTheme.Apply("dark");
            using (SettingsForm darkForm = CreateOffscreenForm(snapshot))
            {
                using Bitmap darkBmp = darkForm.RenderToBitmap();
                width = darkBmp.Width;
                height = darkBmp.Height;
                Application.DoEvents(); // let OnShown's BeginInvoke warm inactive handles
                var sw = System.Diagnostics.Stopwatch.StartNew();
                darkForm.SelectPage(SettingsForm.ProvidersPageId);
                sw.Stop();
                switchProvidersMs = sw.Elapsed.TotalMilliseconds;
                darkForm.SelectPage(SettingsForm.GeneralPageId);
                SavePages(darkForm, "dark");

                var navGeneral = FindNamedChild(darkForm, "Nav_general") as Control;
                var navProviders = FindNamedChild(darkForm, "Nav_providers") as Control;
                var navNetwork = FindNamedChild(darkForm, "Nav_network") as Control;
                var runAtStartup = FindNamedChild(darkForm, "RunAtStartup") as CheckBox;
                var enableNotifications = FindNamedChild(darkForm, "EnableNotifications") as CheckBox;
                var showTaskbarWidget = FindNamedChild(darkForm, "ShowTaskbarWidget") as CheckBox;
                var autoUpdate = FindNamedChild(darkForm, "AutoUpdate") as CheckBox;
                var disableMirror = FindNamedChild(darkForm, "DisableMirrorDownload") as CheckBox;
                var pollInterval = FindNamedChild(darkForm, "PollInterval") as ComboBox;
                var themeCombo = FindNamedChild(darkForm, "Theme") as ComboBox;
                var languageCombo = FindNamedChild(darkForm, "Language") as ComboBox;

                var enableClaude = FindNamedChild(darkForm, "Enable_claude") as CheckBox;
                var moveUpFirst = FindNamedChild(darkForm, $"MoveUp_{snapshot.Providers[0].ProviderId}") as Control;
                var moveDownFirst = FindNamedChild(darkForm, $"MoveDown_{snapshot.Providers[0].ProviderId}") as Control;
                var moveUpLast = FindNamedChild(darkForm, $"MoveUp_{snapshot.Providers[^1].ProviderId}") as Control;
                var moveDownLast = FindNamedChild(darkForm, $"MoveDown_{snapshot.Providers[^1].ProviderId}") as Control;
                var claudePrimary = FindNamedChild(darkForm, "Icon_claude_5h") as CheckBox;
                var claudeSecondary = FindNamedChild(darkForm, "Icon_claude_7d") as CheckBox;
                var agyGemini5h = FindNamedChild(darkForm, "Icon_antigravity_gemini_5h") as CheckBox;
                var agyGemini7d = FindNamedChild(darkForm, "Icon_antigravity_gemini_7d") as CheckBox;
                var agyThird5h = FindNamedChild(darkForm, "Icon_antigravity_claude_gpt_5h") as CheckBox;
                var agyThird7d = FindNamedChild(darkForm, "Icon_antigravity_claude_gpt_7d") as CheckBox;
                var grok7d = FindNamedChild(darkForm, "Icon_grok_7d") as CheckBox;
                var grokMo = FindNamedChild(darkForm, "Icon_grok_mo");
                var hideAll = FindNamedChild(darkForm, "HideAllIcons") as Button;
                var showAll = FindNamedChild(darkForm, "ShowAllIcons") as Button;

                var proxyMode = FindNamedChild(darkForm, "ProxyMode") as ComboBox;
                var proxyProtocol = FindNamedChild(darkForm, "ProxyProtocol") as ComboBox;
                var proxyHost = FindNamedChild(darkForm, "ProxyHost") as TextBox;
                var proxyPort = FindNamedChild(darkForm, "ProxyPort") as NumericUpDown;
                var storageMode = FindNamedChild(darkForm, "StorageMode") as ComboBox;
                var customStorageRoot = FindNamedChild(darkForm, "CustomStorageRoot") as TextBox;
                var browseStorage = FindNamedChild(darkForm, "BrowseStorageFolder") as Button;
                var storageConfigPath = FindNamedChild(darkForm, "StorageConfigPath") as Label;

                var providersPage = FindNamedChild(darkForm, "Page_providers") as Control;
                darkForm.SelectPage(SettingsForm.ProvidersPageId);
                darkForm.PerformLayout();
                var allIconChips = new List<SettingsForm.IconToggleChip>();
                bool allIconsAreChips = true;
                foreach (SettingsForm.ProviderRowConfig row in snapshot.Providers)
                {
                    foreach (SettingsForm.IconOption opt in row.Icons)
                    {
                        if (FindNamedChild(darkForm, $"Icon_{row.ProviderId}_{opt.Id}") is SettingsForm.IconToggleChip chip)
                            allIconChips.Add(chip);
                        else
                            allIconsAreChips = false;
                    }
                }
                bool chipsFitInsidePage = providersPage is not null
                    && allIconChips.All(c =>
                    {
                        Point inPage = providersPage.PointToClient(c.PointToScreen(new Point(c.Width, c.Height)));
                        Size minPref = c.MeasurePreferredSize(c.Font, c.DeviceDpi);
                        return inPage.X <= providersPage.ClientSize.Width
                            && inPage.Y <= providersPage.ClientSize.Height
                            && c.Width >= minPref.Width
                            && c.Height >= minPref.Height;
                    });
                iconChipsOk = allIconsAreChips
                    && allIconChips.Count > 0
                    && chipsFitInsidePage
                    && allIconChips.All(c => c.FrameColor != Color.Empty
                        && c.Width == allIconChips[0].Width
                        && c.Height == allIconChips[0].Height
                        && c.Width >= 100
                        && c.Height >= 22);
                darkForm.SelectPage(SettingsForm.GeneralPageId);

                controlsOk = navGeneral is not null
                    && navProviders is not null
                    && navNetwork is not null
                    && runAtStartup is not null
                    && enableNotifications is not null
                    && showTaskbarWidget is not null
                    && autoUpdate is not null
                    && disableMirror is not null
                    && pollInterval is not null
                    && themeCombo is not null
                    && languageCombo is not null
                    && enableClaude is not null
                    && moveUpFirst is not null
                    && moveDownFirst is not null
                    && moveUpLast is not null
                    && moveDownLast is not null
                    && claudePrimary is not null
                    && claudeSecondary is not null
                    && agyGemini5h is not null
                    && agyGemini7d is not null
                    && agyThird5h is not null
                    && agyThird7d is not null
                    && grok7d is not null
                    && grokMo is null
                    && hideAll is not null
                    && showAll is not null
                    && proxyMode is not null
                    && proxyProtocol is not null
                    && proxyHost is not null
                    && proxyPort is not null
                    && storageMode is not null
                    && customStorageRoot is not null
                    && browseStorage is not null
                    && storageConfigPath is not null;

                if (navGeneral is not null
                    && navProviders is not null
                    && navNetwork is not null
                    && disableMirror is not null
                    && pollInterval is not null
                    && themeCombo is not null
                    && languageCombo is not null
                    && enableClaude is not null
                    && moveUpFirst is not null
                    && moveDownFirst is not null
                    && moveUpLast is not null
                    && moveDownLast is not null
                    && claudePrimary is not null
                    && claudeSecondary is not null
                    && hideAll is not null
                    && showAll is not null
                    && proxyMode is not null
                    && proxyProtocol is not null
                    && proxyHost is not null
                    && proxyPort is not null
                    && storageMode is not null
                    && customStorageRoot is not null
                    && browseStorage is not null)
                {
                    // General page controls
                    darkForm.SelectPage(SettingsForm.GeneralPageId);
                    bool navToGeneral = darkForm.ActivePage == SettingsForm.GeneralPageId;
                    disableMirror.Checked = !snapshot.DisableMirrorDownload;
                    pollInterval.SelectedIndex = 0; // 1 min
                    themeCombo.SelectedIndex = 2;   // dark
                    languageCombo.SelectedIndex = 2; // en

                    // Providers page controls (must be visible for Button.PerformClick)
                    darkForm.SelectPage(SettingsForm.ProvidersPageId);
                    bool navToProviders = darkForm.ActivePage == SettingsForm.ProvidersPageId;
                    enableClaude.Checked = false;
                    bool disabledWhenOff = !claudePrimary.Enabled && !claudeSecondary.Enabled;
                    enableClaude.Checked = true;
                    bool enabledWhenOn = claudePrimary.Enabled && claudeSecondary.Enabled;
                    hideAll.PerformClick();
                    bool cleared = !claudePrimary.Checked && !claudeSecondary.Checked;
                    showAll.PerformClick();
                    bool restoredAll = claudePrimary.Checked && claudeSecondary.Checked;
                    claudePrimary.Checked = false;

                    // Reorder providers: verify boundary disabled states and swap first two rows
                    bool boundaryStatesOk = !moveUpFirst.Enabled && moveDownFirst.Enabled
                        && moveUpLast.Enabled && !moveDownLast.Enabled;
                    string firstBefore = snapshot.Providers[0].ProviderId;
                    string secondBefore = snapshot.Providers[1].ProviderId;
                    moveDownFirst.GetType().GetMethod("PerformClick")!.Invoke(moveDownFirst, null);
                    bool swappedEnabled = moveUpFirst.Enabled;

                    // Network & storage page controls
                    darkForm.SelectPage(SettingsForm.NetworkPageId);
                    bool navToNetwork = darkForm.ActivePage == SettingsForm.NetworkPageId;
                    proxyMode.SelectedIndex = 0; // Direct
                    bool proxyDisabledOnDirect = !proxyProtocol.Enabled && !proxyHost.Enabled && !proxyPort.Enabled;
                    proxyMode.SelectedIndex = 2; // Custom
                    bool proxyEnabledOnCustom = proxyProtocol.Enabled && proxyHost.Enabled && proxyPort.Enabled;
                    proxyProtocol.SelectedItem = "http";
                    proxyHost.Text = "127.0.0.1";
                    proxyPort.Value = 10808;

                    storageMode.SelectedIndex = 0; // AppData
                    bool storageDisabledOnAppData = !customStorageRoot.Enabled && !browseStorage.Enabled;
                    storageMode.SelectedIndex = 2; // Custom
                    bool storageEnabledOnCustom = customStorageRoot.Enabled && browseStorage.Enabled;
                    customStorageRoot.Text = @"C:\Temp\CustomRoot";

                    SettingsForm.SettingsDialogResult captured = darkForm.CaptureResult();
                    bool capturedOrder = captured.Providers[0].ProviderId == secondBefore
                        && captured.Providers[1].ProviderId == firstBefore;
                    bool capturedOnlySecondary = captured.Providers.First(r => r.ProviderId == "claude")
                        .SelectedIcons.SequenceEqual(new[] { "7d" });
                    bool capturedGeneral = captured.DisableMirrorDownload == !snapshot.DisableMirrorDownload
                        && captured.PollMinutes == snapshot.AllowedPollMinutes[0]
                        && captured.Theme == "dark"
                        && captured.Language == "en";
                    bool capturedNetwork = captured.ProxyMode == ProxyMode.Custom
                        && captured.ProxyProtocol == "http"
                        && captured.ProxyHost == "127.0.0.1"
                        && captured.ProxyPort == 10808
                        && captured.StorageMode == SettingsStorageMode.Custom
                        && captured.CustomStorageRoot == @"C:\Temp\CustomRoot";

                    interactionOk = navToProviders && navToNetwork && navToGeneral
                        && disabledWhenOff && enabledWhenOn && cleared && restoredAll
                        && boundaryStatesOk && swappedEnabled && capturedOrder
                        && proxyDisabledOnDirect && proxyEnabledOnCustom
                        && storageDisabledOnAppData && storageEnabledOnCustom
                        && capturedOnlySecondary && capturedGeneral && capturedNetwork;

                    // Validation checks
                    bool validNow = darkForm.ValidateInput() is null;
                    proxyHost.Text = "   ";
                    bool rejectsBlankProxy = darkForm.ValidateInput() is not null;
                    proxyHost.Text = "127.0.0.1";
                    customStorageRoot.Text = "";
                    bool rejectsBlankStorage = darkForm.ValidateInput() is not null;
                    customStorageRoot.Text = @"C:\Temp\CustomRoot";
                    validationOk = validNow && rejectsBlankProxy && rejectsBlankStorage;
                }
            }

            SystemTheme.Apply("light");
            using (SettingsForm lightForm = CreateOffscreenForm(snapshot))
            {
                SavePages(lightForm, "light");
            }
        }
        finally
        {
            SystemTheme.Apply(originalTheme);
        }

        bool ok = singleOk && noneOk && explicitOk && controlsOk && iconChipsOk && interactionOk && validationOk && width > 500 && height > 300;
        var data = new JsonObject
        {
            ["ok"] = ok,
            ["singleMigrationOk"] = singleOk,
            ["noneMigrationOk"] = noneOk,
            ["explicitEmptyOk"] = explicitOk,
            ["controlsOk"] = controlsOk,
            ["iconChipsOk"] = iconChipsOk,
            ["interactionOk"] = interactionOk,
            ["validationOk"] = validationOk,
            ["switchProvidersMs"] = Math.Round(switchProvidersMs, 2),
            ["width"] = width,
            ["height"] = height,
            ["screenshots"] = screenshots,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !ok,
        };
    }

    private static JsonObject ProbeWindowActivation(TrayApplicationContext context)
    {
        // 1. Pure multi-monitor centering & clamping checks (including negative coordinates).
        var leftWork = new Rectangle(-3680, 0, 1760, 1080);
        var primaryWork = new Rectangle(160, 0, 1760, 1080);
        var dialogSize = new Size(720, 480);

        Point leftPos = WindowActivation.ComputeCenteredLocation(leftWork, dialogSize);
        bool leftCenteredOk = leftPos == new Point(-3680 + (1760 - 720) / 2, (1080 - 480) / 2);

        Point clampedOversized = WindowActivation.ComputeCenteredLocation(new Rectangle(100, 50, 400, 300), new Size(600, 500));
        bool oversizedClampOk = clampedOversized == new Point(100, 50);

        bool repositionSameScreenOk = !WindowActivation.NeedsRepositionToScreen(new Rectangle(200, 100, 720, 480), primaryWork);
        bool repositionOtherScreenOk = WindowActivation.NeedsRepositionToScreen(new Rectangle(678, 301, 720, 480), leftWork);
        bool repositionOffscreenOk = WindowActivation.NeedsRepositionToScreen(new Rectangle(-32000, -32000, 720, 480), primaryWork);
        bool geometryOk = leftCenteredOk && oversizedClampOk && repositionSameScreenOk && repositionOtherScreenOk && repositionOffscreenOk;

        // 2. Live SettingsForm open on target screen + minimized/off-screen recovery on re-open.
        bool wasAlreadyOpen = context.ActiveSettingsForm is { IsDisposed: false };
        Screen[] screens = Screen.AllScreens;
        Screen firstTarget = screens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen ?? screens[0];
        Screen secondTarget = Screen.PrimaryScreen ?? screens[0];

        Point firstAnchor = new(
            firstTarget.WorkingArea.Left + firstTarget.WorkingArea.Width / 2,
            firstTarget.WorkingArea.Top + firstTarget.WorkingArea.Height / 2);
        Point secondAnchor = new(
            secondTarget.WorkingArea.Left + secondTarget.WorkingArea.Width / 2,
            secondTarget.WorkingArea.Top + secondTarget.WorkingArea.Height / 2);

        bool firstOpenVisible = false;
        bool firstOnTargetScreen = false;
        bool firstNotOccluded = false;
        bool firstForeground = false;
        string firstBounds = string.Empty;

        bool reopenRestored = false;
        bool reopenOnSecondScreen = false;
        bool reopenNotOccluded = false;
        bool reopenForeground = false;
        string reopenBounds = string.Empty;

        try
        {
            if (wasAlreadyOpen)
                context.ActiveSettingsForm!.Close();

            context.ShowSettingsAt(firstAnchor);
            Application.DoEvents();

            SettingsForm? form = context.ActiveSettingsForm;
            if (form is { IsDisposed: false })
            {
                IntPtr hwnd = form.Handle;
                firstOpenVisible = form.Visible && WindowActivation.IsVisibleAndRestored(hwnd);
                firstOnTargetScreen = !WindowActivation.NeedsRepositionToScreen(form.Bounds, firstTarget.WorkingArea);
                firstNotOccluded = !WindowActivation.IsOccludedByNormalWindow(hwnd);
                firstForeground = WindowActivation.IsForeground(hwnd);
                firstBounds = form.Bounds.ToString();

                // Simulate a user losing the window (stranded off-screen and minimized),
                // then selecting Settings again from the tray menu on another monitor.
                form.Location = new Point(-32000, -32000);
                form.WindowState = FormWindowState.Minimized;
                Application.DoEvents();

                context.ShowSettingsAt(secondAnchor);
                Application.DoEvents();

                hwnd = form.Handle;
                reopenRestored = form.Visible && form.WindowState == FormWindowState.Normal && WindowActivation.IsVisibleAndRestored(hwnd);
                reopenOnSecondScreen = !WindowActivation.NeedsRepositionToScreen(form.Bounds, secondTarget.WorkingArea);
                reopenNotOccluded = !WindowActivation.IsOccludedByNormalWindow(hwnd);
                reopenForeground = WindowActivation.IsForeground(hwnd);
                reopenBounds = form.Bounds.ToString();
            }
        }
        finally
        {
            if (!wasAlreadyOpen && context.ActiveSettingsForm is { IsDisposed: false } active)
                active.Close();
        }

        bool liveOk = firstOpenVisible && firstOnTargetScreen && firstNotOccluded
            && reopenRestored && reopenOnSecondScreen && reopenNotOccluded;
        bool ok = geometryOk && liveOk;

        var data = new JsonObject
        {
            ["ok"] = ok,
            ["screenCount"] = screens.Length,
            ["geometryOk"] = geometryOk,
            ["firstTargetScreen"] = firstTarget.DeviceName,
            ["firstOpenVisible"] = firstOpenVisible,
            ["firstOnTargetScreen"] = firstOnTargetScreen,
            ["firstNotOccluded"] = firstNotOccluded,
            ["firstForeground"] = firstForeground,
            ["firstBounds"] = firstBounds,
            ["secondTargetScreen"] = secondTarget.DeviceName,
            ["reopenRestored"] = reopenRestored,
            ["reopenOnSecondScreen"] = reopenOnSecondScreen,
            ["reopenNotOccluded"] = reopenNotOccluded,
            ["reopenForeground"] = reopenForeground,
            ["reopenBounds"] = reopenBounds,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !ok,
        };
    }

    private static JsonObject ProbeStartupShortcut()
    {
        string root = Path.Combine(Path.GetTempPath(), "JeekStartupProbe-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "Startup.lnk");
        try
        {
            string executable = Environment.ProcessPath!;
            StartupRegistration.WriteShortcut(path, executable);
            bool matches = StartupRegistration.PointsToExecutable(path, executable);
            bool isolated = !StartupRegistration.PointsToExecutable(path, Path.Combine(root, "Other.exe"));
            File.Delete(path);
            bool removed = !StartupRegistration.PointsToExecutable(path, executable);
            var data = new JsonObject { ["matches"] = matches, ["pathIsolation"] = isolated, ["removed"] = removed };
            return new JsonObject { ["structuredContent"] = data,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
                ["isError"] = !(matches && isolated && removed) };
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static JsonObject ProbeAdapterInstallation()
    {
        string root = Path.Combine(Path.GetTempPath(), "JeekTokenPlanUsageProbe-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Path.Combine(root, "Source");
            string target = Path.Combine(root, "Target");
            Directory.CreateDirectory(source);
            string src = Path.Combine(source, McpAdapterInstaller.AdapterName);
            string dst = Path.Combine(target, McpAdapterInstaller.AdapterName);
            File.WriteAllText(src, "first");
            McpAdapterInstaller.Install(source, target);
            bool first = File.ReadAllText(dst) == "first";
            // Simulate an agent holding the old image open with rename sharing.
            using (var held = new FileStream(dst, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                File.WriteAllText(src, "replacement");
                McpAdapterInstaller.Install(source, target);
            }
            bool replaced = File.ReadAllText(dst) == "replacement";
            File.WriteAllText(dst + ".old.stale1", "old");
            File.WriteAllText(dst + ".old.stale2", "old");
            McpAdapterInstaller.Install(source, target);
            bool cleaned = !Directory.EnumerateFiles(target, "*.old.*").Any();
            bool timestamp = File.GetLastWriteTimeUtc(src) == File.GetLastWriteTimeUtc(dst);
            var data = new JsonObject { ["firstInstall"] = first, ["lockedReplacement"] = replaced,
                ["cleanupWithoutUpdate"] = cleaned, ["timestampPreserved"] = timestamp };
            return new JsonObject { ["structuredContent"] = data,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
                ["isError"] = !(first && replaced && cleaned && timestamp) };
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    // Exercise the deployed managed/native SQLite pair with synthetic data.
    // Never open a provider's database or read credentials for this probe.
    private static JsonObject ProbeDependencies()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE ItemTable (key TEXT PRIMARY KEY, value TEXT NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO ItemTable (key, value) VALUES ($key, $value)";
        command.Parameters.AddWithValue("$key", "debug-probe");
        command.Parameters.AddWithValue("$value", "SQLite 测试");
        command.ExecuteNonQuery();
        command.CommandText = "SELECT value FROM ItemTable WHERE key = $key";
        bool roundTrip = Equals(command.ExecuteScalar(), "SQLite 测试");
        command.Parameters.Clear();
        command.CommandText = "SELECT sqlite_version()";
        string? sqliteVersion = command.ExecuteScalar()?.ToString();
        Log.Info($"Dependency probe: SQLite {sqliteVersion}, roundTrip={roundTrip}");
        var data = new JsonObject
        {
            ["sqliteVersion"] = sqliteVersion,
            ["managedSqliteVersion"] = typeof(SqliteConnection).Assembly.GetName().Version?.ToString(),
            ["roundTrip"] = roundTrip,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = data.ToJsonString(),
            }),
            ["structuredContent"] = data,
            ["isError"] = !roundTrip,
        };
    }

    // Runs the same decision code as the tray, but never touches live state,
    // settings, credentials, or the shell notification API.
    private static JsonObject ProbeThresholdNotifications(JsonObject args)
    {
        var samples = args["samples"] as JsonArray
            ?? throw new ArgumentException("Missing samples array.");
        var state = new WindowThresholdState();
        var results = new JsonArray();
        foreach (JsonNode? sample in samples)
        {
            double utilization = sample?["utilization"]?.GetValue<double>()
                ?? throw new ArgumentException("Missing utilization.");
            DateTimeOffset? resetsAt = sample?["resetsAt"]?.GetValue<DateTimeOffset>();
            bool enabled = sample?["enabled"]?.GetValue<bool>() ?? true;
            bool shouldNotify = state.ShouldNotify(new UsageMetric(utilization, resetsAt), enabled);
            results.Add(new JsonObject
            {
                ["shouldNotify"] = shouldNotify,
                ["lastNotifiedThreshold"] = state.LastNotifiedThreshold,
                ["cycleReset"] = state.LastSeenReset?.ToString("O"),
            });
        }
        var data = new JsonObject { ["results"] = results };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = data.ToJsonString(),
            }),
            ["structuredContent"] = data,
        };
    }

    /// Tool work that touches UI state runs on the UI thread, with a timeout so
    /// a blocked message loop turns into a readable error instead of a hang.
    private static Task<object?> InvokeOnUiAsync(Func<object?> func)
    {
        SynchronizationContext? ui = _uiContext;
        if (ui is null)
            return Task.FromResult(func());

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }, null);
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    /// `#Name` path segments: depth-first search through WinForms child controls.
    private static object? FindNamedChild(object parent, string name)
    {
        if (parent is not Control control)
            return null;

        foreach (Control child in control.Controls)
        {
            if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                return child;
            object? found = FindNamedChild(child, name);
            if (found is not null)
                return found;
        }

        return null;
    }
}
