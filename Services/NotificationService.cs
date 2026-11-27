using System.Text.Json;
using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.Services;

public enum AppNotification
{
    RunReminder,
    TrainingPlan,
    MealReminder,
    WeeklySummary,
    PersonalBest,
    Achievement,
    HeartRateLinked,
    Challenge,
    WatchImport,
}

// Reminders and progress notifications. A background job (Android WorkManager, every 30 min)
// calls RunScheduledChecksAsync; each reminder only fires inside its time window and at most
// once per day (or week). Injury risk alerts live in InjuryRiskService and keep their own switch.
public static partial class NotificationService
{
    // Time windows (local hours, end exclusive)
    public const int RunReminderFromHour = 18, RunReminderToHour = 21;
    // Training plan: at the time the user picks (default 7:00), sent up to 4 hours late if the phone slept
    private const string TrainingPlanTimeKey = "notif_training_plan_time";
    private static readonly TimeSpan TrainingPlanLateBy = TimeSpan.FromHours(4);

    public static TimeSpan TrainingPlanTime
    {
        get => TimeSpan.FromMinutes(Get(() => Preferences.Default.Get(TrainingPlanTimeKey, 7 * 60), 7 * 60));
        set => Try(() => Preferences.Default.Set(TrainingPlanTimeKey, (int)value.TotalMinutes));
    }
    public const int MealReminderFromHour = 20, MealReminderToHour = 22;
    public const int WeeklySummaryFromHour = 8;

    private const string RecentRunsKey = "notif_recent_runs";
    private const string LastMealDayKey = "notif_last_meal_day";
    private const string LastSentPrefix = "notif_last_sent_";
    private const string PermissionAskedKey = "notif_permission_asked";
    private const int CacheDays = 60;

    // ---------- Settings ----------

    public static bool IsEnabled(AppNotification type) => Get(() => Preferences.Default.Get(EnabledKey(type), true), true);

    public static void SetEnabled(AppNotification type, bool enabled) =>
        Try(() => Preferences.Default.Set(EnabledKey(type), enabled));

    private static string EnabledKey(AppNotification type) => type switch
    {
        AppNotification.RunReminder => "notif_run_reminder",
        AppNotification.TrainingPlan => "notif_training_plan",
        AppNotification.MealReminder => "notif_meal_reminder",
        AppNotification.WeeklySummary => "notif_weekly_summary",
        AppNotification.Achievement => "notif_achievement",
        AppNotification.HeartRateLinked => "notif_heart_rate_linked",
        AppNotification.Challenge => "notif_challenge",
        AppNotification.WatchImport => "notif_watch_import",
        _ => "notif_personal_best",
    };

    // Queues the background job. Safe to call on every start.
    public static void Schedule() => ScheduleCore();

    // False when notifications are switched off for the app in system settings
    public static bool CanPost() => CanPostCore();

