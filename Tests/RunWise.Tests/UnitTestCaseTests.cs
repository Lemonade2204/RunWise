using RunWise.Models;
using RunWise.Services;
using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;
using Xunit;
using Xunit.Abstractions;

namespace RunWise.Tests;

public class UnitTestCaseTests(ITestOutputHelper output)
{
    void Log(string id, string expected, object? actual) =>
        output.WriteLine($"[{id}] Expected: {expected} | Actual: {actual ?? "no error (accepted)"}");

    const string Email = "lemuelmangao04@gmail.com";


    // ---------- Authentication: Password Reset ----------

    [Theory(DisplayName = "[UT-005] Password reset: an invalid email is refused")]
    [InlineData("Rise@gmail")]
    [InlineData("Risegmail.com")]
    [InlineData("Rise@gmail.com")]
    public void UT005_Reset_InvalidEmail(string email)
    {
        var error = FormRules.ResetEmailError(email);

        Log("UT-005", "\"That doesn't look like an email address\" (no code sent)", $"{email} -> {error}");
        Assert.Equal("That doesn't look like an email address. Check for typos.", error);
    }

    [Fact(DisplayName = "[UT-008] Password reset: a new password under 8 characters is refused")]
    public void UT008_Reset_ShortPassword()
    {
        var error = FormRules.NewPasswordError("newpass123", "newpass123", Email);

        Log("UT-008", "\"Use at least 8 characters\" (password not changed)", error);
        Assert.Equal("Use at least 8 characters for your password.", error);
    }

    [Fact(DisplayName = "[UT-009] Password reset: passwords that don't match are refused")]
    public void UT009_Reset_PasswordsDontMatch()
    {
        var error = FormRules.NewPasswordError("newpass123", "newpass123", Email);

        Log("UT-009", "\"The passwords don't match\" (password not changed)", error);
        Assert.Equal("The passwords don't match.", error);
    }

    [Fact(DisplayName = "[UT-010] Password reset: a 6-digit code and matching strong password pass the form checks")]
    public void UT010_Reset_ValidInput()
    {
        var codeError = FormRules.ResetCodeError("482 913");   // pasted with a space
        var passwordError = FormRules.NewPasswordError("newpass123", "newpass123", Email);

        Log("UT-010", "no error: code 482913 and the password go on to the server",
            $"code '{FormRules.CodeDigits("482 913")}' error: {codeError ?? "none"}; password error: {passwordError ?? "none"}");
        Assert.Null(codeError);
        Assert.Null(passwordError);
    }

    // ---------- Authentication: User Registration ----------

    static string? Register(string name = "Rain", string email = Email, string password = "newpass123",
        string? confirm = null, bool terms = true) =>
        FormRules.RegisterError(name, email, password, confirm ?? password, terms);

    [Fact(DisplayName = "[UT-011] Registration: an empty full name is refused")]
    public void UT011_Register_EmptyName()
    {
        var error = Register(name: "   ");
        Log("UT-011", "\"Please enter your full name\" (account not created)", error);
        Assert.Equal("Please enter your full name", error);
    }

    [Theory(DisplayName = "[UT-012] Registration: an invalid email is refused")]
    [InlineData("Rise@gmail")]
    [InlineData("Rise@gmail.c0m")]
    [InlineData("Rise.gmail.com")]
    public void UT012_Register_InvalidEmail(string email)
    {
        var error = Register(email: email);
        Log("UT-012", "\"Please enter a valid email address\" (account not created)", $"{email} -> {error}");
        Assert.Equal("Please enter a valid email address", error);
    }

    [Fact(DisplayName = "[UT-013] Registration: passwords that don't match are refused")]
    public void UT013_Register_PasswordsDontMatch()
    {
        var error = Register(password: "newpass123", confirm: "newpass123");
        Log("UT-013", "\"Passwords do not match\" (account not created)", error);
        Assert.Equal("Passwords do not match", error);
    }

