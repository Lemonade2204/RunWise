using System.Text.Json.Serialization;

namespace RunWise.Models;

public enum ChallengeState { Waiting, Active, Finished, Cancelled }

// A Run Together challenge: 2-5 runners, 1-30 days (the host picks), most distance wins.
// 'waiting' is the lobby: friends join with the code until the host presses Start.
// Matches public.challenges (supabase/migrations/20261122_run_together_groups.sql).
public class Challenge
{
    public const int MaxRunners = 5;
    public const int MinDays = 1;
    public const int MaxDays = 30;

    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    // the host: picks the length, starts it, can end it early
    [JsonPropertyName("creator_id")] public Guid CreatorId { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "waiting";
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; set; }
    [JsonPropertyName("starts_at")] public DateTimeOffset? StartsAt { get; set; }
    [JsonPropertyName("ends_at")] public DateTimeOffset? EndsAt { get; set; }
    [JsonPropertyName("duration_days")] public int DurationDays { get; set; } = 7;
    [JsonPropertyName("max_players")] public int MaxPlayers { get; set; } = MaxRunners;
    // The host finished it before the time was up
    [JsonPropertyName("ended_early")] public bool EndedEarly { get; set; }

    public bool IsHost(Guid user) => user == CreatorId;

    public string LengthText => $"{DurationDays} day{(DurationDays == 1 ? "" : "s")}";

    // "finished" isn't stored: an active challenge is over once its end time has passed.
    // Ended early counts straight away: the server sets ends_at to its own "now", which the phone's
    // clock may not have reached yet when the page refreshes right after "End now".
    public ChallengeState StateAt(DateTimeOffset now) => Status switch
    {
        "cancelled" => ChallengeState.Cancelled,
        "active" when EndedEarly || (EndsAt is { } end && now >= end) => ChallengeState.Finished,
        "active" => ChallengeState.Active,
        _ => ChallengeState.Waiting
    };

    // "3 days left", "5 h left", "12 min left"
    public string TimeLeftText(DateTimeOffset now)
    {
        if (EndedEarly) return "Ended early";
        if (EndsAt is not { } end || now >= end) return "Finished";
        var left = end - now;
        if (left.TotalDays >= 1)
        {
            var days = (int)Math.Ceiling(left.TotalDays);
            return $"{days} day{(days == 1 ? "" : "s")} left";
        }
        if (left.TotalHours >= 1) return $"{(int)left.TotalHours} h left";
        return $"{Math.Max(1, (int)left.TotalMinutes)} min left";
    }

    // 0..1 of the challenge gone by
    public double ProgressAt(DateTimeOffset now)
    {
        if (StartsAt is not { } start || EndsAt is not { } end || end <= start) return 0;
        return Math.Clamp((now - start) / (end - start), 0, 1);
    }
}

// One runner in a challenge with their totals so far (from the challenge_standings function).
// In the lobby everyone is at zero; the list comes in the order people joined.
public class ChallengeStanding
{
    [JsonPropertyName("user_id")] public Guid UserId { get; set; }
    private string _displayName = "Runner";
    [JsonPropertyName("display_name")]
    public string DisplayName { get => _displayName; set => _displayName = ChallengeScore.Name(value); }
    [JsonPropertyName("distance_km")] public double DistanceKm { get; set; }
    [JsonPropertyName("run_count")] public int RunCount { get; set; }
    [JsonPropertyName("duration_seconds")] public int DurationSeconds { get; set; }
    [JsonPropertyName("is_me")] public bool IsMe { get; set; }
    [JsonPropertyName("is_host")] public bool IsHost { get; set; }
    [JsonPropertyName("shares_routes")] public bool SharesRoutes { get; set; }
    [JsonPropertyName("joined_at")] public DateTimeOffset JoinedAt { get; set; }
}

// A runner's place: 1 = first. Runners within TieKm of each other share a place.
public sealed record ChallengePlace(ChallengeStanding Runner, int Place, bool Tied);

public static class ChallengeScore
{
    // Gaps smaller than this count as a tie (GPS noise)
    public const double TieKm = 0.01;

    // Each runner's colour, by the order they joined (you are always blue)
    public const string MeColor = "#4A6CF7";
    public static readonly string[] OtherColors = { "#F5B700", "#22B07D", "#E5484D", "#9B59B6" };

    // Colours for everyone: you blue, the others in join order
    public static Dictionary<Guid, string> Colors(IEnumerable<ChallengeStanding> runners)
    {
        var result = new Dictionary<Guid, string>();
        var i = 0;
        foreach (var r in runners.OrderBy(r => r.JoinedAt))
            result[r.UserId] = r.IsMe ? MeColor : OtherColors[i++ % OtherColors.Length];
        return result;
    }

