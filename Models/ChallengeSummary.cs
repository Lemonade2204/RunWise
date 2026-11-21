using System.Text.Json.Serialization;

namespace RunWise.Models;

// One run in a finished challenge (from the challenge_summary function). Route is null when the
// runner doesn't share routes or the run had no GPS. Shared routes come in full (thinned to ~300 points).
public class ChallengeRun
{
    [JsonPropertyName("user_id")] public Guid UserId { get; set; }
    [JsonPropertyName("is_me")] public bool IsMe { get; set; }
    private string _displayName = "Runner";
    [JsonPropertyName("display_name")]
    public string DisplayName { get => _displayName; set => _displayName = ChallengeScore.Name(value); }
    [JsonPropertyName("started_at")] public DateTimeOffset StartedAt { get; set; }
    [JsonPropertyName("distance_km")] public double DistanceKm { get; set; }
    [JsonPropertyName("duration_seconds")] public int DurationSeconds { get; set; }
    [JsonPropertyName("calories")] public int Calories { get; set; }
    [JsonPropertyName("max_speed")] public double? MaxSpeed { get; set; }
    // [[lat, lon], ...]
    [JsonPropertyName("route")] public List<double[]>? Route { get; set; }

    public double AvgSpeedKmh => DurationSeconds > 0 ? DistanceKm / (DurationSeconds / 3600.0) : 0;

    public IReadOnlyList<(double Lat, double Lon)> RoutePoints =>
        Route?.Where(p => p.Length >= 2).Select(p => (p[0], p[1])).ToList() ?? new List<(double, double)>();
}

// A runner in the summary, in a fixed order (the columns of the comparison table)
public sealed record ChallengeRunner(Guid UserId, string Name, bool IsMe, string Color, bool SharesRoutes);

// One 24-hour day of the challenge (day 1 starts when the host pressed Start)
public sealed class ChallengeDay
{
    public int Number { get; init; }
    public DateTimeOffset Start { get; init; }
    // each runner's runs that day, in start order
    public Dictionary<Guid, List<ChallengeRun>> Runs { get; init; } = new();

    public List<ChallengeRun> RunsOf(Guid user) => Runs.TryGetValue(user, out var list) ? list : new List<ChallengeRun>();
    public double KmOf(Guid user) => RunsOf(user).Sum(r => r.DistanceKm);
    public bool HasRuns => Runs.Values.Any(l => l.Count > 0);
    public int MostRuns => Runs.Values.Select(l => l.Count).DefaultIfEmpty(0).Max();

    // Who ran furthest that day; null when nobody ran or it was a tie at the top
    public Guid? WinnerId(IEnumerable<Guid> runners)
    {
        var totals = runners.Select(u => (User: u, Km: KmOf(u))).OrderByDescending(t => t.Km).ToList();
        if (totals.Count == 0 || totals[0].Km <= 0) return null;
        if (totals.Count > 1 && totals[0].Km - totals[1].Km < ChallengeScore.TieKm) return null;
        return totals[0].User;
    }
}

// A comparison line: one value per runner (same order as the runners), and which of them are best
public sealed record ChallengeStatRow(string Label, IReadOnlyList<string> Values, IReadOnlyList<bool> Best);

public static class ChallengeSummaryBuilder
{
    public const int MaxDays = Challenge.MaxDays;

    // endsAt: the days actually played (the chosen length, or fewer when it was ended early)
    public static List<ChallengeDay> BuildDays(IEnumerable<ChallengeRun> runs, DateTimeOffset startsAt, DateTimeOffset? endsAt)
    {
        var count = endsAt is { } end
            ? Math.Clamp((int)Math.Ceiling((end - startsAt).TotalDays), 1, MaxDays)
            : 7;
        var days = Enumerable.Range(0, count)
            .Select(i => new ChallengeDay { Number = i + 1, Start = startsAt.AddDays(i) })
            .ToList();
        foreach (var run in runs.OrderBy(r => r.StartedAt))
        {
            var index = (int)Math.Floor((run.StartedAt - startsAt).TotalDays);
            if (index < 0 || index >= days.Count) continue;
            var day = days[index];
            if (!day.Runs.TryGetValue(run.UserId, out var list)) day.Runs[run.UserId] = list = new List<ChallengeRun>();
            list.Add(run);
        }
        return days;
    }

    // The whole challenge
    public static List<ChallengeStatRow> Compare(IReadOnlyList<ChallengeRunner> runners, IReadOnlyCollection<ChallengeRun> runs,
        IReadOnlyList<ChallengeDay> days)
    {
        var ids = runners.Select(r => r.UserId).ToList();
        var rows = CompareRuns(ids, u => runs.Where(r => r.UserId == u).ToList());
        rows.Add(KmRow("Best day", ids.Select(u => days.Select(d => d.KmOf(u)).DefaultIfEmpty(0).Max()).ToList()));
        rows.Add(CountRow("Days active", ids.Select(u => days.Count(d => d.RunsOf(u).Count > 0)).ToList()));
        rows.Add(CountRow("Days won", ids.Select(u => days.Count(d => d.WinnerId(ids) == u)).ToList()));
        return rows;
    }

