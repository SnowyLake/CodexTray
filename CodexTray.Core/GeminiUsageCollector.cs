using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CodexTray.Core;

public sealed record GeminiSubscriptionTier(string Name, DateTimeOffset CheckedAt);

public sealed class GeminiUsageSnapshot
{
    public string Source { get; init; } = "agy";

    public DateTimeOffset UpdatedAt { get; init; }

    public GeminiSubscriptionTier? SubscriptionTier { get; init; }

    public UsageLimit? GeminiFiveHour { get; init; }

    public UsageLimit? GeminiWeekly { get; init; }

    public UsageLimit? PartnerFiveHour { get; init; }

    public UsageLimit? PartnerWeekly { get; init; }

    public bool IsAvailable { get; init; }
}

public sealed class GeminiUsageDashboard
{
    public static GeminiUsageDashboard Empty { get; } = new()
    {
        Snapshot = new GeminiUsageSnapshot(),
        StatusMessage = "Gemini usage is unavailable",
    };

    public required GeminiUsageSnapshot Snapshot { get; init; }

    public required string StatusMessage { get; init; }
}

public sealed partial class GeminiUsageCollector
{
    private const int k_FiveHourWindowMinutes = 300;
    private const int k_WeeklyWindowMinutes = 10_080;
    private static readonly Version s_MinimumVersion = new(1, 4, 10);
    private static readonly Version s_MinimumAcpVersion = new(1, 5, 0);
    private static readonly TimeSpan s_TierRefreshInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan[] s_BackoffSteps = [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];
    private readonly string? m_ExecutablePath;
    private readonly TimeSpan m_UsageTimeout;
    private readonly TimeSpan m_AcpTimeout;
    private readonly Func<DateTimeOffset> m_NowProvider;
    private volatile RefreshState m_State = new();

    public GeminiUsageCollector() : this(null, TimeSpan.FromSeconds(20))
    {
    }

    internal GeminiUsageCollector(string? executablePath, TimeSpan usageTimeout, Func<DateTimeOffset>? nowProvider = null, TimeSpan? acpTimeout = null)
    {
        m_ExecutablePath = executablePath;
        m_UsageTimeout = usageTimeout;
        m_AcpTimeout = acpTimeout ?? TimeSpan.FromSeconds(30);
        m_NowProvider = nowProvider ?? (() => DateTimeOffset.Now);
    }

    public void ResetState() => m_State = new RefreshState();