    // Most km first; ties share a place ("1, 1, 3")
    public static List<ChallengePlace> Rank(IEnumerable<ChallengeStanding> runners)
    {
        var sorted = runners.OrderByDescending(r => r.DistanceKm).ThenByDescending(r => r.IsMe).ToList();
        var places = new List<ChallengePlace>();
        for (int i = 0; i < sorted.Count; i++)
        {
            var place = i > 0 && sorted[i - 1].DistanceKm - sorted[i].DistanceKm < TieKm ? places[i - 1].Place : i + 1;
            places.Add(new ChallengePlace(sorted[i], place, false));
        }
        // mark everyone who shares their place
        return places.Select(p => p with { Tied = places.Count(o => o.Place == p.Place) > 1 }).ToList();
    }

    // 1 = I won outright, 0 = tied for first, -1 = someone else won (for the win/loss record)
    public static int Result(IEnumerable<ChallengeStanding> runners)
    {
        var me = Rank(runners).FirstOrDefault(p => p.Runner.IsMe);
        if (me == null || me.Place != 1) return -1;
        return me.Tied ? 0 : 1;
    }

    // The line at the top of the scoreboard / summary
    public static string Headline(IReadOnlyList<ChallengeStanding> runners, bool finished)
    {
        var ranked = Rank(runners);
        var me = ranked.FirstOrDefault(p => p.Runner.IsMe);
        if (me == null || ranked.Count < 2) return finished ? "Finished" : "Waiting for runners";
        if (ranked.All(p => p.Runner.DistanceKm == 0))
            return finished ? "Nobody ran" : "No runs yet. First run takes the lead!";

        // two runners: the 1-vs-1 wording
        if (ranked.Count == 2)
        {
            var them = ranked.First(p => !p.Runner.IsMe).Runner;
            var gap = me.Runner.DistanceKm - them.DistanceKm;
            if (Math.Abs(gap) < TieKm) return finished ? "It's a tie!" : "Neck and neck";
            var km = Km(Math.Abs(gap));
            if (finished) return gap > 0 ? $"You won by {km} km" : $"{them.DisplayName} won by {km} km";
            return gap > 0 ? $"You're ahead by {km} km" : $"{km} km behind {them.DisplayName}";
        }

        // groups: your place
        var leader = ranked[0].Runner;
        if (me.Place == 1)
        {
            if (me.Tied) return finished ? "Tied for 1st!" : "Tied for 1st";
            var lead = Km(me.Runner.DistanceKm - ranked[1].Runner.DistanceKm);
            return finished ? $"You won by {lead} km" : $"You're 1st · {lead} km ahead";
        }
        var behind = Km(leader.DistanceKm - me.Runner.DistanceKm);
        return finished
            ? $"{leader.DisplayName} won · you were {Ordinal(me.Place)}"
            : $"{Ordinal(me.Place)} · {behind} km behind {leader.DisplayName}";
    }

    // "3 wins · 1 loss · 1 tie" over past challenges
    public static string Record(IEnumerable<int> results)
    {
        var list = results.ToList();
        int wins = list.Count(r => r > 0), losses = list.Count(r => r < 0), ties = list.Count(r => r == 0);
        var parts = new List<string> { $"{wins} win{(wins == 1 ? "" : "s")}", $"{losses} loss{(losses == 1 ? "" : "es")}" };
        if (ties > 0) parts.Add($"{ties} tie{(ties == 1 ? "" : "s")}");
        return string.Join(" · ", parts);
    }

    // Bar length 0..1 for a runner, relative to whoever ran furthest
    public static double Bar(ChallengeStanding runner, IEnumerable<ChallengeStanding> all)
    {
        var max = all.Select(r => r.DistanceKm).DefaultIfEmpty(0).Max();
        return max <= 0 ? 0 : runner.DistanceKm / max;
    }

    public static string Ordinal(int n) => (n % 100) switch
    {
        11 or 12 or 13 => $"{n}th",
        _ => (n % 10) switch { 1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th" }
    };

    // "alex smith" -> "Alex Smith" (same as the Home greeting); empty -> "Runner"
    public static string Name(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Runner";
        var words = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    // Compact dates: "20 Nov 2026", "20–27 Nov 2026", "28 Nov – 4 Dec 2026", "30 Dec 2026 – 5 Jan 2027"
    public static string DateRange(DateTime start, DateTime end)
    {
        if (start.Date == end.Date) return start.ToString("d MMM yyyy");
        if (start.Year != end.Year) return $"{start:d MMM yyyy} – {end:d MMM yyyy}";
        if (start.Month != end.Month) return $"{start:d MMM} – {end:d MMM yyyy}";
        return $"{start:%d}–{end:d MMM yyyy}";
    }

    // two decimals under 1 km so short runs don't round away
    public static string Km(double km) => km < 1 ? km.ToString("0.0#") : km.ToString("0.0");
}
