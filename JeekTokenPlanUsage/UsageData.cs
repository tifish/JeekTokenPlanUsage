namespace JeekTokenPlanUsage;

/// A single usage window (e.g. 5-hour or weekly).
public sealed record UsageMetric(
    double Utilization,
    DateTimeOffset? ResetsAt,
    int? WindowDurationMinutes = null);

/// A named usage window for rich panel display and MCP output.
public sealed record UsageWindow(
    string Id,
    string Label,
    UsageMetric Metric,
    bool LongDate = false);

public enum UsageErrorKind
{
    Auth,
}

/// One provider's full snapshot: primary/secondary slots for tray icons and
/// taskbar widget, plus an optional full window list for the details panel.
public sealed class UsageSnapshot
{
    public UsageMetric? FiveHour { get; init; }
    public UsageMetric? Weekly { get; init; }
    public IReadOnlyList<UsageWindow>? Windows { get; init; }

    /// Non-null when the latest refresh failed; describes why.
    public string? Error { get; init; }
    public UsageErrorKind? ErrorKind { get; init; }

    /// When this snapshot's underlying data was produced (UTC).
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public static UsageSnapshot FromError(string message, UsageErrorKind? kind = null) =>
        new() { Error = message, ErrorKind = kind };
}

public interface IUsageProvider
{
    string Name { get; }
    Task<UsageSnapshot> GetUsageAsync(CancellationToken ct);
}
