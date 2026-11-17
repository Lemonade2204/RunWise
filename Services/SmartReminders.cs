using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.Services;

public sealed record LiveReminder(string Id, string Icon, string Title, string Body, string? Route, string ActionText,
    Color Accent, Color Soft);

// "For you now" on the Notifications page: suggestions worked out from the current runs, meals and
// injury risk each time the page (or the bell badge) asks. Nothing here is sent as a push notification.
public static class SmartReminders
{
    private const string SeenKey = "live_reminders_seen";
    private const string DismissedKey = "live_reminders_dismissed";
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(2);

    private static readonly Color Blue = Color.FromArgb("#4A6CF7"), BlueSoft = Color.FromArgb("#EEF1FE");
    private static readonly Color Green = Color.FromArgb("#1E9E6A"), GreenSoft = Color.FromArgb("#E6F7EF");
    private static readonly Color Red = Color.FromArgb("#C62F3A"), RedSoft = Color.FromArgb("#FDECEC");

    private static List<LiveReminder>? _cache;
    private static DateTime _cachedAt;

    public static async Task<List<LiveReminder>> GetAsync(bool refresh = false)
    {
        if (!refresh && _cache != null && DateTime.Now - _cachedAt < CacheFor) return Visible(_cache);
        try
        {
            _cache = await BuildAsync(DateTime.Now);
            _cachedAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Reminders failed: {ex.Message}");
            _cache ??= new();
        }
        return Visible(_cache);
    }

    // ---------- Seen / dismissed (per day, so a reminder can come back tomorrow) ----------

    public static int UnseenCount(IEnumerable<LiveReminder> items)
    {
        var seen = ReadKeys(SeenKey);
        return items.Count(i => !seen.Contains(DayKey(i.Id)));
    }

    public static void MarkSeen(IEnumerable<LiveReminder> items) =>
        WriteKeys(SeenKey, ReadKeys(SeenKey).Concat(items.Select(i => DayKey(i.Id))));

    public static void Dismiss(string id)
    {
        WriteKeys(DismissedKey, ReadKeys(DismissedKey).Append(DayKey(id)));
    }

    private static List<LiveReminder> Visible(List<LiveReminder> items)
    {
        var dismissed = ReadKeys(DismissedKey);
        return items.Where(i => !dismissed.Contains(DayKey(i.Id))).ToList();
    }

    private static string DayKey(string id) => $"{id}|{DateTime.Today:yyyy-MM-dd}";

    private static HashSet<string> ReadKeys(string key)
    {
        try { return Preferences.Default.Get(key, "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(); }
        catch { return new(); }
    }

    // Only today's keys are kept, so the list never grows
    private static void WriteKeys(string key, IEnumerable<string> keys)
    {
        var today = $"|{DateTime.Today:yyyy-MM-dd}";
        try { Preferences.Default.Set(key, string.Join('\n', keys.Where(k => k.EndsWith(today)).Distinct())); } catch { }
    }

    // ---------- Rules ----------

    private static async Task<List<LiveReminder>> BuildAsync(DateTime now)
    {
        var list = new List<LiveReminder>();
        var runs = await LoadRunsAsync();
        var risk = InjuryRiskService.Instance.Current;
        bool highRisk = risk is { HasEnoughData: true, Level: RiskLevel.High };
        var last = runs.OrderByDescending(r => r.LocalStartTime).FirstOrDefault();

        if (highRisk)
            list.Add(new("risk", "⚠️", "Take a rest day", RiskGuidance.Tip(risk!), "//injuryrisk", "See why", Red, RedSoft));

        // Training plan: today's session (adjusted to the injury risk), or a well done once it's run
        var plan = Training.TrainingPlanStore.LoadLocal();
        var planRuns = runs.Where(r => r.DistanceKm > 0.2).Select(r => (r.LocalStartTime, r.DistanceKm)).ToList();
        if (Training.TrainingPlanner.Today(plan, planRuns, now, risk) is { } today)
        {
            var s = today.Session;
            if (today.Done)
                list.Add(new("plan", "✅", "Today's run is done",
                    $"{s.Planned.Title} ticked off in your training plan. Nice work!", "//trainingplan", "View plan", Green, GreenSoft));
            else if (s.Kind == SessionKind.Rest)
                list.Add(new("plan", "🌿", "Rest day instead",
                    s.AdaptationNote ?? "Your plan swaps today's run for a rest day.", "//trainingplan", "View plan", Green, GreenSoft));
            else
                list.Add(new("plan", s.Planned.IsGoalRun ? "🎯" : "🏃", $"Today's plan: {s.Title}",
                    s.AdaptationNote ?? s.Detail, "//trainingplan", "View plan", Blue, BlueSoft));
        }

        // Refuel in the few hours after a run
        // Skips runs a GPS error made impossibly long (thousands of km), so it never says "eat 700,000 kcal"
        if (last != null && last.DistanceKm >= 1 && last.DistanceKm <= 100
            && (last.Duration.TotalHours <= 0 || last.DistanceKm / last.Duration.TotalHours <= 25))
        {
            var end = last.LocalStartTime + last.Duration;
            var since = now - end;
            if (since >= TimeSpan.Zero && since <= TimeSpan.FromHours(3))
            {
                var water = last.Duration.TotalMinutes >= 60 ? "500–750 ml" : "400–500 ml";
                list.Add(new("refuel", "🍌", "Refuel after your run",
                    $"You burned about {last.Calories:N0} kcal on your {last.DistanceKm:0.#} km run. " +
                    $"Have some carbs and protein within the next hour and drink {water} of water.",
                    $"runfood?runId={Uri.EscapeDataString(last.Id)}", "See food ideas", Green, GreenSoft));
            }
        }

        // Meals: what should be logged by this time of day
        var meals = await LoadMealsTodayAsync();
        if (meals != null && now.Hour >= 9)
        {
            var logged = meals.Select(m => m.Type).ToHashSet();
            var expected = new List<MealType> { MealType.Breakfast };
            if (now.Hour >= 14) expected.Add(MealType.Lunch);
            if (now.Hour >= 20) expected.Add(MealType.Dinner);
            var missing = expected.Where(t => !logged.Contains(t)).Select(t => t.ToString().ToLowerInvariant()).ToList();

            if (meals.Count == 0)
                list.Add(new("meals", "🍽️", "Log today's meals",
                    "Nothing logged yet today. Add your meals so calories eaten vs. burned stays accurate.",
                    "//mealplanner", "Open meal planner", Blue, BlueSoft));
            else if (missing.Count > 0)
                list.Add(new("meals", "🍽️", $"Log your {Join(missing)}",
                    "Logging every meal keeps your calorie balance accurate.",
                    "//mealplanner", "Open meal planner", Blue, BlueSoft));
        }

        return list;
    }

    private static async Task<List<RunSession>> LoadRunsAsync()
    {
        try
        {
            var tracker = MauiProgram.Services?.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            return await tracker.GetAllRunsAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch { return new(); }
    }

    // Null when meals couldn't be read, so no "log your meals" nag on a failed load
    private static async Task<List<MealItem>?> LoadMealsTodayAsync()
    {
        try
        {
            if (MauiProgram.Services?.GetService(typeof(MealStore)) is not MealStore store) return null;
            return await store.GetMealsForDateAsync(DateTime.Today).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch { return null; }
    }

    private static string Join(List<string> words) =>
        words.Count <= 1 ? string.Concat(words) : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
}
