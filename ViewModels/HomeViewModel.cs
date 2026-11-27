using CommunityToolkit.Mvvm.ComponentModel;
using RunWise;
using RunWise.Models;
using System.Collections.ObjectModel;
using System.Globalization;

public partial class HomeViewModel : ObservableObject
{
    private const double ChartHeight = 110.0; // pixels for the tallest bar
    private static string? _userName;          // looked up once per app session

    public HomeViewModel()
    {
        // Subscribe to meal store changes so Today's statistics update in real time
        try
        {
            var mealStore = MauiProgram.Services.GetService(typeof(RunWise.Services.MealStore)) as RunWise.Services.MealStore;
            if (mealStore != null)
            {
                mealStore.MealsChanged += async () => await LoadDashboard();
            }
        }
        catch { }

        // Watch runs are imported in the background (app open, History, background job):
        // refresh distance, steps and calories when they land
        RunWise.Services.WatchRunImporter.Imported += _ =>
            MainThread.BeginInvokeOnMainThread(async () => await LoadDashboard());
    }

    // Observable collection used by the UI for the weekly mileage chart
    public ObservableCollection<DayBar> WeeklyBars { get; } = new ObservableCollection<DayBar>();

    // Injury risk summary card
    public RunWise.ViewModels.RiskCardViewModel RiskCard { get; } = new();

    [ObservableProperty]
    private string greeting = "Hello";
    [ObservableProperty]
    private string todayText = "";

    [ObservableProperty]
    private string weekDistance = "0";
    [ObservableProperty]
    private string weekSummary = "No runs yet this week";

    public enum StatsPeriod { Today, Week, Month }

    private record PeriodStats(string Distance, string Steps, string Burned, string Eaten);

    private readonly Dictionary<StatsPeriod, PeriodStats> _stats = new();

