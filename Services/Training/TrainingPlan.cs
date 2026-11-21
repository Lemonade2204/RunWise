using RunWise.Services.InjuryRisk;

namespace RunWise.Services.Training;

// New goals go at the end: saved plans store the goal as a number
public enum PlanGoal { FiveK, TenK, Consistency, HalfMarathon }

public enum SessionStatus { Done, Missed, Today, Upcoming }

// One planned run (or the goal run). Km is the planned distance before any daily adaptation.
public sealed record PlannedSession(int Week, DateTime Date, SessionKind Kind, double Km, string Title, string Detail, bool IsGoalRun = false);

public sealed class TrainingPlan
{
    public PlanGoal Goal { get; init; }
    public int RunsPerWeek { get; init; }
    public DateTime StartDate { get; init; }     // Monday of week 1
    public int Weeks { get; init; }
    public DateTime CreatedAt { get; init; }
    public double StartWeeklyKm { get; init; }
    public double StartLongestKm { get; init; }
    public List<PlannedSession> Sessions { get; init; } = new();
    // The days the runner chose (Monday first; the last one has the long run). Null on plans made
    // before days could be picked: those used the default days.
    public List<DayOfWeek>? RunDays { get; init; }

    public DateTime EndDate => StartDate.AddDays(Weeks * 7 - 1);
    public int WeekOf(DateTime day) => Math.Clamp((int)((day.Date - StartDate).TotalDays / 7) + 1, 1, Weeks);
    public bool IsFinished(DateTime today) => today.Date > EndDate;
    public IEnumerable<PlannedSession> InWeek(int week) => Sessions.Where(s => s.Week == week);
    public double PlannedKm(int week) => InWeek(week).Sum(s => s.Km);
}

// What the plan starts from: the last 4 weeks of running and the runner's experience
public sealed record PlanSuggestion(PlanGoal Goal, int RunsPerWeek, string Reason);

public sealed record PlanInputs(double WeeklyKm, double LongestRunKm, ExperienceLevel Experience);

// A session as shown today: after the injury-risk and progress adjustments
public sealed record AdaptedSession(PlannedSession Planned, SessionKind Kind, double Km, string Title, string Detail, string? AdaptationNote);

// Builds and adapts training plans. Pure logic (no storage, no UI), so it is unit-tested.
// Progression follows the same safety limits as the injury risk checks: the long run grows at most
// ~10% a week, every 4th week is lighter, and the last week tapers into the goal run.
public static class TrainingPlanner
{
    public const double MaxWeeklyGrowth = 0.10;
    // Lighter week = 90%: enough to recover, small enough that returning to the build next week
    // doesn't trip the injury risk's own weekly-spike check (+10% and +3 km on the week before)
    public const double RecoveryWeekShare = 0.9;
    public const double TaperShare = 0.7;

    public static string GoalTitle(PlanGoal goal) => goal switch
    {
        PlanGoal.FiveK => "Run 5K",
        PlanGoal.TenK => "Run 10K",
        PlanGoal.HalfMarathon => "Run a half marathon",
        _ => "Run consistently",
    };

    // "5K", "10K", "half marathon" (in sentences)
    public static string GoalName(PlanGoal goal) => goal switch
    {
        PlanGoal.FiveK => "5K",
        PlanGoal.TenK => "10K",
        PlanGoal.HalfMarathon => "half marathon",
        _ => "running habit",
    };

    public static double GoalKm(PlanGoal goal) => goal switch { PlanGoal.FiveK => 5, PlanGoal.TenK => 10, PlanGoal.HalfMarathon => 21.1, _ => 0 };

    // Half marathon long runs build to 16 km; the race itself is the first 21.1 (as most plans do)
    public const double HalfMarathonLongestTraining = 16;

    // ---------- Suggestion ----------

