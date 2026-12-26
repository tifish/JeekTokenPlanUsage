using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JeekTools;
using JeekTools.Mcp;

namespace JeekTokenPlanUsage;

/// Unified AOT-safe MCP server over <see cref="McpHost"/> in JeekTools.
/// Active identically in both Debug and Release builds over JeekTokenPlanUsage.Mcp
/// (instance-scoped in Debug, bare pipe name in Release). Zero reflection / ObjectGraph.
internal static class AppMcpServer
{
    private const int MaxVisualNodes = 2000;

    private static McpHost? _host;
    private static TrayApplicationContext? _context;

    public static void Start(TrayApplicationContext context)
    {
        if (_host is not null)
            return;

        _context = context;
        var host = new McpHost(new McpHostOptions
        {
            ServerName = "jeek-token-plan-usage",
            ServerTitle = "JeekTokenPlanUsage",
            GetVersion = () => $"{AutoUpdate.LocalBuild}",
            Enabled = true,
            PipeName = AppInstance.McpPipeName,
            DefaultPort = 0,
            UiInvoker = func => Dispatcher.UIThread.InvokeAsync(func).GetTask().WaitAsync(TimeSpan.FromSeconds(15)),
            Describe = BuildDescribeText,
            ToolListProvider = AppMcpContract.BuildToolList,
        });

        host.AddTool("get_usage", args => BuildUsageToolResultAsync(args, refreshDefault: false));
        host.AddTool("refresh_usage", args => BuildUsageToolResultAsync(args, refreshDefault: true));
        host.AddTool("get_ui_state", _ => BuildUiStateToolResultAsync());
        host.AddTool("ui_action", BuildUiActionToolResultAsync);
        host.AddTool("visual_tree", VisualTreeAsync);
        host.AddTool("screenshot", ScreenshotAsync);
        host.AddTool("probe_update_manifest", _ => ProbeUpdateManifestAsync());
        host.AddTool("probe_cli_parsers", _ => Task.FromResult(ProbeCliParsers()));
        host.AddTool("probe_cli_isolation", _ => Task.FromResult(ProbeCliIsolation()));

        host.Start();
        _host = host;
        Log.Info($@"Unified MCP listening on \\.\pipe\{host.PipeName}");
    }

    public static void Stop()
    {
        _host?.Stop();
        _host = null;
        _context = null;
    }

    private static TrayApplicationContext Context =>
        _context ?? throw new InvalidOperationException("The app is shutting down.");

    private static string BuildDescribeText()
    {
        TrayApplicationContext ctx = Context;
        var sb = new StringBuilder();
        sb.AppendLine($"JeekTokenPlanUsage MCP server ({AutoUpdate.DisplayVersion}).");
        sb.AppendLine($@"Pipe: \\.\pipe\{AppInstance.McpPipeName}");
        sb.AppendLine($"ProcessId: {Environment.ProcessId}");
        sb.AppendLine($"ExecutablePath: {Environment.ProcessPath}");
        sb.AppendLine($"Theme: {ctx.CurrentThemeSetting} (isDark={SystemTheme.IsDarkTheme})");
        sb.AppendLine($"Log file: {Log.FilePath}");
        sb.AppendLine("Windows:");
        foreach (Window win in ctx.GetTrackedWindows())
        {
            sb.AppendLine($"- {win.GetType().Name} #{win.Name} \"{win.Title}\" Visible={win.IsVisible} ClientSize={win.ClientSize}");
        }
        return sb.ToString().TrimEnd();
    }

    private static async Task<JsonObject> BuildUsageToolResultAsync(JsonObject args, bool refreshDefault)
    {
        string? provider = ReadString(args, "provider");
        bool refresh = refreshDefault || (ReadBool(args, "refresh") ?? false);
        McpUsageState state = await ((IMcpUsageSource)Context).GetUsageAsync(provider, refresh, CancellationToken.None);
        return StructuredResult(FormatUsageText(state), state, McpJsonContext.Default.McpUsageState);
    }

    private static async Task<JsonObject> BuildUiStateToolResultAsync()
    {
        McpUiState state = await ((IMcpUsageSource)Context).GetUiStateAsync(CancellationToken.None);
        return StructuredResult(FormatUiStateText(state), state, McpJsonContext.Default.McpUiState);
    }

