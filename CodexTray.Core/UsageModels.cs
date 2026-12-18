using System.Globalization;
using System.Text.Json.Serialization;

namespace CodexTray.Core;

public sealed class UsageResponse
{
    [JsonPropertyName("available")]
    public bool Available { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "none";

    [JsonPropertyName("plan_type")]
    public string PlanType { get; set; } = "unknown";

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;

    [JsonPropertyName("limits")]
    public UsageLimits Limits { get; set; } = new();

    [JsonPropertyName("reset_credits")]
    public ResetCredits ResetCredits { get; set; } = new();

    [JsonPropertyName("display")]
    public UsageDisplay Display { get; set; } = new();
}

public sealed class UsageLimits
{
    [JsonIgnore]
    public UsageLimit Session { get; set; } = new() { Name = "session" };

    [JsonPropertyName("codex_weekly")]
    public UsageLimit Weekly { get; set; } = new() { Name = "weekly", RemainingPercent = 0 };

    [JsonPropertyName("grok_weekly")]
    public UsageLimit GrokWeekly { get; set; } = new() { Name = "weekly", RemainingPercent = 0 };

    [JsonPropertyName("gemini_session")]
    public UsageLimit GeminiSession { get; set; } = new() { Name = "session", RemainingPercent = 0 };

    [JsonPropertyName("opencode_session")]
    public UsageLimit OpenCodeSession { get; set; } = new() { Name = "session", RemainingPercent = 0 };
}

public sealed class UsageLimit
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("used_percent")]
    public int UsedPercent { get; set; }

    [JsonPropertyName("remaining_percent")]
    public int RemainingPercent { get; set; } = 100;

    [JsonPropertyName("window_minutes")]
    public int WindowMinutes { get; set; }

    [JsonPropertyName("resets_at")]
    public long ResetsAt { get; set; }

    [JsonPropertyName("reset_at_local")]
    public string ResetAtLocal { get; set; } = string.Empty;

    [JsonPropertyName("reset_time")]
    public string ResetTime { get; set; } = "unknown";

    [JsonPropertyName("reset_label")]
    public string ResetLabel { get; set; } = string.Empty;

    internal static UsageLimit Unavailable(string name) => new() { Name = name, UsedPercent = 100, RemainingPercent = 0 };

    internal static string FormatResetClock(long epochSeconds, DateTimeOffset now)
    {
        return epochSeconds <= 0
            ? "unknown"
            : DateTimeOffset.FromUnixTimeSeconds(epochSeconds).ToOffset(now.Offset).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    internal static string FormatSessionResetLabel(long epochSeconds, DateTimeOffset now)
    {
        if (epochSeconds <= 0)
        {
            return "unknown";
        }

        TimeSpan remaining = GetRemainingTime(epochSeconds, now);
        return string.Create(CultureInfo.InvariantCulture, $"{(long)Math.Floor(remaining.TotalHours)}h{remaining.Minutes:D2}m");
    }

    internal static string FormatWindowResetLabel(UsageLimit limit, bool useAbsoluteResetTime, DateTimeOffset now, int shortWindowMinutes)
    {
        if (limit.ResetsAt <= 0)
        {
            return "unknown";
        }

        if (limit.WindowMinutes > 0 && limit.WindowMinutes <= shortWindowMinutes)
        {
            return useAbsoluteResetTime
                ? FormatResetClock(limit.ResetsAt, now)
                : FormatSessionResetLabel(limit.ResetsAt, now);
        }

        return useAbsoluteResetTime
            ? FormatResetDate(limit.ResetsAt, now)
            : FormatResetLabel(limit.ResetsAt, now);
    }

    /// <summary>
    /// Formats a reset epoch as a countdown label.
    /// </summary>
    public static string FormatResetLabel(long epochSeconds, DateTimeOffset now)
    {
        if (epochSeconds <= 0)
        {
            return "unknown";
        }

        TimeSpan remaining = GetRemainingTime(epochSeconds, now);
        long days = (long)Math.Floor(remaining.TotalDays);
        return string.Create(CultureInfo.InvariantCulture, $"{days}d{remaining.Hours:D2}h");
    }

    /// <summary>
    /// Formats a reset epoch as an absolute local month-day label.
    /// </summary>
    public static string FormatResetDate(long epochSeconds, DateTimeOffset now)
    {
        if (epochSeconds <= 0)
        {
            return "unknown";
        }

        return DateTimeOffset.FromUnixTimeSeconds(epochSeconds).ToOffset(now.Offset).ToString("MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gets the non-negative remaining time until a reset epoch.
    /// </summary>
    internal static TimeSpan GetRemainingTime(long epochSeconds, DateTimeOffset now)
    {
        DateTimeOffset resetAt = DateTimeOffset.FromUnixTimeSeconds(epochSeconds).ToOffset(now.Offset);
        TimeSpan remaining = resetAt - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }
}

public sealed class ResetCredits
{
    [JsonIgnore]
    public string Error { get; set; } = string.Empty;

    [JsonPropertyName("available")]
    public bool Available { get; set; }

    [JsonPropertyName("available_count")]
    public int AvailableCount { get; set; }

    [JsonPropertyName("nearest_expiry_local")]
    public string NearestExpiryLocal { get; set; } = "N/A";

    [JsonPropertyName("other_expiries_local")]
    public string OtherExpiriesLocal { get; set; } = string.Empty;
}

public sealed class UsageDisplay
{
    [JsonPropertyName("codex_weekly")]
    public string Weekly { get; set; } = CodexTrayDefaults.UnavailableDisplay;

    [JsonPropertyName("grok_weekly")]
    public string GrokWeekly { get; set; } = CodexTrayDefaults.UnavailableDisplay;

    [JsonPropertyName("gemini_session")]
    public string GeminiSession { get; set; } = CodexTrayDefaults.UnavailableDisplay;

    [JsonPropertyName("opencode_session")]
    public string OpenCodeSession { get; set; } = CodexTrayDefaults.UnavailableDisplay;

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = CodexTrayDefaults.UnavailableDisplay;
}

public sealed record GrokPluginUsage(UsageLimit Weekly, string Display);

public sealed record GeminiPluginUsage(UsageLimit Session, string Display);

public sealed record OpenCodePluginUsage(UsageLimit Session, string Display);
