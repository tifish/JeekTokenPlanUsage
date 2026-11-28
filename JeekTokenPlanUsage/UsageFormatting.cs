using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// T3 Code pace classification for a usage window: spending faster than, matching,
/// or slower than the elapsed portion of the window.
internal enum LimitPace
{
    Ahead,
    On,
    Under,
}

/// Formatting and T3 Code pace-calculation helpers shared by the tray tooltip,
/// taskbar widget, and details popup.
internal static class UsageFormatting
{
    public readonly record struct ResetDisplay(string Remaining, string Absolute);

    public static double RemainingPercentExact(double usedPercent) =>
        Math.Clamp(100.0 - usedPercent, 0.0, 100.0);

    public static int RemainingPercent(double usedPercent) =>
        (int)Math.Round(RemainingPercentExact(usedPercent));

    public static double? ElapsedShare(UsageMetric metric, DateTimeOffset now)
    {
        if (metric.ResetsAt is null || metric.WindowDurationMinutes is not > 0)
            return null;
        double lengthMs = metric.WindowDurationMinutes.Value * 60_000.0;
        double remainingMs = (metric.ResetsAt.Value - now).TotalMilliseconds;
        return Math.Clamp((lengthMs - remainingMs) / lengthMs, 0.0, 1.0);
    }

    /// Remaining percentage of the window's time — where an even-pace tick sits
    /// on a "remaining quota" progress bar (matches T3 Code's paceRemainingPercent).
    public static int? PaceRemainingPercent(UsageMetric metric, DateTimeOffset now)
    {
        double? elapsed = ElapsedShare(metric, now);
        return elapsed is double e ? (int)Math.Round((1.0 - e) * 100.0) : null;
    }

    public static LimitPace? PaceOf(UsageMetric metric, DateTimeOffset now)
    {
        double? elapsed = ElapsedShare(metric, now);
        if (elapsed is not double e)
            return null;
        double gap = Math.Clamp(metric.Utilization, 0.0, 100.0) - e * 100.0;
        if (gap > 5.0)
            return LimitPace.Ahead;
        if (gap < -5.0)
            return LimitPace.Under;
        return LimitPace.On;
    }

    public static ResetDisplay? FormatResetParts(DateTimeOffset? reset, bool longDate, DateTimeOffset? nowOverride = null)
    {
        if (reset is null)
            return null;
        DateTimeOffset now = nowOverride ?? DateTimeOffset.Now;
        DateTimeOffset local = reset.Value.ToLocalTime();
        string absolute = longDate ? local.ToString("MM-dd HH:mm") : local.ToString("HH:mm");
        return new ResetDisplay(FormatRemaining(reset.Value - now), absolute);
    }

    public static string FormatRefillPill(DateTimeOffset? reset, DateTimeOffset? nowOverride = null)
    {
        if (reset is null)
            return string.Empty;
        TimeSpan remaining = reset.Value - (nowOverride ?? DateTimeOffset.Now);
        if (remaining <= TimeSpan.Zero)
            return $"↻ {Strings.Panel_ResetsNow}";
        if (remaining < TimeSpan.FromMinutes(1))
            return "↻ <1m";
        return $"↻ {FormatRemaining(remaining)}";
    }

    public static string FormatReset(DateTimeOffset? reset, bool longDate)
    {
        if (FormatResetParts(reset, longDate) is not { } display)
            return "?";
        return string.Format(
            Strings.Tray_ResetFormat,
            display.Remaining,
            display.Absolute);
    }

    public static string FormatResetAligned(DateTimeOffset? reset, bool longDate, int remainingWidth)
    {
        if (FormatResetParts(reset, longDate) is not { } display)
            return "?";
        return string.Format(
            Strings.Tray_ResetFormat,
            display.Remaining.PadRight(remainingWidth),
            display.Absolute);
    }

    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return "0m";
        int days = remaining.Days;
        int hours = remaining.Hours;
        int minutes = remaining.Minutes;
        if (days > 0)
            return $"{days}d {hours}h";
        if (hours > 0)
            return $"{hours}h {minutes}m";
        return $"{Math.Max(1, minutes)}m";
    }

    /// Like FormatRemaining but shows only the largest non-zero unit (e.g. "2d",
    /// "5h", "45m"), trading precision for width — used by the taskbar widget.
    public static string FormatRemainingShort(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return "0m";
        if (remaining.Days > 0)
            return $"{remaining.Days}d";
        if (remaining.Hours > 0)
            return $"{remaining.Hours}h";
        return $"{Math.Max(1, remaining.Minutes)}m";
    }
}
