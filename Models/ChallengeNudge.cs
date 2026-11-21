namespace RunWise.Models;

// A Run Together notification. Key makes sure each one is only sent once.
public sealed record ChallengeNotice(string Key, string Icon, string Title, string Body, string Route);

// Decides which Run Together notifications are due (no MAUI here, so it's unit tested):
//  - the challenge ended: the result, once (tap -> summary)
//  - the challenge started (for everyone but the host, who pressed Start), once
//  - time to run: once a day in the early evening while it runs, only if you haven't run today,
//    worded by where you stand ("1.2 km behind Alex", "you lead by 0.8 km", "last day!")
public static class ChallengeNudge
{
    public const int NudgeFromHour = 17, NudgeToHour = 20;
    // a start notification that arrives later than this would just be noise
    private static readonly TimeSpan StartNoticeWithin = TimeSpan.FromHours(12);
    private static readonly TimeSpan ResultNewsFor = TimeSpan.FromDays(3);

    public static List<ChallengeNotice> Decide(Challenge c, IReadOnlyList<ChallengeStanding> runners, DateTimeOffset now,
        bool ranToday, Func<string, bool> alreadySent)
    {
        var notices = new List<ChallengeNotice>();
        if (runners.Count < 2) return notices;
        var state = c.StateAt(now);
        var me = runners.FirstOrDefault(r => r.IsMe);
        if (me == null) return notices;

        if (state == ChallengeState.Finished)
        {
            var key = EndKey(c.Id);
            // a result from days ago (seen long before) isn't news any more
            var recent = c.EndsAt is { } ended && now - ended <= ResultNewsFor;
            if (recent && !alreadySent(key)) notices.Add(Ended(c, runners, key));
            return notices;
        }
        if (state != ChallengeState.Active) return notices;

        // started, for those who didn't press Start themselves
        var startKey = $"challenge-start-{c.Id}";
        if (!me.IsHost && c.StartsAt is { } started && now - started < StartNoticeWithin && !alreadySent(startKey))
        {
            var host = runners.FirstOrDefault(r => r.IsHost)?.DisplayName ?? "The host";
            notices.Add(new ChallengeNotice(startKey, "🏁", "Your challenge has started!",
                $"{host} started the {c.LengthText} challenge. Every run you save from now on counts.", "//challenge"));
        }

        // time to run
        var nudgeKey = $"challenge-nudge-{c.Id}-{now:yyyy-MM-dd}";
        if (!ranToday && now.Hour >= NudgeFromHour && now.Hour < NudgeToHour && !alreadySent(nudgeKey))
            notices.Add(Nudge(c, runners, now, nudgeKey));

        return notices;
    }

    public static string EndKey(Guid challengeId) => $"challenge-end-{challengeId}";

    private static ChallengeNotice Ended(Challenge c, IReadOnlyList<ChallengeStanding> runners, string key)
    {
        var ranked = ChallengeScore.Rank(runners);
        var me = ranked.First(p => p.Runner.IsMe);
        var winner = ranked[0].Runner;
        var nobodyRan = runners.All(r => r.DistanceKm <= 0);

        var title = nobodyRan ? "Your challenge has ended"
            : me.Place == 1 && !me.Tied ? "You won the challenge!"
            : me.Place == 1 ? "Tied for 1st in your challenge!"
            : runners.Count == 2 ? $"{winner.DisplayName} won the challenge"
            : $"Challenge over: you finished {ChallengeScore.Ordinal(me.Place)}";
        var icon = !nobodyRan && me.Place == 1 ? "🏆" : "🏁";

        var scores = string.Join(" · ", ranked.Select(p => $"{(p.Runner.IsMe ? "You" : p.Runner.DisplayName)} {ChallengeScore.Km(p.Runner.DistanceKm)} km"));
        var body = nobodyRan ? "Nobody ran this time. Start a new one and get moving!" : $"Final: {scores}. Tap to see the summary.";
        return new ChallengeNotice(key, icon, title, body, $"challengesummary?id={c.Id}");
    }

    private static ChallengeNotice Nudge(Challenge c, IReadOnlyList<ChallengeStanding> runners, DateTimeOffset now, string key)
    {
        var ranked = ChallengeScore.Rank(runners);
        var me = ranked.First(p => p.Runner.IsMe);
        var leader = ranked[0].Runner;
        var lastDay = c.EndsAt is { } end && end - now <= TimeSpan.FromDays(1);

        string body;
        if (runners.All(r => r.DistanceKm <= 0))
            body = "Nobody has run yet. Go first and take the lead!";
        else if (me.Place == 1 && !me.Tied)
        {
            var second = ranked[1].Runner;
            body = $"You lead by {ChallengeScore.Km(me.Runner.DistanceKm - second.DistanceKm)} km over {second.DisplayName}. A run today keeps the gap.";
        }
        else if (me.Place == 1)
            body = "You're tied for 1st. One run today puts you ahead.";
        else
            body = $"You're {ChallengeScore.Ordinal(me.Place)}, {ChallengeScore.Km(leader.DistanceKm - me.Runner.DistanceKm)} km behind {leader.DisplayName}. A run today closes the gap.";

        var title = lastDay ? "Last day of your challenge!" : $"{c.TimeLeftText(now)} in your challenge";
        return new ChallengeNotice(key, "🏃", title, body, "//challenge");
    }
}