    private static async Task<JsonObject> BuildUiActionToolResultAsync(JsonObject args)
    {
        var request = new McpUiActionRequest(
            Action: ReadString(args, "action") ?? throw new ArgumentException("Missing action."),
            Provider: ReadString(args, "provider"),
            Paused: ReadBool(args, "paused"),
            Enabled: ReadBool(args, "enabled"),
            Visible: ReadBool(args, "visible"),
            Mode: ReadString(args, "mode"),
            Icons: ReadStringList(args, "icons"),
            Providers: ReadStringList(args, "providers"),
            Minutes: ReadInt(args, "minutes"),
            Language: ReadString(args, "language"),
            Offset: ReadInt(args, "offset"),
            Protocol: ReadString(args, "protocol"),
            Host: ReadString(args, "host"),
            Port: ReadInt(args, "port"),
            CustomRoot: ReadString(args, "customRoot"),
            AllowUpdateLaunch: ReadBool(args, "allowUpdateLaunch"));

        McpUiActionResult result = await ((IMcpUsageSource)Context).InvokeUiActionAsync(request, CancellationToken.None);
        JsonObject response = StructuredResult(FormatUiActionText(result), result, McpJsonContext.Default.McpUiActionResult);
        if (!result.Succeeded)
            response["isError"] = true;
        return response;
    }

