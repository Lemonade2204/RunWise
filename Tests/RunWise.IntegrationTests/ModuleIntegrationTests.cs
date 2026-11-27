using RunWise.Models;
using RunWise.Services;
using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;
using Xunit;
using Xunit.Abstractions;
using static RunWise.IntegrationTests.TestData;

namespace RunWise.IntegrationTests;

// Each test passes data out of one module and into the next, the way the app does, and checks the
// result on the receiving side. Test IDs match Table "Integration Testing" / Appendix E of the manuscript.
// Each test prints "[INT-xxx] Expected: ... | Actual: ..." to the test output.
public class ModuleIntegrationTests(ITestOutputHelper output)
{
    void Log(string id, string expected, object? actual) =>
        output.WriteLine($"[{id}] Expected: {expected} | Actual: {actual}");

    static WatchWorkout Workout(string recordId, DateTime startUtc, int minutes, double meters, bool walk = false) =>
        new(recordId, "com.sec.android.app.shealth", startUtc, startUtc.AddMinutes(minutes), meters,
            Steps: null, CaloriesKcal: null, Route: Array.Empty<RunSession.RoutePoint>(), IsWalk: walk);

    static readonly DateTime MorningUtc = DateTime.SpecifyKind(Today.AddDays(-1).AddHours(6), DateTimeKind.Utc);

    // ---------- Smartwatch -> Run History ----------

    [Fact(DisplayName = "[INT-001] Smartwatch -> Run History: a watch run is imported once with a Watch label")]
    public void WatchRun_IsImportedIntoHistory_Once()
    {
        var history = new List<RunSession>();
        var workout = Workout("hc-run-1", MorningUtc, 30, 5000);

        var fresh = WatchRunImport.NewWorkouts(new[] { workout }, history, new HashSet<string>());
        history.AddRange(fresh.Select(WatchRunImport.ToRun));
        var again = WatchRunImport.NewWorkouts(new[] { workout }, history, new HashSet<string>());

        var run = Assert.Single(history);
        Log("INT-001", "1 run, 5.00 km, Watch source, 0 new on re-import",
            $"{history.Count} run, {run.DistanceKm:0.00} km, watch={WatchRunImport.IsWatchRun(run.Id)}, {again.Count} new on re-import");
        Assert.True(WatchRunImport.IsWatchRun(run.Id));
        Assert.Equal(5.0, run.DistanceKm, 2);
        Assert.Equal(TimeSpan.FromMinutes(30), run.Duration);
        Assert.Equal(6500, run.Steps);      // estimated like RunWise runs when the watch sent none
        Assert.Equal(310, run.Calories);
        Assert.Empty(again);
    }

    [Fact(DisplayName = "[INT-002] Run Tracking + Smartwatch: a run tracked on both is kept once")]
    public void RunTrackedOnPhoneAndWatch_IsNotDuplicated()
    {
        // Run Tracking saved this run on the phone while the watch recorded it too
        var phoneRun = new RunSession
        {
            StartTime = MorningUtc.AddMinutes(1),
            EndTime = MorningUtc.AddMinutes(31),
            Duration = TimeSpan.FromMinutes(30),
            DistanceMeters = 4950
        };
        var watch = Workout("hc-run-2", MorningUtc, 30, 5000);

        var fresh = WatchRunImport.NewWorkouts(new[] { watch }, new[] { phoneRun }, new HashSet<string>());

        Log("INT-002", "0 watch runs added; phone run stays a RunWise run",
            $"{fresh.Count} added; phone run watch={WatchRunImport.IsWatchRun(phoneRun.Id)}");
        Assert.Empty(fresh);
        Assert.False(WatchRunImport.IsWatchRun(phoneRun.Id));
    }

    [Fact(DisplayName = "[INT-003] Smartwatch heart rate -> Health Analytics: one source, correct zone time")]
    public void WatchHeartRate_FeedsHeartRateZones()
    {
        // The watch app and Google Fit both report the same 10 minutes at 150 bpm
        var samples = new List<(string, DateTime, int)>();
        for (int s = 0; s < 600; s += 10)
        {
            samples.Add(("com.sec.android.app.shealth", MorningUtc.AddSeconds(s), 150));
            samples.Add(("com.google.android.apps.fitness", MorningUtc.AddSeconds(s), 150));
        }

        var (source, readings) = WatchRunImport.PickHeartRateSource(samples, "com.sec.android.app.shealth");
        var maxHr = TrainingAnalytics.EstimateMaxHeartRate(age: 30, highestSeenOnRuns: null);   // 187
        var zones = TrainingAnalytics.TimeInZones(new[] { (IReadOnlyList<(DateTime, int)>)readings }, maxHr);

        Log("INT-003", "Samsung Health only, 60 readings, 100% Cardio, ~595 s",
            $"{WatchRunImport.SourceName(source!)}, {readings.Count} readings, {zones.Share(HeartRateZone.Cardio):P0} Cardio, {zones.TotalSeconds} s");
        Assert.Equal("com.sec.android.app.shealth", source);
        Assert.Equal(60, readings.Count);                 // not 120: the copy isn't mixed in
        Assert.Equal(1.0, zones.Share(HeartRateZone.Cardio));
        Assert.Equal(595, zones.TotalSeconds);
    }

