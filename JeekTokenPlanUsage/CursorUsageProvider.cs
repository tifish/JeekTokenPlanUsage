using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using JeekTokenPlanUsage.Resources;
using Microsoft.Data.Sqlite;

namespace JeekTokenPlanUsage;

/// Reads Cursor usage using CLI/local credentials (CURSOR_AUTH_TOKEN,
/// ~/.cursor/cli-config.json, or Cursor IDE's state.vscdb).
/// Primary path mirrors T3 Code's Connect RPC call to
/// `api2.cursor.sh/aiserver.v1.DashboardService/GetCurrentPeriodUsage`, which
/// returns billing cycle bounds and all plan usage pools in one request.
/// Falls back to cursor.com's dashboard cookie endpoint when needed.
public sealed class CursorUsageProvider : IUsageProvider
{
    private const string DefaultApiEndpoint = "https://api2.cursor.sh";
    private const string ConnectUsagePath = "/aiserver.v1.DashboardService/GetCurrentPeriodUsage";
    private const string DashboardUsageUrl = "https://cursor.com/api/dashboard/get-current-period-usage";
    private const string LegacyUsageUrl = "https://cursor.com/api/usage";
    private const string DashboardReferer = "https://cursor.com/dashboard?tab=spending";

    private static readonly string CliConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".cursor", "cli-config.json");

    private static readonly string StateDbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Cursor", "User", "globalStorage", "state.vscdb");

    public static bool HasLocalCredentials() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CURSOR_AUTH_TOKEN"))
        || File.Exists(StateDbPath)
        || File.Exists(CliConfigPath);

    private readonly HttpClient _http;

    public CursorUsageProvider()
    {
        _http = new HttpClient(AppProxy.CreateHandler()) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    public string Name => "Cursor";

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken ct)
    {
        (string? token, string? credError) = ResolveAccessToken();
        if (token is null)
            return UsageSnapshot.FromError(credError ?? Strings.Cursor_ReadCredFailed, UsageErrorKind.Auth);

        // Primary path: T3 Code's CLI Connect RPC endpoint (single call with cycle start/end).
        (UsageSnapshot? connectSnap, bool connectAuthFailed, string? connectError) =
            await TryFetchConnectUsageAsync(token, ct);
        if (connectSnap is not null)
            return connectSnap;

        // Fallback: cookie-based dashboard API when we have a JWT carrying `sub`.
        if (TryExtractUserId(token, out string? userId, out _))
        {
            string sessionToken = $"{userId}%3A%3A{token}";
            Task<(string? body, string? error, bool authFailed)> usageTask = FetchDashboardUsageAsync(sessionToken, ct);
            Task<(DateTimeOffset? reset, int? durationMins)> resetTask = FetchBillingCycleAsync(sessionToken, userId!, ct);

            (string? body, string? error, bool authFailed) = await usageTask;
            if (body is not null)
            {
                (DateTimeOffset? reset, int? durationMins) = await resetTask;
                return ParseDashboardUsage(body, reset, durationMins);
            }
            if (authFailed)
                return UsageSnapshot.FromError(Strings.Cursor_TokenInvalid, UsageErrorKind.Auth);
            if (error is not null)
                return UsageSnapshot.FromError(error);
        }

        if (connectAuthFailed)
            return UsageSnapshot.FromError(Strings.Cursor_TokenInvalid, UsageErrorKind.Auth);
        return UsageSnapshot.FromError(connectError ?? Strings.Error_FetchUsage);
    }

    private async Task<(UsageSnapshot? Snap, bool AuthFailed, string? Error)> TryFetchConnectUsageAsync(
        string token,
        CancellationToken ct)
    {
        string? endpoint = Environment.GetEnvironmentVariable("CURSOR_API_ENDPOINT")?.Trim();
        if (string.IsNullOrEmpty(endpoint))
            endpoint = DefaultApiEndpoint;
        endpoint = endpoint.TrimEnd('/');

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint + ConnectUsagePath)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("connect-protocol-version", "1");
        req.Headers.TryAddWithoutValidation("x-cursor-client-type", "cli");

        try
        {
            using HttpResponseMessage resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (null, true, Strings.Cursor_TokenInvalid);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                return (null, false, Strings.Error_RateLimit429);
            if (!resp.IsSuccessStatusCode)
                return (null, false, $"HTTP {(int)resp.StatusCode}");

            string body = await resp.Content.ReadAsStringAsync(ct);
            UsageSnapshot snap = ParseConnectUsageResponse(body);
            return snap.Error is null ? (snap, false, null) : (null, false, snap.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, false, string.Format(Strings.Error_NetworkFormat, ex.Message));
        }
    }

    private async Task<(string? body, string? error, bool authFailed)> FetchDashboardUsageAsync(
        string sessionToken,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, DashboardUsageUrl)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Cookie", $"WorkosCursorSessionToken={sessionToken}");
        req.Headers.TryAddWithoutValidation("Origin", "https://cursor.com");
        req.Headers.Referrer = new Uri(DashboardReferer);
        req.Headers.Accept.ParseAdd("*/*");

        try
        {
            using HttpResponseMessage resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (null, Strings.Cursor_TokenInvalid, true);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                return (null, Strings.Error_RateLimit429, false);
            if (!resp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)resp.StatusCode}", false);

            return (await resp.Content.ReadAsStringAsync(ct), null, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, string.Format(Strings.Error_NetworkFormat, ex.Message), false);
        }
    }

    private async Task<(DateTimeOffset? Reset, int? DurationMins)> FetchBillingCycleAsync(
        string sessionToken,
        string userId,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{LegacyUsageUrl}?user={Uri.EscapeDataString(userId)}");
            req.Headers.TryAddWithoutValidation("Cookie", $"WorkosCursorSessionToken={sessionToken}");

            using HttpResponseMessage resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return (null, null);

            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("startOfMonth", out JsonElement som)
                || som.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(som.GetString(), out DateTimeOffset start))
                return (null, null);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset next = start;
            while (next <= now)
                next = next.AddMonths(1);
            DateTimeOffset prev = next.AddMonths(-1);
            int durationMins = Math.Max(1, (int)Math.Round((next - prev).TotalMinutes));
            return (next, durationMins);
        }
        catch
        {
            return (null, null);
        }
    }

    /// Parses Cursor's `GetCurrentPeriodUsage` Connect RPC JSON response.
    /// Exposed internally for Debug MCP parser probes.
    internal static UsageSnapshot ParseConnectUsageResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            long? startMs = ReadUnixMs(doc.RootElement, "billingCycleStart");
            long? endMs = ReadUnixMs(doc.RootElement, "billingCycleEnd");
            DateTimeOffset? reset = endMs is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(endMs.Value) : null;
            int? durationMins = startMs is > 0 && endMs is > 0 && endMs > startMs
                ? Math.Max(1, (int)Math.Round((endMs.Value - startMs.Value) / 60_000.0))
                : null;
            return ParsePlanUsageElement(doc.RootElement, reset, durationMins);
        }
        catch (JsonException ex)
        {
            return UsageSnapshot.FromError(string.Format(Strings.Error_ParseFormat, ex.Message));
        }
    }

    private static UsageSnapshot ParseDashboardUsage(string body, DateTimeOffset? reset, int? durationMins)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return ParsePlanUsageElement(doc.RootElement, reset, durationMins);
        }
        catch (JsonException ex)
        {
            return UsageSnapshot.FromError(string.Format(Strings.Error_ParseFormat, ex.Message));
        }
    }

    private static UsageSnapshot ParsePlanUsageElement(JsonElement root, DateTimeOffset? reset, int? durationMins)
    {
        if (!root.TryGetProperty("planUsage", out JsonElement plan) || plan.ValueKind != JsonValueKind.Object)
            return UsageSnapshot.FromError(Strings.Cursor_ResponseMissingPlan);

        UsageMetric? auto = ReadPercent(plan, "autoPercentUsed", reset, durationMins);
        UsageMetric? api = ReadPercent(plan, "apiPercentUsed", reset, durationMins);
        UsageMetric? total = ReadPercent(plan, "totalPercentUsed", reset, durationMins);

        var windows = new List<UsageWindow>();
        if (auto is not null)
            windows.Add(new UsageWindow("autoPercentUsed", Strings.Cursor_WindowAuto, auto, LongDate: true));
        if (api is not null)
            windows.Add(new UsageWindow("apiPercentUsed", Strings.Cursor_WindowApi, api, LongDate: true));
        if (total is not null && windows.Count == 0)
            windows.Add(new UsageWindow("totalPercentUsed", Strings.Cursor_WindowOverall, total, LongDate: true));

        if (windows.Count == 0)
            return UsageSnapshot.FromError(Strings.Cursor_ResponseMissingPlan);

        return new UsageSnapshot
        {
            FiveHour = auto ?? total,
            Weekly = api ?? total,
            Windows = windows,
        };
    }

    private static UsageMetric? ReadPercent(JsonElement plan, string property, DateTimeOffset? reset, int? durationMins)
    {
        if (!plan.TryGetProperty(property, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            return null;
        return new UsageMetric(Math.Clamp(el.GetDouble(), 0, 100), reset, durationMins);
    }

    private static long? ReadUnixMs(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out JsonElement el))
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long num))
            return num;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long parsed))
            return parsed;
        return null;
    }

    private static (string? Token, string? Error) ResolveAccessToken()
    {
        string? envToken = Environment.GetEnvironmentVariable("CURSOR_AUTH_TOKEN")?.Trim();
        if (!string.IsNullOrEmpty(envToken))
            return (envToken, null);

        string? cliToken = TryReadCliConfigToken();
        if (!string.IsNullOrEmpty(cliToken))
            return (cliToken, null);

        return ReadStateDbAccessToken();
    }

    private static string? TryReadCliConfigToken()
    {
        if (!File.Exists(CliConfigPath))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(CliConfigPath));
            if (doc.RootElement.TryGetProperty("authInfo", out JsonElement auth) && auth.ValueKind == JsonValueKind.Object)
            {
                foreach (string key in new[] { "accessToken", "token", "authToken" })
                {
                    if (auth.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.String)
                    {
                        string? value = el.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(value))
                            return value;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static (string? Token, string? Error) ReadStateDbAccessToken()
    {
        if (!File.Exists(StateDbPath))
            return (null, Strings.Cursor_DbNotFound);

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = StateDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        try
        {
            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM ItemTable WHERE key = 'cursorAuth/accessToken'";
            string? token = cmd.ExecuteScalar() as string;
            return string.IsNullOrEmpty(token)
                ? (null, Strings.Cursor_CredEmpty)
                : (token, null);
        }
        catch (Exception ex)
        {
            return (null, string.Format(Strings.Cursor_ReadCredFailedFormat, ex.Message));
        }
    }

    private static bool TryExtractUserId(string jwt, out string? userId, out string? error)
    {
        userId = null;
        error = null;
        string[] parts = jwt.Split('.');
        if (parts.Length < 2)
        {
            error = Strings.Jwt_Invalid;
            return false;
        }

        try
        {
            byte[] payloadBytes = Base64UrlDecode(parts[1]);
            using var doc = JsonDocument.Parse(payloadBytes);
            if (!doc.RootElement.TryGetProperty("sub", out JsonElement sub) || sub.ValueKind != JsonValueKind.String)
            {
                error = Strings.Jwt_MissingSub;
                return false;
            }
            string? subValue = sub.GetString();
            if (string.IsNullOrEmpty(subValue))
            {
                error = Strings.Jwt_EmptySub;
                return false;
            }
            int bar = subValue.IndexOf('|');
            userId = bar >= 0 ? subValue[(bar + 1)..] : subValue;
            return !string.IsNullOrEmpty(userId);
        }
        catch (Exception ex)
        {
            error = string.Format(Strings.Jwt_ParseFailedFormat, ex.Message);
            return false;
        }
    }

    private static byte[] Base64UrlDecode(string s)
    {
        string padded = s.Replace('-', '+').Replace('_', '/');
        int rem = padded.Length % 4;
        if (rem > 0) padded += new string('=', 4 - rem);
        return Convert.FromBase64String(padded);
    }
}
