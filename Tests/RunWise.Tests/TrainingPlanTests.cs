using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;
using Xunit;

namespace RunWise.Tests;

// The adaptive training plan: how it's built, how progress is tracked and how it adapts.
public class TrainingPlanTests
{
    private static readonly DateTime Monday = new(2026, 11, 16);   // a Monday
    private static readonly IReadOnlyList<(DateTime, double)> NoRuns = Array.Empty<(DateTime, double)>();

    private static TrainingPlan FiveK(ExperienceLevel exp = ExperienceLevel.Beginner, double weekly = 8, double longest = 3) =>
        TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(weekly, longest, exp), Monday);

    // ---------- Building ----------

    [Fact]
    public void FiveK_EndsWithA5kGoalRunOnTheLastDay()
    {
        var plan = FiveK();
        var last = plan.Sessions.OrderBy(s => s.Date).Last();
        Assert.True(last.IsGoalRun);
        Assert.Equal(5, last.Km);
        Assert.Equal(plan.Weeks, last.Week);
    }

    [Fact]
    public void TenK_EndsWithA10kGoalRun()
    {
        var plan = TrainingPlanner.Create(PlanGoal.TenK, 4, new PlanInputs(15, 6, ExperienceLevel.Regular), Monday);
        Assert.Equal(10, plan.Sessions.Single(s => s.IsGoalRun).Km);
        Assert.True(plan.Weeks >= 6);
    }

    [Fact]
    public void LongRun_NeverGrowsMoreThanAbout10PercentOverTheRecentLongest()
    {
        // Same comparison as the injury risk's long-run check: against the longest run of the
        // previous few weeks, so returning to the build after a lighter week isn't a "spike"
        var plan = TrainingPlanner.Create(PlanGoal.TenK, 3, new PlanInputs(10, 4, ExperienceLevel.Regular), Monday);
        var longs = plan.Sessions.Where(s => s.Kind is SessionKind.Long || s.IsGoalRun).OrderBy(s => s.Week).ToList();
        for (int i = 1; i < longs.Count; i++)
        {
            var recentLongest = longs.Skip(Math.Max(0, i - 3)).Take(Math.Min(3, i)).Max(s => s.Km);
            // +10% or +0.5 km (whichever is more), plus 0.5 km for rounding to the nearest half km
            var allowed = Math.Max(recentLongest * 1.1, recentLongest + 0.5) + 0.5;
            Assert.True(longs[i].Km <= allowed, $"week {longs[i].Week}: {longs[i].Km} km after recent longest {recentLongest} km");
        }
    }

    [Theory]
    [InlineData(PlanGoal.FiveK, 3, 8, 3, ExperienceLevel.Beginner)]
    [InlineData(PlanGoal.TenK, 3, 10, 4, ExperienceLevel.Beginner)]
    [InlineData(PlanGoal.TenK, 4, 15, 6, ExperienceLevel.Regular)]
    [InlineData(PlanGoal.Consistency, 4, 12, 5, ExperienceLevel.Regular)]
    public void Plan_NeverTripsTheInjuryRisksOwnWeeklySpikeCheck(PlanGoal goal, int runs, double weekly, double longest, ExperienceLevel exp)
    {
        // The weekly-spike factor flags a week that is >10% AND >= 3 km above the week before
        var c = InjuryRiskConfig.Default;
        var plan = TrainingPlanner.Create(goal, runs, new PlanInputs(weekly, longest, exp), Monday);
        for (int w = 2; w <= plan.Weeks; w++)
        {
            double before = plan.PlannedKm(w - 1), now = plan.PlannedKm(w);
            var spike = now - before >= c.WeeklySpikeMinIncreaseKm && (now - before) / before > c.WeeklySpikeStartRatio;
            Assert.False(spike, $"{goal} week {w}: {now} km after {before} km");
        }
    }

    [Fact]
    public void EveryFourthWeek_IsLighter()
    {
        var plan = TrainingPlanner.Create(PlanGoal.TenK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), Monday);
        Assert.True(plan.Weeks > 5);
        Assert.True(plan.PlannedKm(4) < plan.PlannedKm(3));
    }

    [Fact]
    public void StartsFromCurrentLevel_NotAbove()
    {
        var plan = FiveK(weekly: 6, longest: 2.5);
        var firstLong = plan.InWeek(1).Single(s => s.Kind == SessionKind.Long);
        Assert.True(firstLong.Km <= 2.5);
    }

    [Fact]
    public void RunsPerWeek_MatchesTheChoice()
    {
        var plan = TrainingPlanner.Create(PlanGoal.FiveK, 4, new PlanInputs(10, 4, ExperienceLevel.Regular), Monday);
        Assert.All(Enumerable.Range(1, plan.Weeks), w => Assert.Equal(4, plan.InWeek(w).Count()));
    }

    [Fact]
    public void StartsThisWeek_EarlyInTheWeek_OtherwiseNextMonday()
    {
        Assert.Equal(Monday, TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), Monday.AddDays(2)).StartDate);
        Assert.Equal(Monday.AddDays(7), TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), Monday.AddDays(4)).StartDate);
    }

    [Fact]
    public void TempoRuns_OnlyForRegularRunners()
    {
        Assert.Contains(FiveK(ExperienceLevel.Regular, 12, 4).Sessions, s => s.Kind == SessionKind.Tempo);
        Assert.DoesNotContain(FiveK(ExperienceLevel.Beginner).Sessions, s => s.Kind == SessionKind.Tempo);
        Assert.DoesNotContain(FiveK(ExperienceLevel.New).Sessions, s => s.Kind == SessionKind.Tempo);
    }

    [Fact]
    public void NewRunners_StartWithRunWalks()
    {
        var plan = FiveK(ExperienceLevel.New, 3, 2);
        Assert.Contains(plan.InWeek(1), s => s.Title.StartsWith("Run-walk"));
    }

    // ---------- Progress ----------

    [Fact]
    public void Session_IsDone_WhenARunThatDayCoversAtLeastHalfTheDistance()
    {
        var plan = FiveK();
        var s = plan.InWeek(1).First();
        Assert.True(TrainingPlanner.IsDone(s, new[] { (s.Date.AddHours(7), s.Km * 0.6) }));
        Assert.False(TrainingPlanner.IsDone(s, new[] { (s.Date.AddHours(7), s.Km * 0.3) }));
        Assert.False(TrainingPlanner.IsDone(s, new[] { (s.Date.AddDays(1), s.Km) }));
    }

    [Fact]
    public void Status_MissedTodayUpcoming()
    {
        var plan = FiveK();
        var s = plan.InWeek(1).First();
        Assert.Equal(SessionStatus.Missed, TrainingPlanner.Status(s, NoRuns, s.Date.AddDays(1)));
        Assert.Equal(SessionStatus.Today, TrainingPlanner.Status(s, NoRuns, s.Date));
        Assert.Equal(SessionStatus.Upcoming, TrainingPlanner.Status(s, NoRuns, s.Date.AddDays(-1)));
    }

    // ---------- Adapting ----------

    [Fact]
    public void MostlyMissedWeek_NextWeekDoesNotProgress()
    {
        var plan = FiveK();
        var week2 = plan.InWeek(2).Single(s => s.Kind == SessionKind.Long);
        var today = week2.Date;
        var adapted = TrainingPlanner.Adapt(plan, week2, NoRuns, today, risk: null, profile: null);
        if (plan.PlannedKm(2) > plan.PlannedKm(1))
        {
            Assert.True(adapted.Km < week2.Km);
            Assert.Contains("missed most of last week", adapted.AdaptationNote);
        }
    }

    [Fact]
    public void CompletedWeek_KeepsTheProgression()
    {
        var plan = FiveK();
        var runs = plan.InWeek(1).Select(s => (s.Date, s.Km)).ToList();
        var week2 = plan.InWeek(2).Single(s => s.Kind == SessionKind.Long);
        var adapted = TrainingPlanner.Adapt(plan, week2, runs, week2.Date, null, null);
        Assert.Equal(week2.Km, adapted.Km);
        Assert.Null(adapted.AdaptationNote);
    }

    [Fact]
    public void HighRisk_TurnsTodaysRunIntoARecoveryRun()
    {
        var plan = FiveK(ExperienceLevel.Regular, 12, 4);
        var s = plan.InWeek(2).Single(x => x.Kind == SessionKind.Long);
        var adapted = TrainingPlanner.Adapt(plan, s, plan.InWeek(1).Select(x => (x.Date, x.Km)).ToList(), s.Date,
            RiskPreviewSamples.High(s.Date), null);
        Assert.Contains(adapted.Kind, new[] { SessionKind.Recovery, SessionKind.Rest });
        Assert.True(adapted.Km < s.Km);
        Assert.Contains("injury risk", adapted.AdaptationNote ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ModerateRisk_MakesTempoEasyAndShorter()
    {
        var plan = FiveK(ExperienceLevel.Regular, 12, 4);
        var tempo = plan.Sessions.First(x => x.Kind == SessionKind.Tempo);
        var runs = plan.Sessions.Where(x => x.Date < tempo.Date).Select(x => (x.Date, x.Km)).ToList();
        var adapted = TrainingPlanner.Adapt(plan, tempo, runs, tempo.Date, RiskPreviewSamples.Moderate(tempo.Date), null);
        Assert.Equal(SessionKind.Easy, adapted.Kind);
        Assert.True(adapted.Km <= tempo.Km);
    }

    [Fact]
    public void LowRisk_LeavesTheSessionAlone_AndAddsAHeartRateTarget()
    {
        var plan = FiveK();
        var s = plan.InWeek(1).First();
        var adapted = TrainingPlanner.Adapt(plan, s, NoRuns, s.Date, RiskPreviewSamples.Low(s.Date),
            new RunnerProfile(ExperienceLevel.Beginner, 187));
        Assert.Equal(s.Km, adapted.Km);
        Assert.Contains("bpm", adapted.Detail);
    }

    [Fact]
    public void GoalRun_IsNeverChangedByTheRisk()
    {
        var plan = FiveK();
        var goal = plan.Sessions.Single(s => s.IsGoalRun);
        var adapted = TrainingPlanner.Adapt(plan, goal, plan.Sessions.Select(s => (s.Date, s.Km)).ToList(), goal.Date,
            RiskPreviewSamples.Moderate(goal.Date), null);
        Assert.Equal(goal.Km, adapted.Km);
        Assert.True(adapted.Planned.IsGoalRun);
    }

    // ---------- Today (reminders / notifications) ----------

    [Fact]
    public void Today_RunDay_ReturnsSessionUntilItIsRun()
    {
        var plan = FiveK();
        var s = plan.Sessions[0];
        var today = TrainingPlanner.Today(plan, NoRuns, s.Date, null);
        Assert.NotNull(today);
        Assert.False(today!.Value.Done);
        Assert.Equal(s, today.Value.Session.Planned);

        var ran = new List<(DateTime, double)> { (s.Date.AddHours(7), s.Km) };
        Assert.True(TrainingPlanner.Today(plan, ran, s.Date, null)!.Value.Done);
    }

    [Fact]
    public void Today_NoPlanOrRestDay_ReturnsNull()
    {
        var plan = FiveK();
        Assert.Null(TrainingPlanner.Today(null, NoRuns, Monday, null));
        Assert.Null(TrainingPlanner.Today(plan, NoRuns, plan.Sessions[0].Date.AddDays(1), null));   // day after a run
    }

    // ---------- Suggestion ----------

    [Fact]
    public void Suggest_NoRecentRuns_StartsWithConsistencyAnd3Runs()
    {
        var s = TrainingPlanner.Suggest(new PlanInputs(0, 0, ExperienceLevel.Beginner), recentRuns: 0);
        Assert.Equal(PlanGoal.Consistency, s.Goal);
        Assert.Equal(3, s.RunsPerWeek);
    }

    [Fact]
    public void Suggest_NewRunner_Gets5kWith3RunsEvenIfRunningOften()
    {
        var s = TrainingPlanner.Suggest(new PlanInputs(10, 6, ExperienceLevel.New), recentRuns: 4);
        Assert.Equal(PlanGoal.FiveK, s.Goal);
        Assert.Equal(3, s.RunsPerWeek);
    }

    [Fact]
    public void Suggest_ShortRuns_Gets5k()
    {
        var s = TrainingPlanner.Suggest(new PlanInputs(8, 3, ExperienceLevel.Beginner), recentRuns: 8);
        Assert.Equal(PlanGoal.FiveK, s.Goal);
        Assert.Equal(3, s.RunsPerWeek);
    }

    [Fact]
    public void Suggest_AlreadyRunning5k_Gets10k()
    {
        var s = TrainingPlanner.Suggest(new PlanInputs(15, 5.5, ExperienceLevel.Regular), recentRuns: 9);
        Assert.Equal(PlanGoal.TenK, s.Goal);
    }

    [Fact]
    public void Suggest_FourRunsOnlyWhenAlreadyAveraging3AWeek()
    {
        var input = new PlanInputs(20, 6, ExperienceLevel.Regular);
        Assert.Equal(4, TrainingPlanner.Suggest(input, recentRuns: 12).RunsPerWeek);
        Assert.Equal(3, TrainingPlanner.Suggest(input, recentRuns: 11).RunsPerWeek);
    }

    // ---------- Chosen days ----------

    [Fact]
    public void ChosenDays_AreUsed_LongRunOnTheLastOne()
    {
        var days = new[] { DayOfWeek.Saturday, DayOfWeek.Monday, DayOfWeek.Wednesday };
        var plan = TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), Monday, days);

        var week1 = plan.InWeek(1).OrderBy(s => s.Date).ToList();
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday }, week1.Select(s => s.Date.DayOfWeek));
        Assert.Equal(SessionKind.Long, week1[2].Kind);
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday }, plan.RunDays);
    }

    [Fact]
    public void WrongNumberOfDays_FallsBackToTheDefaults()
    {
        var plan = TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), Monday,
            new[] { DayOfWeek.Monday });
        Assert.Equal(TrainingPlanner.DefaultDays(3), plan.RunDays);
    }

    [Fact]
    public void BackToBackDays_AreSpotted()
    {
        Assert.False(TrainingPlanner.HasBackToBackDays(TrainingPlanner.DefaultDays(3)));
        Assert.True(TrainingPlanner.HasBackToBackDays(new[] { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Wednesday }));
        Assert.True(TrainingPlanner.HasBackToBackDays(new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Thursday }));
    }

    // ---------- A day early or late still counts ----------

    [Fact]
    public void RunADayLate_CountsForTheMissedSession()
    {
        var plan = FiveK();
        var tuesday = plan.InWeek(1).OrderBy(s => s.Date).First();          // Tue session
        var wednesdayRun = (tuesday.Date.AddDays(1).AddHours(7), tuesday.Km);

        var done = TrainingPlanner.DoneSessions(plan, new[] { wednesdayRun });

        Assert.Contains(tuesday, done);
        Assert.Equal(SessionStatus.Done, TrainingPlanner.Status(tuesday, done, tuesday.Date.AddDays(3)));
    }

    [Fact]
    public void OneRun_TicksOffOnlyOneSession_AndOnlyOnFreeDays()
    {
        var plan = FiveK();
        var week1 = plan.InWeek(1).OrderBy(s => s.Date).ToList();          // Tue, Thu, Sun
        var wednesdayRun = (week1[0].Date.AddDays(1).AddHours(7), week1[0].Km);

        var done = TrainingPlanner.DoneSessions(plan, new[] { wednesdayRun });
        Assert.Contains(week1[0], done);
        Assert.DoesNotContain(week1[1], done);   // Thursday still to do

        // a short run doesn't count, and a run on another session's day only counts for that one
        Assert.Empty(TrainingPlanner.DoneSessions(plan, new[] { (week1[0].Date.AddDays(1), week1[0].Km * 0.3) }));
        Assert.Equal(new[] { week1[1] }, TrainingPlanner.DoneSessions(plan, new[] { (week1[1].Date, week1[1].Km) }));
    }

    // ---------- Half marathon ----------

    [Fact]
    public void HalfMarathon_BuildsLongRunsTo16kAndEndsWithTheRace()
    {
        var plan = TrainingPlanner.Create(PlanGoal.HalfMarathon, 4, new PlanInputs(25, 10, ExperienceLevel.Regular), Monday);

        var goal = plan.Sessions.Single(s => s.IsGoalRun);
        Assert.Equal(21.1, goal.Km, 1);
        Assert.Equal(plan.Sessions.Max(s => s.Date), goal.Date);
        var longestTraining = plan.Sessions.Where(s => !s.IsGoalRun).Max(s => s.Km);
        Assert.InRange(longestTraining, 14, TrainingPlanner.HalfMarathonLongestTraining);
        Assert.InRange(plan.Weeks, 10, 24);
        Assert.Contains("half marathon goal run", goal.Detail);
    }

    [Fact]
    public void Suggest_LongRunnersGetAHalfMarathon()
    {
        var s = TrainingPlanner.Suggest(new PlanInputs(25, 11, ExperienceLevel.Regular), recentRuns: 12);
        Assert.Equal(PlanGoal.HalfMarathon, s.Goal);
    }
}