    [Fact(DisplayName = "[UT-014] Registration: not agreeing to the Terms is refused")]
    public void UT014_Register_TermsNotChecked()
    {
        var error = Register(terms: false);
        Log("UT-014", "asked to agree to the Terms of Service and Privacy Policy (account not created)", error);
        Assert.Equal("Please agree to the Terms of Service and Privacy Policy", error);
    }

    [Fact(DisplayName = "[UT-015] Registration: complete and valid details pass the form checks")]
    public void UT015_Register_ValidDetails()
    {
        var error = Register();
        Log("UT-015", "no error: the details go on to the server, which emails the verification code", error);
        Assert.Null(error);
    }

    // ---------- Run Tracking ----------

    [Fact(DisplayName = "[UT-021] Live tracking: distance, pace and duration are worked out correctly")]
    public void UT021_LiveTracking_Stats()
    {
        var run = new RunSession { DistanceMeters = 5000, Duration = TimeSpan.FromMinutes(30) };

        Log("UT-021", "5.00 km, 00:30:00, 6:00 /km, 10 km/h",
            $"{run.DistanceFormatted:0.00} km, {run.DurationFormatted}, {run.AveragePaceMinPerKmFormatted}, {run.AveragePaceKmh} km/h");
        Assert.Equal(5.0, run.DistanceFormatted);
        Assert.Equal("00:30:00", run.DurationFormatted);
        Assert.Equal("6:00 /km", run.AveragePaceMinPerKmFormatted);
        Assert.Equal(10, run.AveragePaceKmh, 3);
        Assert.Equal("--:--", RunSession.FormatPace(0, TimeSpan.FromSeconds(5)));   // just started: no pace yet
    }

    [Fact(DisplayName = "[UT-023] Stop run: a very short run is treated as empty (Discard prompt)")]
    public void UT023_StopRun_ShortRunIsEmpty()
    {
        var shortRun = new RunSession { DistanceMeters = 30 };
        var realRun = new RunSession { DistanceMeters = 2400 };

        Log("UT-023", "30 m run is empty (\"Discard this run?\"), 2.4 km run is not",
            $"30 m empty={shortRun.IsEmpty}, 2.4 km empty={realRun.IsEmpty}");
        Assert.True(shortRun.IsEmpty);
        Assert.False(realRun.IsEmpty);
    }

    // ---------- Run History / Smartwatch ----------

    static WatchWorkout Workout(string id, DateTime start) =>
        new(id, "com.sec.android.app.shealth", start, start.AddMinutes(30), 5000, null, null, Array.Empty<RunSession.RoutePoint>());

    [Fact(DisplayName = "[UT-030] Filter History: Watch and RunWise runs are told apart")]
    public void UT030_FilterHistory_BySource()
    {
        var start = new DateTime(2026, 11, 17, 6, 0, 0, DateTimeKind.Utc);
        var runs = new List<RunSession>
        {
            new() { StartTime = start.AddDays(-2), DistanceMeters = 3000, Duration = TimeSpan.FromMinutes(18) },
            WatchRunImport.ToRun(Workout("hc-1", start)),
            new() { StartTime = start.AddDays(-1), DistanceMeters = 4000, Duration = TimeSpan.FromMinutes(24) },
        };

        var watch = runs.Where(r => WatchRunImport.IsWatchRun(r.Id)).ToList();
        var runWise = runs.Where(r => !WatchRunImport.IsWatchRun(r.Id)).ToList();

        Log("UT-030", "Watch filter: 1 run (5 km); RunWise filter: 2 runs",
            $"Watch filter: {watch.Count} run ({watch[0].DistanceKm} km); RunWise filter: {runWise.Count} runs");
        Assert.Single(watch);
        Assert.Equal(5, watch[0].DistanceKm);
        Assert.Equal(2, runWise.Count);
    }

