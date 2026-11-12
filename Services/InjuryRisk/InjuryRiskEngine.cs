namespace RunWise.Services.InjuryRisk;

// Transparent rule-based injury risk scoring. Each factor turns one training pattern into
// 0..weight points; the points add up to a 0-100 score. Nothing here is a diagnosis, only
// patterns that research links to a higher chance of overuse injury.
//
// Windows, with "today" as day 0:
//   acute     days -6..0    ("this week")
//   previous  days -13..-7  ("last week")
//   chronic   days -27..0   (for the acute:chronic ratio)
//   baseline  days -34..-7  (the 28 days before this week: pace, heart rate, longest run)
public sealed class InjuryRiskEngine : IInjuryRiskModel
{
    private readonly InjuryRiskConfig _c;

    public InjuryRiskEngine(InjuryRiskConfig? config = null) => _c = config ?? InjuryRiskConfig.Default;

    public InjuryRiskConfig Config => _c;

    public RiskAssessment Assess(IReadOnlyList<RunSample> runs, DateTime today, DateTime nowUtc)
    {
        today = today.Date;
        var past = runs.Where(r => r.Day <= today).OrderBy(r => r.StartUtc).ToList();

        var acuteStart = today.AddDays(-(_c.AcuteWindowDays - 1));
        var previousStart = acuteStart.AddDays(-_c.AcuteWindowDays);
        var chronicStart = today.AddDays(-(_c.BaselineWindowDays - 1));
        var baselineStart = acuteStart.AddDays(-_c.BaselineWindowDays);

        var acute = InRange(past, acuteStart, today);
        var previous = InRange(past, previousStart, acuteStart.AddDays(-1));
        var chronic = InRange(past, chronicStart, today);
        var baseline = InRange(past, baselineStart, acuteStart.AddDays(-1));

        var runDays = past.Select(r => r.Day).ToHashSet();
        var historyDays = past.Count == 0 ? 0 : (today - past[0].Day).Days + 1;
        var hasEnoughData = past.Count >= _c.MinRunsForAssessment && historyDays >= _c.MinHistoryDays;

        var baselinePaces = baseline.Where(r => r.PaceMinPerKm.HasValue).Select(r => r.PaceMinPerKm!.Value).ToList();
        var baselineHr = baseline.Where(r => r.AvgHeartRate.HasValue).Select(r => (double)r.AvgHeartRate!.Value).ToList();
        var chronicWeeklyKm = chronic.Sum(r => r.DistanceKm) * 7.0 / _c.BaselineWindowDays;
        var acuteKm = acute.Sum(r => r.DistanceKm);

        var metrics = new TrainingLoadMetrics
        {
            ThisWeekKm = acuteKm,
            PreviousWeekKm = previous.Sum(r => r.DistanceKm),
            ThisWeekMinutes = acute.Sum(r => r.DurationMinutes),
            RunsThisWeek = acute.Count,
            ChronicWeeklyKm = chronicWeeklyKm,
            AcuteChronicRatio = chronicWeeklyKm > 0 ? acuteKm / chronicWeeklyKm : null,
            ConsecutiveRunDays = ConsecutiveRunDays(runDays, today),
            RestDaysLast14 = Enumerable.Range(0, 14).Count(i => !runDays.Contains(today.AddDays(-i))),
            BaselinePaceMinPerKm = baselinePaces.Count > 0 ? Median(baselinePaces) : null,
            RecentPaceMinPerKm = WeightedPace(acute),
            BaselineHeartRate = baselineHr.Count > 0 ? baselineHr.Average() : null,
            LongestRecentRunKm = acute.Select(r => r.DistanceKm).DefaultIfEmpty(0).Max(),
            LongestBaselineRunKm = baseline.Select(r => r.DistanceKm).DefaultIfEmpty(0).Max(),
            HistoryDays = historyDays,
            TotalRuns = past.Count,
            RunsWithHeartRate = past.Count(r => r.AvgHeartRate.HasValue)
        };

        var factors = new List<RiskFactor>();
        bool usedHr = false;

        // Rest is always worth checking, even for a brand new runner
        factors.Add(RecoveryFactor(metrics));

        if (hasEnoughData)
        {
            factors.Add(WeeklySpikeFactor(metrics));
            factors.Add(AcwrFactor(metrics));
            factors.Add(IntensityFactor(metrics, baselinePaces.Count));
            factors.Add(LongRunFactor(metrics));

            if (past.Any(r => r.AvgHeartRate.HasValue))
            {
                var cardiac = CardiacFactor(past, acute, baseline, today, metrics.BaselinePaceMinPerKm);
                if (cardiac != null)
                {
                    factors.Add(cardiac);
                    usedHr = true;
                }
            }
        }

        var score = (int)Math.Round(Math.Min(100, factors.Sum(f => f.Points)));
        var confidence = Confidence(hasEnoughData, usedHr, historyDays, chronic.Count);

        return new RiskAssessment
        {
            Score = score,
            Level = score >= _c.HighThreshold ? RiskLevel.High : score >= _c.ModerateThreshold ? RiskLevel.Moderate : RiskLevel.Low,
            Factors = factors,
            Confidence = confidence,
            ConfidenceLevel = confidence >= 0.8 ? ConfidenceLevel.High : confidence >= 0.5 ? ConfidenceLevel.Medium : ConfidenceLevel.Low,
            HasEnoughData = hasEnoughData,
            UsedHeartRate = usedHr,
            Day = today,
            TimestampUtc = nowUtc,
            Metrics = metrics
        };
    }