    // Which plan fits the runner, from the last 4 weeks: no recent running → build the habit first;
    // already running 5 km (and not new) → 10K; otherwise 5K. 4 runs a week only for runners who
    // already average 3+ runs a week and aren't new, so the plan doesn't add days on top of distance.
    public static PlanSuggestion Suggest(PlanInputs input, int recentRuns)
    {
        var perWeek = recentRuns / 4.0;
        var runs = perWeek >= 3 && input.Experience != ExperienceLevel.New ? 4 : 3;

        if (recentRuns == 0)
            return new(PlanGoal.Consistency, 3,
                "You haven't run in the last 4 weeks, so start by making running a habit.");
        if (input.LongestRunKm >= 10 && input.WeeklyKm >= 20 && input.Experience == ExperienceLevel.Regular)
            return new(PlanGoal.HalfMarathon, runs,
                $"You already run {input.LongestRunKm:0.#} km and about {input.WeeklyKm:0} km a week, so a half marathon is within reach.");
        if (input.LongestRunKm >= 5 && input.Experience != ExperienceLevel.New)
            return new(PlanGoal.TenK, runs,
                $"You already run {input.LongestRunKm:0.#} km, so 10K is a good next step" +
                (runs == 4 ? $" and you average {perWeek:0.#} runs a week." : "."));
        return new(PlanGoal.FiveK, runs,
            input.Experience == ExperienceLevel.New
                ? "5K is a great first goal, with 3 runs a week to give your body time to adapt."
                : $"Your longest run is {input.LongestRunKm:0.#} km, so 5K is the right goal to build towards" +
                  (runs == 4 ? $" and you average {perWeek:0.#} runs a week." : "."));
    }

    // ---------- Building ----------

    // The days a plan uses when the runner didn't pick any (spread out, long run on Sunday)
    public static List<DayOfWeek> DefaultDays(int runsPerWeek) => runsPerWeek >= 4
        ? new() { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday }
        : new() { DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday };

    // Monday-first order (Sunday last), the order the week is laid out in
    public static int WeekIndex(DayOfWeek d) => ((int)d + 6) % 7;

    // True when two chosen days follow each other (Sunday → Monday counts too): fine for some
    // runners, but worth a gentle warning since rest days between runs lower the injury risk
    public static bool HasBackToBackDays(IReadOnlyCollection<DayOfWeek> days)
    {
        var idx = days.Select(WeekIndex).Distinct().OrderBy(i => i).ToList();
        if (idx.Count < 2) return false;
        for (int i = 1; i < idx.Count; i++) if (idx[i] - idx[i - 1] == 1) return true;
        return idx[0] == 0 && idx[^1] == 6;
    }