    [Fact(DisplayName = "[UT-036] Watch Import: importing the same watch run again doesn't duplicate it")]
    public void UT036_WatchImport_NoDuplicate()
    {
        var workout = Workout("hc-7", new DateTime(2026, 11, 17, 6, 0, 0, DateTimeKind.Utc));
        var history = new List<RunSession> { WatchRunImport.ToRun(workout) };

        var second = WatchRunImport.NewWorkouts(new[] { workout }, history, new HashSet<string>());

        Log("UT-036", "0 new runs on the second import", $"{second.Count} new runs");
        Assert.Empty(second);
    }

    // ---------- Injury Risk Assessment ----------

    [Fact(DisplayName = "[UT-037] Risk Assessment: fewer than 3 runs shows 'Not enough data yet'")]
    public void UT037_Risk_FewRuns()
    {
        var a = new RunBuilder().Run(1, 5).Run(3, 5).Assess();
        var card = RiskPresentation.Card(a);

        Log("UT-037", "\"Not enough data yet\"", card.Headline);
        Assert.False(a.HasEnoughData);
        Assert.Equal("Not enough data yet", card.Headline);
    }

    [Fact(DisplayName = "[UT-038] Risk Assessment: a 50%+ weekly distance increase raises the score")]
    public void UT038_Risk_WeeklySpike()
    {
        var before = new RunBuilder().SteadyBase(0).Assess();
        var b = new RunBuilder().SteadyBase(7);
        foreach (var d in new[] { 0, 2, 4, 6 }) b.Run(d, 7.5);   // 20 km -> 30 km (+50%)
        var after = b.Assess();
        var spike = after.Factors.Single(f => f.Id == RiskFactorId.WeeklySpike);

        Log("UT-038", "score increases and the weekly spike factor is shown",
            $"score {before.Score} -> {after.Score}; weekly spike {spike.Points:0}/{spike.MaxPoints:0} pts: {spike.Name}");
        Assert.True(after.Score > before.Score);
        Assert.True(spike.IsFlagged);
    }

    [Fact(DisplayName = "[UT-039] Risk Assessment: 5+ days in a row flags the recovery factor")]
    public void UT039_Risk_ConsecutiveDays()
    {
        var b = new RunBuilder().SteadyBase(7);
        for (int d = 0; d < 6; d++) b.Run(d, 5);
        var a = b.Assess();
        var recovery = a.Factors.Single(f => f.Id == RiskFactorId.InsufficientRecovery);

        Log("UT-039", "recovery days factor flagged", $"{a.Metrics.ConsecutiveRunDays} days in a row; flagged={recovery.IsFlagged} ({recovery.Name})");
        Assert.True(a.Metrics.ConsecutiveRunDays >= 5);
        Assert.True(recovery.IsFlagged);
    }

    [Fact(DisplayName = "[UT-040] Risk Level: a normal training load is LOW (score 0-29)")]
    public void UT040_Risk_NormalLoadIsLow()
    {
        var a = new RunBuilder().SteadyBase(0).Assess();
        Log("UT-040", "LOW, score 0-29", $"{a.Level}, score {a.Score}");
        Assert.Equal(RiskLevel.Low, a.Level);
        Assert.InRange(a.Score, 0, 29);
    }

    [Fact(DisplayName = "[UT-041] Disclaimer: the injury risk card always carries the non-clinical disclaimer")]
    public void UT041_Risk_Disclaimer()
    {
        var withData = RiskPresentation.Card(new RunBuilder().SteadyBase(0).Assess());
        var noData = RiskPresentation.Card(null);

        Log("UT-041", "non-clinical disclaimer shown", withData.Disclaimer);
        Assert.Contains("non-clinical", withData.Disclaimer);
        Assert.Equal(RiskGuidance.Disclaimer, withData.Disclaimer);
        Assert.Contains(RiskGuidance.Disclaimer, noData.AccessibilityDescription);
    }

    // ---------- Run Together ----------

    [Theory(DisplayName = "[UT-050] Join Challenge: an invite code that isn't 6 characters is refused")]
    [InlineData("K7QX2")]
    [InlineData("K7QX2MM")]
    [InlineData("")]
    public void UT050_Join_WrongLengthCode(string code)
    {
        var error = FormRules.InviteCodeError(code);
        Log("UT-050", "\"Codes are 6 letters and numbers\" (not joined)", $"'{code}' -> {error}");
        Assert.Equal("Codes are 6 letters and numbers, like K7QX2M.", error);
    }