    private static async Task<JsonObject> VisualTreeAsync(JsonObject args)
    {
        string target = ReadString(args, "window") ?? "active";
        int maxDepth = Math.Max(1, ReadInt(args, "max_depth") ?? 12);

        string text = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Window window = ResolveTargetWindow(target);
            var sb = new StringBuilder();
            int count = 0;
            AppendVisual(sb, window, 0, maxDepth, ref count);
            if (count >= MaxVisualNodes)
                sb.AppendLine($"… truncated at {MaxVisualNodes} nodes.");
            return sb.ToString();
        });

        return McpHost.ToolText(text);
    }

    private static async Task<JsonObject> ScreenshotAsync(JsonObject args)
    {
        string target = ReadString(args, "window") ?? "active";
        string? savePath = ReadString(args, "save_path");

        var (bytes, pixelSize, windowName) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Window window = ResolveTargetWindow(target);
            if (!window.IsVisible)
                throw new InvalidOperationException($"Window '{window.GetType().Name}' is not visible.");

            double scaling = window.RenderScaling;
            int w = Math.Max(1, (int)Math.Ceiling(window.ClientSize.Width * scaling));
            int h = Math.Max(1, (int)Math.Ceiling(window.ClientSize.Height * scaling));
            var size = new PixelSize(w, h);

            using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            bitmap.Render(window);
            using var stream = new MemoryStream();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return (stream.ToArray(), size, window.GetType().Name);
        });

        if (!string.IsNullOrWhiteSpace(savePath))
        {
            string? dir = Path.GetDirectoryName(savePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(savePath, bytes);
        }

        string caption = $"{windowName} screenshot, {pixelSize.Width}x{pixelSize.Height}px"
            + (string.IsNullOrWhiteSpace(savePath) ? "." : $", saved to {savePath}.");

        return new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = caption },
                new JsonObject
                {
                    ["type"] = "image",
                    ["data"] = Convert.ToBase64String(bytes),
                    ["mimeType"] = "image/png",
                }),
        };
    }

    private static Window ResolveTargetWindow(string target)
    {
        TrayApplicationContext ctx = Context;
        return target.Trim().ToLowerInvariant() switch
        {
            "details" => ctx.DetailsWindow ?? throw new InvalidOperationException("DetailsWindow is not open."),
            "settings" => ctx.ActiveSettingsWindow ?? throw new InvalidOperationException("SettingsWindow is not open."),
            "about" => ctx.ActiveAboutWindow ?? throw new InvalidOperationException("AboutWindow is not open."),
            "confirmation" => ctx.ActiveConfirmationWindow ?? throw new InvalidOperationException("ConfirmationWindow is not open."),
            "active" or "" => ctx.GetTrackedWindows().FirstOrDefault(static w => w.IsVisible)
                ?? throw new InvalidOperationException("No visible window. Call ui_action with show_details, show_settings, or show_about first."),
            _ => throw new ArgumentException($"Unknown window '{target}'. Use 'details', 'settings', 'about', 'confirmation', or 'active'."),
        };
    }

    private static void AppendVisual(StringBuilder sb, Visual visual, int depth, int maxDepth, ref int count)
    {
        if (count >= MaxVisualNodes)
            return;
        count++;

        sb.Append(' ', depth * 2).Append(visual.GetType().Name);
        if (visual is StyledElement styled && !string.IsNullOrEmpty(styled.Name))
            sb.Append(" #").Append(styled.Name);

        Rect bounds = visual.Bounds;
        sb.Append($" [{bounds.X:0},{bounds.Y:0} {bounds.Width:0}x{bounds.Height:0}]");
        if (!visual.IsVisible)
            sb.Append(" HIDDEN");

        switch (visual)
        {
            case TextBlock { Text.Length: > 0 } tb:
                sb.Append($" Text=\"{McpHost.Truncate(tb.Text, 80)}\"");
                break;
            case TextBox { Text.Length: > 0 } box:
                sb.Append($" Text=\"{McpHost.Truncate(box.Text, 80)}\"");
                break;
        }

        sb.AppendLine();

        if (depth >= maxDepth)
        {
            if (visual.GetVisualChildren().Any())
                sb.Append(' ', (depth + 1) * 2).AppendLine("…");
            return;
        }

        foreach (Visual child in visual.GetVisualChildren())
            AppendVisual(sb, child, depth + 1, maxDepth, ref count);
    }

    private static async Task<JsonObject> ProbeUpdateManifestAsync()
    {
        var data = new JsonObject();
        try
        {
            var (manifest, source) = await AutoUpdate.ProbeManifestAsync().ConfigureAwait(false);
            data["source"] = source.Name;
            data["version"] = manifest.Version;
        }
        catch (HttpRequestException ex)
        {
            data["error"] = ex.Message;
        }
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = data.ContainsKey("error"),
        };
    }

    private static JsonObject ProbeCliParsers()
    {
        var now = new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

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
        bool agyOk = agyJsonSnap.Error is null
            && agyJsonSnap.Windows?.Count == 4
            && agyJsonSnap.FiveHour is { Utilization: 50.0, WindowDurationMinutes: 300 }
            && agyJsonSnap.Weekly is { Utilization: 25.0, WindowDurationMinutes: 10080 };

        const string grokUsageJson = """
        {
          "status": "ok",
          "plan": "Ultra",
          "period": "weekly",
          "usedPercent": 18.5,
          "resetsAt": "2026-12-11T07:25:49Z"
        }
        """;
        UsageSnapshot grokSnap = GrokUsageProvider.ParseUsageJsonResponse(grokUsageJson);
        bool grokOk = grokSnap.Error is null
            && grokSnap.FiveHour is { Utilization: 18.5, WindowDurationMinutes: 10080 }
            && grokSnap.Windows?.Count == 1;

        var aheadMetric = new UsageMetric(80, now.AddHours(4), 300);
        var onMetric = new UsageMetric(50, now.AddMinutes(150), 300);
        var underMetric = new UsageMetric(15, now.AddHours(1), 300);
        (string badge20Text, bool badge20Warn) = IconRenderer.FormatRemainingBadge(UsageFormatting.RemainingPercentExact(80), isError: false);
        bool paceOk = UsageFormatting.RemainingPercent(42) == 58
            && UsageFormatting.PaceRemainingPercent(aheadMetric, now) == 80
            && UsageFormatting.PaceOf(aheadMetric, now) == LimitPace.Ahead
            && UsageFormatting.PaceOf(onMetric, now) == LimitPace.On
            && UsageFormatting.PaceOf(underMetric, now) == LimitPace.Under
            && badge20Text == "20" && badge20Warn;

        bool allOk = claudeOk && codexOk && agyOk && grokOk && paceOk;
        var data = new JsonObject
        {
            ["claudeOk"] = claudeOk,
            ["codexOk"] = codexOk,
            ["antigravityOk"] = agyOk,
            ["grokOk"] = grokOk,
            ["paceOk"] = paceOk,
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

        bool fullscreenClassifyOk = UserActivity.IsFullscreenNotificationState(2)
            && UserActivity.IsFullscreenNotificationState(3)
            && !UserActivity.IsFullscreenNotificationState(1);

        bool allOk = neutralDirOk && emptyMcpOk && fullscreenClassifyOk;
        var data = new JsonObject
        {
            ["neutralDir"] = neutralDir,
            ["neutralDirOk"] = neutralDirOk,
            ["emptyMcpOk"] = emptyMcpOk,
            ["fullscreenClassifyOk"] = fullscreenClassifyOk,
            ["liveAwayReason"] = UserActivity.GetAwayReason(TimeSpan.FromMinutes(5)).ToString(),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }),
            ["structuredContent"] = data,
            ["isError"] = !allOk,
        };
    }

    private static JsonObject StructuredResult<T>(string text, T structured, JsonTypeInfo<T> typeInfo) => new()
    {
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = text,
        }),
        ["structuredContent"] = JsonSerializer.SerializeToNode(structured, typeInfo)!,
    };

    private static string FormatUsageText(McpUsageState state)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"generatedAt: {state.GeneratedAt:O}");
        sb.AppendLine($"paused: {state.Paused.ToString().ToLowerInvariant()}");
        foreach (McpProviderState provider in state.Providers)
        {
            string status = provider.Error is null ? "ok" : $"error: {provider.Error}";
            sb.AppendLine($"{provider.Name} ({provider.Id}, enabled={provider.Enabled.ToString().ToLowerInvariant()}): {status}");
            foreach (McpUsageWindow window in provider.Windows)
            {
                string usage = window.Utilization is null ? "n/a" : $"{window.Utilization:0.#}%";
                string reset = window.ResetsAt is null ? "n/a" : window.ResetsAt.Value.ToString("O");
                sb.AppendLine($"  - {window.Label}: {usage}, resetsAt={reset}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static string FormatUiStateText(McpUiState state)
    {
        McpUiSettings s = state.Settings;
        string providerIconsText = string.Join(
            ", ",
            s.ProviderIcons.Select(kv => $"{kv.Key}=[{string.Join(",", kv.Value)}]"));
        return string.Join(Environment.NewLine, new[]
        {
            $"generatedAt: {state.GeneratedAt:O}",
            $"paused: {s.Paused.ToString().ToLowerInvariant()}",
            $"detailsVisible: {state.DetailsVisible.ToString().ToLowerInvariant()}",
            $"settingsVisible: {state.SettingsVisible.ToString().ToLowerInvariant()}",
            $"providers: claude={s.ShowClaude.ToString().ToLowerInvariant()}, codex={s.ShowCodex.ToString().ToLowerInvariant()}, antigravity={s.ShowAntigravity.ToString().ToLowerInvariant()}, grok={s.ShowGrok.ToString().ToLowerInvariant()}",
            $"providerOrder: {string.Join(", ", s.ProviderOrder)}",
            $"providerIcons: {providerIconsText}",
            $"pollMinutes: {s.PollMinutes}",
            $"language: {(string.IsNullOrEmpty(s.Language) ? "system" : s.Language)}",
            $"theme: {s.Theme}",
            $"notifications: {s.EnableThresholdNotifications.ToString().ToLowerInvariant()}",
            $"taskbarWidget: {s.ShowTaskbarWidget.ToString().ToLowerInvariant()}, offset={s.TaskbarWidgetOffset}",
            $"startup: {s.RunAtStartup.ToString().ToLowerInvariant()}",
            $"autoUpdate: {s.AutoUpdate.ToString().ToLowerInvariant()}",
            $"proxy: {s.ProxyMode} {s.ProxyProtocol}://{s.ProxyHost}:{s.ProxyPort}",
            $"storage: {s.StorageMode}, config={s.RoamingConfigDirectory}",
            $"logPath: {state.LogPath}",
        });
    }

    private static string FormatUiActionText(McpUiActionResult result) =>
        $"{result.Action}: {(result.Succeeded ? "ok" : "failed")} - {result.Message}";

    private static string? ReadString(JsonObject args, string property) =>
        args.TryGetPropertyValue(property, out JsonNode? node) && node is not null
            ? node.GetValue<string>()
            : null;

    private static IReadOnlyList<string>? ReadStringList(JsonObject args, string property)
    {
        if (!args.TryGetPropertyValue(property, out JsonNode? node) || node is null)
            return null;
        if (node is not JsonArray arr)
            throw new ArgumentException($"{property} must be an array of strings.");
        var result = new List<string>(arr.Count);
        foreach (JsonNode? item in arr)
            result.Add(item?.GetValue<string>() ?? throw new ArgumentException($"{property} items must be strings."));
        return result;
    }

    private static bool? ReadBool(JsonObject args, string property) =>
        args.TryGetPropertyValue(property, out JsonNode? node) && node is not null
            ? node.GetValue<bool>()
            : null;

    private static int? ReadInt(JsonObject args, string property) =>
        args.TryGetPropertyValue(property, out JsonNode? node) && node is not null
            ? node.GetValue<int>()
            : null;
}