    // One day: all of that day's runs
    public static List<ChallengeStatRow> CompareDay(IReadOnlyList<ChallengeRunner> runners, ChallengeDay day) =>
        CompareRuns(runners.Select(r => r.UserId).ToList(), day.RunsOf);

    // Run N of a day: each runner's Nth run that day ("—" when they didn't run that many times)
    public static List<ChallengeStatRow> CompareRun(IReadOnlyList<ChallengeRunner> runners, ChallengeDay day, int n)
    {
        var picked = runners.Select(r => day.RunsOf(r.UserId).ElementAtOrDefault(n)).ToList();
        const string none = "—";
        List<string> Text(Func<ChallengeRun, string> f) => picked.Select(r => r == null ? none : f(r)).ToList();
        // a missing run never counts as best
        List<bool> Best(Func<ChallengeRun, double?> value, double tolerance) =>
            BestOf(picked.Select(r => r == null ? null : value(r)).ToList(), tolerance);

        return new List<ChallengeStatRow>
        {
            new("Distance", Text(r => $"{ChallengeScore.Km(r.DistanceKm)} km"), Best(r => r.DistanceKm, ChallengeScore.TieKm)),
            new("Time", Text(r => Duration(r.DurationSeconds)), Best(r => r.DurationSeconds, 1)),
            new("Avg speed", Text(r => $"{r.AvgSpeedKmh:0.0} km/h"), Best(r => r.AvgSpeedKmh, 0.05)),
            new("Top speed", Text(r => r.MaxSpeed is double s ? $"{s:0.0} km/h" : none), Best(r => r.MaxSpeed, 0.05)),
            new("Calories", Text(r => $"{r.Calories} kcal"), Best(r => r.Calories, 1)),
            new("Started", Text(r => r.StartedAt.LocalDateTime.ToString("h:mm tt")), picked.Select(_ => false).ToList()),
        };
    }

    private static List<ChallengeStatRow> CompareRuns(List<Guid> ids, Func<Guid, List<ChallengeRun>> runsOf)
    {
        var lists = ids.Select(runsOf).ToList();
        var seconds = lists.Select(l => l.Sum(r => r.DurationSeconds)).ToList();
        var fastest = lists.Select(l => l.Where(r => r.DurationSeconds > 0).Select(r => r.AvgSpeedKmh).DefaultIfEmpty(0).Max()).ToList();

        return new List<ChallengeStatRow>
        {
            KmRow("Total distance", lists.Select(l => l.Sum(r => r.DistanceKm)).ToList()),
            CountRow("Runs", lists.Select(l => l.Count).ToList()),
            new("Time running", seconds.Select(Duration).ToList(), BestOf(seconds.Select(s => (double?)s).ToList(), 1)),
            KmRow("Longest run", lists.Select(l => l.Select(r => r.DistanceKm).DefaultIfEmpty(0).Max()).ToList()),
            new("Fastest avg speed", fastest.Select(f => $"{f:0.0} km/h").ToList(), BestOf(fastest.Select(f => (double?)f).ToList(), 0.05)),
        };
    }

    private static ChallengeStatRow KmRow(string label, List<double> km) =>
        new(label, km.Select(k => $"{ChallengeScore.Km(k)} km").ToList(), BestOf(km.Select(k => (double?)k).ToList(), ChallengeScore.TieKm));

    private static ChallengeStatRow CountRow(string label, List<int> counts) =>
        new(label, counts.Select(c => c.ToString()).ToList(), BestOf(counts.Select(c => (double?)c).ToList(), 0.5));

    // Highlights the top value(s). Nothing is highlighted when everyone is level or it's all zero.
    public static List<bool> BestOf(IReadOnlyList<double?> values, double tolerance)
    {
        var present = values.Where(v => v != null).Select(v => v!.Value).ToList();
        if (present.Count == 0) return values.Select(_ => false).ToList();
        var max = present.Max();
        var best = values.Select(v => v is double d && max - d < tolerance).ToList();
        var everyoneLevel = values.All(v => v is double d && max - d < tolerance);
        return max <= 0 || everyoneLevel ? values.Select(_ => false).ToList() : best;
    }

    public static string Duration(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        // seconds under an hour, so "5m" vs "5m" can't hide which one was longer
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
            : t.TotalMinutes >= 1 ? (t.Seconds > 0 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.Minutes}m")
            : $"{t.Seconds}s";
    }
}