    // ---------- Factors ----------

    private RiskFactor WeeklySpikeFactor(TrainingLoadMetrics m)
    {
        const string name = "Weekly distance spike";
        if (m.PreviousWeekKm <= 0)
            return NotScored(RiskFactorId.WeeklySpike, name, _c.WeeklySpikeWeight,
                "No runs last week to compare with, so the weekly change isn't scored (the workload ratio still is).");

        var increase = (m.ThisWeekKm - m.PreviousWeekKm) / m.PreviousWeekKm;
        var severity = m.ThisWeekKm - m.PreviousWeekKm >= _c.WeeklySpikeMinIncreaseKm
            ? Ramp(increase, _c.WeeklySpikeStartRatio, _c.WeeklySpikeMaxRatio)
            : 0;

        var text = severity > 0
            ? $"You ran {m.ThisWeekKm:0.#} km in the last 7 days, {HowMuchMore(1 + increase)} the week before ({m.PreviousWeekKm:0.#} km). Raising weekly distance by more than about 10% at a time can raise injury risk."
            : $"Your last 7 days ({m.ThisWeekKm:0.#} km) are in line with the week before ({m.PreviousWeekKm:0.#} km).";
        return Factor(RiskFactorId.WeeklySpike, name, severity, _c.WeeklySpikeWeight, text);
    }

    private RiskFactor AcwrFactor(TrainingLoadMetrics m)
    {
        const string name = "Training load vs. your usual";
        if (m.ChronicWeeklyKm < _c.AcwrMinChronicWeeklyKm || m.AcuteChronicRatio is not double ratio)
            return NotScored(RiskFactorId.AcuteChronicRatio, name, _c.AcwrWeight,
                "Not enough running in the last 4 weeks to compare this week against.");

        var severity = Ramp(ratio, _c.AcwrStart, _c.AcwrMax);
        var text = severity > 0
            ? $"This week's {m.ThisWeekKm:0.#} km is {ratio:0.0}x your 4-week average of {m.ChronicWeeklyKm:0.#} km per week. Loads well above what your body is used to are linked to more overuse injuries."
            : $"This week's load is {ratio:0.0}x your 4-week average, within a typical range.";
        return Factor(RiskFactorId.AcuteChronicRatio, name, severity, _c.AcwrWeight, text);
    }

    private RiskFactor RecoveryFactor(TrainingLoadMetrics m)
    {
        const string name = "Recovery days";
        var days = m.ConsecutiveRunDays;
        var severity = days >= _c.ConsecutiveDaysStart
            ? Ramp(days, _c.ConsecutiveDaysStart - 1, _c.ConsecutiveDaysMax)
            : 0;
        var text = severity > 0
            ? $"You've run {days} days in a row without a rest day. Muscles, tendons and bones adapt on rest days."
            : m.RestDaysLast14 > 0
                ? $"You've had {m.RestDaysLast14} rest {(m.RestDaysLast14 == 1 ? "day" : "days")} in the last 2 weeks."
                : "Rest days look fine.";
        return Factor(RiskFactorId.InsufficientRecovery, name, severity, _c.RecoveryWeight, text);
    }

