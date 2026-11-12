namespace RunWise.Services;

public enum HeartRateZone { Easy, FatBurn, Cardio, Peak }

// Seconds spent in each zone, plus the max heart rate the zones were based on
public sealed record ZoneBreakdown(IReadOnlyDictionary<HeartRateZone, double> Seconds, int MaxHeartRate)
{
    public double TotalSeconds => Seconds.Values.Sum();
    public double Share(HeartRateZone zone) => TotalSeconds > 0 ? Seconds[zone] / TotalSeconds : 0;
}

// A run reduced to what the weekly charts need
public sealed record RunTotals(DateTime LocalStart, double DistanceKm, TimeSpan Duration, int Calories);

// One week (7 days ending on End) of running. Pace only uses runs with a believable pace,
// so a GPS jump (or a forgotten stop) doesn't turn the week's pace into nonsense.
public sealed record WeekTotals(DateTime Start, DateTime End, double DistanceKm, TimeSpan Time, int Calories, int Runs,
                                double PacedKm = 0, double PacedMinutes = 0)
{
    // Minutes per km over the week's believable runs; null when there are none
    public double? PaceMinPerKm => PacedKm >= 0.1 ? PacedMinutes / PacedKm : null;
}

// Pure calculations for the analytics page (no MAUI), so they can be unit-tested
public static class TrainingAnalytics
{
    // Zones as a share of max heart rate
    public const double FatBurnFrom = 0.60, CardioFrom = 0.70, PeakFrom = 0.85;

    // Longest gap between two readings that still counts as continuous (watches sample every 1-10 s)
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LastReading = TimeSpan.FromSeconds(5);

    // Tanaka formula (208 − 0.7 × age), raised to the highest heart rate actually seen on runs,
    // because a real reading beats an estimate. 190 when neither is known.
    public static int EstimateMaxHeartRate(int? age, int? highestSeenOnRuns)
    {
        int? estimate = age is > 0 and < 120 ? (int)Math.Round(208 - 0.7 * age.Value) : null;
        int? seen = highestSeenOnRuns is >= 120 and <= 230 ? highestSeenOnRuns : null;
        var best = Math.Max(estimate ?? 0, seen ?? 0);
        return best > 0 ? best : 190;
    }

    public static HeartRateZone ZoneFor(int bpm, int maxHeartRate)
    {
        var share = (double)bpm / maxHeartRate;
        return share >= PeakFrom ? HeartRateZone.Peak
             : share >= CardioFrom ? HeartRateZone.Cardio
             : share >= FatBurnFrom ? HeartRateZone.FatBurn
             : HeartRateZone.Easy;
    }

    // Each reading counts until the next one (at most 30 s, so watch gaps don't inflate a zone)
    public static ZoneBreakdown TimeInZones(IEnumerable<IReadOnlyList<(DateTime Time, int Bpm)>> runs, int maxHeartRate)
    {
        var seconds = Enum.GetValues<HeartRateZone>().ToDictionary(z => z, _ => 0.0);
        foreach (var run in runs)
        {
            var readings = run.Where(r => r.Bpm is >= 35 and <= 230).OrderBy(r => r.Time).ToList();
            for (int i = 0; i < readings.Count; i++)
            {
                var span = i + 1 < readings.Count ? readings[i + 1].Time - readings[i].Time : LastReading;
                if (span > MaxGap) span = MaxGap;
                if (span <= TimeSpan.Zero) continue;
                seconds[ZoneFor(readings[i].Bpm, maxHeartRate)] += span.TotalSeconds;
            }
        }
        return new ZoneBreakdown(seconds, maxHeartRate);
    }

    // The last `count` 7-day blocks, oldest first, the newest ending today
    public static List<WeekTotals> Weeks(IEnumerable<RunTotals> runs, DateTime today, int count)
    {
        var list = runs.ToList();
        var weeks = new List<WeekTotals>();
        for (int w = count - 1; w >= 0; w--)
        {
            var end = today.Date.AddDays(-7 * w);
            var start = end.AddDays(-6);
            var inWeek = list.Where(r => r.LocalStart.Date >= start && r.LocalStart.Date <= end).ToList();
            var paced = inWeek.Where(HasBelievablePace).ToList();
            weeks.Add(new WeekTotals(start, end,
                inWeek.Sum(r => r.DistanceKm),
                TimeSpan.FromSeconds(inWeek.Sum(r => r.Duration.TotalSeconds)),
                inWeek.Sum(r => r.Calories),
                inWeek.Count,
                paced.Sum(r => r.DistanceKm),
                paced.Sum(r => r.Duration.TotalMinutes)));
        }
        return weeks;
    }

    // Same bounds as the injury risk engine: faster than 2:30 /km is a GPS jump, slower than 15:00 /km
    // is mostly standing still or a forgotten stop. Very short runs are too noisy to count.
    public const double FastestPace = 2.5, SlowestPace = 15;
    public static bool HasBelievablePace(RunTotals r)
    {
        if (r.DistanceKm < 0.2 || r.Duration.TotalMinutes <= 0) return false;
        var pace = r.Duration.TotalMinutes / r.DistanceKm;
        return pace >= FastestPace && pace <= SlowestPace;
    }

    // How much faster the latest week with runs is than the earliest one, e.g. 0.10 = 10% faster.
    // Null with fewer than 2 weeks that have runs.
    public static double? PaceChange(IReadOnlyList<WeekTotals> weeks)
    {
        var paced = weeks.Where(w => w.PaceMinPerKm != null).ToList();
        if (paced.Count < 2) return null;
        var first = paced[0].PaceMinPerKm!.Value;
        var last = paced[^1].PaceMinPerKm!.Value;
        return (first - last) / first;
    }

    // 0-1 bar fill: this week compared with the best of the weeks (for pace, lower is better)
    public static double Fill(double value, IEnumerable<double> all, bool lowerIsBetter = false)
    {
        var values = all.Where(v => v > 0).ToList();
        if (value <= 0 || values.Count == 0) return 0;
        return lowerIsBetter ? Math.Clamp(values.Min() / value, 0, 1) : Math.Clamp(value / values.Max(), 0, 1);
    }

    public static string FormatPace(double minPerKm)
    {
        var t = TimeSpan.FromSeconds(Math.Round(minPerKm * 60));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    public static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m";
}
