using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using RunWise.Models;
using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;
using Xunit;
using Xunit.Abstractions;

namespace RunWise.UITests;

// "App Screen" figures for the manuscript's integration test cases (Appendix E). RunWise.IntegrationTests
// checks each hand-off in code; these show the same hand-off in the real app on the phone.
//
// Each test puts the run history its case needs into the test account (Supabase), logs in, opens the screen
// of Module 2 and saves TestResults/Screenshots/INT-xxx-test.png (the step) and INT-xxx-result.png (what
// Module 2 shows). Afterwards the added runs and plan are deleted and the account's own runs are put back.
//
// INT-014 also needs a second account (friendEmail / friendPassword in Tests/test-account.json) to join the challenge.
// Run with:  dotnet test Tests\RunWise.UITests --filter "FullyQualifiedName~IntegrationScreens"
[TestCaseOrderer("RunWise.UITests.ByTestCaseId", "RunWise.UITests")]
public class IntegrationScreens(ITestOutputHelper output)
{
    static readonly TimeSpan Screen = TimeSpan.FromSeconds(30);
    static DateTime Today => DateTime.Today;

    void Log(string id, string expected, string actual) =>
        output.WriteLine($"[{id}] Expected: {expected} | Actual: {actual}");

    // ---------- Run histories (dates relative to today, phone time) ----------

    // A run that started at 06:00 local time `daysAgo` days ago
    static RunSession Run(int daysAgo, double km, double paceMinPerKm = 6.0, int? avgHr = null) => new()
    {
        StartTime = DateTime.SpecifyKind(Today.AddDays(-daysAgo).AddHours(6), DateTimeKind.Local).ToUniversalTime(),
        Duration = TimeSpan.FromMinutes(km * paceMinPerKm),
        DistanceMeters = km * 1000,
        Steps = (int)Math.Round(km * 1300),
        Calories = (int)Math.Round(km * 62),
        AvgHeartRate = avgHr,
        MaxHeartRate = avgHr + 12,
        MinHeartRate = avgHr - 25,
    };

    // 4 runs a week (days 0, 2, 4, 6 of each 7-day block) from `fromDaysAgo` back six weeks
    static List<RunSession> SteadyBase(int fromDaysAgo, int? hr = null)
    {
        var runs = new List<RunSession>();
        for (int d = fromDaysAgo; d <= 41; d++)
            if (d % 7 is 0 or 2 or 4 or 6) runs.Add(Run(d, 5, 6.0, hr));
        return runs;
    }

    // Steady base, then 8 hard days in a row ending `endDaysAgo` days ago
    static List<RunSession> Overtraining(int endDaysAgo = 0)
    {
        var runs = SteadyBase(7 + endDaysAgo, hr: 145);
        for (int d = endDaysAgo; d < endDaysAgo + 8; d++) runs.Add(Run(d, 9, 5.0, 170));
        return runs;
    }

    // What the app will work out from these runs (same path as InjuryRiskService)
    static RiskAssessment Assess(IEnumerable<RunSession> runs)
    {
        var samples = RunSampleSanitizer.Clean(runs.Select(RunInputMapper.From).OfType<RunInput>(), TimeZoneInfo.Local, DateTime.UtcNow);
        return new InjuryRiskEngine().Assess(samples, Today, DateTime.UtcNow);
    }

    // 5K plan, 3 runs a week on Monday, Wednesday and Saturday, made today
    static readonly DayOfWeek[] MonWedSat = { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday };
    static TrainingPlan Plan() =>
        TrainingPlanner.Create(PlanGoal.FiveK, 3, new PlanInputs(15, 5, ExperienceLevel.Regular), Today, MonWedSat);

    // ---------- App helpers ----------

    static (TestBackend Db, AppSession App) Setup(string id, Action<TestBackend> seed)
    {
        Skip.If(AppSession.TestEmail is null || AppSession.TestPassword is null, "No test account in Tests/test-account.json.");
        var db = TestBackend.SignIn();
        try
        {
            db.SetAsideExistingRuns();
            seed(db);
            var app = AppSession.Start(id);
            try { app.LogIn(); }
            catch { app.Dispose(); throw; }
            return (db, app);
        }
        catch { db.Dispose(); throw; }
    }