    private StatsPeriod _selectedPeriod = StatsPeriod.Today;
    public StatsPeriod SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            if (!SetProperty(ref _selectedPeriod, value)) return;
            OnPropertyChanged(nameof(TodayTabColor));
            OnPropertyChanged(nameof(TodayTabTextColor));
            OnPropertyChanged(nameof(WeekTabColor));
            OnPropertyChanged(nameof(WeekTabTextColor));
            OnPropertyChanged(nameof(MonthTabColor));
            OnPropertyChanged(nameof(MonthTabTextColor));
            ShowSelectedStats();
        }
    }

    public Color TodayTabColor => TabColor(StatsPeriod.Today);
    public Color TodayTabTextColor => TabTextColor(StatsPeriod.Today);
    public Color WeekTabColor => TabColor(StatsPeriod.Week);
    public Color WeekTabTextColor => TabTextColor(StatsPeriod.Week);
    public Color MonthTabColor => TabColor(StatsPeriod.Month);
    public Color MonthTabTextColor => TabTextColor(StatsPeriod.Month);

    // selected tab is a white pill on the grey track
    private Color TabColor(StatsPeriod p) => p == SelectedPeriod ? Colors.White : Colors.Transparent;
    private Color TabTextColor(StatsPeriod p) => p == SelectedPeriod ? Color.FromArgb("#1B2237") : Color.FromArgb("#7C8496");

    // Weekly mileage y axis: the busiest day at the top, half of it in the middle
    [ObservableProperty]
    private string axisTop = "";
    [ObservableProperty]
    private string axisMid = "";

    [ObservableProperty]
    private string statsDistance = "0 km";
    [ObservableProperty]
    private string statsSteps = "0";
    [ObservableProperty]
    private string statsBurned = "0 kcal";
    [ObservableProperty]
    private string statsEaten = "0 kcal";

    private void ShowSelectedStats()
    {
        if (!_stats.TryGetValue(SelectedPeriod, out var s)) return;
        StatsDistance = s.Distance;
        StatsSteps = s.Steps;
        StatsBurned = s.Burned;
        StatsEaten = s.Eaten;
    }

    [ObservableProperty]
    private string recentRunId = "";
    [ObservableProperty]
    private string recentRunDate = "";
    [ObservableProperty]
    private string recentDistance = "";
    [ObservableProperty]
    private string recentDuration = "";
    [ObservableProperty]
    private string recentAvgPace = "";
    [ObservableProperty]
    private string recentCalories = "";
    [ObservableProperty]
    private string recentDistanceValue = "0.00";
    [ObservableProperty]
    private string recentSpeedValue = "0.0";
    [ObservableProperty]
    private string recentCaloriesValue = "0";

    [ObservableProperty]
    private string longestDistance = "0 km";
    [ObservableProperty]
    private string longestDuration = "00:00:00";
    [ObservableProperty]
    private string bestPace = "0 km/h";

    [ObservableProperty]
    private bool hasRecentRun = false;
    [ObservableProperty]
    private bool noRuns = true;

    public class DayBar
    {
        public string DayLabel { get; set; } = "";
        public double Kilometers { get; set; }
        public double BarHeight { get; set; }
        public string DistanceLabel { get; set; } = "";
        public bool IsToday { get; set; }
        public bool HasDistance => Kilometers > 0;
        public Color BarColor => IsToday ? Color.FromArgb("#4A6CF7") : Color.FromArgb("#A9B9FB");
        public Color TrackColor => IsToday ? Color.FromArgb("#E8EDFF") : Color.FromArgb("#F3F5FA");
        // the chart draws with shapes, which take brushes
        public Brush BarBrush => new SolidColorBrush(BarColor);
        public Brush TrackBrush => new SolidColorBrush(TrackColor);
        public Color DayColor => IsToday ? Color.FromArgb("#4A6CF7") : Color.FromArgb("#9AA3B5");
        public FontAttributes DayFont => IsToday ? FontAttributes.Bold : FontAttributes.None;
    }

    // ---------- Run Together challenge in progress (card at the top of Home) ----------

    [ObservableProperty] private bool hasChallenge;
    [ObservableProperty] private string challengeHeadline = "";
    [ObservableProperty] private string challengeStatus = "";      // "LIVE · 2 days left"
    [ObservableProperty] private string challengeLabel = "";       // "3-day challenge"
    [ObservableProperty] private string challengeDayOf = "";       // "Day 1 of 3"
    [ObservableProperty] private string challengeEnds = "";        // "Ends Mon 23 Nov, 6:04 PM"
    [ObservableProperty] private double challengeProgress;
    public ObservableCollection<RunWise.ViewModels.ChallengePlayerItem> ChallengePlayers { get; } = new();

    // Only while a challenge is running; the lobby and finished ones live on the Run Together page
    private async Task LoadChallengeAsync()
    {
        try
        {
            if (MauiProgram.Services.GetService(typeof(RunWise.Services.SupabaseDatabaseService)) is not RunWise.Services.SupabaseDatabaseService db)
                return;
            var (ok, _, challenge) = await db.GetLatestChallengeAsync();
            var now = DateTimeOffset.UtcNow;
            if (!ok || challenge == null || challenge.StateAt(now) != ChallengeState.Active)
            {
                await MainThread.InvokeOnMainThreadAsync(() => HasChallenge = false);
                return;
            }
            var (ok2, _, standings) = await db.GetChallengeStandingsAsync(challenge.Id);
            if (!ok2 || standings == null || standings.Count < 2) return;

            var colors = ChallengeScore.Colors(standings);
            var anyKm = standings.Any(s => s.DistanceKm > 0);
            var items = ChallengeScore.Rank(standings).Select(p =>
            {
                var s = p.Runner;
                var color = Color.FromArgb(colors[s.UserId]);
                return new RunWise.ViewModels.ChallengePlayerItem
                {
                    Name = s.IsMe ? "You" : s.DisplayName,
                    Initial = string.IsNullOrWhiteSpace(s.DisplayName) ? "?" : char.ToUpperInvariant(s.DisplayName.Trim()[0]).ToString(),
                    Color = color,
                    SoftColor = color.WithAlpha(0.18f),
                    IsMe = s.IsMe,
                    KmText = ChallengeScore.Km(s.DistanceKm),
                    Bar = ChallengeScore.Bar(s, standings),
                    Detail = s.RunCount == 0 ? "No runs yet"
                        : $"{s.RunCount} run{(s.RunCount == 1 ? "" : "s")} · {RunWise.Models.ChallengeSummaryBuilder.Duration(s.DurationSeconds)}",
                    PlaceText = anyKm ? ChallengeScore.Ordinal(p.Place) : "",
                };
            }).ToList();

            var day = challenge.StartsAt is { } st ? Math.Clamp((int)Math.Floor((now - st).TotalDays) + 1, 1, challenge.DurationDays) : 1;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                ChallengeHeadline = ChallengeScore.Headline(standings, finished: false);
                ChallengeStatus = $"LIVE  ·  {challenge.TimeLeftText(now)}";
                ChallengeLabel = $"{challenge.DurationDays}-day challenge";
                ChallengeDayOf = $"Day {day} of {challenge.DurationDays}";
                ChallengeEnds = challenge.EndsAt is { } en ? $"Ends {en.LocalDateTime:ddd d MMM, h:mm tt}" : "";
                ChallengeProgress = challenge.ProgressAt(now);
                ChallengePlayers.Clear();
                foreach (var item in items) ChallengePlayers.Add(item);
                HasChallenge = true;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Home challenge card failed: {ex.Message}");
        }
    }

    public async Task LoadDashboard()
    {
        // the challenge card loads alongside the rest, without holding it up
        _ = LoadChallengeAsync();

        var today = DateTime.Today;
        var hour = DateTime.Now.Hour;
        var salutation = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";

        try
        {
            var name = await GetUserNameAsync();
            var tracker = MauiProgram.Services.GetService(typeof(RunWise.Services.RunTrackerService)) as RunWise.Services.RunTrackerService
                ?? new RunWise.Services.RunTrackerService();
            var runs = await tracker.GetAllRunsAsync() ?? new List<RunSession>();

            // Keeps the risk in sync with edits, deletes and runs synced from other devices
            try
            {
                var risk = await RunWise.Services.InjuryRiskService.Instance.RecalculateAsync(runs);
                await MainThread.InvokeOnMainThreadAsync(() => RiskCard.Apply(risk));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Injury risk failed to update: {ex}");
            }

            // Monday..Sunday of the current week
            var startOfWeek = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var startOfMonth = new DateTime(today.Year, today.Month, 1);
            var weekRuns = runs.Where(r => r.LocalStartTime.Date >= startOfWeek && r.LocalStartTime.Date < startOfWeek.AddDays(7)).ToList();

            // Calories eaten per day, from whichever of the week or month starts earlier up to today
            var eatenByDay = await GetEatenByDayAsync(startOfWeek < startOfMonth ? startOfWeek : startOfMonth, today);

            // runs and walks imported from the watch both count here
            PeriodStats StatsFrom(DateTime from)
            {
                var periodRuns = runs.Where(r => r.LocalStartTime.Date >= from && r.LocalStartTime.Date <= today).ToList();
                var eaten = eatenByDay.Where(kv => kv.Key >= from).Sum(kv => kv.Value);
                return new PeriodStats(
                    $"{periodRuns.Sum(r => r.DistanceKm):0.##} km",
                    periodRuns.Sum(r => r.Steps).ToString("N0"),
                    $"{periodRuns.Sum(r => r.Calories):N0} kcal",
                    $"{eaten:N0} kcal");
            }
            var recentRun = runs.OrderByDescending(r => r.StartTime).FirstOrDefault();

            var totals = Enumerable.Range(0, 7)
                .Select(i => weekRuns.Where(r => r.LocalStartTime.Date == startOfWeek.AddDays(i)).Sum(r => r.DistanceKm))
                .ToArray();
            var max = totals.Max();
            var bars = Enumerable.Range(0, 7).Select(i =>
            {
                var day = startOfWeek.AddDays(i);
                // unrounded so a 0.05 km day still gets its bar and lines up with the axis
                var km = totals[i];
                return new DayBar
                {
                    DayLabel = day.ToString("ddd", CultureInfo.InvariantCulture),
                    Kilometers = km,
                    // short runs still get a visible bar
                    BarHeight = max > 0 && km > 0 ? Math.Clamp(km / max * ChartHeight, 10, ChartHeight) : 0,
                    DistanceLabel = km > 0 ? km.ToString("0.0") : "",
                    IsToday = day == today
                };
            }).ToList();

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                Greeting = string.IsNullOrWhiteSpace(name) ? salutation : $"{salutation}, {name}";
                TodayText = today.ToString("dddd, MMMM d");

                var weekKm = weekRuns.Sum(r => r.DistanceKm);
                var weekTime = TimeSpan.FromSeconds(weekRuns.Sum(r => r.Duration.TotalSeconds));
                // two decimals under 1 km, otherwise a 0.05 km week would round up to "0.1"
                WeekDistance = weekKm == 0 ? "0" : weekKm < 1 ? weekKm.ToString("0.0#") : weekKm.ToString("0.0");
                WeekSummary = weekRuns.Count == 0
                    ? "No runs yet this week"
                    : $"{weekRuns.Count} {(weekRuns.Count == 1 ? "run" : "runs")} · {FormatTime(weekTime)} · {weekRuns.Sum(r => r.Calories):N0} kcal";

                _stats[StatsPeriod.Today] = StatsFrom(today);
                _stats[StatsPeriod.Week] = StatsFrom(startOfWeek);
                _stats[StatsPeriod.Month] = StatsFrom(startOfMonth);
                ShowSelectedStats();

                WeeklyBars.Clear();
                foreach (var b in bars) WeeklyBars.Add(b);
                AxisTop = max > 0 ? AxisText(max) : "";
                AxisMid = max > 0 ? AxisText(max / 2) : "";

                NoRuns = recentRun == null;
                HasRecentRun = recentRun != null;
                if (recentRun == null) return;

                RecentRunId = recentRun.Id;
                RecentRunDate = recentRun.LocalStartTime.ToString("ddd, MMM d · h:mm tt");
                RecentDistance = $"{recentRun.DistanceFormatted} km";
                RecentDuration = recentRun.Duration.TotalHours >= 1
                    ? recentRun.Duration.ToString(@"h\:mm\:ss")
                    : recentRun.Duration.ToString(@"m\:ss");
                RecentAvgPace = recentRun.AveragePaceFormatted;
                RecentCalories = $"{recentRun.Calories:N0} kcal";
                RecentDistanceValue = recentRun.DistanceKm.ToString("0.00");
                RecentSpeedValue = recentRun.AveragePaceKmh.ToString("0.0");
                RecentCaloriesValue = recentRun.Calories.ToString("N0");

                LongestDistance = $"{runs.Max(r => r.DistanceKm):0.##} km";
                LongestDuration = runs.OrderByDescending(r => r.Duration).First().DurationFormatted;
                var bestPaceVal = runs.Where(r => r.Duration.TotalSeconds > 0).Select(r => r.AveragePaceKmh).DefaultIfEmpty(0).Max();
                BestPace = $"{bestPaceVal:0.##} km/h";
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Home dashboard failed to load: {ex}");
        }
    }

    private static async Task<Dictionary<DateTime, int>> GetEatenByDayAsync(DateTime from, DateTime to)
    {
        var result = new Dictionary<DateTime, int>();
        var mealStore = MauiProgram.Services.GetService(typeof(RunWise.Services.MealStore)) as RunWise.Services.MealStore;
        if (mealStore == null) return result;

        // Meals are loaded one day per request, so fetch a few days at a time
        using var gate = new SemaphoreSlim(6);
        var days = Enumerable.Range(0, (to - from).Days + 1).Select(i => from.AddDays(i)).ToList();
        var totals = await Task.WhenAll(days.Select(async day =>
        {
            await gate.WaitAsync();
            try { return await mealStore.GetTotalCaloriesForDateAsync(day); }
            catch { return 0; }
            finally { gate.Release(); }
        }));
        for (int i = 0; i < days.Count; i++) result[days[i]] = totals[i];
        return result;
    }

    // "1h 42m" or "35m"
    // under a minute shows seconds, so a short run doesn't read "0m"
    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
        : t.TotalMinutes >= 1 ? $"{t.Minutes}m"
        : $"{t.Seconds}s";

    private static string AxisText(double km) =>
        km >= 10 ? km.ToString("0") : km >= 1 ? km.ToString("0.#") : km.ToString("0.##");

    private static async Task<string?> GetUserNameAsync()
    {
        if (_userName != null) return _userName;
        try
        {
            var auth = MauiProgram.Services.GetService(typeof(RunWise.Services.SupabaseAuthService)) as RunWise.Services.SupabaseAuthService;
            if (auth == null || string.IsNullOrEmpty(auth.UserId)) return null;
            var (ok, _, profile) = await auth.GetProfileAsync();
            if (ok && profile != null) _userName = DisplayName(profile.Username);
        }
        catch { }
        return _userName;
    }
    public static void ForgetUserName() => _userName = null;

    
    private static string DisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var words = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture) + w[1..]));
    }
}