    [Fact(DisplayName = "[UT-051] Join Challenge: a valid invite code is accepted (typed in lowercase with a dash)")]
    public void UT051_Join_ValidCode()
    {
        var typed = " k7q-x2m ";
        var error = FormRules.InviteCodeError(typed);
        Log("UT-051", "code K7QX2M sent to the server, no error", $"'{FormRules.InviteCode(typed)}', error: {error ?? "none"}");
        Assert.Null(error);
        Assert.Equal("K7QX2M", FormRules.InviteCode(typed));
    }

    [Fact(DisplayName = "[UT-054] End Challenge: the final scores show the winner")]
    public void UT054_EndChallenge_ShowsWinner()
    {
        var start = new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
        var runners = new List<ChallengeStanding>
        {
            new() { UserId = Guid.NewGuid(), IsMe = true, DisplayName = "Lemuel", DistanceKm = 18.4, JoinedAt = start },
            new() { UserId = Guid.NewGuid(), DisplayName = "Sun Jin", DistanceKm = 21.0, JoinedAt = start.AddMinutes(1) },
            new() { UserId = Guid.NewGuid(), DisplayName = "Jhudiel", DistanceKm = 12.2, JoinedAt = start.AddMinutes(2) },
        };

        var headline = ChallengeScore.Headline(runners, finished: true);
        var ranked = ChallengeScore.Rank(runners);

        Log("UT-054", "Sun Jin wins, you were 2nd", $"{headline}; order: {string.Join(", ", ranked.Select(r => $"{r.Place}. {r.Runner.DisplayName}"))}");
        Assert.Equal("Sun Jin won · you were 2nd", headline);
        Assert.Equal("Sun Jin", ranked[0].Runner.DisplayName);
    }

    // ---------- Profile and Training ----------

    [Fact(DisplayName = "[UT-058] Achievements: reaching a distance milestone unlocks the badge")]
    public void UT058_Achievements_Milestone()
    {
        var earlier = new List<RunSession>
        {
            new() { StartTime = new DateTime(2026, 11, 10, 6, 0, 0, DateTimeKind.Utc), DistanceMeters = 4000, Duration = TimeSpan.FromMinutes(25) },
            new() { StartTime = new DateTime(2026, 11, 12, 6, 0, 0, DateTimeKind.Utc), DistanceMeters = 4000, Duration = TimeSpan.FromMinutes(25) },
        };
        var milestoneRun = new RunSession { StartTime = new DateTime(2026, 11, 15, 6, 0, 0, DateTimeKind.Utc), DistanceMeters = 2500, Duration = TimeSpan.FromMinutes(15) };

        var unlocked = Achievements.NewlyUnlocked(earlier, milestoneRun);

        Log("UT-058", "\"First 10 km\" unlocked (4 + 4 + 2.5 = 10.5 km)", string.Join(", ", unlocked.Select(a => a.Title)));
        Assert.Contains(unlocked, a => a.Id == "total_10");
    }

    [Fact(DisplayName = "[UT-060] Training Plan: a weekly training plan is created")]
    public void UT060_TrainingPlan_Weekly()
    {
        var plan = TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(8, 3, ExperienceLevel.Beginner), new DateTime(2026, 11, 16));
        var weeks = Enumerable.Range(1, plan.Weeks).Select(w => plan.InWeek(w).Count()).ToList();

        Log("UT-060", "a plan of several weeks, 3 runs each week, ending with a 5 km goal run",
            $"{plan.Weeks} weeks, runs per week: {string.Join(" ", weeks)}, goal run {plan.Sessions.Single(s => s.IsGoalRun).Km} km");
        Assert.True(plan.Weeks >= 4);
        Assert.All(weeks, n => Assert.Equal(3, n));
        Assert.Equal(5, plan.Sessions.Single(s => s.IsGoalRun).Km);
    }
}