    // Side menu items without an AutomationId (Health Analytics, Achievements)
    static void OpenMenuText(AppSession app, string label)
    {
        app.Tap("TopBarMenu");
        Thread.Sleep(800);
        if (!app.TapText(label)) throw new NoSuchElementException($"No '{label}' in the side menu.");
    }

    // Scrolls until a text containing `part` is on screen
    static bool ScrollToText(AppSession app, string part)
    {
        if (app.HasText(part)) return true;
        try
        {
            app.Driver.FindElement(MobileBy.AndroidUIAutomator(
                $"new UiScrollable(new UiSelector().scrollable(true)).scrollIntoView(new UiSelector().textContains(\"{part}\"))"));
        }
        catch (WebDriverException) { }
        return app.HasText(part);
    }

    static void OpenHistory(AppSession app)
    {
        app.Tap("NavHistory");
        app.TryWaitFor("HistoryViewRunButton", Screen);
        Thread.Sleep(1500);
    }

    static void OpenInjuryRisk(AppSession app)
    {
        app.OpenFromMenu("MenuInjuryRisk");
        app.TryWaitFor("InjuryRiskDisclaimer", Screen);
        Thread.Sleep(2500);   // the assessment is worked out from the runs
    }

    static void OpenTrainingPlan(AppSession app)
    {
        app.OpenFromMenu("MenuTrainingPlan");
        app.TryWaitFor("TrainingPlanTitle", Screen);
        Thread.Sleep(3000);
    }

    // ---------- Smartwatch -> Run History ----------