    // Android 13+ asks the user; earlier versions allow notifications by default
    public static async Task<bool> EnsurePermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return CanPost();
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
            if (status != PermissionStatus.Granted)
                status = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>);
            return status == PermissionStatus.Granted;
        }
        catch { return false; }
    }

    // Asked once, after the first saved run, when the notifications have something to say
    public static async Task RequestPermissionOnceAsync()
    {
        if (Get(() => Preferences.Default.Get(PermissionAskedKey, false), true)) return;
        Try(() => Preferences.Default.Set(PermissionAskedKey, true));
        await EnsurePermissionAsync();
    }

    public static void SendTest() =>
        ShowCore(AppNotification.RunReminder, "Notifications are on 👟",
            "This is how RunWise reminders will look.", "//profile");

    // ---------- Things the app tells us while it's open ----------

    // Kept on the phone so the background job doesn't depend on reaching the server
    public static void RememberRuns(IEnumerable<RunSession> runs)
    {
        try
        {
            var since = DateTime.UtcNow.AddDays(-CacheDays);
            var merged = LoadCachedRuns()
                .Concat(runs.Select(r => new CachedRun(r.Id, ToUtc(r.StartTime), r.DistanceKm, r.Duration.TotalSeconds)))
                .Where(r => r.StartUtc >= since)
                .GroupBy(r => r.Id).Select(g => g.Last())
                .OrderBy(r => r.StartUtc)
                .ToList();
            Preferences.Default.Set(RecentRunsKey, JsonSerializer.Serialize(merged));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Run cache not saved: {ex.Message}"); }
    }

    public static void RememberMealsLogged(DateTime day) =>
        Try(() => Preferences.Default.Set(LastMealDayKey, day.Date.ToString("yyyy-MM-dd")));

    // ---------- Personal bests (right after a run is saved) ----------

    public static void CheckPersonalBests(RunSession saved, IEnumerable<RunSession> earlierRuns)
    {
        try
        {
            if (!IsEnabled(AppNotification.PersonalBest)) return;
            var earlier = earlierRuns.Where(r => r.Id != saved.Id && r.DistanceKm > 0.2).ToList();
            // A "best" means little until there's some history to beat
            if (earlier.Count < 3) return;

            var lines = new List<string>();

            var longest = earlier.Max(r => r.DistanceKm);
            if (saved.DistanceKm >= 1 && saved.DistanceKm > longest + 0.05)
                lines.Add($"Longest run ever: {saved.DistanceKm:0.##} km (previous best {longest:0.##} km).");

            // Fastest average pace over runs of 3 km or more; faster than 2:30 /km is a GPS glitch
            static double? Pace(RunSession r)
            {
                if (r.DistanceKm < 3 || r.Duration.TotalMinutes <= 0) return null;
                var minPerKm = r.Duration.TotalMinutes / r.DistanceKm;
                return minPerKm >= 2.5 ? minPerKm : null;
            }
            var earlierPaces = earlier.Select(Pace).OfType<double>().ToList();
            if (Pace(saved) is double pace && earlierPaces.Count >= 2 && pace < earlierPaces.Min() - 0.01)
                lines.Add($"Fastest pace on a 3 km+ run: {FormatPace(pace)} /km (previous best {FormatPace(earlierPaces.Min())}).");

            if (lines.Count == 0) return;
            Show(AppNotification.PersonalBest, "🏅", "New personal best!", string.Join("\n", lines),
                $"rundetails?runId={Uri.EscapeDataString(saved.Id)}");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Personal best check failed: {ex.Message}"); }
    }

    // ---------- Achievements (right after a run is saved) ----------

    public static void CheckAchievements(RunSession saved, IEnumerable<RunSession> earlierRuns)
    {
        try
        {
            if (!IsEnabled(AppNotification.Achievement)) return;
            var unlocked = Achievements.NewlyUnlocked(earlierRuns, saved);
            if (unlocked.Count == 0) return;

            var title = unlocked.Count == 1 ? $"Achievement unlocked: {unlocked[0].Title}" : $"{unlocked.Count} achievements unlocked!";
            var body = string.Join("\n", unlocked.Select(a => $"{a.Icon} {a.Title}: {a.Description}"));
            Show(AppNotification.Achievement, "🏆", title, body, "//achievements");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Achievement check failed: {ex.Message}"); }
    }

    // ---------- Heart rate attached to runs (after the watch synced) ----------

    public static void HeartRateLinked(IReadOnlyList<RunSession> runs)
    {
        try
        {
            if (runs.Count == 0 || !IsEnabled(AppNotification.HeartRateLinked)) return;

            static string Line(RunSession r)
            {
                var start = r.LocalStartTime;
                var day = start.Date == DateTime.Today ? "today" : start.Date == DateTime.Today.AddDays(-1) ? "yesterday" : start.ToString("ddd, MMM d");
                var max = r.MaxHeartRate is int m ? $", max {m}" : "";
                return $"{r.DistanceKm:0.##} km run {day} at {start:h:mm tt}: avg {r.AvgHeartRate} bpm{max}.";
            }

            if (runs.Count == 1)
                Show(AppNotification.HeartRateLinked, "❤️", "Heart rate added to your run", Line(runs[0]),
                    $"rundetails?runId={Uri.EscapeDataString(runs[0].Id)}");
            else
                Show(AppNotification.HeartRateLinked, "❤️", $"Heart rate added to {runs.Count} runs",
                    string.Join("\n", runs.Select(Line)), "//heartrate");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Heart rate notification failed: {ex.Message}"); }
    }

    // ---------- Runs imported from a watch (automatically, through Health Connect) ----------

    public static void WatchRunsImported(IReadOnlyList<RunSession> runs, string source)
    {
        try
        {
            if (runs.Count == 0 || !IsEnabled(AppNotification.WatchImport)) return;

            static string Line(RunSession r)
            {
                var start = r.LocalStartTime;
                var day = start.Date == DateTime.Today ? "today" : start.Date == DateTime.Today.AddDays(-1) ? "yesterday" : start.ToString("ddd, MMM d");
                var bpm = r.AvgHeartRate is int hr ? $" · avg {hr} bpm" : "";
                return $"{r.DistanceKm:0.##} km {day} at {start:h:mm tt} · {r.DurationFormatted}{bpm}";
            }

            // "run", "walk", or "workouts" when both came in
            var noun = runs.All(r => r.IsWalk) ? "walk" : runs.Any(r => r.IsWalk) ? "workout" : "run";
            if (runs.Count == 1)
                Show(AppNotification.WatchImport, "⌚", $"{char.ToUpper(noun[0])}{noun[1..]} imported from {source}",
                    $"{Line(runs[0])}. It's in your history now.", $"rundetails?runId={Uri.EscapeDataString(runs[0].Id)}");
            else
                Show(AppNotification.WatchImport, "⌚", $"{runs.Count} {noun}s imported from {source}",
                    string.Join("\n", runs.OrderByDescending(r => r.LocalStartTime).Select(Line)), "//history");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Watch import notification failed: {ex.Message}"); }
    }

    // Watch runs that came in without a map just got it (Health Connect now shares their routes)
    public static void WatchMapsAdded(IReadOnlyList<RunSession> runs)
    {
        try
        {
            if (runs.Count == 0 || !IsEnabled(AppNotification.WatchImport)) return;

            static string Line(RunSession r)
            {
                var start = r.LocalStartTime;
                var day = start.Date == DateTime.Today ? "today" : start.Date == DateTime.Today.AddDays(-1) ? "yesterday" : start.ToString("ddd, MMM d");
                return $"{r.DistanceKm:0.##} km {(r.IsWalk ? "walk" : "run")} {day} at {start:h:mm tt}";
            }

            if (runs.Count == 1)
                Show(AppNotification.WatchImport, "🗺️", runs[0].IsWalk ? "Map added to your walk" : "Map added to your run",
                    $"{Line(runs[0])}. Tap to see where you went.", $"rundetails?runId={Uri.EscapeDataString(runs[0].Id)}");
            else
                Show(AppNotification.WatchImport, "🗺️", $"Maps added to {runs.Count} watch workouts",
                    string.Join("\n", runs.OrderByDescending(r => r.LocalStartTime).Select(Line)), "//history");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Maps notification failed: {ex.Message}"); }
    }

    // ---------- Background checks ----------

    public static async Task RunScheduledChecksAsync(DateTime now)
    {
        // Pull in runs the watch synced while the app was closed (before the reminders below, so a
        // freshly imported run counts as "ran today"). Quiet when Health Connect access isn't given.
        try { await WatchRunImporter.AutoImportAsync(inBackground: true).WaitAsync(TimeSpan.FromMinutes(2)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Background watch import failed: {ex.Message}"); }

        bool runDue = IsEnabled(AppNotification.RunReminder) && InWindow(now, RunReminderFromHour, RunReminderToHour)
                      && !SentFor(AppNotification.RunReminder, DayKey(now));
        var planAt = TrainingPlanTime;
        bool planDue = IsEnabled(AppNotification.TrainingPlan)
                       && now.TimeOfDay >= planAt && now.TimeOfDay < planAt + TrainingPlanLateBy
                       && !SentFor(AppNotification.TrainingPlan, DayKey(now));
        bool mealDue = IsEnabled(AppNotification.MealReminder) && InWindow(now, MealReminderFromHour, MealReminderToHour)
                       && !SentFor(AppNotification.MealReminder, DayKey(now));
        // The summary for last week goes out Monday morning, or Tuesday if the phone slept through Monday
        bool weeklyDue = IsEnabled(AppNotification.WeeklySummary)
                         && (now.DayOfWeek == DayOfWeek.Monday && now.Hour >= WeeklySummaryFromHour || now.DayOfWeek == DayOfWeek.Tuesday)
                         && !SentFor(AppNotification.WeeklySummary, DayKey(WeekStart(now)));

        // Run Together: checked about once an hour (it asks the server)
        bool challengeDue = IsEnabled(AppNotification.Challenge) && ChallengeCheckDue(now);

        // Most runs of the job end here without touching storage or the network
        if (!(runDue || planDue || mealDue || weeklyDue || challengeDue) || !CanPost()) return;

        var runs = await LoadRunsAsync();
        if (planDue) await TrainingPlanReminderAsync(runs, now);
        // a challenge "time to run" tonight replaces the general run reminder
        var challengeNudged = challengeDue && await ChallengeChecksAsync(runs, now);
        if (runDue && !challengeNudged) RunReminder(runs, now);
        if (mealDue) await MealReminderAsync(now);
        if (weeklyDue) WeeklySummary(runs, now);
    }

    private static void RunReminder(List<CachedRun> runs, DateTime now)
    {
        if (runs.Count == 0) return; // never ran with the app: nothing to remind about
        // With an active training plan the plan decides when to run (and when to rest)
        if (Training.TrainingPlanStore.LoadLocal() is { } plan && !plan.IsFinished(now)) return;
        var lastDay = runs.Max(r => r.StartUtc).ToLocalTime().Date;
        var days = (now.Date - lastDay).Days;

        // Day 2, 4 and 7 without a run, then once a week, so it never turns into nagging
        if (!(days is 2 or 4 or 7 || days > 7 && days % 7 == 0)) return;

        // When the injury risk is high, resting is the right call: don't push for a run
        if (InjuryRiskService.Instance.Current is { HasEnoughData: true, Level: RiskLevel.High }) return;

        var body = days switch
        {
            2 => "It's been 2 days since your last run. Even an easy 20 minutes keeps the momentum going.",
            4 => "4 days without a run. A short, easy one today is a great way back in.",
            7 => "A week since your last run. Lace up for an easy one, your legs will thank you.",
            _ => $"It's been {days} days since your last run. Ready to start again with something easy?",
        };
        Show(AppNotification.RunReminder, "🏃", "Time for a run?", body, "//run");
        MarkSent(AppNotification.RunReminder, DayKey(now));
    }

    // Morning of a planned run day: today's session, already adjusted to the injury risk
    private static async Task TrainingPlanReminderAsync(List<CachedRun> runs, DateTime now)
    {
        var plan = Training.TrainingPlanStore.LoadLocal();
        var done = runs.Select(r => (r.StartUtc.ToLocalTime(), r.Km)).ToList();
        RiskAssessment? risk = null;
        try { risk = await InjuryRiskService.Instance.GetCurrentAsync(); } catch { }

        var today = Training.TrainingPlanner.Today(plan, done, now, risk);
        MarkSent(AppNotification.TrainingPlan, DayKey(now));   // checked once a day, run day or not
        if (today is not { Done: false } t) return;

        var s = t.Session;
        if (s.Kind == SessionKind.Rest)
            Show(AppNotification.TrainingPlan, "🌿", "Rest day instead",
                s.AdaptationNote ?? "Your plan swaps today's run for a rest day.", "//trainingplan");
        else
            Show(AppNotification.TrainingPlan, s.Planned.IsGoalRun ? "🎯" : "🏃", $"Today: {s.Title}",
                s.AdaptationNote ?? (s.Planned.IsGoalRun ? "It's goal run day. You trained for this!" : "Your training plan has a run for you today."),
                "//trainingplan");
    }

    private static async Task MealReminderAsync(DateTime now)
    {
        // Only for people who use the meal log, and only while they still do (logged in the last 2 weeks)
        var last = Get(() => Preferences.Default.Get(LastMealDayKey, ""), "");
        if (!DateTime.TryParse(last, out var lastDay) || (now.Date - lastDay.Date).Days > 14) return;
        if (lastDay.Date == now.Date) return;

        // The phone may have missed a meal logged on another device: ask the store too
        try
        {
            if (MauiProgram.Services?.GetService(typeof(MealStore)) is MealStore store)
            {
                var meals = await store.GetMealsForDateAsync(now.Date).WaitAsync(TimeSpan.FromSeconds(20));
                if (meals.Count > 0)
                {
                    RememberMealsLogged(now.Date);
                    return;
                }
            }
        }
        catch { /* offline: go by what the phone knows */ }

        Show(AppNotification.MealReminder, "🍽️", "Log today's meals",
            "You haven't logged any meals today. Logging keeps your calories eaten vs. burned accurate.", "//mealplanner");
        MarkSent(AppNotification.MealReminder, DayKey(now));
    }

    private static void WeeklySummary(List<CachedRun> runs, DateTime now)
    {
        var thisWeek = WeekStart(now);
        var lastWeek = thisWeek.AddDays(-7);
        var weekBefore = lastWeek.AddDays(-7);

        List<CachedRun> In(DateTime from, DateTime to) =>
            runs.Where(r => r.StartUtc.ToLocalTime() >= from && r.StartUtc.ToLocalTime() < to).ToList();
        var week = In(lastWeek, thisWeek);
        var before = In(weekBefore, lastWeek);

        // Nothing to report for someone who hasn't been running at all
        if (week.Count == 0 && before.Count == 0)
        {
            MarkSent(AppNotification.WeeklySummary, DayKey(thisWeek));
            return;
        }

        string body;
        if (week.Count == 0)
        {
            body = $"No runs last week (the week before: {before.Sum(r => r.Km):0.#} km). A short easy run is a great way to restart.";
        }
        else
        {
            var km = week.Sum(r => r.Km);
            var time = TimeSpan.FromSeconds(week.Sum(r => r.Seconds));
            var timeText = time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes:00}m" : $"{time.Minutes}m";
            body = $"{week.Count} {(week.Count == 1 ? "run" : "runs")} · {km:0.#} km · {timeText}. Longest run: {week.Max(r => r.Km):0.#} km.";

            var beforeKm = before.Sum(r => r.Km);
            if (beforeKm > 0)
            {
                var change = (km - beforeKm) / beforeKm;
                body += Math.Abs(change) < 0.01
                    ? " Same distance as the week before."
                    : $" {(change > 0 ? "Up" : "Down")} {Math.Abs(change):P0} on the week before.";
            }
        }

        Show(AppNotification.WeeklySummary, "📊", "Your week in running", body, "//history");
        MarkSent(AppNotification.WeeklySummary, DayKey(thisWeek));
    }

    // ---------- Helpers ----------

    private sealed record CachedRun(string Id, DateTime StartUtc, double Km, double Seconds);

    // Sends the phone notification and keeps a copy for the in-app Notifications page
    private static void Show(AppNotification type, string icon, string title, string body, string? route)
    {
        NotificationInbox.Add(icon, title, body, route);
        ShowCore(type, $"{title} {icon}", body, route);
    }

    // Fresh runs when the server or local file answers in time, merged with the phone's own copy
    private static async Task<List<CachedRun>> LoadRunsAsync()
    {
        try
        {
            var tracker = MauiProgram.Services?.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            var runs = await tracker.GetAllRunsAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (runs.Count > 0) RememberRuns(runs);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Background run load failed: {ex.Message}"); }
        return LoadCachedRuns();
    }

    private static List<CachedRun> LoadCachedRuns()
    {
        try
        {
            var json = Preferences.Default.Get(RecentRunsKey, "");
            return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<List<CachedRun>>(json) ?? new();
        }
        catch { return new(); }
    }

    private static bool InWindow(DateTime now, int fromHour, int toHour) => now.Hour >= fromHour && now.Hour < toHour;

    private static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // Monday

    private static string DayKey(DateTime d) => d.ToString("yyyy-MM-dd");

    private static bool SentFor(AppNotification type, string key) =>
        Get(() => Preferences.Default.Get(LastSentPrefix + type, ""), "") == key;

    private static void MarkSent(AppNotification type, string key) =>
        Try(() => Preferences.Default.Set(LastSentPrefix + type, key));

    private static DateTime ToUtc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };

    private static string FormatPace(double minPerKm)
    {
        var t = TimeSpan.FromMinutes(minPerKm);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private static T Get<T>(Func<T> read, T fallback)
    {
        try { return read(); } catch { return fallback; }
    }

    private static void Try(Action action)
    {
        try { action(); } catch { }
    }

#if !ANDROID
    private static void ScheduleCore() { }
    private static bool CanPostCore() => false;
    private static void ShowCore(AppNotification type, string title, string body, string? route) { }
#endif
}
