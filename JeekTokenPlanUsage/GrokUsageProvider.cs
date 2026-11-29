using System.Diagnostics;
using System.Text.Json;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Reads Grok (SuperGrok / Grok Build) usage via the Grok CLI ACP stdio server
/// (`grok agent stdio` -> JSON-RPC `initialize` -> `_x.ai/billing`), avoiding
/// direct HTTP calls and manual auth.json token management.
public sealed class GrokUsageProvider : IUsageProvider
{
    private const int WeeklyDurationMinutes = 7 * 24 * 60;
    private const int MonthlyDurationMinutes = 30 * 24 * 60;
    private const int ProbeTimeoutSeconds = 25;

    private static readonly Uri ProxyProbeUri = new("https://cli-chat-proxy.grok.com/");

    private static readonly string AuthPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".grok",
        "auth.json");

    public static bool HasLocalCredentials() =>
        ResolveGrokPath() is not null && File.Exists(AuthPath);

    public static string CredentialWatchSignature()
    {
        try
        {
            var info = new FileInfo(AuthPath);
            if (!info.Exists)
                return $"grok:{AuthPath}|missing";

            return $"grok:{AuthPath}|present|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return $"grok:{AuthPath}|unavailable";
        }
    }

    public string Name => "Grok";

    internal static ProcessStartInfo CreateStartInfo(string grokPath) =>
        CliProcessHelper.CreateStartInfo(
            grokPath,
            new[] { "agent", "stdio" },
            ProxyProbeUri);

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken ct)
    {
        string? grokPath = ResolveGrokPath();
        if (grokPath is null)
        {
            Log.Warn("Grok CLI not found");
            return UsageSnapshot.FromError(Strings.Grok_CliNotFound);
        }

        Log.Info($"Grok usage probe via CLI stdio: {Path.GetFileName(grokPath)} agent stdio");
        ProcessStartInfo psi = CreateStartInfo(grokPath);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return UsageSnapshot.FromError(Strings.Error_FetchUsage);
        }
        catch (Exception ex)
        {
            Log.Warn($"Grok CLI start failed: {ex.Message}");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_StartFailedFormat, "grok", ex.Message));
        }

        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ProbeTimeoutSeconds));

        try
        {
            await WriteLineAsync(
                process.StandardInput,
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientInfo\":{\"name\":\"JeekTokenPlanUsage\",\"version\":\"1.0\"},\"clientCapabilities\":{}}}",
                timeoutCts.Token);

            JsonDocument? initResp = await ReadJsonRpcResponseAsync(process.StandardOutput, 1, timeoutCts.Token);
            if (initResp is null)
                return BuildExitError(process, await SafeReadStderrAsync(stderrTask));
            initResp.Dispose();

            await WriteLineAsync(
                process.StandardInput,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"_x.ai/billing\",\"params\":{}}",
                timeoutCts.Token);

            JsonDocument? billingResp = await ReadJsonRpcResponseAsync(process.StandardOutput, 2, timeoutCts.Token);
            if (billingResp is null)
                return BuildExitError(process, await SafeReadStderrAsync(stderrTask));

            using (billingResp)
            {
                UsageSnapshot snap = ParseBillingRpcElement(billingResp.RootElement);
                if (snap.Error is null)
                {
                    double primary = snap.FiveHour?.Utilization ?? -1;
                    Log.Info($"Grok CLI usage refreshed: primary={primary:0.##}% windows={snap.Windows?.Count ?? 0}");
                }
                else
                {
                    Log.Warn($"Grok CLI usage returned error: {snap.Error}");
                }
                return snap;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn("Grok CLI stdio probe timed out");
            return UsageSnapshot.FromError(string.Format(Strings.Cli_TimeoutFormat, "grok"));
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            CliProcessHelper.TryKillProcessTree(process);
        }
    }

    /// Parses a JSON-RPC response from `grok agent stdio` `_x.ai/billing`.
    /// Exposed internally for Debug MCP parser probes.
    internal static UsageSnapshot ParseBillingRpcResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseBillingRpcElement(doc.RootElement);
        }
        catch (JsonException ex)
        {
            return UsageSnapshot.FromError(string.Format(Strings.Error_ParseFormat, ex.Message));
        }
    }

    private static UsageSnapshot ParseBillingRpcElement(JsonElement root)
    {
        if (root.TryGetProperty("error", out JsonElement errObj) && errObj.ValueKind == JsonValueKind.Object)
        {
            string message = errObj.TryGetProperty("message", out JsonElement msg) && msg.ValueKind == JsonValueKind.String
                ? msg.GetString() ?? Strings.Error_FetchUsage
                : Strings.Error_FetchUsage;
            if (IsAuthText(message))
                return UsageSnapshot.FromError(Strings.Grok_TokenInvalid, UsageErrorKind.Auth);
            return UsageSnapshot.FromError(CliProcessHelper.TrimSnippet(message, 120));
        }

        JsonElement payload = root.TryGetProperty("result", out JsonElement res) && res.ValueKind == JsonValueKind.Object
            ? res
            : root;

        if (!payload.TryGetProperty("config", out JsonElement config) || config.ValueKind != JsonValueKind.Object)
            return UsageSnapshot.FromError(Strings.Grok_ResponseMissingConfig);

        UsageMetric? primary = ParseCurrentPeriodWindow(config, out string primaryId, out string primaryLabel);
        UsageMetric? monthly = ParseMonthlyCreditsWindow(config);

        var windows = new List<UsageWindow>();
        if (primary is not null)
            windows.Add(new UsageWindow(primaryId, primaryLabel, primary, LongDate: true));
        if (monthly is not null)
            windows.Add(new UsageWindow("monthly", Strings.Window_Monthly, monthly, LongDate: true));

        if (windows.Count == 0)
            return UsageSnapshot.FromError(Strings.Grok_ResponseMissingConfig);

        return new UsageSnapshot
        {
            FiveHour = primary ?? monthly,
            Weekly = monthly,
            Windows = windows,
        };
    }

    private static UsageMetric? ParseCurrentPeriodWindow(
        JsonElement config,
        out string id,
        out string label)
    {
        id = "weekly";
        label = Strings.Window_Weekly;

        double percent = 0;
        bool hasPercentField = false;
        if (TryReadNumber(config, "creditUsagePercent", out double p))
        {
            percent = p;
            hasPercentField = true;
        }
        else if (TryReadWrappedNumber(config, "creditUsagePercent", out double wrapped))
        {
            percent = wrapped;
            hasPercentField = true;
        }

        DateTimeOffset? reset = null;
        int durationMins = WeeklyDurationMinutes;
        bool hasPeriod = false;

        if (config.TryGetProperty("currentPeriod", out JsonElement period) && period.ValueKind == JsonValueKind.Object)
        {
            hasPeriod = true;
            if (period.TryGetProperty("type", out JsonElement typeEl) && typeEl.ValueKind == JsonValueKind.String)
            {
                string type = typeEl.GetString() ?? string.Empty;
                if (type.Contains("MONTHLY", StringComparison.OrdinalIgnoreCase))
                {
                    id = "monthly_period";
                    label = Strings.Window_Monthly;
                    durationMins = MonthlyDurationMinutes;
                }
            }

            DateTimeOffset? startAt = ReadIsoDate(period, "start");
            DateTimeOffset? endAt = ReadIsoDate(period, "end");
            if (endAt is { } e)
            {
                reset = e;
                if (startAt is { } s && e > s)
                    durationMins = Math.Max(1, (int)Math.Round((e - s).TotalMinutes));
            }
        }

        if (reset is null)
        {
            DateTimeOffset? startAt = ReadIsoDate(config, "billingPeriodStart");
            DateTimeOffset? endAt = ReadIsoDate(config, "billingPeriodEnd");
            if (endAt is { } e)
            {
                reset = e;
                if (startAt is { } s && e > s)
                    durationMins = Math.Max(1, (int)Math.Round((e - s).TotalMinutes));
            }
        }

        if (!hasPeriod && !hasPercentField)
            return null;

        return new UsageMetric(Math.Clamp(percent, 0, 100), reset, durationMins);
    }

    private static UsageMetric? ParseMonthlyCreditsWindow(JsonElement config)
    {
        if (!TryReadWrappedNumber(config, "monthlyLimit", out double limit) || limit <= 0)
            return null;
        if (!TryReadWrappedNumber(config, "used", out double used))
            used = 0;

        double percent = Math.Clamp(used / limit * 100.0, 0, 100);
        DateTimeOffset? startAt = ReadIsoDate(config, "billingPeriodStart");
        DateTimeOffset? endAt = ReadIsoDate(config, "billingPeriodEnd");
        int durationMins = MonthlyDurationMinutes;
        if (startAt is { } s && endAt is { } e && e > s)
            durationMins = Math.Max(1, (int)Math.Round((e - s).TotalMinutes));

        return new UsageMetric(percent, endAt, durationMins);
    }

    private static DateTimeOffset? ReadIsoDate(JsonElement obj, string property)
    {
        if (obj.TryGetProperty(property, out JsonElement el)
            && el.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(el.GetString(), out DateTimeOffset dt))
            return dt;
        return null;
    }

    private static bool TryReadNumber(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            return false;
        value = el.GetDouble();
        return true;
    }

    private static bool TryReadWrappedNumber(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out JsonElement el))
            return false;
        if (el.ValueKind == JsonValueKind.Number)
        {
            value = el.GetDouble();
            return true;
        }
        if (el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty("val", out JsonElement val)
            && val.ValueKind == JsonValueKind.Number)
        {
            value = val.GetDouble();
            return true;
        }
        return false;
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
                // Ignore non-JSON diagnostic lines.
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
            return UsageSnapshot.FromError(Strings.Grok_TokenInvalid, UsageErrorKind.Auth);
        if (!string.IsNullOrEmpty(snippet))
            return UsageSnapshot.FromError(snippet);
        int code = process.HasExited ? process.ExitCode : -1;
        return UsageSnapshot.FromError(string.Format(Strings.Cli_FailedFormat, "grok", code));
    }

    private static bool IsAuthText(string text) =>
        text.Contains("login", StringComparison.OrdinalIgnoreCase)
        || text.Contains("auth", StringComparison.OrdinalIgnoreCase)
        || text.Contains("401", StringComparison.OrdinalIgnoreCase)
        || text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
        || text.Contains("sign in", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveGrokPath()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return CliProcessHelper.ResolveExecutable(
            new[]
            {
                Path.Combine(user, ".grok", "bin", "grok.exe"),
                Path.Combine(user, ".grok", "bin", "agent.exe"),
            },
            new[] { "grok.exe", "grok.cmd", "grok" });
    }
}