    public static TrainingPlan Create(PlanGoal goal, int runsPerWeek, PlanInputs input, DateTime today,
        IReadOnlyCollection<DayOfWeek>? runDays = null)
    {
        runsPerWeek = Math.Clamp(runsPerWeek, 3, 4);
        var longShare = runsPerWeek == 3 ? 0.40 : 0.35;   // part of the week's distance in the long run

        // Start this week if it's early in the week, otherwise next Monday
        var monday = today.Date.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var start = today.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday ? monday : monday.AddDays(7);

        // Starting point: never above what the runner already does
        var minLong = goal switch { PlanGoal.TenK => 4.0, PlanGoal.HalfMarathon => 6.0, _ => 2.0 };
        var startLong = Math.Max(minLong, Math.Min(input.LongestRunKm, Math.Max(input.WeeklyKm * longShare * 1.2, minLong)));
        var goalKm = GoalKm(goal);

        // Long run per week: +10% (at least +0.5 km) until the goal distance, recovery every 4th week
        var longs = new List<double>();
        var buildLong = startLong;
        var minWeeks = goal switch { PlanGoal.FiveK => 4, PlanGoal.TenK => 6, PlanGoal.HalfMarathon => 10, _ => 6 };
        var targetLong = goal switch
        {
            PlanGoal.Consistency => startLong,
            PlanGoal.HalfMarathon => HalfMarathonLongestTraining,
            _ => goalKm,
        };
        var maxWeeks = goal == PlanGoal.HalfMarathon ? 24 : 20;
        for (int w = 1; w <= maxWeeks; w++)
        {
            if (w % 4 == 0) { longs.Add(RoundDown(buildLong * RecoveryWeekShare)); continue; }
            // Grow by 10% (at least 0.5 km), except straight after a lighter week: then just return to the previous level
            if (w > 1 && (w - 1) % 4 != 0) buildLong = Math.Min(targetLong, Math.Max(buildLong * (1 + MaxWeeklyGrowth), buildLong + 0.5));
            longs.Add(RoundDown(buildLong));
            // Done once the goal distance has been reached in a long run, plus room for the minimum length
            if (buildLong >= targetLong - 0.01 && longs.Count >= minWeeks - 1) break;
        }
        // Final week: taper into the goal run
        longs.Add(goal == PlanGoal.Consistency ? Round(buildLong) : goalKm);
        var weeks = longs.Count;

        // The runner's days (exactly one per run), in week order; the last one gets the long run
        var days = (runDays != null && runDays.Distinct().Count() == runsPerWeek ? runDays.Distinct() : DefaultDays(runsPerWeek))
            .OrderBy(WeekIndex).ToArray();

        var sessions = new List<PlannedSession>();
        double? previousWeekKm = null;
        for (int w = 1; w <= weeks; w++)
        {
            var isLast = w == weeks;
            var isRecovery = w % 4 == 0 && !isLast;
            var longKm = longs[w - 1];
            var weekly = isLast ? longKm + (longKm / longShare - longKm) * TaperShare * 0.6 : longKm / longShare;
            // Safety cap: a week may grow at most 10% or 2.5 km on the one before, so the plan never
            // trips the injury risk's weekly-spike check (which needs both +10% and +3 km)
            if (previousWeekKm is double prev && !isLast)
                weekly = Math.Min(weekly, prev + Math.Max(prev * MaxWeeklyGrowth, 2.5));
            var shortCount = runsPerWeek - 1;
            var shortKm = Math.Max(1.5, RoundDown((weekly - longKm) / shortCount));
            previousWeekKm = longKm + shortKm * shortCount;
            var runWalk = input.Experience == ExperienceLevel.New && goal != PlanGoal.TenK && w <= 2;
            var tempoAllowed = input.Experience == ExperienceLevel.Regular && goal != PlanGoal.Consistency
                               && w >= 2 && !isRecovery && !isLast;

            var weekStart = start.AddDays((w - 1) * 7);
            for (int i = 0; i < days.Length; i++)
            {
                var date = weekStart.AddDays(((int)days[i] + 6) % 7);
                var isLongDay = i == days.Length - 1;
                if (isLongDay)
                {
                    sessions.Add(isLast && goal != PlanGoal.Consistency
                        ? new(w, date, SessionKind.Normal, longKm, $"Goal run · {longKm:0.#} km",
                              $"Your {GoalName(goal)} goal run. Start easy, settle into a steady pace you can hold, and enjoy it. You trained for this.", IsGoalRun: true)
                        : new(w, date, SessionKind.Long, longKm, $"Long run · {longKm:0.#} km",
                              isRecovery ? "A lighter long run this week so your body can absorb the training. Easy, conversational pace."
                                         : "Your key run of the week. Easy, conversational pace the whole way; it's about time on your feet, not speed."));
                }
                else if (tempoAllowed && i == 1)
                {
                    sessions.Add(new(w, date, SessionKind.Tempo, shortKm, $"Tempo run · {shortKm:0.#} km",
                        "Warm up with 10 easy minutes, run 15–20 minutes comfortably hard (short phrases only), then cool down easy."));
                }
                else if (runWalk)
                {
                    sessions.Add(new(w, date, SessionKind.Easy, shortKm, $"Run-walk · {shortKm:0.#} km",
                        "Alternate 1–2 minutes of gentle running with 1 minute of walking. Run a little longer each time it feels easy."));
                }
                else
                {
                    sessions.Add(new(w, date, SessionKind.Easy, shortKm, $"Easy run · {shortKm:0.#} km",
                        isLast ? "Short and easy to keep your legs fresh for the goal run."
                               : "Comfortable, conversational pace. Most of your running should feel like this."));
                }
            }
        }

        return new TrainingPlan
        {
            Goal = goal,
            RunsPerWeek = runsPerWeek,
            StartDate = start,
            Weeks = weeks,
            CreatedAt = today,
            StartWeeklyKm = Math.Round(input.WeeklyKm, 1),
            StartLongestKm = Math.Round(input.LongestRunKm, 1),
            Sessions = sessions,
            RunDays = days.ToList(),
        };
    }

