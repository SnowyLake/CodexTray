namespace CodexTray.Core;

internal sealed class TokenCostPeriodAccumulator
{
    private readonly DateTimeOffset m_AsOf;
    private readonly DateTimeOffset m_LastTwentyFourHoursStart;
    private readonly DateTime m_Today;
    private readonly DateTime m_LastSevenDaysStart;
    private readonly DateTime m_LastThirtyDaysStart;
    private readonly DateTime m_CurrentWeekStart;
    private readonly DateTime m_CurrentMonthStart;
    private readonly DateTime m_CurrentYearStart;
    private readonly PeriodAccumulator[] m_LastThirtyDaysDailyPeriods;
    private readonly PeriodAccumulator[] m_CurrentMonthDailyPeriods;
    private readonly Dictionary<string, PeriodSet> m_ModelPeriods = new(StringComparer.OrdinalIgnoreCase);
    private readonly PeriodSet m_Totals = new();

    /// <summary>
    /// Creates rolling and calendar periods relative to one local timestamp.
    /// </summary>
    public TokenCostPeriodAccumulator(DateTimeOffset asOf)
    {
        m_AsOf = asOf;
        m_LastTwentyFourHoursStart = asOf.AddHours(-24);
        m_Today = asOf.LocalDateTime.Date;
        m_LastSevenDaysStart = m_Today.AddDays(-6);
        m_LastThirtyDaysStart = m_Today.AddDays(-29);
        m_CurrentWeekStart = m_Today.AddDays(-(((int)m_Today.DayOfWeek + 6) % 7));
        m_CurrentMonthStart = new DateTime(m_Today.Year, m_Today.Month, 1);
        m_CurrentYearStart = new DateTime(m_Today.Year, 1, 1);
        m_LastThirtyDaysDailyPeriods = Enumerable.Range(0, 30).Select(_ => new PeriodAccumulator()).ToArray();
        m_CurrentMonthDailyPeriods = Enumerable.Range(0, m_Today.Day).Select(_ => new PeriodAccumulator()).ToArray();
    }

