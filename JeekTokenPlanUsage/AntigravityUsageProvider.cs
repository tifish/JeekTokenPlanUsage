using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Reads Google Antigravity (`agy`) quota via the CLI.
/// Primary path runs the dedicated `agy usage --json` subcommand (with streaming
/// stderr auth detection so unauthenticated sessions fail fast without blocking).
/// Parses structured JSON quota payloads or formatted text inside `response`,
/// falling back to headless `agy -p /usage --output-format json` and then
/// ConPTY interactive `/usage` only if earlier paths fail with a non-auth error
/// (e.g. older CLI builds).
public sealed partial class AntigravityUsageProvider : IUsageProvider
{
    private const int FiveHourDurationMinutes = 5 * 60;
    private const int WeeklyDurationMinutes = 7 * 24 * 60;
    private const int MonthlyDurationMinutes = 30 * 24 * 60;
    private const int HeadlessTimeoutSeconds = 20;
    private const int ConPtyTimeoutSeconds = 25;

    private static readonly Uri ProxyProbeUri = new("https://daily-cloudcode-pa.googleapis.com/");

    private static readonly string CliDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini",
        "antigravity-cli");

    private static readonly string AltDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini",
        "antigravity");

    public static bool HasLocalCredentials() =>
        ResolveAgyPath() is not null && (Directory.Exists(CliDataDir) || Directory.Exists(AltDataDir));

    public static string CredentialWatchSignature()
    {
        return string.Join("\n", new[]
        {
            DirectoryWatchSignature("cli", CliDataDir),
            DirectoryWatchSignature("alt", AltDataDir),
        });
    }

    public string Name => "Antigravity";

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken ct)
    {
        string? agyPath = ResolveAgyPath();
        if (agyPath is null)
        {
            Log.Warn("Antigravity CLI (agy) not found");
            return UsageSnapshot.FromError(Strings.Antigravity_CliNotFound);
        }

        // 1. Primary path: dedicated `agy usage --json` subcommand.
        UsageSnapshot? usageCmd = await ProbeJsonCommandAsync(
            CreateUsageStartInfo(agyPath),
            $"{Path.GetFileName(agyPath)} usage --json",
            ct);
        if (usageCmd is not null)
        {
            if (usageCmd.Error is null || usageCmd.ErrorKind == UsageErrorKind.Auth)
                return usageCmd;
            Log.Warn($"Antigravity `agy usage --json` probe returned error ({usageCmd.Error}); falling back to `-p /usage`");
        }

        // 2. Fallback path: headless print mode `agy -p /usage --output-format json` (older CLI builds).
        UsageSnapshot? headless = await ProbeJsonCommandAsync(
            CreateHeadlessStartInfo(agyPath),
            $"{Path.GetFileName(agyPath)} -p /usage --output-format json",
            ct);
        if (headless is not null)
        {
            if (headless.Error is null || headless.ErrorKind == UsageErrorKind.Auth)
                return headless;
            Log.Warn($"Antigravity headless JSON probe returned error ({headless.Error}); falling back to ConPTY /usage");
        }

        // 3. Final fallback path: interactive ConPTY `/usage`.
        return await Task.Run(() => ProbeViaConPty(agyPath, ct), ct);
    }

    internal static ProcessStartInfo CreateUsageStartInfo(string agyPath) =>
        CliProcessHelper.CreateStartInfo(
            agyPath,
            new[] { "usage", "--json" },
            ProxyProbeUri,
            removeAntigravityEnv: true);

    internal static ProcessStartInfo CreateHeadlessStartInfo(string agyPath) =>
        CliProcessHelper.CreateStartInfo(
            agyPath,
            new[] { "-p", "/usage", "--output-format", "json" },
            ProxyProbeUri,
            removeAntigravityEnv: true);

    private static async Task<UsageSnapshot?> ProbeJsonCommandAsync(
        ProcessStartInfo psi,
        string commandDescription,
        CancellationToken ct)
    {
        Log.Info($"Antigravity usage probe via JSON CLI: {commandDescription}");

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Antigravity CLI start failed ({commandDescription}): {ex.Message}");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_StartFailedFormat, "agy", ex.Message));
        }

        process.StandardInput.Close();

        var stderrBuilder = new StringBuilder();
        var authDetected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task stderrTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    string? line = await process.StandardError.ReadLineAsync();
                    if (line is null)
                        break;
                    stderrBuilder.AppendLine(line);
                    if (LooksLikeAuthPrompt(line))
                        authDetected.TrySetResult(true);
                }
            }
            catch { }
        });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(HeadlessTimeoutSeconds));

        try
        {
            Task exitTask = process.WaitForExitAsync(timeoutCts.Token);
            Task winner = await Task.WhenAny(exitTask, authDetected.Task);
            if (winner == authDetected.Task)
            {
                Log.Warn("Antigravity CLI requires interactive Google sign-in");
                CliProcessHelper.TryKillProcessTree(process);
                return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);
            }

            await exitTask;
            await Task.WhenAny(stderrTask, Task.Delay(300));
            string stdout = await stdoutTask;
            string stderr = stderrBuilder.ToString();

            if (LooksLikeAuthPrompt(stderr) || LooksLikeAuthPrompt(stdout))
            {
                Log.Warn("Antigravity CLI requires interactive Google sign-in");
                return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                string snippet = CliProcessHelper.TrimSnippet(stderr);
                return UsageSnapshot.FromError(string.IsNullOrEmpty(snippet)
                    ? string.Format(Strings.Cli_FailedFormat, "agy", process.ExitCode)
                    : snippet);
            }

            UsageSnapshot snap = ParsePrintJsonResponse(stdout);
            if (snap.Error is null)
                Log.Info($"Antigravity JSON CLI usage refreshed ({commandDescription}): windows={snap.Windows?.Count ?? 0}");
            return snap;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"Antigravity JSON CLI probe timed out ({commandDescription})");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_TimeoutFormat, "agy"));
        }
        finally
        {
            CliProcessHelper.TryKillProcessTree(process);
        }
    }

    /// Parses the JSON emitted by `agy usage --json` or `agy -p /usage --output-format json`.
    /// Supports structured `data.groups[].buckets[]` / `groups[]` / `buckets[]`
    /// schemas as well as formatted `/usage` text embedded in `response`.
    internal static UsageSnapshot ParsePrintJsonResponse(string rawOutput, DateTimeOffset? nowOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return UsageSnapshot.FromError(Strings.Antigravity_ParseEmpty);

        if (LooksLikeAuthPrompt(rawOutput))
            return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);

        string json = ExtractJsonObject(rawOutput);
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return UsageSnapshot.FromError(Strings.Antigravity_ParseEmpty);

            if (root.TryGetProperty("status", out JsonElement statusEl)
                && statusEl.ValueKind == JsonValueKind.String
                && string.Equals(statusEl.GetString(), "ERROR", StringComparison.OrdinalIgnoreCase))
            {
                string err = root.TryGetProperty("error", out JsonElement eEl) && eEl.ValueKind == JsonValueKind.String
                    ? eEl.GetString() ?? Strings.Error_FetchUsage
                    : Strings.Error_FetchUsage;
                return LooksLikeAuthPrompt(err)
                    ? UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth)
                    : UsageSnapshot.FromError(CliProcessHelper.TrimSnippet(err, 120));
            }

            DateTimeOffset now = nowOverride ?? DateTimeOffset.UtcNow;
            var windows = new List<UsageWindow>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Try structured JSON buckets (`command.data.groups`, `data.groups`, `groups`, `buckets`, etc.).
            if (root.TryGetProperty("command", out JsonElement commandEl) && commandEl.ValueKind == JsonValueKind.Object)
            {
                if (commandEl.TryGetProperty("data", out JsonElement cmdDataEl) && cmdDataEl.ValueKind == JsonValueKind.Object)
                    ExtractStructuredGroups(cmdDataEl, windows, seenIds, now);
                if (windows.Count == 0)
                    ExtractStructuredGroups(commandEl, windows, seenIds, now);
            }

            if (windows.Count == 0 && root.TryGetProperty("data", out JsonElement dataEl) && dataEl.ValueKind == JsonValueKind.Object)
                ExtractStructuredGroups(dataEl, windows, seenIds, now);

            if (windows.Count == 0)
                ExtractStructuredGroups(root, windows, seenIds, now);

            if (windows.Count > 0)
            {
                LogMissingResetsDiagnostic("structured", root, windows);
                return BuildSnapshotFromWindows(windows);
            }

            // 2. Fall back to parsing `/usage` text inside the `response` field if present.
            if (root.TryGetProperty("response", out JsonElement respEl) && respEl.ValueKind == JsonValueKind.String)
            {
                string text = respEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    // Sometimes `response` itself wraps a JSON payload.
                    string trimmed = text.Trim();
                    if (trimmed.StartsWith('{'))
                    {
                        UsageSnapshot nested = ParsePrintJsonResponse(trimmed, now);
                        if (nested.Error is null || nested.ErrorKind == UsageErrorKind.Auth)
                            return nested;
                    }
                    UsageSnapshot textSnap = ParseUsageScreen(text, now);
                    if (textSnap.Windows is { Count: > 0 })
                        LogMissingResetsDiagnostic("response-text", root, textSnap.Windows, text);
                    return textSnap;
                }
            }

            return UsageSnapshot.FromError(Strings.Antigravity_ParseEmpty);
        }
        catch (JsonException)
        {
            // Non-JSON output: try parsing as plain /usage screen text.
            return ParseUsageScreen(rawOutput, nowOverride);
        }
    }

    private static void ExtractStructuredGroups(
        JsonElement container,
        List<UsageWindow> windows,
        HashSet<string> seenIds,
        DateTimeOffset now)
    {
        foreach (string groupsProp in new[] { "groups", "model_groups", "modelGroups" })
        {
            if (container.TryGetProperty(groupsProp, out JsonElement groupsEl) && groupsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement group in groupsEl.EnumerateArray())
                {
                    if (group.ValueKind != JsonValueKind.Object)
                        continue;
                    string? groupName = ReadFirstString(group, "model_group", "modelGroup", "name", "label", "group");
                    string? formattedGroup = string.IsNullOrWhiteSpace(groupName) ? null : FormatGroupName(groupName);
                    ExtractBucketsFromObject(group, formattedGroup, windows, seenIds, now);
                }
            }
        }

        if (windows.Count == 0)
            ExtractBucketsFromObject(container, null, windows, seenIds, now);
    }

    private static void ExtractBucketsFromObject(
        JsonElement obj,
        string? groupName,
        List<UsageWindow> windows,
        HashSet<string> seenIds,
        DateTimeOffset now)
    {
        foreach (string bucketsProp in new[] { "buckets", "windows", "quotas", "quota_buckets", "quotaBuckets" })
        {
            if (!obj.TryGetProperty(bucketsProp, out JsonElement bucketsEl) || bucketsEl.ValueKind != JsonValueKind.Array)
                continue;

            foreach (JsonElement bucket in bucketsEl.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object)
                    continue;
                TryAddStructuredBucket(bucket, groupName, windows, seenIds, now);
            }
        }
    }

    private static void TryAddStructuredBucket(
        JsonElement bucket,
        string? groupName,
        List<UsageWindow> windows,
        HashSet<string> seenIds,
        DateTimeOffset now)
    {
        double? usedPercent = null;
        if (TryReadDouble(bucket, out double remFrac, "remaining_fraction", "remainingFraction"))
        {
            double pct = remFrac <= 1.0 ? remFrac * 100.0 : remFrac;
            usedPercent = Math.Clamp(100.0 - pct, 0, 100);
        }
        else if (TryReadDouble(bucket, out double remPct, "remaining_percent", "remainingPercent", "remaining"))
        {
            double pct = remPct <= 1.0 && !bucket.TryGetProperty("remaining_percent", out _) && !bucket.TryGetProperty("remainingPercent", out _)
                ? remPct * 100.0
                : remPct;
            usedPercent = Math.Clamp(100.0 - pct, 0, 100);
        }
        else if (TryReadDouble(bucket, out double usedFrac, "used_fraction", "usedFraction"))
        {
            double pct = usedFrac <= 1.0 ? usedFrac * 100.0 : usedFrac;
            usedPercent = Math.Clamp(pct, 0, 100);
        }
        else if (TryReadDouble(bucket, out double usedPct, "used_percent", "usedPercent", "utilization"))
        {
            usedPercent = Math.Clamp(usedPct, 0, 100);
        }

        if (usedPercent is null)
            return;

        string? bucketGroup = ReadFirstString(bucket, "model_group", "modelGroup", "group");
        string? effectiveGroup = !string.IsNullOrWhiteSpace(bucketGroup)
            ? FormatGroupName(bucketGroup)
            : groupName;

        string rawWindow = ReadFirstString(bucket, "window", "label", "name", "id", "window_type", "windowType") ?? "Quota";
        (string idKind, string shortKind, int? durationMins, bool longDate) = ClassifyWindow(rawWindow);
        if (TryReadInt(bucket, out int explicitMins, "window_duration_mins", "windowDurationMins") && explicitMins > 0)
        {
            durationMins = explicitMins;
            longDate = explicitMins > 24 * 60;
        }

        DateTimeOffset? resetsAt = ReadResetTime(bucket, now);
        string label = string.IsNullOrEmpty(effectiveGroup) ? shortKind : $"{effectiveGroup} · {shortKind}";
        string id = MakeWindowId(effectiveGroup, idKind);
        if (!seenIds.Add(id))
            return;

        windows.Add(new UsageWindow(
            id,
            label,
            new UsageMetric(usedPercent.Value, resetsAt, durationMins),
            longDate));
    }

    private static DateTimeOffset? ReadResetTime(JsonElement obj, DateTimeOffset now)
    {
        foreach (string key in new[]
        {
            "resets", "resets_at", "resetsAt", "reset_time", "resetTime",
            "reset_at", "resetAt", "reset", "next_reset", "nextReset",
            "next_reset_at", "nextResetAt", "refill_at", "refillAt",
            "period_end", "periodEnd", "resets_in", "resetsIn",
        })
        {
            if (!obj.TryGetProperty(key, out JsonElement el))
                continue;
            if (el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    continue;
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dt))
                {
                    // `agy` uses Unix epoch ("1970-01-01T00:00:00Z") as a sentinel when a bucket is
                    // untouched (100% remaining) and has no active reset timer yet.
                    return dt.ToUnixTimeSeconds() > 0 ? dt : null;
                }
                if (TryParseResetLine("Resets " + s, now, out DateTimeOffset rel))
                    return rel;
            }
            else if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long unix) && unix > 0)
            {
                return unix > 10_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                    : DateTimeOffset.FromUnixTimeSeconds(unix);
            }
        }

        foreach (string key in new[] { "resets_in_seconds", "resetsInSeconds", "reset_in_seconds", "resetInSeconds" })
        {
            if (TryReadDouble(obj, out double secs, key) && secs > 0)
                return now.AddSeconds(secs);
        }

        return null;
    }

    private static void LogMissingResetsDiagnostic(
        string mode,
        JsonElement root,
        IReadOnlyList<UsageWindow> windows,
        string? rawText = null)
    {
#if DEBUG
        if (windows.Any(static w => w.Metric.ResetsAt is not null))
            return;
        try
        {
            string keys = root.ValueKind == JsonValueKind.Object
                ? string.Join(",", root.EnumerateObject().Select(static p => p.Name))
                : root.ValueKind.ToString();
            string sample = string.Empty;
            if (!string.IsNullOrWhiteSpace(rawText))
            {
                IEnumerable<string> safeLines = rawText
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(static l => l.Trim())
                    .Where(static l => !l.StartsWith("Account:", StringComparison.OrdinalIgnoreCase) && !l.Contains('@'))
                    .Take(12);
                sample = " | text=" + CliProcessHelper.TrimSnippet(string.Join(" / ", safeLines), 240);
            }
            Log.Info($"Antigravity debug ({mode}): all resetsAt null; rootKeys=[{keys}]{sample}");
        }
        catch { }
#endif
    }

    private static string? ReadFirstString(JsonElement obj, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (obj.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s))
                    return s;
            }
        }
        return null;
    }

    private static bool TryReadDouble(JsonElement obj, out double value, params string[] keys)
    {
        value = 0;
        foreach (string key in keys)
        {
            if (obj.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.Number)
            {
                value = el.GetDouble();
                return true;
            }
        }
        return false;
    }

    private static bool TryReadInt(JsonElement obj, out int value, params string[] keys)
    {
        value = 0;
        foreach (string key in keys)
        {
            if (obj.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value))
                return true;
        }
        return false;
    }

    private static string ExtractJsonObject(string raw)
    {
        int start = raw.IndexOf('{');
        int end = raw.LastIndexOf('}');
        return start >= 0 && end > start ? raw[start..(end + 1)] : raw;
    }

    internal static Dictionary<string, string> BuildConPtyEnvironment() =>
        CliProcessHelper.BuildChildEnvironment(
            ProxyProbeUri,
            removeAntigravityEnv: true);

    private static UsageSnapshot ProbeViaConPty(string agyPath, CancellationToken ct)
    {
        Log.Info($"Antigravity usage probe via ConPTY fallback: {Path.GetFileName(agyPath)} /usage");
        try
        {
            Dictionary<string, string> env = BuildConPtyEnvironment();
            using var session = ConPtySession.Start(
                $"\"{agyPath}\"",
                workingDirectory: CliProcessHelper.GetNeutralWorkingDirectory(),
                cols: 140,
                rows: 80,
                environment: env);
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(ConPtyTimeoutSeconds);
            DateTimeOffset started = DateTimeOffset.UtcNow;
            bool sentUsage = false;
            DateTimeOffset? firstQuotaSeen = null;
            string lastQuotaScreen = string.Empty;
            var capturedPages = new List<string>();
            int pagesScrolled = 0;

            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                string screen = session.GetScreenText();
                if (LooksLikeAuthPrompt(screen))
                {
                    Log.Warn("Antigravity CLI requires interactive Google sign-in");
                    return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);
                }

                if (!sentUsage)
                {
                    bool ready = LooksReadyForCommand(screen)
                        || (DateTimeOffset.UtcNow - started >= TimeSpan.FromSeconds(3)
                            && session.LastOutputUtc > DateTimeOffset.MinValue
                            && DateTimeOffset.UtcNow - session.LastOutputUtc >= TimeSpan.FromMilliseconds(500));
                    if (ready)
                    {
                        session.SendText("/usage\r");
                        sentUsage = true;
                    }
                }
                else if (HasQuotaContent(screen))
                {
                    firstQuotaSeen ??= DateTimeOffset.UtcNow;
                    bool settled = DateTimeOffset.UtcNow - session.LastOutputUtc >= TimeSpan.FromMilliseconds(600)
                        || DateTimeOffset.UtcNow - firstQuotaSeen.Value >= TimeSpan.FromSeconds(4);
                    if (settled)
                    {
                        if (screen != lastQuotaScreen)
                        {
                            capturedPages.Add(screen);
                            lastQuotaScreen = screen;
                        }

                        if (HasMorePages(screen) && pagesScrolled < 3)
                        {
                            pagesScrolled++;
                            session.SendText("\x1b[6~"); // Page Down
                            firstQuotaSeen = DateTimeOffset.UtcNow;
                            Thread.Sleep(450);
                            continue;
                        }

                        session.SendText("\x1b");
                        string merged = string.Join("\n", capturedPages);
                        UsageSnapshot snap = ParseUsageScreen(merged);
                        if (snap.Error is null)
                            Log.Info($"Antigravity ConPTY usage refreshed: windows={snap.Windows?.Count ?? 0}");
                        else
                            Log.Warn($"Antigravity ConPTY usage parse error: {snap.Error}");
                        return snap;
                    }
                }
                else if (session.HasExited)
                {
                    break;
                }

                Thread.Sleep(150);
            }

            string finalScreen = session.GetScreenText();
            if (LooksLikeAuthPrompt(finalScreen))
                return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);

            if (HasQuotaContent(finalScreen))
                return ParseUsageScreen(finalScreen);

            Log.Warn("Antigravity CLI /usage timed out without quota output");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_TimeoutFormat, "agy"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"Antigravity ConPTY probe failed: {ex.Message}");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_StartFailedFormat, "agy", ex.Message));
        }
    }

    /// Parses the text rendered by `agy`'s `/usage` ("Models & Quota") view.
    /// Exposed internally for Debug MCP parser probes.
    internal static UsageSnapshot ParseUsageScreen(string screenText, DateTimeOffset? nowOverride = null)
    {
        if (string.IsNullOrWhiteSpace(screenText))
            return UsageSnapshot.FromError(Strings.Antigravity_ParseEmpty);

        if (LooksLikeAuthPrompt(screenText))
            return UsageSnapshot.FromError(Strings.Antigravity_AuthRequired, UsageErrorKind.Auth);

        DateTimeOffset now = nowOverride ?? DateTimeOffset.UtcNow;
        string[] lines = screenText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

        var windows = new List<UsageWindow>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentGroup = null;
        string? pendingLimitTitle = null;
        int pendingIndex = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || IsChromeLine(trimmed))
                continue;

            if (IsGroupHeader(trimmed, lines, i))
            {
                currentGroup = FormatGroupName(trimmed);
                pendingLimitTitle = null;
                continue;
            }

            if (trimmed.StartsWith("Models within this group", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("Account:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (LooksLikeLimitHeading(trimmed) && !PercentRegex().IsMatch(trimmed))
            {
                pendingLimitTitle = trimmed;
                pendingIndex = i;
                continue;
            }

            Match pctMatch = PercentRegex().Match(trimmed);
            if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rawPct))
            {
                string title = pendingLimitTitle ?? trimmed;
                if (pendingLimitTitle is not null && i - pendingIndex > 3)
                    title = trimmed;
                pendingLimitTitle = null;

                bool isRemaining = !title.Contains("used", StringComparison.OrdinalIgnoreCase)
                    && !trimmed.Contains("used", StringComparison.OrdinalIgnoreCase);
                double usedPercent = Math.Clamp(isRemaining ? 100.0 - rawPct : rawPct, 0, 100);

                (string idKind, string shortKind, int? durationMins, bool longDate) = ClassifyWindow(title);
                DateTimeOffset? resetsAt = TryParseResetLine(trimmed, now, out DateTimeOffset sameLineReset)
                    ? sameLineReset
                    : LookAheadResetTime(lines, i + 1, now);

                string label = string.IsNullOrEmpty(currentGroup)
                    ? shortKind
                    : $"{currentGroup} · {shortKind}";
                string id = MakeWindowId(currentGroup, idKind);
                if (!seenIds.Add(id))
                    continue;

                windows.Add(new UsageWindow(
                    id,
                    label,
                    new UsageMetric(usedPercent, resetsAt, durationMins),
                    longDate));
            }
        }

        return windows.Count == 0
            ? UsageSnapshot.FromError(Strings.Antigravity_ParseEmpty)
            : BuildSnapshotFromWindows(windows);
    }

    private static UsageSnapshot BuildSnapshotFromWindows(IReadOnlyList<UsageWindow> windows)
    {
        UsageMetric? fiveHour = windows
            .Where(static w => w.Metric.WindowDurationMinutes is <= 24 * 60)
            .OrderByDescending(static w => w.Metric.Utilization)
            .Select(static w => w.Metric)
            .FirstOrDefault();

        UsageMetric? weekly = windows
            .Where(static w => w.Metric.WindowDurationMinutes is > 24 * 60)
            .OrderByDescending(static w => w.Metric.Utilization)
            .Select(static w => w.Metric)
            .FirstOrDefault();

        fiveHour ??= windows[0].Metric;
        if (weekly is null && windows.Count > 1)
            weekly = windows[1].Metric;

        return new UsageSnapshot
        {
            FiveHour = fiveHour,
            Weekly = weekly,
            Windows = windows,
        };
    }

    private static DateTimeOffset? LookAheadResetTime(string[] lines, int startIndex, DateTimeOffset now)
    {
        for (int i = startIndex; i < Math.Min(lines.Length, startIndex + 3); i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
                continue;
            if (line.Contains("Quota available", StringComparison.OrdinalIgnoreCase))
                return null;
            if (LooksLikeLimitHeading(line) || IsGroupHeader(line, lines, i) || PercentRegex().IsMatch(line))
                return null;

            if (TryParseResetLine(line, now, out DateTimeOffset reset))
                return reset;
        }
        return null;
    }

    private static bool TryParseResetLine(string line, DateTimeOffset now, out DateTimeOffset reset)
    {
        reset = default;
        int kwIdx = line.IndexOf("reset", StringComparison.OrdinalIgnoreCase);
        if (kwIdx < 0)
            kwIdx = line.IndexOf("refresh", StringComparison.OrdinalIgnoreCase);
        if (kwIdx < 0)
            kwIdx = line.IndexOf("refill", StringComparison.OrdinalIgnoreCase);
        if (kwIdx < 0)
            return false;

        string tail = line[kwIdx..];

        Match iso = IsoTimestampRegex().Match(tail);
        if (iso.Success && DateTimeOffset.TryParse(iso.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
        {
            reset = parsed;
            return true;
        }

        // Parse relative durations strictly after the reset/refresh keyword so window
        // titles like "5h Limit: 80% (resets in 2h 15m)" never mistake "5h" for reset time.
        int days = 0, hours = 0, mins = 0, secs = 0;
        bool matchedAny = false;
        foreach (Match m in DurationTokenRegex().Matches(tail))
        {
            if (!int.TryParse(m.Groups["v"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
                continue;
            char u = char.ToLowerInvariant(m.Groups["u"].Value[0]);
            switch (u)
            {
                case 'd': days += val; matchedAny = true; break;
                case 'h': hours += val; matchedAny = true; break;
                case 'm': mins += val; matchedAny = true; break;
                case 's': secs += val; matchedAny = true; break;
            }
        }

        if (matchedAny)
        {
            TimeSpan span = new(days, hours, mins, secs);
            if (span > TimeSpan.Zero)
            {
                reset = now + span;
                return true;
            }
        }

        // Fallback: absolute date/time after "Resets at ..." / "Resets on ..." / "Resets ...".
        Match abs = ResetTailDateRegex().Match(tail);
        if (abs.Success)
        {
            string candidate = abs.Groups[1].Value.Trim().TrimEnd(')', '.', ']');
            if (DateTimeOffset.TryParse(candidate, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out DateTimeOffset absDt))
            {
                reset = absDt;
                return true;
            }
        }

        return false;
    }

    private static (string IdKind, string Label, int? DurationMins, bool LongDate) ClassifyWindow(string title)
    {
        if (title.Contains("Five Hour", StringComparison.OrdinalIgnoreCase)
            || title.Contains("5-hour", StringComparison.OrdinalIgnoreCase)
            || title.Contains("5 hour", StringComparison.OrdinalIgnoreCase)
            || title.Contains("5h", StringComparison.OrdinalIgnoreCase))
            return ("5h", "5h", FiveHourDurationMinutes, false);

        if (title.Contains("Weekly", StringComparison.OrdinalIgnoreCase)
            || title.Contains("7-day", StringComparison.OrdinalIgnoreCase)
            || title.Contains("7d", StringComparison.OrdinalIgnoreCase))
            return ("weekly", Strings.Window_Weekly, WeeklyDurationMinutes, true);

        if (title.Contains("Monthly", StringComparison.OrdinalIgnoreCase))
            return ("monthly", Strings.Window_Monthly, MonthlyDurationMinutes, true);

        string cleaned = title
            .Replace("Limit Remaining", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Remaining", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        string fallback = string.IsNullOrEmpty(cleaned) ? "Quota" : cleaned;
        return (fallback.ToLowerInvariant(), fallback, null, false);
    }

    private static bool LooksLikeLimitHeading(string line) =>
        line.Contains("Limit", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Remaining", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Five Hour", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Weekly", StringComparison.OrdinalIgnoreCase);

    private static bool IsGroupHeader(string line, string[] lines, int index)
    {
        string cleaned = StripHeadingDecoration(line);
        if (cleaned.Length < 3 || cleaned.Length > 60)
            return false;
        if (cleaned.Contains("Models & Quota", StringComparison.OrdinalIgnoreCase)
            || cleaned.StartsWith("Models within this group", StringComparison.OrdinalIgnoreCase)
            || PercentRegex().IsMatch(cleaned))
            return false;
        if (cleaned.EndsWith("MODELS", StringComparison.OrdinalIgnoreCase))
            return true;
        if (index + 1 < lines.Length
            && lines[index + 1].Trim().StartsWith("Models within this group", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string StripHeadingDecoration(string raw) =>
        raw.Trim().Trim('#', '*', '_', ':', ' ');

    private static string FormatGroupName(string raw)
    {
        string trimmed = StripHeadingDecoration(raw);
        if (trimmed.Equals("GEMINI MODELS", StringComparison.OrdinalIgnoreCase))
            return "Gemini";
        if (trimmed.Equals("CLAUDE AND GPT MODELS", StringComparison.OrdinalIgnoreCase))
            return "Claude & GPT";
        if (trimmed.EndsWith(" MODELS", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^7].Trim();
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(trimmed.ToLowerInvariant())
            .Replace(" And ", " & ", StringComparison.Ordinal)
            .Replace("Gpt", "GPT", StringComparison.Ordinal);
    }

    private static string MakeWindowId(string? group, string kind)
    {
        string g = string.IsNullOrEmpty(group) ? "default" : group.ToLowerInvariant().Replace(" ", "_").Replace("&", "and");
        string k = kind.ToLowerInvariant().Replace(" ", "_");
        return $"{g}_{k}";
    }

    private static bool IsChromeLine(string line) =>
        line.Contains("Models & Quota", StringComparison.OrdinalIgnoreCase)
        || (line.Contains("Scroll", StringComparison.OrdinalIgnoreCase) && line.Contains("Close", StringComparison.OrdinalIgnoreCase))
        || PageIndicatorRegex().IsMatch(line)
        || line.All(static c => c is '─' or '-' or '=' or ' ' or '>');

    private static bool LooksLikeAuthPrompt(string text) =>
        text.Contains("Authentication required", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Please sign in", StringComparison.OrdinalIgnoreCase)
        || text.Contains("accounts.google.com/o/oauth2", StringComparison.OrdinalIgnoreCase)
        || text.Contains("authorization code", StringComparison.OrdinalIgnoreCase);

    private static bool LooksReadyForCommand(string text) =>
        text.Contains("\n>") || text.StartsWith(">", StringComparison.Ordinal)
        || text.Contains("AI Credits", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Type a message", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Gemini", StringComparison.OrdinalIgnoreCase);

    private static bool HasQuotaContent(string text) =>
        text.Contains("Models & Quota", StringComparison.OrdinalIgnoreCase)
        && PercentRegex().IsMatch(text);

    private static bool HasMorePages(string text)
    {
        Match m = PageIndicatorRegex().Match(text);
        if (!m.Success)
            return false;
        return int.TryParse(m.Groups[2].Value, out int end)
            && int.TryParse(m.Groups[3].Value, out int total)
            && end < total;
    }

    private static string? ResolveAgyPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return CliProcessHelper.ResolveExecutable(
            new[]
            {
                Path.Combine(localAppData, "agy", "bin", "agy.exe"),
                Path.Combine(user, ".local", "bin", "agy.exe"),
            },
            new[] { "agy.exe", "agy.cmd", "agy" });
    }

    private static string DirectoryWatchSignature(string prefix, string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return $"{prefix}:{dir}|missing";
            long maxTicks = Directory.GetLastWriteTimeUtc(dir).Ticks;
            int count = 0;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                count++;
                long ticks = File.GetLastWriteTimeUtc(file).Ticks;
                if (ticks > maxTicks)
                    maxTicks = ticks;
            }
            return $"{prefix}:{dir}|present|{count}|{maxTicks}";
        }
        catch
        {
            return $"{prefix}:{dir}|unavailable";
        }
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%")]
    private static partial Regex PercentRegex();

    [GeneratedRegex(@"\((\d+)\s*[–-]\s*(\d+)\s+of\s+(\d+)\s+lines\)", RegexOptions.IgnoreCase)]
    private static partial Regex PageIndicatorRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<v>\d+)\s*(?<u>days?|d|hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex DurationTokenRegex();

    [GeneratedRegex(@"(?:resets?|refresh(?:es)?|refills?)\s*(?:at|on|:)?\s*([A-Za-z0-9,:/.\-\s+]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ResetTailDateRegex();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})")]
    private static partial Regex IsoTimestampRegex();
}