    private RiskFactor IntensityFactor(TrainingLoadMetrics m, int baselineRuns)
    {
        const string name = "Pace jump";
        if (baselineRuns < _c.MinBaselineRunsForPace || m.BaselinePaceMinPerKm is not double basePace || m.RecentPaceMinPerKm is not double recentPace)
            return NotScored(RiskFactorId.IntensityJump, name, _c.IntensityWeight,
                "Not enough earlier runs to set a baseline pace yet.");

        var faster = (basePace - recentPace) / basePace;
        var severity = Ramp(faster, _c.IntensityStartFaster, _c.IntensityMaxFaster);
        var text = severity > 0
            ? $"This week's average pace ({FormatPace(recentPace)}) is {faster:P0} faster than your usual {FormatPace(basePace)}. A sudden step up in intensity adds strain."
            : $"This week's average pace ({FormatPace(recentPace)}) is close to your usual {FormatPace(basePace)}.";
        return Factor(RiskFactorId.IntensityJump, name, severity, _c.IntensityWeight, text);
    }

    private RiskFactor LongRunFactor(TrainingLoadMetrics m)
    {
        const string name = "Long-run spike";
        if (m.LongestBaselineRunKm <= 0)
            return NotScored(RiskFactorId.LongRunSpike, name, _c.LongRunWeight,
                "No runs in the 4 weeks before this one to compare your longest run with.");

        var ratio = m.LongestRecentRunKm / m.LongestBaselineRunKm;
        var severity = m.LongestRecentRunKm - m.LongestBaselineRunKm >= _c.LongRunMinIncreaseKm
            ? Ramp(ratio, _c.LongRunStartRatio, _c.LongRunMaxRatio)
            : 0;
        var text = severity > 0
            ? $"Your {m.LongestRecentRunKm:0.#} km run this week is {HowMuchMore(ratio, "longer than")} your longest run in the 4 weeks before ({m.LongestBaselineRunKm:0.#} km)."
            : "Your longest run this week is in line with recent weeks.";
        return Factor(RiskFactorId.LongRunSpike, name, severity, _c.LongRunWeight, text);
    }

    // Null when there's heart rate data but nothing comparable yet
    private RiskFactor? CardiacFactor(List<RunSample> past, List<RunSample> acute, List<RunSample> baseline, DateTime today, double? baselinePace)
    {
        const string name = "Heart rate at your usual pace";
        static bool Usable(RunSample r) => r.AvgHeartRate.HasValue && r.PaceMinPerKm.HasValue;
        bool Similar(double a, double b) => Math.Abs(a - b) / b <= _c.SimilarPaceTolerance;

        // 1) Recent runs vs earlier runs at a similar pace
        var basePeers = baseline.Where(Usable).ToList();
        var deltas = new List<double>();
        foreach (var run in acute.Where(Usable))
        {
            var peers = basePeers.Where(b => Similar(run.PaceMinPerKm!.Value, b.PaceMinPerKm!.Value)).ToList();
            if (peers.Count >= _c.MinBaselineRunsForHr)
                deltas.Add(run.AvgHeartRate!.Value - peers.Average(p => p.AvgHeartRate!.Value));
        }
        double? elevation = deltas.Count > 0 ? deltas.Average() : null;

        // 2) Heart rate rising run after run at the same pace
        var window = past.Where(r => Usable(r) && r.Day > today.AddDays(-_c.HrTrendWindowDays)).ToList();
        double? rise = null;
        if (window.Count >= _c.HrTrendRuns)
        {
            var refPace = baselinePace ?? Median(window.Select(r => r.PaceMinPerKm!.Value).ToList());
            var trend = window.Where(r => Similar(r.PaceMinPerKm!.Value, refPace)).TakeLast(_c.HrTrendRuns).ToList();
            if (trend.Count == _c.HrTrendRuns)
            {
                bool rising = trend.Zip(trend.Skip(1), (a, b) => b.AvgHeartRate > a.AvgHeartRate).All(x => x);
                rise = rising ? trend[^1].AvgHeartRate!.Value - trend[0].AvgHeartRate!.Value : 0;
            }
        }

        if (elevation == null && rise == null) return null;

        var elevationSeverity = elevation is double e ? Ramp(e, _c.HrElevationStartBpm, _c.HrElevationMaxBpm) : 0;
        var riseSeverity = rise is double r2 ? Ramp(r2, _c.HrTrendStartBpm, _c.HrTrendMaxBpm) : 0;
        var severity = Math.Max(elevationSeverity, riseSeverity);

        string text;
        if (severity <= 0)
            text = "Your heart rate at your usual pace looks steady.";
        else if (elevationSeverity >= riseSeverity)
            text = $"Your heart rate this week is about {elevation:0} bpm higher than on earlier runs at a similar pace. That can be a sign of fatigue, heat, poor sleep or illness.";
        else
            text = $"Your heart rate has gone up {rise:0} bpm over your last {_c.HrTrendRuns} runs at a similar pace. That can be a sign your body hasn't fully recovered.";
        return Factor(RiskFactorId.CardiacStrain, name, severity, _c.CardiacWeight, text);
    }