    // ---------- Progress ----------

    // A session counts as done when there's a run that day of at least half the planned distance
    public static bool IsDone(PlannedSession s, IReadOnlyList<(DateTime Day, double Km)> runs) =>
        runs.Any(r => r.Day.Date == s.Date.Date && r.Km >= s.Km * 0.5);

    public static SessionStatus Status(PlannedSession s, IReadOnlyList<(DateTime Day, double Km)> runs, DateTime today) =>
        IsDone(s, runs) ? SessionStatus.Done
        : s.Date.Date < today.Date ? SessionStatus.Missed
        : s.Date.Date == today.Date ? SessionStatus.Today
        : SessionStatus.Upcoming;

    // Which sessions are done, allowing for life: a run counts for the session on its own day, and a
    // run on a day *without* a session counts for a not-yet-done session the day before (ran a day
    // late) or else the day after (ran a day early). One run ticks off at most one session, and it
    // still has to cover at least half the planned distance.
    public static HashSet<PlannedSession> DoneSessions(TrainingPlan plan, IReadOnlyList<(DateTime Day, double Km)> runs)
    {
        var done = plan.Sessions.Where(s => IsDone(s, runs)).ToHashSet();
        var byDate = plan.Sessions.GroupBy(s => s.Date.Date).ToDictionary(g => g.Key, g => g.First());

        foreach (var run in runs.OrderBy(r => r.Day))
        {
            var day = run.Day.Date;
            if (byDate.ContainsKey(day)) continue;   // that day has its own session
            foreach (var neighbour in new[] { day.AddDays(-1), day.AddDays(1) })
            {
                if (byDate.TryGetValue(neighbour, out var s) && !done.Contains(s) && run.Km >= s.Km * 0.5)
                {
                    done.Add(s);
                    break;
                }
            }
        }
        return done;
    }

    public static SessionStatus Status(PlannedSession s, ISet<PlannedSession> done, DateTime today) =>
        done.Contains(s) ? SessionStatus.Done
        : s.Date.Date < today.Date ? SessionStatus.Missed
        : s.Date.Date == today.Date ? SessionStatus.Today
        : SessionStatus.Upcoming;

    // Share of a finished week's sessions that were done (null for weeks not over yet)
    public static double? WeekCompletion(TrainingPlan plan, int week, IReadOnlyList<(DateTime Day, double Km)> runs, DateTime today)
    {
        var sessions = plan.InWeek(week).ToList();
        if (sessions.Count == 0 || sessions.Max(s => s.Date) >= today.Date) return null;
        var done = DoneSessions(plan, runs);
        return sessions.Count(done.Contains) / (double)sessions.Count;
    }

    // ---------- Adapting ----------

    // Today's planned run (adapted) and whether it's already done; null on days without a run or
    // outside the plan. Used by the reminders and notifications.
    public static (AdaptedSession Session, bool Done)? Today(TrainingPlan? plan, IReadOnlyList<(DateTime Day, double Km)> runs,
        DateTime today, RiskAssessment? risk)
    {
        var s = plan?.Sessions.FirstOrDefault(x => x.Date.Date == today.Date);
        if (plan == null || s == null) return null;
        return (Adapt(plan, s, runs, today.Date, risk, null), DoneSessions(plan, runs).Contains(s));
    }