    [SkippableFact(DisplayName = "[INT-001] Smartwatch -> Run History: the imported watch run is listed once with a Watch label")]
    public void INT001_WatchRun_InHistory()
    {
        var (db, app) = Setup("INT-001", d => d.AddRun(Run(0, 5.0, 6.0), watch: true));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // History: the watch run, once
            app.Tap("HistoryFilterWatch");
            Thread.Sleep(1500);
            var listed = app.TryFind("HistoryViewRunButton") is not null;
            app.SaveScreenshot("result");    // Watch filter: the run is a watch run
            Log("INT-001", "the run appears once in Run History with a Watch label", $"listed under Watch: {listed}; on screen: {app.ScreenTexts()}");
            Assert.True(listed);
        }
    }

    [SkippableFact(DisplayName = "[INT-002] Run Tracking -> Smartwatch: a run tracked in RunWise is kept once, not as a watch run")]
    public void INT002_PhoneRun_NotDuplicated()
    {
        var (db, app) = Setup("INT-002", d => d.AddRun(Run(0, 5.0, 6.0)));
        using (db) using (app)
        {
            OpenHistory(app);
            app.Tap("HistoryFilterWatch");
            Thread.Sleep(1500);
            var watchEmpty = app.TryFind("HistoryViewRunButton") is null;
            app.SaveScreenshot("test");      // Watch filter: no watch copy
            app.Tap("HistoryFilterRunWise");
            Thread.Sleep(1500);
            var phoneListed = app.TryFind("HistoryViewRunButton") is not null;
            app.SaveScreenshot("result");    // RunWise filter: the one run
            Log("INT-002", "only the RunWise run is kept; no watch copy", $"watch runs: {(watchEmpty ? "none" : "listed")}; RunWise run listed: {phoneListed}");
            Assert.True(watchEmpty);
            Assert.True(phoneListed);
        }
    }

    // ---------- Smartwatch heart rate -> Run details ----------

    [SkippableFact(DisplayName = "[INT-003] Smartwatch heart rate -> Health Analytics: the run's heart rate is shown from one source")]
    public void INT003_WatchHeartRate_OnRunDetails()
    {
        var run = Run(0, 5.0, 6.0, avgHr: 145);
        for (int s = 0; s < 1800; s += 30)
            run.HeartRateSeries.Add(new RunSession.HeartRatePoint { S = s, Bpm = 140 + (s / 30 % 5) * 2 });
        var (db, app) = Setup("INT-003", d => d.AddRun(run, watch: true));
        using (db) using (app)
        {
            OpenHistory(app);
            app.Tap("HistoryViewRunButton");
            app.TryWaitFor("RunDetailsShareButton", Screen);
            Thread.Sleep(2000);
            app.SaveScreenshot("test");      // Run details of the watch run
            var shown = ScrollToText(app, "Heart Rate");
            Thread.Sleep(800);
            app.SaveScreenshot("result");    // its heart rate graph and average
            Log("INT-003", "heart rate from one app only, average 145 bpm, graph shown", $"Heart Rate section: {shown}; on screen: {app.ScreenTexts()}");
            Assert.True(shown);
        }
    }

    // ---------- Run History -> Injury Risk ----------

    [SkippableFact(DisplayName = "[INT-004] Smartwatch -> Injury Risk: two imported runs give 'Not enough data yet'")]
    public void INT004_FewRuns_NotEnoughData()
    {
        var (db, app) = Setup("INT-004", d => d.AddRuns(new[] { Run(3, 5.0), Run(0, 5.0) }, watch: true));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // the two watch runs
            OpenInjuryRisk(app);
            var text = app.HasText("Not enough data yet");
            app.SaveScreenshot("result");
            Log("INT-004", "\"Not enough data yet\" on the risk card", $"shown: {text}");
            Assert.True(text);
        }
    }

    [SkippableFact(DisplayName = "[INT-005] Run History -> Injury Risk: steady training is LOW")]
    public void INT005_Steady_Low()
    {
        var runs = SteadyBase(0);
        var (db, app) = Setup("INT-005", d => d.AddRuns(runs));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // six weeks of steady runs
            OpenInjuryRisk(app);
            var low = app.HasText("Low");
            app.SaveScreenshot("result");
            Log("INT-005", $"LOW risk (engine: {Assess(runs).Level}, score {Assess(runs).Score})", $"Low shown: {low}; on screen: {app.ScreenTexts()}");
            Assert.True(low);
        }
    }

    [SkippableFact(DisplayName = "[INT-006] Run History -> Injury Risk: a weekly distance jump raises the risk")]
    public void INT006_WeeklySpike()
    {
        var runs = SteadyBase(7);
        foreach (var d in new[] { 0, 2, 4, 6 }) runs.Add(Run(d, 9));
        var expected = Assess(runs);
        var (db, app) = Setup("INT-006", d => d.AddRuns(runs));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // this week's 9 km runs
            OpenInjuryRisk(app);
            var level = app.HasText("Moderate") ? "Moderate" : app.HasText("High") ? "High" : "neither";
            app.SaveScreenshot("result");
            Log("INT-006", $"MODERATE or HIGH, weekly jump flagged (engine: {expected.Level}, score {expected.Score})", $"level shown: {level}; on screen: {app.ScreenTexts()}");
            Assert.NotEqual("neither", level);
        }
    }

    [SkippableFact(DisplayName = "[INT-007] Run History -> Injury Risk: 7 days in a row flags recovery")]
    public void INT007_ConsecutiveDays()
    {
        var runs = SteadyBase(7);
        for (int d = 0; d < 7; d++) runs.Add(Run(d, 5));
        var expected = Assess(runs);
        var (db, app) = Setup("INT-007", d => d.AddRuns(runs));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // a run every day this week
            OpenInjuryRisk(app);
            var shown = ScrollToText(app, "Recovery days");
            Thread.Sleep(800);
            app.SaveScreenshot("result");
            Log("INT-007", $"Recovery days flagged ({expected.Metrics.ConsecutiveRunDays} days in a row)", $"Recovery days shown: {shown}; on screen: {app.ScreenTexts()}");
            Assert.True(shown);
        }
    }

    // ---------- Injury Risk -> Home / Training Plan ----------

    [SkippableFact(DisplayName = "[INT-008] Injury Risk -> Home Dashboard: a HIGH assessment shows on the risk card")]
    public void INT008_High_OnHome()
    {
        var runs = Overtraining();
        var expected = Assess(runs);
        var (db, app) = Setup("INT-008", d => d.AddRuns(runs));
        using (db) using (app)
        {
            // Home works the risk out after login; its card is further down the page
            Thread.Sleep(4000);
            var shown = ScrollToText(app, "injury risk pattern") || ScrollToText(app, "High");
            Thread.Sleep(800);
            var high = app.HasText("High");
            app.SaveScreenshot("result");    // Home: the risk card
            OpenInjuryRisk(app);
            app.SaveScreenshot("test");      // Injury Risk: the HIGH assessment behind it
            Log("INT-008", $"HIGH on the Home risk card (engine: {expected.Level})", $"risk card shown: {shown}, High: {high}; on screen: {app.ScreenTexts()}");
            Assert.True(high);
        }
    }

    [SkippableFact(DisplayName = "[INT-009] Injury Risk -> Training Plan: HIGH risk turns today's run into rest or recovery")]
    public void INT009_High_AdaptsPlan()
    {
        var runs = Overtraining(endDaysAgo: 1);   // nothing run yet today, so today's session is still open
        var expected = Assess(runs);
        var (db, app) = Setup("INT-009", d => { d.AddRuns(runs); d.SetTrainingPlan(Plan()); });
        using (db) using (app)
        {
            OpenInjuryRisk(app);
            app.SaveScreenshot("test");      // the HIGH assessment
            OpenTrainingPlan(app);
            var adapted = app.HasText("Rest") || app.HasText("Recovery");
            app.SaveScreenshot("result");    // today's session changed
            Log("INT-009", $"today's run replaced by rest or recovery, with a note (engine: {expected.Level})", $"rest/recovery shown: {adapted}; on screen: {app.ScreenTexts()}");
            Assert.True(adapted);
        }
    }

    [SkippableFact(DisplayName = "[INT-010] Injury Risk -> Training Plan: LOW risk keeps today's run as planned")]
    public void INT010_Low_KeepsPlan()
    {
        var runs = SteadyBase(1);
        var expected = Assess(runs);
        var (db, app) = Setup("INT-010", d => { d.AddRuns(runs); d.SetTrainingPlan(Plan()); });
        using (db) using (app)
        {
            OpenInjuryRisk(app);
            app.SaveScreenshot("test");      // the LOW assessment
            OpenTrainingPlan(app);
            var changed = app.HasText("instead");
            app.SaveScreenshot("result");    // today's session as planned
            Log("INT-010", $"today's run unchanged, no note (engine: {expected.Level})", $"adaptation note shown: {changed}; on screen: {app.ScreenTexts()}");
            Assert.False(changed);
        }
    }

    [SkippableFact(DisplayName = "[INT-011] Run Tracking -> Training Plan: a saved run ticks off the planned session")]
    public void INT011_Run_TicksOffSession()
    {
        var plan = Plan();
        var first = plan.InWeek(plan.WeekOf(Today)).Where(s => s.Date < Today).OrderBy(s => s.Date).FirstOrDefault();
        Skip.If(first is null, "No planned session before today in this week (run it from Tuesday on).");
        var run = Run((int)(Today - first!.Date).TotalDays, first.Km);
        var (db, app) = Setup("INT-011", d => { d.AddRun(run); d.SetTrainingPlan(plan); });
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // the saved run
            OpenTrainingPlan(app);
            ScrollToText(app, "This week");
            Thread.Sleep(800);
            app.SaveScreenshot("result");    // this week: that day ticked off
            Log("INT-011", $"{first.Date:ddd d MMM} session ({first.Km} km) ticked off", $"on screen: {app.ScreenTexts()}");
        }
    }

    // ---------- Run History -> Health Analytics / Achievements ----------

    [SkippableFact(DisplayName = "[INT-012] Run History -> Health Analytics: weekly totals match the saved runs")]
    public void INT012_WeeklyTotals()
    {
        // Health Analytics shows the last 7 days: three runs inside them and one 9 days ago (outside)
        var thisWeek = new[] { Run(0, 5), Run(1, 6, 5.5), Run(2, 4) };
        var runs = thisWeek.Append(Run(9, 10)).ToList();
        var (db, app) = Setup("INT-012", d => d.AddRuns(runs));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // the saved runs
            OpenMenuText(app, "Health Analytics");
            Thread.Sleep(4000);
            var km = thisWeek.Sum(r => r.DistanceKm);
            var texts = app.ScreenTexts();
            var shown = texts.Contains($"| {km:0.#} | km") && texts.Contains("| 3 | runs");
            app.SaveScreenshot("result");    // the last 7 days' totals
            Log("INT-012", $"last 7 days {km} km, 3 runs (the run 9 days ago left out)", $"{km} km and 3 runs shown: {shown}; on screen: {texts}");
            Assert.True(shown);
        }
    }

    [SkippableFact(DisplayName = "[INT-013] Run Tracking -> Achievements: a new 5 km run unlocks its badges")]
    public void INT013_Achievements()
    {
        var (db, app) = Setup("INT-013", d => d.AddRuns(new[] { Run(3, 3), Run(1, 3), Run(0, 5) }));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // the new 5 km run on top of two 3 km runs
            OpenMenuText(app, "Achievements");
            Thread.Sleep(3000);
            var shown = ScrollToText(app, "5K");
            app.SaveScreenshot("result");    // 5K Finisher and First 10 km unlocked
            Log("INT-013", "5K Finisher and First 10 km unlocked", $"5K badge on screen: {shown}; on screen: {app.ScreenTexts()}");
        }
    }

    // ---------- Run Tracking -> Run Together ----------

    // The test account hosts a 1-day challenge, the friend account joins it, both have runs inside it
    // (you 5 + 6 km, the friend 9 km), then the host ends it early, which finishes it with a winner.
    // The finished challenge stays in both accounts' Challenge history (the database has no way to delete it).
    [SkippableFact(DisplayName = "[INT-014] Run Tracking -> Run Together: runs during a challenge decide the winner")]
    public void INT014_Challenge_Winner()
    {
        Skip.If(RunWise.Testing.TestAccount.FriendEmail is null || RunWise.Testing.TestAccount.FriendPassword is null,
            "Needs a second account: friendEmail / friendPassword in Tests/test-account.json.");
        using var friend = TestBackend.SignIn(RunWise.Testing.TestAccount.FriendEmail, RunWise.Testing.TestAccount.FriendPassword);
        friend.SetAsideExistingRuns();
        string? challengeId = null;

        var (db, app) = Setup("INT-014", host =>
        {
            var created = host.Rpc("create_challenge", new { p_share_routes = false, p_days = 1 });
            challengeId = created.GetProperty("id").GetString();
            friend.Rpc("join_challenge", new { p_code = created.GetProperty("code").GetString(), p_share_routes = false });
            var started = host.Rpc("start_challenge", new { p_id = challengeId });
            var start = started.GetProperty("starts_at").GetDateTime().ToUniversalTime();
            // runs saved just after the start, inside the challenge
            RunSession At(int seconds, double km, double pace) => new()
            {
                StartTime = start.AddSeconds(seconds), Duration = TimeSpan.FromMinutes(km * pace),
                DistanceMeters = km * 1000, Steps = (int)(km * 1300), Calories = (int)(km * 62),
            };
            host.AddRun(At(1, 5, 6.0));
            host.AddRun(At(2, 6, 5.8));
            friend.AddRun(At(3, 9, 5.5));
        });
        using (db) using (app)
        {
            app.OpenFromMenu("MenuRunTogether");
            Thread.Sleep(5000);
            app.SaveScreenshot("test");      // running: 11 km vs 9 km

            // the host taps End now (and confirms), which finishes it with the scores as they are
            ScrollToText(app, "End now");
            app.TapText("End now");
            Thread.Sleep(1500);
            if (app.TryFind("SheetConfirmButton") is not null) app.Tap("SheetConfirmButton");
            else app.TapText("End now");
            Thread.Sleep(4000);
            // builds before the Challenge.StateAt fix still say LIVE until the page reloads: pull down to refresh
            for (int i = 0; i < 3 && !app.HasText("won by"); i++)
            {
                var size = app.Driver.Manage().Window.Size;
                app.Driver.ExecuteScript("mobile: swipeGesture", new Dictionary<string, object>
                {
                    ["left"] = size.Width / 10, ["top"] = size.Height / 5,
                    ["width"] = size.Width * 8 / 10, ["height"] = size.Height / 2,
                    ["direction"] = "down", ["percent"] = 0.8
                });
                Thread.Sleep(4000);
            }
            ScrollToText(app, "won by");
            var won = app.HasText("won by");
            app.SaveScreenshot("result");    // finished: "You won by 2.0 km"
            if (app.TapText("See the summary"))
            {
                Thread.Sleep(5000);
                app.SaveScreenshot("summary");
            }
            Log("INT-014", "you 11 km, friend 9 km; 'You won by 2.0 km'", $"winner shown: {won}; on screen: {app.ScreenTexts()}");
            Assert.True(won);
        }
    }

    // ---------- Profile Setup / Run Tracking -> Food Recommendation ----------

    // Meal Planner -> Log Food -> "Recommended food": the "Based on your run" foods for today's run
    static string OpenRunFoods(AppSession app)
    {
        app.OpenFromMenu("MenuMealPlanner");
        app.WaitFor("LogFoodButton", Screen);
        app.Tap("LogFoodButton");
        app.WaitFor("FoodSearchEntry", Screen);
        app.Tap("FoodRecommendedTab");
        // the foods come from the calorie database: wait until they're listed
        for (int i = 0; i < 40 && !(app.HasText("You ran") && app.HasText("kcal") && !app.HasText("Checking your runs")); i++)
            Thread.Sleep(1000);
        Thread.Sleep(6000);
        ScrollToText(app, "Based on your run");
        Thread.Sleep(800);
        return app.ScreenTexts();
    }

    [SkippableFact(DisplayName = "[INT-017] Profile Setup -> Food Recommendation: an egg allergy keeps egg dishes out")]
    public void INT017_EggAllergy_NoEggDishes()
    {
        var (db, app) = Setup("INT-017", d => { d.SetAllergies("eggs"); d.AddRun(Run(0, 5)); });
        using (db) using (app)
        {
            app.Tap("NavProfile");
            Thread.Sleep(3000);
            ScrollToText(app, "Eggs");
            Thread.Sleep(800);
            app.SaveScreenshot("test");      // Profile: Eggs under food allergies
            var texts = OpenRunFoods(app);
            var eggPattern = new System.Text.RegularExpressions.Regex(
                @"\b(eggs?|itlog|omelet(te)?|torta|tortang|\w*silog|leche flan|flan|custard|mayo)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var foods = texts.Split(" | ").SkipWhile(t => !t.StartsWith("You ran")).ToList();
            var eggs = foods.Where(t => eggPattern.IsMatch(t)).ToList();
            app.SaveScreenshot("result");    // Recommended food: no egg dishes
            Log("INT-017", "no egg dishes are recommended",
                $"egg dishes listed: {(eggs.Count == 0 ? "none" : string.Join(", ", eggs))}; on screen: {string.Join(" | ", foods)}");
            Assert.True(foods.Count > 0, "The run recommendations didn't load.");
            Assert.Empty(eggs);
        }
    }

    [SkippableFact(DisplayName = "[INT-018] Run Tracking -> Food Recommendation: recovery foods are sized to the run's calories")]
    public void INT018_RunCalories_SizeTheMeal()
    {
        var run = Run(0, 5);   // 310 kcal
        var (db, app) = Setup("INT-018", d => d.AddRun(run));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // the run saved today: 310 kcal
            var texts = OpenRunFoods(app);
            var burned = texts.Contains($"burned {run.Calories} kcal");
            var target = texts.Contains($"about {run.Calories} kcal");
            app.SaveScreenshot("result");    // "You ran 5 km today and burned 310 kcal", target 310 kcal, foods
            Log("INT-018", $"burned {run.Calories} kcal shown, meal target about {run.Calories} kcal, recovery foods listed",
                $"burned shown: {burned}, target shown: {target}; on screen: {texts}");
            Assert.True(burned);
            Assert.True(target);
        }
    }

    // ---------- Injury Risk -> Run Tracking (AI voice coach) ----------

    [SkippableFact(DisplayName = "[INT-019] Injury Risk -> AI Voice Coach: with HIGH risk the run starts as an easy run")]
    public void INT019_HighRisk_EasyRunCoach()
    {
        var runs = Overtraining(endDaysAgo: 1);
        var (db, app) = Setup("INT-019", d => d.AddRuns(runs));
        using (db) using (app)
        {
            app.AllowPermissions = true;
            app.Tap("NavRun");
            app.WaitFor("StartRunButton", Screen);
            Thread.Sleep(1500);
            app.Tap("StartRunButton");
            for (int i = 0; i < 10 && !app.HasText("High injury risk today"); i++) Thread.Sleep(1000);
            var warned = app.HasText("High injury risk today");
            app.SaveScreenshot("test");      // "High injury risk today" with "Switch to an easy run"
            app.TapText("Switch to an easy run");
            app.AnswerPermissionIfAsked(TimeSpan.FromSeconds(8));
            app.ReturnToApp();
            app.AnswerPermissionIfAsked(TimeSpan.FromSeconds(3));
            for (int i = 0; i < 15 && app.TryFind("StopRunButton") is null; i++) Thread.Sleep(1000);
            Thread.Sleep(4000);   // the coach's start announcement
            var easy = app.HasText("Easy session");
            var running = app.TryFind("StopRunButton") is not null;
            app.SaveScreenshot("result");    // running as an easy session
            var texts = app.ScreenTexts();
            // tidy up: stop and throw the test run away
            if (running)
            {
                app.Tap("StopRunButton");
                if (app.TryWaitFor("DiscardRunButton", TimeSpan.FromSeconds(10)) is not null) app.Tap("DiscardRunButton");
                Thread.Sleep(1500);
            }
            Log("INT-019", "HIGH risk warning, then the run starts as an easy session for the voice coach",
                $"warning shown: {warned}; running: {running}; easy session: {easy}; on screen: {texts}");
            Assert.True(warned);
            Assert.True(running && easy);
        }
    }

    // ---------- Authentication -> Run History (Supabase) ----------

    [SkippableFact(DisplayName = "[INT-015] Authentication -> Run History (Supabase): the signed-in user's saved run is shown")]
    public void INT015_SignedIn_SeesRun()
    {
        var (db, app) = Setup("INT-015", d => d.AddRun(Run(0, 5.123, 5.86)));
        using (db) using (app)
        {
            app.SaveScreenshot("test");      // signed in: Home
            OpenHistory(app);
            var shown = app.HasText("5.12");
            app.SaveScreenshot("result");    // the run read back from Supabase
            Log("INT-015", "the saved 5.12 km run is read back into Run History", $"5.12 km shown: {shown}");
            Assert.True(shown);
        }
    }

    [SkippableFact(DisplayName = "[INT-016] Authentication -> Run History (Supabase): signed out, the runs can't be seen")]
    public void INT016_SignedOut_NoRuns()
    {
        var (db, app) = Setup("INT-016", d => d.AddRun(Run(0, 5.0)));
        using (db) using (app)
        {
            OpenHistory(app);
            app.SaveScreenshot("test");      // signed in: the run is there
            app.OpenFromMenu("MenuLogout");
            app.TryWaitForText("SheetTitle", TimeSpan.FromSeconds(10));
            app.Tap("SheetConfirmButton");
            var login = app.TryWaitFor("LoginEmailEntry", Screen) is not null;
            app.SaveScreenshot("result");    // signed out: back on Login, no runs
            Log("INT-016", "signed out: Login page, the runs are not shown", $"Login page shown: {login}");
            Assert.True(login);
        }
    }
}