    // ---------- Helpers ----------

    private double Confidence(bool hasEnoughData, bool usedHr, int historyDays, int runsInBaselineWindow)
    {
        var c = 1.0;
        if (!usedHr) c -= _c.ConfidencePenaltyNoHr;
        if (historyDays < _c.BaselineWindowDays) c -= _c.ConfidencePenaltyShortHistory;
        if (runsInBaselineWindow < _c.ConfidenceFewRunsThreshold) c -= _c.ConfidencePenaltyFewRuns;
        if (!hasEnoughData) c = Math.Min(c, 0.3);
        return Math.Clamp(c, 0, 1);
    }

    private static RiskFactor Factor(RiskFactorId id, string name, double severity, double weight, string text) =>
        new(id, name, Math.Round(severity * weight, 1), weight, text);

    // Inputs were missing, so the factor added nothing and wasn't really checked
    private static RiskFactor NotScored(RiskFactorId id, string name, double weight, string text) =>
        new(id, name, 0, weight, text, Scored: false);

    // 0 below start; crossing the threshold is worth at least a quarter of the weight,
    // then it grows linearly to the full weight at max
    internal static double Ramp(double value, double start, double max)
    {
        if (value <= start) return 0;
        if (value >= max) return 1;
        return 0.25 + 0.75 * (value - start) / (max - start);
    }

    private static int ConsecutiveRunDays(HashSet<DateTime> runDays, DateTime today)
    {
        // Today doesn't break the streak until it's over
        var day = runDays.Contains(today) ? today : today.AddDays(-1);
        int count = 0;
        while (runDays.Contains(day)) { count++; day = day.AddDays(-1); }
        return count;
    }

    private static List<RunSample> InRange(List<RunSample> runs, DateTime from, DateTime to) =>
        runs.Where(r => r.Day >= from && r.Day <= to).ToList();

    private static double? WeightedPace(List<RunSample> runs)
    {
        var withPace = runs.Where(r => r.PaceMinPerKm.HasValue).ToList();
        var km = withPace.Sum(r => r.DistanceKm);
        return km > 0 ? withPace.Sum(r => r.PaceMinPerKm!.Value * r.DistanceKm) / km : null;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    // "35% more than" for small jumps, "4.2× as much as" / "11× as long as" once it's doubled,
    // so big jumps don't read as "1,089% longer"
    private static string HowMuchMore(double ratio, string moreThan = "more than")
    {
        if (ratio < 2) return $"{ratio - 1:P0} {moreThan}";
        var times = ratio < 10 ? $"{ratio:0.#}×" : $"{ratio:0}×";
        return moreThan == "more than" ? $"{times} as much as" : $"{times} as long as";
    }

    internal static string FormatPace(double minPerKm)
    {
        var t = TimeSpan.FromMinutes(minPerKm);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00} /km";
    }
}