    // The session as it should be run today: scaled back after a mostly missed week (this week repeats
    // last week's distance instead of progressing), then adjusted to today's injury risk.
    public static AdaptedSession Adapt(TrainingPlan plan, PlannedSession s, IReadOnlyList<(DateTime Day, double Km)> runs,
        DateTime today, RiskAssessment? risk, RunnerProfile? profile)
    {
        var kind = s.Kind;
        var km = s.Km;
        var notes = new List<string>();

        // 1. Progress: most of last week missed → don't progress this week. Each run is capped at the
        //    matching run of last week (same slot: the long run at last week's long run, and so on).
        if (s.Week > 1 && WeekCompletion(plan, s.Week - 1, runs, today) is double done && done < 0.5)
        {
            var slot = plan.InWeek(s.Week).OrderBy(x => x.Date).ToList().IndexOf(s);
            var previous = plan.InWeek(s.Week - 1).OrderBy(x => x.Date).ElementAtOrDefault(slot);
            if (previous != null && previous.Km < km && !s.IsGoalRun)
            {
                km = previous.Km;
                notes.Add("You missed most of last week, so this week repeats last week's distance instead of increasing it.");
            }
        }

        // 2. Today's injury risk (only matters for today and later)
        if (risk is { HasEnoughData: true } && s.Date.Date >= today.Date && !s.IsGoalRun)
        {
            var adj = RiskGuidance.Adjustment(risk);
            if (adj.SuggestRestDay && s.Date.Date == today.Date)
            {
                kind = SessionKind.Rest;
                km = 0;
                notes.Add("Your injury risk shows too few rest days lately, so today is a rest day instead. The plan carries on next session.");
            }
            else if (adj.SwapForRecoveryRun)
            {
                kind = SessionKind.Recovery;
                km = Round(Math.Max(1.5, km * adj.VolumeMultiplier));
                notes.Add("Your injury risk is high, so this is a short, very easy recovery run instead.");
            }
            else if (adj.VolumeMultiplier < 1 || adj.CapIntensityToEasy)
            {
                if (adj.CapIntensityToEasy && kind is SessionKind.Tempo) kind = SessionKind.Easy;
                if (adj.CapIntensityToEasy && kind is SessionKind.Long) kind = SessionKind.Easy;
                km = Round(Math.Max(1.5, km * adj.VolumeMultiplier));
                notes.Add($"Your injury risk is moderate, so this run is about {(1 - adj.VolumeMultiplier):P0} shorter and kept at an easy pace.");
            }
        }

        var title = kind == s.Kind && Math.Abs(km - s.Km) < 0.01 ? s.Title : TitleFor(kind, km, s);
        var detail = kind == s.Kind ? s.Detail : DetailFor(kind);
        detail += (profile ?? RunnerProfile.Unknown).HeartRateTarget(kind);
        return new AdaptedSession(s, kind, km, title, detail, notes.Count > 0 ? string.Join(" ", notes) : null);
    }

    private static string TitleFor(SessionKind kind, double km, PlannedSession s) => kind switch
    {
        SessionKind.Rest => "Rest day",
        SessionKind.Recovery => $"Recovery run · {km:0.#} km",
        SessionKind.Easy => $"Easy run · {km:0.#} km",
        SessionKind.Long => $"Long run · {km:0.#} km",
        SessionKind.Tempo => $"Tempo run · {km:0.#} km",
        _ => s.IsGoalRun ? $"Goal run · {km:0.#} km" : $"Run · {km:0.#} km",
    };

    private static string DetailFor(SessionKind kind) => kind switch
    {
        SessionKind.Rest => "Take today off, or go for a gentle walk. Rest is when your body adapts.",
        SessionKind.Recovery => "Short and very easy, no faster than a relaxed jog. Stop if anything hurts.",
        _ => "Comfortable, conversational pace.",
    };

    // Nearest 0.5 km
    private static double Round(double km) => Math.Round(km * 2, MidpointRounding.AwayFromZero) / 2;

    // Down to 0.5 km: used for the build-up so rounding never adds to the weekly increase
    private static double RoundDown(double km) => Math.Floor(km * 2 + 1e-9) / 2;
}