    // ---------- Run History -> Injury Risk Assessment ----------

    [Fact(DisplayName = "[INT-004] Smartwatch -> Injury Risk: too few imported runs gives 'Not enough data yet'")]
    public void FewImportedRuns_NotEnoughDataYet()
    {
        var runs = new[]
        {
            WatchRunImport.ToRun(Workout("hc-a", MorningUtc.AddDays(-3), 30, 5000)),
            WatchRunImport.ToRun(Workout("hc-b", MorningUtc, 30, 5000)),
        };

        var risk = AssessInjuryRisk(runs);
        var card = RiskPresentation.Card(risk);

        Log("INT-004", "HasEnoughData = false, card says 'Not enough data yet'", $"HasEnoughData = {risk.HasEnoughData}, card says '{card.Headline}'");
        Assert.False(risk.HasEnoughData);
        Assert.Equal("Not enough data yet", card.Headline);
    }

    [Fact(DisplayName = "[INT-005] Run History -> Injury Risk: a steady training load is LOW")]
    public void SteadyHistory_IsLowRisk()
    {
        var risk = AssessInjuryRisk(SteadyBase(0));

        Log("INT-005", "LOW, score 0-29, no factor flagged", $"{risk.Level}, score {risk.Score}, {risk.FlaggedFactors.Count()} flagged");
        Assert.True(risk.HasEnoughData);
        Assert.Equal(RiskLevel.Low, risk.Level);
        Assert.InRange(risk.Score, 0, 29);
    }

    [Fact(DisplayName = "[INT-006] Run History -> Injury Risk: a weekly distance jump raises the risk")]
    public void WeeklySpike_RaisesRisk()
    {
        var before = AssessInjuryRisk(SteadyBase(0));

        // the same base, but this week's four runs are 9 km instead of 5 km (+80%)
        var runs = SteadyBase(7);
        foreach (var d in new[] { 0, 2, 4, 6 }) runs.Add(Run(d, 9));
        var after = AssessInjuryRisk(runs);

        Log("INT-006", "score goes up, Weekly spike flagged, level MODERATE or HIGH",
            $"score {before.Score} -> {after.Score}, flagged: {string.Join(", ", after.FlaggedFactors.Select(f => f.Id))}, level {after.Level}");
        Assert.True(after.Score > before.Score);
        Assert.Contains(after.FlaggedFactors, f => f.Id == RiskFactorId.WeeklySpike);
        Assert.True(after.Level >= RiskLevel.Moderate);
    }

    [Fact(DisplayName = "[INT-007] Run History -> Injury Risk: 5+ days in a row flags recovery")]
    public void ConsecutiveDays_FlagRecovery()
    {
        var runs = SteadyBase(7);
        for (int d = 0; d < 7; d++) runs.Add(Run(d, 5));   // 7 days in a row, same distance
        var risk = AssessInjuryRisk(runs);

        Log("INT-007", "InsufficientRecovery flagged, 5 or more days in a row",
            $"flagged: {string.Join(", ", risk.FlaggedFactors.Select(f => f.Id))}, {risk.Metrics.ConsecutiveRunDays} days in a row");
        Assert.Contains(risk.FlaggedFactors, f => f.Id == RiskFactorId.InsufficientRecovery);
        Assert.True(risk.Metrics.ConsecutiveRunDays >= 5);
    }