    public async Task<GeminiUsageDashboard> CollectDashboardAsync(bool useAbsoluteResetTime = false, CancellationToken cancellationToken = default, bool forceRefresh = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // WHY: A hide or restore swaps this state so a late result cannot reinstate its tier or backoff.
        RefreshState state = m_State;
        if (!forceRefresh && state.Failure != null && m_NowProvider() < state.RetryAt)
        {
            return state.Failure;
        }

        GeminiUsageDashboard result;
        try
        {
            string? executable = m_ExecutablePath ?? FindExecutable();
            result = executable == null ? Unavailable("Install Antigravity CLI") : await QueryAsync(executable, useAbsoluteResetTime, state, forceRefresh, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = Unavailable("Usage timed out");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode is 2 or 3)
        {
            result = Unavailable("Install Antigravity CLI");
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            result = Unavailable("Install Antigravity CLI");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
        {
            result = Unavailable("Could not run Antigravity CLI");
        }
        catch (JsonException)
        {
            result = Unavailable("Invalid CLI usage response");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (result.Snapshot.IsAvailable)
        {
            state.Failure = null;
            state.Step = 0;
        }
        else
        {
            state.SubscriptionTier = null;
            state.Failure = result;
            state.RetryAt = m_NowProvider() + s_BackoffSteps[state.Step];
            state.Step = Math.Min(state.Step + 1, s_BackoffSteps.Length - 1);
        }

        return result;
    }

    private static string? FindExecutable()
    {
        string[] directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        string installDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin");
        foreach (string entry in directories.Append(installDirectory))
        {
            string candidate = Path.Combine(entry.Trim().Trim('"'), "agy.exe");
            if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private async Task<GeminiUsageDashboard> QueryAsync(string executable, bool useAbsoluteResetTime, RefreshState state, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Unavailable("Could not run Antigravity CLI");
        }

        // WHY: Keep the verified image through both launches so an upgrade or downgrade between /usage and ACP takes effect on the next refresh.
        using SafeFileHandle image = File.OpenHandle(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        executable = GetImagePath(image);
        Version? installed;
        CliOutput usage;
        int exitCode;
        using (CancellationTokenSource usageDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            usageDeadline.CancelAfter(m_UsageTimeout);
            installed = await ReadVersionAsync(executable, image, state, usageDeadline.Token).ConfigureAwait(false);
            if (installed == null || installed < s_MinimumVersion)
            {
                return Unavailable("Update Antigravity CLI");
            }

            const string usageArguments = """-p /usage --output-format json --settings {\"disableSlashCommands\":false} --log-file NUL""";
            (usage, exitCode) = await RunCliAsync(executable, usageArguments, ReadCommandOutputAsync, usageDeadline.Token).ConfigureAwait(false);
            if (exitCode != 0 || usageDeadline.IsCancellationRequested)
            {
                return Unavailable(ClassifyCommandFailure(exitCode, usage.Output, usage.Error, usageDeadline.IsCancellationRequested));
            }
        }
        using JsonDocument document = JsonDocument.Parse(usage.Output);
        JsonElement root = document.RootElement;
        if (StringProperty(root, "status") == "ERROR")
        {
            return Unavailable(ClassifyCommandFailure(exitCode, StringProperty(root, "error"), usage.Error));
        }

        JsonElement command = Property(root, "command");
        JsonElement groups = Property(Property(command, "data"), "groups");
        if (StringProperty(root, "status") != "SUCCESS" || StringProperty(command, "name") != "usage" || groups.ValueKind != JsonValueKind.Array)
        {
            return Unavailable("Invalid CLI usage response");
        }

        DateTimeOffset now = m_NowProvider();
        Dictionary<string, UsageLimit> limits = [];
        foreach (JsonElement group in groups.EnumerateArray())
        {
            JsonElement buckets = Property(group, "buckets");
            if (buckets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement bucket in buckets.EnumerateArray())
            {
                string id = StringProperty(bucket, "id");
                (string name, int minutes) = id switch
                {
                    "gemini-5h" => ("session", k_FiveHourWindowMinutes),
                    "gemini-weekly" => ("weekly", k_WeeklyWindowMinutes),
                    "3p-5h" => ("partner_session", k_FiveHourWindowMinutes),
                    "3p-weekly" => ("partner_weekly", k_WeeklyWindowMinutes),
                    _ => (string.Empty, 0),
                };
                JsonElement fraction = Property(bucket, "remaining_fraction");
                if (minutes == 0 || Property(bucket, "disabled").ValueKind == JsonValueKind.True || fraction.ValueKind != JsonValueKind.Number
                    || !fraction.TryGetDouble(out double remaining) || !double.IsFinite(remaining) || remaining is < 0 or > 1)
                {
                    continue;
                }

                int percent = (int)Math.Round(remaining * 100, MidpointRounding.AwayFromZero);
                JsonElement resetTime = Property(bucket, "reset_time");
                UsageLimit limit = new()
                {
                    Name = name,
                    WindowMinutes = minutes,
                    RemainingPercent = percent,
                    UsedPercent = 100 - percent,
                    ResetsAt = resetTime.ValueKind == JsonValueKind.String && resetTime.TryGetDateTimeOffset(out DateTimeOffset reset) ? Math.Max(0, reset.ToUnixTimeSeconds()) : 0,
                };
                limit.ResetLabel = FormatResetLabel(limit, useAbsoluteResetTime, now);
                limits.TryAdd(id, limit);
            }
        }

        if (limits.Count == 0)
        {
            // Earlier agy versions return a successful empty list in API-key mode without identifying the account type.
            return Unavailable(groups.GetArrayLength() == 0 ? "Check subscription account in agy" : "No supported CLI quota windows");
        }

        if (installed < s_MinimumAcpVersion)
        {
            state.SubscriptionTier = null;
        }
        else if (forceRefresh || state.SubscriptionTier == null || now - state.SubscriptionTier.CheckedAt >= s_TierRefreshInterval)
        {
            // WHY: /usage has no account or tier field. Keep the separate authentication timestamp and let a manual refresh recheck after a switch.
            string? name = await TryReadAcpTierAsync(executable, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            state.SubscriptionTier = name == null ? null : new GeminiSubscriptionTier(name, m_NowProvider());
        }

        return new GeminiUsageDashboard
        {
            Snapshot = new GeminiUsageSnapshot
            {
                UpdatedAt = now,
                SubscriptionTier = state.SubscriptionTier,
                GeminiFiveHour = limits.GetValueOrDefault("gemini-5h"),
                GeminiWeekly = limits.GetValueOrDefault("gemini-weekly"),
                PartnerFiveHour = limits.GetValueOrDefault("3p-5h"),
                PartnerWeekly = limits.GetValueOrDefault("3p-weekly"),
                IsAvailable = true,
            },
            StatusMessage = string.Empty,
        };
    }

    private static JsonElement Property(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) ? value : default;

    private static string StringProperty(JsonElement item, string name) => Property(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : string.Empty;

    private static async Task<Version?> ReadVersionAsync(string executable, SafeFileHandle image, RefreshState state, CancellationToken token)
    {
        CliImage? stamp = GetCliImage(executable, image);
        if (state.VersionCache is { } cached)
        {
            if (cached.Image == stamp)
            {
                return cached.Version;
            }
            state.VersionCache = null;
            state.SubscriptionTier = null;
        }

        var (reply, exitCode) = await RunCliAsync(executable, "--version", ReadCommandOutputAsync, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (exitCode != 0 || !Version.TryParse(reply.Output.Trim(), out Version? version))
        {
            return null;
        }
        if (stamp.HasValue)
        {
            state.VersionCache = (stamp.Value, version);
        }
        return version;
    }

    private sealed record CliOutput(string Output, string Error);

    private static async Task<CliOutput> ReadCommandOutputAsync(StreamWriter input, StreamReader output, StreamReader error)
    {
        input.Close();
        string[] streams = await Task.WhenAll(output.ReadToEndAsync(), error.ReadToEndAsync()).ConfigureAwait(false);
        return new CliOutput(streams[0], streams[1]);
    }

    private static string ClassifyCommandFailure(int exitCode, string output, string error, bool timedOut = false)
    {
        bool Contains(string value) => output.Contains(value, StringComparison.OrdinalIgnoreCase) || error.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Contains("unknown flag") || Contains("flag provided but not defined") || Contains("flags provided but not defined"))
        {
            return "Update Antigravity CLI";
        }
        if (exitCode == 2 && (Contains("GEMINI_API_KEY") || Contains("API key")) && (Contains("not available") || Contains("AI Studio") || Contains("unavailable")))
        {
            return "Sign in with a subscription account";
        }
        if (Contains("authentication required") || Contains("not authenticated") || Contains("not logged in") || Contains("sign in") || Contains("invalid_grant"))
        {
            return "Sign in to Antigravity CLI";
        }
        if (Contains("rate limit") || Contains("too many requests"))
        {
            return "Usage rate limited";
        }
        return timedOut ? "Usage timed out" : "Antigravity CLI query failed";
    }

    private static GeminiUsageDashboard Unavailable(string message) => new()
    {
        Snapshot = new GeminiUsageSnapshot { UpdatedAt = DateTimeOffset.Now },
        StatusMessage = message,
    };

    private sealed class RefreshState
    {
        public (CliImage Image, Version Version)? VersionCache;
        public GeminiUsageDashboard? Failure;
        public DateTimeOffset RetryAt;
        public int Step;
        public GeminiSubscriptionTier? SubscriptionTier;
    }

    /// <summary>
    /// Builds the Gemini 5-hour Session value exposed to monitor plugins.
    /// </summary>
    public static GeminiPluginUsage BuildPluginUsage(GeminiUsageDashboard dashboard)
    {
        GeminiUsageSnapshot snapshot = dashboard.Snapshot;
        UsageLimit? fiveHour = snapshot.IsAvailable ? snapshot.GeminiFiveHour : null;
        if (fiveHour == null)
        {
            return new GeminiPluginUsage(
                new UsageLimit { Name = "session", UsedPercent = 100, RemainingPercent = 0 },
                CodexTrayDefaults.UnavailableDisplay);
        }

        int remainingPercent = Math.Clamp(fiveHour.RemainingPercent, 0, 100);
        int usedPercent = 100 - remainingPercent;
        return new GeminiPluginUsage(
            new UsageLimit
            {
                Name = "session",
                UsedPercent = usedPercent,
                RemainingPercent = remainingPercent,
            },
            $"{remainingPercent}%");
    }

    /// <summary>
    /// Formats a reset label for one Gemini quota window according to absolute or countdown display mode.
    /// </summary>
    public static string FormatResetLabel(UsageLimit limit, bool useAbsoluteResetTime, DateTimeOffset now)
    {
        if (limit.ResetsAt <= 0)
        {
            return "unknown";
        }

        if (limit.WindowMinutes > 0 && limit.WindowMinutes <= k_FiveHourWindowMinutes)
        {
            if (useAbsoluteResetTime)
            {
                return DateTimeOffset.FromUnixTimeSeconds(limit.ResetsAt).ToOffset(now.Offset).ToString("HH:mm", CultureInfo.InvariantCulture);
            }

            TimeSpan remaining = UsageLimit.GetRemainingTime(limit.ResetsAt, now);
            long hours = (long)Math.Floor(remaining.TotalHours);
            return string.Create(CultureInfo.InvariantCulture, $"{hours}h{remaining.Minutes:D2}m");
        }

        return useAbsoluteResetTime
            ? UsageLimit.FormatResetDate(limit.ResetsAt, now)
            : UsageLimit.FormatResetLabel(limit.ResetsAt, now);
    }
}
