using System.Diagnostics;
using System.Text;
using System.Text.Json;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Reads Claude Code usage via the Claude CLI stdio control protocol
/// (`--input-format stream-json --output-format stream-json --print`), sending
/// `initialize` and `get_usage` control requests with zero token consumption.
/// Falls back to a running WSL distro when Windows `claude` is not installed.
public sealed class ClaudeUsageProvider : IUsageProvider
{
    private const int SessionDurationMinutes = 5 * 60;
    private const int WeeklyDurationMinutes = 7 * 24 * 60;
    private const int ProbeTimeoutSeconds = 25;
    private const int WslProbeTimeoutSeconds = 5;

    private static readonly Uri ProxyProbeUri = new("https://api.anthropic.com/");

    private static readonly string CredentialsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");

    public static bool HasLocalCredentials() =>
        ResolveWindowsClaudePath() is not null
        || File.Exists(CredentialsPath)
        || ListWslDistros().Any(WslHasClaude);

    public static string CredentialWatchSignature()
    {
        var parts = new List<string> { FileSignature("win", CredentialsPath) };
        foreach (string distro in ListWslDistros())
            parts.Add(WslCredentialSignature(distro));
        parts.Sort(StringComparer.Ordinal);
        return string.Join("\n", parts);
    }

    public string Name => "Claude";

