using System.Diagnostics;
using System.Text.Json;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Reads Codex usage via the official Codex CLI app-server JSON-RPC stdio
/// protocol (`codex app-server --stdio` -> `initialize` -> `initialized` ->
/// `account/rateLimits/read`), matching T3 Code's approach with zero direct
/// HTTP/curl calls or manual auth.json token handling.
public sealed class CodexUsageProvider : IUsageProvider
{
    private const int SessionDurationMinutes = 5 * 60;
    private const int WeeklyDurationMinutes = 7 * 24 * 60;
    private const int MonthlyDurationMinutes = 30 * 24 * 60;
    private const int ProbeTimeoutSeconds = 25;

    private static readonly Uri ProxyProbeUri = new("https://chatgpt.com/");

    public static bool HasLocalCredentials() =>
        ResolveCodexPath() is not null && File.Exists(AuthPath());

    public static string CredentialWatchSignature() => AuthWatchSignature(AuthPath());

    public string Name => "Codex";

    internal static ProcessStartInfo CreateStartInfo(string codexPath) =>
        CliProcessHelper.CreateStartInfo(
            codexPath,
            // Disable plugin sync so app-server does not spawn background `git.exe`
            // subprocesses on every usage poll.
            new[] { "app-server", "--stdio", "-c", "features.plugins=false" },
            ProxyProbeUri);

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken ct)
    {
        string? codexPath = ResolveCodexPath();
        if (codexPath is null)
        {
            Log.Warn("Codex CLI not found");
            return UsageSnapshot.FromError(Strings.Codex_CliNotFound);
        }

        Log.Info($"Codex usage probe via CLI app-server: {Path.GetFileName(codexPath)}");
        ProcessStartInfo psi = CreateStartInfo(codexPath);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return UsageSnapshot.FromError(Strings.Error_FetchUsage);
        }
        catch (Exception ex)
        {
            Log.Warn($"Codex CLI start failed: {ex.Message}");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_StartFailedFormat, "codex", ex.Message));
        }

        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ProbeTimeoutSeconds));

        try
        {
            await WriteLineAsync(
                process.StandardInput,
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"JeekTokenPlanUsage\",\"version\":\"1.0\"},\"capabilities\":{}}}",
                timeoutCts.Token);

            JsonDocument? initResp = await ReadJsonRpcResponseAsync(process.StandardOutput, 1, timeoutCts.Token);
            if (initResp is null)
                return BuildExitError(process, await SafeReadStderrAsync(stderrTask));
            initResp.Dispose();

            await WriteLineAsync(
                process.StandardInput,
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}",
                timeoutCts.Token);

            await WriteLineAsync(
                process.StandardInput,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}",
                timeoutCts.Token);

            JsonDocument? limitsResp = await ReadJsonRpcResponseAsync(process.StandardOutput, 2, timeoutCts.Token);
            if (limitsResp is null)
                return BuildExitError(process, await SafeReadStderrAsync(stderrTask));

            using (limitsResp)
            {
                UsageSnapshot snap = ParseRateLimitsRpcElement(limitsResp.RootElement);
                if (snap.Error is null)
                    Log.Info($"Codex CLI usage refreshed: windows={snap.Windows?.Count ?? 0}");
                else
                    Log.Warn($"Codex CLI usage error: {snap.Error}");
                return snap;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn("Codex CLI app-server probe timed out");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_TimeoutFormat, "codex"));
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            CliProcessHelper.TryKillProcessTree(process);
        }
    }

    /// Parses a JSON-RPC response to `account/rateLimits/read` into a UsageSnapshot.
    /// Exposed internally for Debug MCP parser probes.
    internal static UsageSnapshot ParseRateLimitsRpcResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseRateLimitsRpcElement(doc.RootElement);
        }
        catch (JsonException ex)
        {
            return UsageSnapshot.FromError(string.Format(Strings.Error_ParseFormat, ex.Message));
        }
    }

    private static UsageSnapshot ParseRateLimitsRpcElement(JsonElement root)
    {
        if (root.TryGetProperty("error", out JsonElement errObj) && errObj.ValueKind == JsonValueKind.Object)
        {
            string message = errObj.TryGetProperty("message", out JsonElement msg) && msg.ValueKind == JsonValueKind.String
                ? msg.GetString() ?? Strings.Error_FetchUsage
                : Strings.Error_FetchUsage;
            if (IsAuthText(message))
                return UsageSnapshot.FromError(Strings.Codex_TokenInvalid, UsageErrorKind.Auth);
            return UsageSnapshot.FromError(CliProcessHelper.TrimSnippet(message, 120));
        }

        if (!root.TryGetProperty("result", out JsonElement result) || result.ValueKind != JsonValueKind.Object)
            return UsageSnapshot.FromError(Strings.Codex_ResponseMissingRateLimit);

        JsonElement snapshot = default;
        bool hasSnapshot = false;
        if (result.TryGetProperty("rateLimitsByLimitId", out JsonElement byId)
            && byId.ValueKind == JsonValueKind.Object
            && byId.TryGetProperty("codex", out JsonElement codexBucket)
            && codexBucket.ValueKind == JsonValueKind.Object)
        {
            snapshot = codexBucket;
            hasSnapshot = true;
        }
        else if (result.TryGetProperty("rateLimits", out JsonElement rl) && rl.ValueKind == JsonValueKind.Object)
        {
            snapshot = rl;
            hasSnapshot = true;
        }

        if (!hasSnapshot)
            return UsageSnapshot.FromError(Strings.Codex_ResponseMissingRateLimit);

        string? planType = snapshot.TryGetProperty("planType", out JsonElement pt) && pt.ValueKind == JsonValueKind.String
            ? pt.GetString()
            : null;
        bool isMonthlyPlan = string.Equals(planType, "free", StringComparison.OrdinalIgnoreCase)
            || string.Equals(planType, "go", StringComparison.OrdinalIgnoreCase);

        var windows = new List<UsageWindow>();
        UsageMetric? fiveHour = null;
        UsageMetric? weekly = null;

        AddWindow("primary", isMonthlyPlan ? MonthlyDurationMinutes : SessionDurationMinutes);
        AddWindow("secondary", WeeklyDurationMinutes);

        if (snapshot.TryGetProperty("individualLimit", out JsonElement individual)
            && individual.ValueKind == JsonValueKind.Object
            && individual.TryGetProperty("remainingPercent", out JsonElement remEl)
            && remEl.ValueKind == JsonValueKind.Number)
        {
            double used = Math.Clamp(100.0 - remEl.GetDouble(), 0, 100);
            DateTimeOffset? reset = ReadUnixReset(individual, "resetsAt");
            var metric = new UsageMetric(used, reset, MonthlyDurationMinutes);
            windows.Add(new UsageWindow("individual", Strings.Window_MonthlyCreditLimit, metric, LongDate: true));
            weekly ??= metric;
        }

        if (windows.Count == 0)
            return UsageSnapshot.FromError(Strings.Codex_ResponseMissingRateLimit);

        return new UsageSnapshot
        {
            FiveHour = fiveHour,
            Weekly = weekly,
            Windows = windows,
        };

        void AddWindow(string property, int fallbackDurationMins)
        {
            if (!snapshot.TryGetProperty(property, out JsonElement el) || el.ValueKind != JsonValueKind.Object)
                return;
            if (!el.TryGetProperty("usedPercent", out JsonElement u) || u.ValueKind != JsonValueKind.Number)
                return;

            double used = Math.Clamp(u.GetDouble(), 0, 100);
            int durationMins = el.TryGetProperty("windowDurationMins", out JsonElement dm)
                && dm.ValueKind == JsonValueKind.Number
                && dm.TryGetInt32(out int parsedMins)
                && parsedMins > 0
                    ? parsedMins
                    : fallbackDurationMins;
            DateTimeOffset? resetsAt = ReadUnixReset(el, "resetsAt");

            bool longDate = durationMins > 24 * 60;
            string label = durationMins >= MonthlyDurationMinutes
                ? Strings.Window_Monthly
                : durationMins >= WeeklyDurationMinutes
                    ? Strings.Window_Weekly
                    : Strings.Window_Session;

            var metric = new UsageMetric(used, resetsAt, durationMins);
            windows.Add(new UsageWindow(property, label, metric, longDate));

            if (durationMins <= 24 * 60)
                fiveHour ??= metric;
            else
                weekly ??= metric;
        }
    }

    private static DateTimeOffset? ReadUnixReset(JsonElement obj, string property)
    {
        if (!obj.TryGetProperty(property, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            return null;
        if (!el.TryGetInt64(out long sec) || sec <= 0)
            return null;
        return DateTimeOffset.FromUnixTimeSeconds(sec);
    }

    private static async Task WriteLineAsync(StreamWriter stdin, string line, CancellationToken ct)
    {
        await stdin.WriteLineAsync(line.AsMemory(), ct);
        await stdin.FlushAsync(ct);
    }

    private static async Task<JsonDocument?> ReadJsonRpcResponseAsync(
        StreamReader stdout,
        int expectedId,
        CancellationToken ct)
    {
        while (true)
        {
            string? line = await stdout.ReadLineAsync(ct);
            if (line is null)
                return null;
            if (string.IsNullOrWhiteSpace(line) || line[0] != '{')
                continue;

            try
            {
                JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("id", out JsonElement idEl)
                    && idEl.ValueKind == JsonValueKind.Number
                    && idEl.TryGetInt32(out int id)
                    && id == expectedId)
                {
                    return doc;
                }
                doc.Dispose();
            }
            catch (JsonException)
            {
                // Ignore non-JSON lines emitted by CLI warnings.
            }
        }
    }

    private static async Task<string> SafeReadStderrAsync(Task<string> stderrTask)
    {
        try
        {
            Task completed = await Task.WhenAny(stderrTask, Task.Delay(500));
            return completed == stderrTask ? await stderrTask : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static UsageSnapshot BuildExitError(Process process, string stderr)
    {
        string snippet = CliProcessHelper.TrimSnippet(stderr);
        if (IsAuthText(snippet))
            return UsageSnapshot.FromError(Strings.Codex_TokenInvalid, UsageErrorKind.Auth);
        if (!string.IsNullOrEmpty(snippet))
            return UsageSnapshot.FromError(snippet);
        int code = process.HasExited ? process.ExitCode : -1;
        return UsageSnapshot.FromError(string.Format(Strings.Cli_FailedFormat, "codex", code));
    }

    private static bool IsAuthText(string text) =>
        text.Contains("authentication", StringComparison.OrdinalIgnoreCase)
        || text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
        || text.Contains("sign in", StringComparison.OrdinalIgnoreCase)
        || text.Contains("login", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveCodexPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return CliProcessHelper.ResolveExecutable(
            new[]
            {
                Path.Combine(localAppData, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
                Path.Combine(appData, "npm", "codex.cmd"),
            },
            new[] { "codex.exe", "codex.cmd", "codex.ps1", "codex" });
    }

    private static string AuthPath()
    {
        string? codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(codexHome))
            return Path.Combine(codexHome, "auth.json");

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json");
    }

    private static string AuthWatchSignature(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return $"codex:{path}|missing";

            return $"codex:{path}|present|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return $"codex:{path}|unavailable";
        }
    }
}