    /// <summary>
    /// Adds one event and valid paired response timing to every matching rolling and calendar period.
    /// </summary>
    public void Add(
        DateTimeOffset timestamp,
        long tokens,
        decimal? costUsd,
        string? model = null,
        long cacheReadTokens = 0,
        long cacheableInputTokens = 0,
        long timedOutputTokens = 0,
        long timedDurationMilliseconds = 0,
        bool hasUnpricedUsage = false)
    {
        DateTime eventDate = timestamp.LocalDateTime.Date;
        if (eventDate > m_Today)
        {
            return;
        }

        if (timedOutputTokens < 0 || timedDurationMilliseconds <= 0)
        {
            timedOutputTokens = 0;
            timedDurationMilliseconds = 0;
        }

        bool isLastTwentyFourHours = timestamp >= m_LastTwentyFourHoursStart && timestamp <= m_AsOf;
        if (eventDate >= m_LastThirtyDaysStart)
        {
            m_LastThirtyDaysDailyPeriods[(eventDate - m_LastThirtyDaysStart).Days].Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
        }

        if (eventDate >= m_CurrentMonthStart)
        {
            m_CurrentMonthDailyPeriods[(eventDate - m_CurrentMonthStart).Days].Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
        }

        m_Totals.Add(isLastTwentyFourHours, eventDate, m_Today, m_LastSevenDaysStart, m_LastThirtyDaysStart, m_CurrentWeekStart, m_CurrentMonthStart, m_CurrentYearStart,
                     tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
        if (!string.IsNullOrWhiteSpace(model))
        {
            if (!m_ModelPeriods.TryGetValue(model, out PeriodSet? modelPeriods))
            {
                modelPeriods = new PeriodSet();
                m_ModelPeriods.Add(model, modelPeriods);
            }

            modelPeriods.Add(isLastTwentyFourHours, eventDate, m_Today, m_LastSevenDaysStart, m_LastThirtyDaysStart, m_CurrentWeekStart, m_CurrentMonthStart, m_CurrentYearStart,
                             tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
        }
    }

    /// <summary>
    /// Converts the accumulated periods into statistics with the timing source's estimation status.
    /// </summary>
    public TokenCostStatistics ToStatistics(bool isSpeedEstimated = false, IReadOnlyList<SessionLogEntry>? sessionLogs = null)
    {
        return new TokenCostStatistics
        {
            IsSpeedEstimated = isSpeedEstimated,
            SessionLogs = sessionLogs ?? [],
            LastTwentyFourHours = m_Totals.LastTwentyFourHours.ToSummary(),
            Today = m_Totals.Today.ToSummary(),
            LastSevenDays = m_Totals.LastSevenDays.ToSummary(),
            LastThirtyDays = m_Totals.LastThirtyDays.ToSummary(),
            CurrentWeek = m_Totals.CurrentWeek.ToSummary(),
            CurrentMonth = m_Totals.CurrentMonth.ToSummary(),
            CurrentYear = m_Totals.CurrentYear.ToSummary(),
            Lifetime = m_Totals.Lifetime.ToSummary(),
            LastThirtyDaysDaily = ToDailySummaries(m_LastThirtyDaysDailyPeriods, m_LastThirtyDaysStart),
            CurrentMonthDaily = ToDailySummaries(m_CurrentMonthDailyPeriods, m_CurrentMonthStart),
            Models = m_ModelPeriods
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => pair.Value.ToModelStatistics(pair.Key))
                .ToArray(),
        };
    }

    private static TokenCostDailySummary[] ToDailySummaries(PeriodAccumulator[] periods, DateTime startDate)
    {
        return periods.Select((period, index) => new TokenCostDailySummary
        {
            Date = startDate.AddDays(index),
            Summary = period.ToSummary(),
        }).ToArray();
    }

    private sealed class PeriodSet
    {
        public PeriodAccumulator LastTwentyFourHours { get; } = new();
        public PeriodAccumulator Today { get; } = new();
        public PeriodAccumulator LastSevenDays { get; } = new();
        public PeriodAccumulator LastThirtyDays { get; } = new();
        public PeriodAccumulator CurrentWeek { get; } = new();
        public PeriodAccumulator CurrentMonth { get; } = new();
        public PeriodAccumulator CurrentYear { get; } = new();
        public PeriodAccumulator Lifetime { get; } = new();

        public void Add(
            bool isLastTwentyFourHours,
            DateTime eventDate,
            DateTime today,
            DateTime lastSevenDaysStart,
            DateTime lastThirtyDaysStart,
            DateTime currentWeekStart,
            DateTime currentMonthStart,
            DateTime currentYearStart,
            long tokens,
            decimal? costUsd,
            long cacheReadTokens,
            long cacheableInputTokens,
            long timedOutputTokens,
            long timedDurationMilliseconds,
            bool hasUnpricedUsage)
        {
            if (isLastTwentyFourHours)
            {
                LastTwentyFourHours.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate == today)
            {
                Today.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate >= lastSevenDaysStart)
            {
                LastSevenDays.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate >= lastThirtyDaysStart)
            {
                LastThirtyDays.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate >= currentWeekStart)
            {
                CurrentWeek.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate >= currentMonthStart)
            {
                CurrentMonth.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            if (eventDate >= currentYearStart)
            {
                CurrentYear.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
            }
            Lifetime.Add(tokens, costUsd, cacheReadTokens, cacheableInputTokens, timedOutputTokens, timedDurationMilliseconds, hasUnpricedUsage);
        }

        public TokenCostModelStatistics ToModelStatistics(string model)
        {
            return new TokenCostModelStatistics
            {
                Model = model,
                LastTwentyFourHours = LastTwentyFourHours.ToSummary(),
                Today = Today.ToSummary(),
                LastSevenDays = LastSevenDays.ToSummary(),
                LastThirtyDays = LastThirtyDays.ToSummary(),
                CurrentWeek = CurrentWeek.ToSummary(),
                CurrentMonth = CurrentMonth.ToSummary(),
                CurrentYear = CurrentYear.ToSummary(),
                Lifetime = Lifetime.ToSummary(),
            };
        }
    }

    private sealed class PeriodAccumulator
    {
        private bool m_HasUnpricedUsage;
        private long m_TotalTokens;
        private long m_CacheReadTokens;
        private long m_CacheableInputTokens;
        private long m_TimedOutputTokens;
        private long m_TimedDurationMilliseconds;
        private decimal m_TotalCost;

        public void Add(long tokens, decimal? costUsd, long cacheReadTokens, long cacheableInputTokens, long timedOutputTokens, long timedDurationMilliseconds, bool hasUnpricedUsage)
        {
            m_HasUnpricedUsage |= hasUnpricedUsage;
            m_TotalTokens = checked(m_TotalTokens + tokens);
            m_CacheReadTokens = checked(m_CacheReadTokens + Math.Max(0, cacheReadTokens));
            m_CacheableInputTokens = checked(m_CacheableInputTokens + Math.Max(0, cacheableInputTokens));
            m_TimedOutputTokens = checked(m_TimedOutputTokens + timedOutputTokens);
            m_TimedDurationMilliseconds = checked(m_TimedDurationMilliseconds + timedDurationMilliseconds);
            if (costUsd.HasValue)
            {
                m_TotalCost += costUsd.Value;
            }
            else if (tokens > 0)
            {
                m_HasUnpricedUsage = true;
            }
        }

        public TokenCostSummary ToSummary()
        {
            return new TokenCostSummary
            {
                TotalTokens = m_TotalTokens,
                CostUsd = m_TotalCost,
                HasUnpricedUsage = m_HasUnpricedUsage,
                CacheReadTokens = m_CacheReadTokens,
                CacheableInputTokens = m_CacheableInputTokens,
                TimedOutputTokens = m_TimedOutputTokens,
                TimedDurationMilliseconds = m_TimedDurationMilliseconds,
            };
        }
    }
}