    [Fact(DisplayName = "[INT-008] Injury Risk -> Dashboard: a HIGH assessment shows on the risk card")]
    public void HighRisk_ShowsOnDashboardCard()
    {
        var risk = AssessInjuryRisk(OvertrainingHistory());
        var card = RiskPresentation.Card(risk);

        Log("INT-008", "High, score shown, 1-3 factors, disclaimer",
            $"{card.LevelText}, {card.ScoreText}, {card.TopFactors.Count} factors, disclaimer={card.Disclaimer == RiskGuidance.Disclaimer}");
        Assert.Equal(RiskLevel.High, risk.Level);
        Assert.Equal("High", card.LevelText);
        Assert.Equal($"{risk.Score}/100", card.ScoreText);
        Assert.InRange(card.TopFactors.Count, 1, RiskPresentation.MaxCardFactors);
        Assert.Equal(RiskGuidance.Disclaimer, card.Disclaimer);
    }

    // ---------- Injury Risk / Run History -> Training Plan ----------

    static readonly DayOfWeek[] MonWedSat = { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday };

    static TrainingPlan PlanFor(IReadOnlyList<RunSession> history) =>
        TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(15, 5, ExperienceLevel.Regular), Today, MonWedSat);

    static List<(DateTime Day, double Km)> PlanRuns(IEnumerable<RunSession> runs) =>
        runs.Select(r => (r.LocalStartTime.Date, r.DistanceKm)).ToList();

    [Fact(DisplayName = "[INT-009] Injury Risk -> Training Plan: HIGH risk turns today's run into rest or recovery")]
    public void HighRisk_AdaptsTodaysPlannedRun()
    {
        var history = OvertrainingHistory();
        var risk = AssessInjuryRisk(history);
        var plan = PlanFor(history);

        var today = TrainingPlanner.Today(plan, Array.Empty<(DateTime, double)>(), Today, risk);

        Assert.NotNull(today);
        var s = today.Value.Session;
        Log("INT-009", "planned run replaced by Rest or Recovery, with a note",
            $"{s.Planned.Kind} {s.Planned.Km} km -> {s.Kind} {s.Km} km; note: {s.AdaptationNote}");
        Assert.Contains(s.Kind, new[] { SessionKind.Rest, SessionKind.Recovery });
        Assert.True(s.Km < s.Planned.Km);
        Assert.False(string.IsNullOrEmpty(s.AdaptationNote));
    }

    [Fact(DisplayName = "[INT-010] Injury Risk -> Training Plan: LOW risk keeps today's run as planned")]
    public void LowRisk_KeepsTodaysPlannedRun()
    {
        var history = SteadyBase(1);
        var risk = AssessInjuryRisk(history);
        var plan = PlanFor(history);

        var s = TrainingPlanner.Today(plan, Array.Empty<(DateTime, double)>(), Today, risk)!.Value.Session;

        Log("INT-010", "same kind and distance, no note", $"{s.Planned.Kind} {s.Planned.Km} km -> {s.Kind} {s.Km} km; note: {s.AdaptationNote ?? "none"}");
        Assert.Equal(RiskLevel.Low, risk.Level);
        Assert.Equal(s.Planned.Kind, s.Kind);
        Assert.Equal(s.Planned.Km, s.Km);
        Assert.Null(s.AdaptationNote);
    }

    [Fact(DisplayName = "[INT-011] Run Tracking -> Training Plan: a saved run ticks off the planned session")]
    public void SavedRun_CompletesPlannedSession()
    {
        var plan = PlanFor(new List<RunSession>());
        var week1 = plan.InWeek(1).OrderBy(s => s.Date).ToList();
        var first = week1[0];
        var afterWeek = week1[^1].Date.AddDays(1);

        // the runner did the first session and skipped the rest of the week
        var run = Run(daysAgo: (int)(Today - first.Date).TotalDays, km: first.Km);
        var done = TrainingPlanner.DoneSessions(plan, PlanRuns(new[] { run }));
        var statuses = week1.Select(s => TrainingPlanner.Status(s, done, afterWeek)).ToList();

        Log("INT-011", "first session Done, the others Missed", string.Join(", ", statuses));
        Assert.Equal(SessionStatus.Done, statuses[0]);
        Assert.All(statuses.Skip(1), st => Assert.Equal(SessionStatus.Missed, st));
    }

    // ---------- Run History -> Health Analytics / Achievements ----------

    [Fact(DisplayName = "[INT-012] Run History -> Health Analytics: weekly totals match the saved runs")]
    public void History_FeedsWeeklyAnalytics()
    {
        var runs = new List<RunSession> { Run(0, 5), Run(2, 6, 5.5), Run(5, 4), Run(9, 10) };

        // same projection HealthAnalyticsViewModel uses
        var weeks = TrainingAnalytics.Weeks(
            runs.Select(r => new RunTotals(r.LocalStartTime, r.DistanceKm, r.Duration, r.Calories)), Today, 2);
        var thisWeek = weeks[^1];
        var expectedKm = runs.Take(3).Sum(r => r.DistanceKm);
        var expectedKcal = runs.Take(3).Sum(r => r.Calories);

        Log("INT-012", $"this week {expectedKm} km, 3 runs, {expectedKcal} kcal; last week 10 km",
            $"this week {thisWeek.DistanceKm} km, {thisWeek.Runs} runs, {thisWeek.Calories} kcal; last week {weeks[0].DistanceKm} km");
        Assert.Equal(expectedKm, thisWeek.DistanceKm, 3);
        Assert.Equal(3, thisWeek.Runs);
        Assert.Equal(expectedKcal, thisWeek.Calories);
        Assert.Equal(10, weeks[0].DistanceKm, 3);
        Assert.NotNull(thisWeek.PaceMinPerKm);
    }

    [Fact(DisplayName = "[INT-013] Run Tracking -> Achievements: a new 5 km run unlocks its badges")]
    public void NewRun_UnlocksAchievements()
    {
        var earlier = new List<RunSession> { Run(3, 3), Run(1, 3) };
        var newRun = Run(0, 5);

        var unlocked = Achievements.NewlyUnlocked(earlier, newRun).Select(a => a.Id).ToList();

        Log("INT-013", "run_5 (5K Finisher) and total_10 (First 10 km), not run_3 again", string.Join(", ", unlocked));
        Assert.Contains("run_5", unlocked);
        Assert.Contains("total_10", unlocked);
        Assert.DoesNotContain("run_3", unlocked);   // already earned by an earlier run
    }

    // ---------- Run Tracking -> Run Together ----------

    [Fact(DisplayName = "[INT-014] Run Tracking -> Run Together: runs during a challenge decide the winner")]
    public void ChallengeRuns_DecideStandingsAndWinner()
    {
        var start = new DateTimeOffset(Today.AddDays(-7), TimeSpan.Zero);
        var end = start.AddDays(7);
        var me = Guid.NewGuid();
        var friend = Guid.NewGuid();

        var runs = new List<ChallengeRun>
        {
            new() { UserId = me, IsMe = true, StartedAt = start.AddHours(7), DistanceKm = 5, DurationSeconds = 1800 },
            new() { UserId = me, IsMe = true, StartedAt = start.AddDays(3).AddHours(7), DistanceKm = 6, DurationSeconds = 2100 },
            new() { UserId = friend, StartedAt = start.AddDays(1).AddHours(18), DistanceKm = 9, DurationSeconds = 3000 },
            new() { UserId = friend, StartedAt = end.AddHours(2), DistanceKm = 20, DurationSeconds = 7000 },   // after the end: not counted
        };

        var days = ChallengeSummaryBuilder.BuildDays(runs, start, end);
        var standings = new List<ChallengeStanding>
        {
            new() { UserId = me, IsMe = true, DisplayName = "You", DistanceKm = days.Sum(d => d.KmOf(me)), JoinedAt = start },
            new() { UserId = friend, DisplayName = "Ana", DistanceKm = days.Sum(d => d.KmOf(friend)), JoinedAt = start.AddMinutes(1) },
        };
        var headline = ChallengeScore.Headline(standings, finished: true);

        Log("INT-014", "7 days; me 11 km, Ana 9 km; 'You won by 2.0 km'",
            $"{days.Count} days; me {standings[0].DistanceKm} km, Ana {standings[1].DistanceKm} km; '{headline}'");
        Assert.Equal(7, days.Count);
        Assert.Equal(11, standings[0].DistanceKm, 3);
        Assert.Equal(9, standings[1].DistanceKm, 3);
        Assert.Equal(1, ChallengeScore.Result(standings));
        Assert.Equal("You won by 2.0 km", headline);
    }

    // ---------- Profile Setup / Run Tracking -> Food Recommendation ----------

    static readonly System.Text.RegularExpressions.Regex EggDish =
        DietaryProfile.Allergens.Single(a => a.Key == "eggs").Pattern;

    [Fact(DisplayName = "[INT-017] Profile Setup -> Food Recommendation: an egg allergy keeps egg dishes out")]
    public void EggAllergy_FiltersRecommendations()
    {
        var uid = SupabaseAuthService.Current.UserId!;
        try
        {
            DietaryProfile.Save(uid, Array.Empty<string>(), null);
            var before = RecoveryFoods.SearchTerms(MealType.Lunch, 600).Where(t => EggDish.IsMatch(t)).ToList();

            // what Profile setup saves (and login copies to the phone) when "Eggs" is ticked
            DietaryProfile.Save(uid, new[] { "eggs" }, null);
            var terms = RecoveryFoods.SearchTerms(MealType.Lunch, 600).ToList();
            var after = terms.Where(t => EggDish.IsMatch(t)).ToList();
            var dishes = new[] { "Tortang talong", "Leche flan", "Tapsilog", "Chicken tinola" };
            var safe = dishes.Where(DietaryProfile.IsSafe).ToList();

            Log("INT-017", "no egg dishes are recommended",
                $"before: {before.Count} egg dishes ({string.Join(", ", before)}); after: {after.Count} of {terms.Count}; " +
                $"of {string.Join(", ", dishes)} only {string.Join(", ", safe)} allowed");
            Assert.NotEmpty(before);
            Assert.Empty(after);
            Assert.Equal(new[] { "Chicken tinola" }, safe);
        }
        finally { DietaryProfile.Save(uid, Array.Empty<string>(), null); }
    }

    [Fact(DisplayName = "[INT-018] Run Tracking -> Food Recommendation: recovery foods are sized to the run's calories")]
    public void RunCalories_SizeTheRecoveryMeal()
    {
        var run = Run(0, 5);                          // 310 kcal, as Run Tracking saves it
        var gpsJump = Run(0, 900, 0.5);               // a GPS error: 900 km in 7.5 min
        var runs = new[] { run, gpsJump }.Where(RecoveryFoods.IsPlausibleRun).ToList();
        var burned = runs.Sum(r => r.Calories);

        var lunch = RecoveryFoods.TargetKcal(burned, MealType.Lunch);
        var snack = RecoveryFoods.TargetKcal(burned, MealType.Snack);
        var shortRun = RecoveryFoods.TargetKcal(Run(0, 1).Calories, MealType.Lunch);   // 62 kcal
        var longRun = RecoveryFoods.TargetKcal(Run(0, 21).Calories, MealType.Lunch);   // 1302 kcal
        var terms = RecoveryFoods.SearchTerms(MealType.Lunch, lunch).ToList();

        Log("INT-018", "meal target = 310 kcal burned (150-900 for a meal, 400 max for a snack); GPS error left out",
            $"{runs.Count} run counted, burned {burned} kcal -> lunch {lunch} kcal, snack {snack} kcal; " +
            $"1 km run -> {shortRun}, 21 km run -> {longRun}; {terms.Count} recovery dishes searched ({string.Join(", ", terms.Take(3))}, ...)");
        Assert.Single(runs);
        Assert.Equal(310, lunch);
        Assert.Equal(310, snack);
        Assert.Equal(150, shortRun);
        Assert.Equal(900, longRun);
        Assert.NotEmpty(terms);
    }

    // ---------- Injury Risk -> Run Tracking (AI voice coach) ----------

    [Fact(DisplayName = "[INT-019] Injury Risk -> AI Voice Coach: HIGH risk makes the coach advise an easier run, sending only the risk level")]
    public void HighRisk_ShapesTheVoiceCoach()
    {
        var risk = AssessInjuryRisk(OvertrainingHistory());
        // the line InjuryRiskService.GetCoachPromptContext adds to every AI coach prompt
        var prompt = RiskGuidance.CoachPromptContext(RiskGuidance.Context(risk), easySessionChosen: false);
        var suggestion = RiskGuidance.SuggestedRun(risk, typicalKm: 5);
        var lowPrompt = RiskGuidance.CoachPromptContext(RiskGuidance.Context(AssessInjuryRisk(SteadyBase(0))), false);

        var personal = new[] { "km", "kcal", "bpm", "2026", "@", risk.Score.ToString() }.Where(prompt.Contains).ToList();
        Log("INT-019", "coach told HIGH risk and to keep it easy; no run details sent; today's run is rest or recovery",
            $"prompt: \"{prompt}\"; personal data in it: {(personal.Count == 0 ? "none" : string.Join(", ", personal))}; " +
            $"suggested: {suggestion.Kind}; LOW risk adds: \"{lowPrompt}\"");
        Assert.Equal(RiskLevel.High, risk.Level);
        Assert.Contains("HIGH", prompt);
        Assert.Contains("easy, conversational pace", prompt);
        Assert.Contains("Do not push for speed or extra distance", prompt);
        Assert.Empty(personal);
        Assert.Contains(suggestion.Kind, new[] { SessionKind.Rest, SessionKind.Recovery });
        Assert.Equal("", lowPrompt);
    }
}