    internal static ProcessStartInfo CreateWindowsStartInfo(string winCli) =>
        CliProcessHelper.CreateStartInfo(
            winCli,
            new[]
            {
                "--output-format", "stream-json",
                "--input-format", "stream-json",
                "--verbose",
                "--print",
                "--permission-prompt-tool", "stdio",
                "--strict-mcp-config",
                "--mcp-config", CliProcessHelper.GetEmptyMcpConfigPath(),
                "--no-session-persistence",
            },
            ProxyProbeUri,
            removeClaudeEnv: true);

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken ct)
    {
        string? winCli = ResolveWindowsClaudePath();
        if (winCli is not null)
        {
            Log.Info($"Claude usage probe via Windows CLI: {Path.GetFileName(winCli)}");
            ProcessStartInfo psi = CreateWindowsStartInfo(winCli);
            return await ProbeControlUsageAsync(psi, "Windows", ct);
        }

        IReadOnlyList<string> distros = ListWslDistros();
        foreach (string distro in distros)
        {
            if (!WslHasClaude(distro))
                continue;

            Log.Info($"Claude usage probe via WSL CLI ({distro})");
            const string cmd =
                "cd /tmp 2>/dev/null || true; " +
                "if command -v claude >/dev/null 2>&1; then exec claude --output-format stream-json --input-format stream-json --verbose --print --permission-prompt-tool stdio --strict-mcp-config --mcp-config '{\"mcpServers\":{}}' --no-session-persistence; " +
                "elif [ -x \"$HOME/.local/bin/claude\" ]; then exec \"$HOME/.local/bin/claude\" --output-format stream-json --input-format stream-json --verbose --print --permission-prompt-tool stdio --strict-mcp-config --mcp-config '{\"mcpServers\":{}}' --no-session-persistence; " +
                "else exit 127; fi";
            ProcessStartInfo psi = CliProcessHelper.CreateStartInfo(
                "wsl.exe",
                new[] { "-d", distro, "--", "bash", "-lic", cmd },
                ProxyProbeUri,
                removeClaudeEnv: true);
            return await ProbeControlUsageAsync(psi, $"WSL:{distro}", ct);
        }

        Log.Warn("Claude CLI not found on Windows PATH or running WSL distros");
        return UsageSnapshot.FromError(Strings.Claude_CliNotFound);
    }

    private static async Task<UsageSnapshot> ProbeControlUsageAsync(
        ProcessStartInfo psi,
        string sourceLabel,
        CancellationToken ct)
    {
        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return UsageSnapshot.FromError(Strings.Error_FetchUsage);
        }
        catch (Exception ex)
        {
            Log.Warn($"Claude CLI start failed ({sourceLabel}): {ex.Message}");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_StartFailedFormat, "claude", ex.Message));
        }

        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ProbeTimeoutSeconds));

        try
        {
            const string initId = "init_1";
            const string usageId = "usage_1";

            await WriteJsonLineAsync(
                process.StandardInput,
                $"{{\"type\":\"control_request\",\"request_id\":\"{initId}\",\"request\":{{\"subtype\":\"initialize\"}}}}",
                timeoutCts.Token);

            JsonDocument? initResp = await ReadControlResponseAsync(process.StandardOutput, initId, timeoutCts.Token);
            if (initResp is null)
            {
                string err = await SafeReadStderrAsync(stderrTask);
                return BuildExitError(process, err);
            }

            using (initResp)
            {
                if (TryExtractControlError(initResp.RootElement, out string? initError, out bool initAuth))
                    return UsageSnapshot.FromError(initError, initAuth ? UsageErrorKind.Auth : null);
            }

            await WriteJsonLineAsync(
                process.StandardInput,
                $"{{\"type\":\"control_request\",\"request_id\":\"{usageId}\",\"request\":{{\"subtype\":\"get_usage\",\"skip_behaviors\":true}}}}",
                timeoutCts.Token);

            JsonDocument? usageResp = await ReadControlResponseAsync(process.StandardOutput, usageId, timeoutCts.Token);
            if (usageResp is null)
            {
                string err = await SafeReadStderrAsync(stderrTask);
                return BuildExitError(process, err);
            }

            using (usageResp)
            {
                UsageSnapshot snap = ParseControlUsageElement(usageResp.RootElement);
                if (snap.Error is null)
                    Log.Info($"Claude CLI usage refreshed ({sourceLabel}): windows={snap.Windows?.Count ?? 0}");
                else
                    Log.Warn($"Claude CLI usage returned error ({sourceLabel}): {snap.Error}");
                return snap;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"Claude CLI usage probe timed out ({sourceLabel})");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_TimeoutFormat, "claude"));
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            CliProcessHelper.TryKillProcessTree(process);
        }
    }

    private static async Task WriteJsonLineAsync(StreamWriter stdin, string line, CancellationToken ct)
    {
        await stdin.WriteLineAsync(line.AsMemory(), ct);
        await stdin.FlushAsync(ct);
    }

    private static async Task<JsonDocument?> ReadControlResponseAsync(
        StreamReader stdout,
        string expectedRequestId,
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
                    && doc.RootElement.TryGetProperty("type", out JsonElement typeEl)
                    && typeEl.ValueKind == JsonValueKind.String
                    && typeEl.GetString() == "control_response"
                    && doc.RootElement.TryGetProperty("response", out JsonElement respEl)
                    && respEl.ValueKind == JsonValueKind.Object
                    && respEl.TryGetProperty("request_id", out JsonElement idEl)
                    && idEl.ValueKind == JsonValueKind.String
                    && idEl.GetString() == expectedRequestId)
                {
                    return doc;
                }
                doc.Dispose();
            }
            catch (JsonException)
            {
                // Ignore non-JSON diagnostic lines on stdout.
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
            return UsageSnapshot.FromError(Strings.Claude_TokenInvalid, UsageErrorKind.Auth);
        if (!string.IsNullOrEmpty(snippet))
            return UsageSnapshot.FromError(snippet);
        int code = process.HasExited ? process.ExitCode : -1;
        return UsageSnapshot.FromError(string.Format(Strings.Cli_FailedFormat, "claude", code));
    }

    /// Parses a Claude CLI `control_response` envelope (or raw `get_usage` payload)
    /// into a UsageSnapshot. Exposed internally for Debug MCP parser probes.
    internal static UsageSnapshot ParseControlUsageResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseControlUsageElement(doc.RootElement);
        }
        catch (JsonException ex)
        {
            return UsageSnapshot.FromError(string.Format(Strings.Error_ParseFormat, ex.Message));
        }
    }

    private static UsageSnapshot ParseControlUsageElement(JsonElement root)
    {
        if (TryExtractControlError(root, out string? error, out bool isAuth))
            return UsageSnapshot.FromError(error, isAuth ? UsageErrorKind.Auth : null);

        JsonElement payload = root;
        if (root.TryGetProperty("response", out JsonElement envelope) && envelope.ValueKind == JsonValueKind.Object)
        {
            payload = envelope.TryGetProperty("response", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object
                ? inner
                : envelope;
        }

        if (payload.TryGetProperty("rate_limits_available", out JsonElement avail)
            && avail.ValueKind == JsonValueKind.False)
        {
            return UsageSnapshot.FromError(Strings.Claude_LimitsUnavailable);
        }

        if (!payload.TryGetProperty("rate_limits", out JsonElement rateLimits)
            || rateLimits.ValueKind != JsonValueKind.Object)
        {
            return UsageSnapshot.FromError(Strings.Claude_LimitsUnavailable);
        }

        var windows = new List<UsageWindow>();
        UsageMetric? fiveHour = ParseBucket(rateLimits, "five_hour", SessionDurationMinutes);
        if (fiveHour is not null)
            windows.Add(new UsageWindow("five_hour", Strings.Window_Session, fiveHour, LongDate: false));

        UsageMetric? weekly = ParseBucket(rateLimits, "seven_day", WeeklyDurationMinutes);
        if (weekly is not null)
            windows.Add(new UsageWindow("seven_day", Strings.Window_Weekly, weekly, LongDate: true));

        if (rateLimits.TryGetProperty("model_scoped", out JsonElement scoped) && scoped.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in scoped.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;
                string? displayName = entry.TryGetProperty("display_name", out JsonElement dn) && dn.ValueKind == JsonValueKind.String
                    ? dn.GetString()?.Trim()
                    : null;
                if (string.IsNullOrEmpty(displayName))
                    continue;
                UsageMetric? metric = ParseMetricObject(entry, WeeklyDurationMinutes);
                if (metric is null)
                    continue;
                string id = "seven_day_" + displayName.ToLowerInvariant().Replace(' ', '_');
                windows.Add(new UsageWindow(id, $"{Strings.Window_Weekly} · {displayName}", metric, LongDate: true));
            }
        }

        double? spendPercent = ReadSpendPercent(rateLimits);
        if (spendPercent is double sp)
        {
            windows.Add(new UsageWindow(
                "monthly_spend",
                Strings.Window_MonthlySpend,
                new UsageMetric(sp, null),
                LongDate: true));
        }

        if (windows.Count == 0)
            return UsageSnapshot.FromError(Strings.Claude_LimitsUnavailable);

        return new UsageSnapshot
        {
            FiveHour = fiveHour,
            Weekly = weekly,
            Windows = windows,
        };
    }

    private static bool TryExtractControlError(JsonElement root, out string error, out bool isAuth)
    {
        error = string.Empty;
        isAuth = false;
        if (!root.TryGetProperty("response", out JsonElement envelope) || envelope.ValueKind != JsonValueKind.Object)
            return false;

        if (!envelope.TryGetProperty("subtype", out JsonElement subtype)
            || subtype.ValueKind != JsonValueKind.String
            || subtype.GetString() != "error")
            return false;

        string message = envelope.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.String
            ? errEl.GetString() ?? Strings.Error_FetchUsage
            : Strings.Error_FetchUsage;
        isAuth = IsAuthText(message);
        error = isAuth ? Strings.Claude_TokenInvalid : CliProcessHelper.TrimSnippet(message, 120);
        return true;
    }

    private static UsageMetric? ParseBucket(JsonElement rateLimits, string property, int durationMinutes)
    {
        if (!rateLimits.TryGetProperty(property, out JsonElement el) || el.ValueKind != JsonValueKind.Object)
            return null;
        return ParseMetricObject(el, durationMinutes);
    }

    private static UsageMetric? ParseMetricObject(JsonElement el, int durationMinutes)
    {
        if (!el.TryGetProperty("utilization", out JsonElement u) || u.ValueKind != JsonValueKind.Number)
            return null;

        double pct = Math.Clamp(u.GetDouble(), 0, 100);
        DateTimeOffset? resetsAt = null;
        if (el.TryGetProperty("resets_at", out JsonElement r))
        {
            if (r.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(r.GetString(), out DateTimeOffset dt))
                resetsAt = dt;
            else if (r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out long unixSec) && unixSec > 0)
                resetsAt = DateTimeOffset.FromUnixTimeSeconds(unixSec);
        }

        return new UsageMetric(pct, resetsAt, durationMinutes);
    }

    private static double? ReadSpendPercent(JsonElement rateLimits)
    {
        if (rateLimits.TryGetProperty("spend", out JsonElement spend)
            && spend.ValueKind == JsonValueKind.Object
            && spend.TryGetProperty("enabled", out JsonElement enabled)
            && enabled.ValueKind == JsonValueKind.True
            && spend.TryGetProperty("used", out JsonElement used)
            && spend.TryGetProperty("limit", out JsonElement limit)
            && used.ValueKind == JsonValueKind.Object
            && limit.ValueKind == JsonValueKind.Object
            && used.TryGetProperty("amount_minor", out JsonElement ua)
            && limit.TryGetProperty("amount_minor", out JsonElement la)
            && ua.ValueKind == JsonValueKind.Number
            && la.ValueKind == JsonValueKind.Number
            && la.GetDouble() > 0)
        {
            return Math.Clamp(ua.GetDouble() / la.GetDouble() * 100.0, 0, 100);
        }

        if (rateLimits.TryGetProperty("extra_usage", out JsonElement extra)
            && extra.ValueKind == JsonValueKind.Object
            && extra.TryGetProperty("is_enabled", out JsonElement isEnabled)
            && isEnabled.ValueKind == JsonValueKind.True)
        {
            if (extra.TryGetProperty("used_credits", out JsonElement uc)
                && extra.TryGetProperty("monthly_limit", out JsonElement ml)
                && uc.ValueKind == JsonValueKind.Number
                && ml.ValueKind == JsonValueKind.Number
                && ml.GetDouble() > 0)
            {
                return Math.Clamp(uc.GetDouble() / ml.GetDouble() * 100.0, 0, 100);
            }
            if (extra.TryGetProperty("utilization", out JsonElement util) && util.ValueKind == JsonValueKind.Number)
                return Math.Clamp(util.GetDouble(), 0, 100);
        }

        return null;
    }

    private static bool IsAuthText(string text) =>
        text.Contains("login", StringComparison.OrdinalIgnoreCase)
        || text.Contains("auth", StringComparison.OrdinalIgnoreCase)
        || text.Contains("401", StringComparison.OrdinalIgnoreCase)
        || text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
        || text.Contains("expired", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveWindowsClaudePath()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        return CliProcessHelper.ResolveExecutable(
            new[]
            {
                Path.Combine(user, ".local", "bin", "claude.exe"),
                Path.Combine(appData, "npm", "claude.cmd"),
                Path.Combine(localAppData, "Programs", "claude", "claude.exe"),
            },
            new[] { "claude.exe", "claude.cmd", "claude" });
    }

    private static bool _loggedWslListFailure;

    private static IReadOnlyList<string> ListWslDistros()
    {
        try
        {
            var psi = new ProcessStartInfo("wsl.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add("-q");
            psi.ArgumentList.Add("--running");
            using Process? p = Process.Start(psi);
            if (p is null)
                return Array.Empty<string>();
            using var ms = new MemoryStream();
            Task copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            if (!p.WaitForExit(WslProbeTimeoutSeconds * 1000))
            {
                CliProcessHelper.TryKillProcessTree(p);
                return Array.Empty<string>();
            }
            copy.GetAwaiter().GetResult();
            if (p.ExitCode != 0 || ms.Length == 0)
                return Array.Empty<string>();

            byte[] bytes = ms.ToArray();
            string text = DecodeWslText(bytes);
            return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(static s => s.Trim().TrimEnd('\0'))
                .Where(static s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            if (!_loggedWslListFailure)
            {
                _loggedWslListFailure = true;
                Log.Warn($"Unable to list running WSL distros: {ex.Message}");
            }
            return Array.Empty<string>();
        }
    }

    private static bool WslHasClaude(string distro)
    {
        var psi = CliProcessHelper.CreateStartInfo(
            "wsl.exe",
            new[] { "-d", distro, "--", "bash", "-lic", "command -v claude >/dev/null 2>&1 || [ -x \"$HOME/.local/bin/claude\" ]" });
        var result = CliProcessHelper.RunAsync(psi, TimeSpan.FromSeconds(WslProbeTimeoutSeconds), CancellationToken.None)
            .GetAwaiter().GetResult();
        return result.Succeeded;
    }

    private static string WslCredentialSignature(string distro)
    {
        var psi = CliProcessHelper.CreateStartInfo(
            "wsl.exe",
            new[] { "-d", distro, "--", "sh", "-lc", "stat -c '%s:%Y' ~/.claude/.credentials.json 2>/dev/null || echo missing" });
        var result = CliProcessHelper.RunAsync(psi, TimeSpan.FromSeconds(WslProbeTimeoutSeconds), CancellationToken.None)
            .GetAwaiter().GetResult();
        return result.Succeeded ? $"wsl:{distro}|{result.Stdout.Trim()}" : $"wsl:{distro}|unavailable";
    }

    private static string FileSignature(string prefix, string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                ? $"{prefix}:{path}|present|{info.Length}|{info.LastWriteTimeUtc.Ticks}"
                : $"{prefix}:{path}|missing";
        }
        catch
        {
            return $"{prefix}:{path}|unavailable";
        }
    }

    private static string DecodeWslText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        int nulls = bytes.Count(static b => b == 0);
        return nulls > bytes.Length / 4
            ? Encoding.Unicode.GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
    }
}
