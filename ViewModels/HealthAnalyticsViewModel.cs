using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Controls;
using RunWise.Models;
using RunWise.Services;
using System.Collections.ObjectModel;

namespace RunWise.ViewModels;

// One line in a card's details section; RunId is set when tapping the row should open that run
public record DetailRow(string Title, string Value, string Subtitle = "", string? RunId = null)
{
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool CanOpen => RunId != null;
}

// One heart rate zone column: colour strip, share of time, name and bpm range
public record ZoneItem(string Name, string Range, string PercentText, Color Color, double Share = 0);

// One weekly summary bar: full bar = the best of the last 6 weeks
public record SummaryBar(string Label, string Value, double Fill, Color Color);

// Health Analytics page: running, nutrition, heart rate and body stats for the last week or month
public partial class HealthAnalyticsViewModel : ObservableObject
{
    public static readonly Color DistanceColor = Color.FromArgb("#4A6CF7");
    public static readonly Color EatenColor = Color.FromArgb("#22B07D");
    public static readonly Color BurnedColor = Color.FromArgb("#F59E0B");

    private readonly RunTrackerService _runTrackerService;
    private readonly HeartRateService _heartRate = new HeartRateService();

    public HealthAnalyticsViewModel()
    {
        _runTrackerService =
            IPlatformApplication.Current?.Services.GetService<RunTrackerService>()
            ?? new RunTrackerService();
    }

    // Raised after the chart data changes so the page can redraw its GraphicsViews
    public event Action? ChartsUpdated;

    public BarChartDrawable DistanceChart { get; } = new() { ValueFormat = "0.#" };
    public BarChartDrawable CaloriesChart { get; } = new();
    public PaceTrendChartDrawable PaceChart { get; } = new();

    // Heart rate zones (time on runs in the selected range)
    private static readonly (HeartRateZone Zone, string Name, Color Color)[] ZoneStyles =
    {
        (HeartRateZone.Easy, "Easy", Color.FromArgb("#60A5FA")),
        (HeartRateZone.FatBurn, "Fat burn", Color.FromArgb("#22B07D")),
        (HeartRateZone.Cardio, "Cardio", Color.FromArgb("#F5B800")),
        (HeartRateZone.Peak, "Peak", Color.FromArgb("#F0605D")),
    };
    public ObservableCollection<ZoneItem> Zones { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoZones))]
    bool hasZones;
    public bool NoZones => !HasZones;
    [ObservableProperty] string zonesMessage = "Loading heart rate…";
    [ObservableProperty] string zonesSubtitle = "";

    // Pace progress (last 6 weeks, independent of the week/month switch)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPaceTrend))]
    bool hasPaceTrend;
    public bool NoPaceTrend => !HasPaceTrend;
    [ObservableProperty] string paceChangeText = "";
    [ObservableProperty] Color paceChangeColor = Color.FromArgb("#22B07D");

    // Weekly summary (last 7 days vs. the best of the last 6 weeks)
    public ObservableCollection<SummaryBar> WeeklyBars { get; } = new();

    // Injury risk summary
    [ObservableProperty] bool hasRisk;
    [ObservableProperty] string riskTitle = "";
    [ObservableProperty] string riskText = "";
    [ObservableProperty] Color riskColor = Color.FromArgb("#1E7A48");
    [ObservableProperty] Color riskSoft = Color.FromArgb("#E4F7EC");

    private int? _age;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RangeTitle))]
    bool isWeek = true;

    public string RangeTitle => IsWeek ? "Last 7 days" : "Last 30 days";

    [ObservableProperty] bool isLoading;

    // Activity
    [ObservableProperty] string distanceText = "0";
    [ObservableProperty] string runsText = "0";
    [ObservableProperty] string activeTimeText = "0m";
    [ObservableProperty] string avgSpeedText = "--";
    [ObservableProperty] string speedTrendText = "";
    [ObservableProperty] bool speedTrendUp = true;
    [ObservableProperty] string streakText = "0 days";
    [ObservableProperty] string bestRunText = "No runs yet";

    // Nutrition
    [ObservableProperty] string eatenText = "0";
    [ObservableProperty] string burnedText = "0";
    [ObservableProperty] string netText = "0";
    [ObservableProperty] string avgEatenText = "0";

    // Heart rate
    [ObservableProperty] string avgRunBpmText = "--";
    [ObservableProperty] string maxBpmText = "--";
    [ObservableProperty] string restingBpmText = "--";

    // Body
    [ObservableProperty] bool hasBmi;
    [ObservableProperty] string bmiText = "--";
    [ObservableProperty] string bmiCategory = "Add your height and weight in Profile";
    [ObservableProperty] Color bmiColor = Color.FromArgb("#9AA3B5");
    [ObservableProperty] string weightText = "--";
    [ObservableProperty] string heightText = "--";

    // Details pop-up: one card's section is shown at a time
    [ObservableProperty] bool isDetailsOpen;
    [ObservableProperty] string detailsTitle = "";
    [ObservableProperty] bool showActivityDetails;
    [ObservableProperty] bool showCaloriesDetails;
    [ObservableProperty] bool showHeartDetails;
    [ObservableProperty] bool showBodyDetails;

    public ObservableCollection<DetailRow> ActivityStats { get; } = new();
    public ObservableCollection<DetailRow> ActivityRuns { get; } = new();
    public ObservableCollection<DetailRow> CaloriesStats { get; } = new();
    public ObservableCollection<DetailRow> CaloriesDays { get; } = new();
    public ObservableCollection<DetailRow> HeartRuns { get; } = new();
    public ObservableCollection<DetailRow> BodyStats { get; } = new();

    [RelayCommand]
    void OpenDetails(string section)
    {
        ShowActivityDetails = section == "activity";
        ShowCaloriesDetails = section == "calories";
        ShowHeartDetails = section == "heart";
        ShowBodyDetails = section == "body";
        DetailsTitle = section switch
        {
            "activity" => "Activity details",
            "calories" => "Calories details",
            "heart" => "Heart rate details",
            _ => "Body details",
        };
        IsDetailsOpen = true;
    }

    [RelayCommand]
    void CloseDetails() => IsDetailsOpen = false;

    [RelayCommand]
    async Task OpenRun(string? runId)
    {
        if (string.IsNullOrEmpty(runId)) return;
        IsDetailsOpen = false;
        await Shell.Current.GoToAsync($"rundetails?runId={Uri.EscapeDataString(runId)}");
    }

    [RelayCommand]
    async Task SetRange(string range)
    {
        var week = range == "week";
        if (week == IsWeek) return;
        IsWeek = week;
        await Load();
    }

    [RelayCommand]
    async Task Load()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var days = IsWeek ? 7 : 30;
            var start = DateTime.Today.AddDays(-(days - 1));
            var dates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();

            var allRuns = await _runTrackerService.GetAllRunsAsync();
            var runs = allRuns.Where(r => r.LocalStartTime.Date >= start).ToList();
            var previous = allRuns.Where(r => r.LocalStartTime.Date >= start.AddDays(-days) && r.LocalStartTime.Date < start).ToList();

            UpdateActivity(runs, previous, allRuns);
            UpdateHeartRateFromRuns(runs);

            var eaten = await LoadCaloriesEatenAsync(dates);
            var burned = dates.Select(d => (double)runs.Where(r => r.LocalStartTime.Date == d).Sum(r => r.Calories)).ToList();
            UpdateNutrition(eaten, burned);
            UpdateCaloriesDetails(dates, eaten, burned, runs);

            var distance = dates.Select(d => runs.Where(r => r.LocalStartTime.Date == d).Sum(r => r.DistanceKm)).ToList();
            var labels = AxisLabels(dates);
            _reportDates = dates;
            _reportDistance = distance;
            _reportEaten = eaten;
            _reportBurned = burned;
            _reportAxis = labels;
            DistanceChart.Series = new[] { new BarSeries(DistanceColor, distance) };
            DistanceChart.AxisLabels = labels;
            CaloriesChart.Series = new[] { new BarSeries(EatenColor, eaten), new BarSeries(BurnedColor, burned) };
            CaloriesChart.AxisLabels = labels;

            UpdateWeeklyTrends(allRuns);
            UpdateRisk();
            ChartsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Analytics load error: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }

        // Slower sources fill in after the page is showing
        await LoadProfileAsync();
        await LoadRestingHeartRateAsync();
        await LoadHeartRateZonesAsync();
    }

    // Pace progress chart and weekly summary bars, from the last 6 seven-day weeks
    private void UpdateWeeklyTrends(List<RunSession> allRuns)
    {
        var weeks = TrainingAnalytics.Weeks(
            allRuns.Select(r => new RunTotals(r.LocalStartTime, r.DistanceKm, r.Duration, r.Calories)), DateTime.Today, 6);

        PaceChart.Points = weeks.Select((w, i) => (i == weeks.Count - 1 ? "Now" : $"W{i + 1}", w.PaceMinPerKm)).ToList();
        var change = TrainingAnalytics.PaceChange(weeks);
        HasPaceTrend = change != null;
        if (change is double c)
        {
            PaceChangeText = Math.Abs(c) < 0.005 ? "No change"
                : c > 0 ? $"↓ {c:P0} faster" : $"↑ {-c:P0} slower";
            PaceChangeColor = Color.FromArgb(c >= 0 ? "#22B07D" : "#B45309");
        }

        var now = weeks[^1];
        var paces = weeks.Select(w => w.PaceMinPerKm ?? 0).ToList();
        WeeklyBars.Clear();
        WeeklyBars.Add(new("Total distance", $"{now.DistanceKm:0.#} km",
            TrainingAnalytics.Fill(now.DistanceKm, weeks.Select(w => w.DistanceKm)), DistanceColor));
        WeeklyBars.Add(new("Calories burned", $"{now.Calories:N0} kcal",
            TrainingAnalytics.Fill(now.Calories, weeks.Select(w => (double)w.Calories)), Color.FromArgb("#F0605D")));
        WeeklyBars.Add(new("Active time", TrainingAnalytics.FormatTime(now.Time),
            TrainingAnalytics.Fill(now.Time.TotalMinutes, weeks.Select(w => w.Time.TotalMinutes)), EatenColor));
        WeeklyBars.Add(new("Avg pace", now.PaceMinPerKm is double p ? $"{TrainingAnalytics.FormatPace(p)} /km" : "--",
            TrainingAnalytics.Fill(now.PaceMinPerKm ?? 0, paces, lowerIsBetter: true), BurnedColor));
    }

    // Short injury risk card; the full breakdown is on the Injury risk page
    private void UpdateRisk()
    {
        var a = InjuryRiskService.Instance.Current;
        HasRisk = a != null;
        if (a == null) return;
        RiskTitle = a.HasEnoughData ? $"Injury risk: {Services.InjuryRisk.RiskGuidance.LevelLabel(a.Level)}" : "Injury risk: not enough data yet";
        RiskText = Services.InjuryRisk.RiskGuidance.Tip(a);
        var (accent, soft) = a.HasEnoughData ? Services.InjuryRisk.RiskPresentation.Colors(a.Level) : ("#5B6275", "#F1F3F8");
        RiskColor = Color.FromArgb(accent);
        RiskSoft = Color.FromArgb(soft);
    }

    // Time in each heart rate zone across the runs in the selected range (Health Connect readings)
    private async Task LoadHeartRateZonesAsync()
    {
        try
        {
            if (!await _heartRate.CanReadAsync())
            {
                ShowZones(null, "Connect Health Connect on the Heart rate page to see your heart rate zones.");
                return;
            }

            var days = IsWeek ? 7 : 30;
            var start = DateTime.Today.AddDays(-(days - 1));
            var allRuns = await _runTrackerService.GetAllRunsAsync();
            var runs = allRuns.Where(r => r.LocalStartTime.Date >= start)
                              .OrderByDescending(r => r.LocalStartTime).Take(30).ToList();

            var perRun = new List<IReadOnlyList<(DateTime, int)>>();
            foreach (var run in runs)
            {
                var readings = await _heartRate.ReadRunHeartRateAsync(run);
                if (readings.Count > 0) perRun.Add(readings.Select(r => (r.Time, r.Bpm)).ToList());
            }

            var highest = allRuns.Where(r => r.MaxHeartRate.HasValue).Select(r => r.MaxHeartRate!.Value).DefaultIfEmpty().Max();
            var maxHr = TrainingAnalytics.EstimateMaxHeartRate(_age, highest > 0 ? highest : null);
            var zones = TrainingAnalytics.TimeInZones(perRun, maxHr);
            ShowZones(zones.TotalSeconds > 0 ? zones : null,
                runs.Count == 0 ? "No runs in this period." : "No heart rate recorded on runs in this period. Wear your watch while running.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Analytics zones error: {ex.Message}");
            ShowZones(null, "Couldn't read heart rate right now.");
        }
    }

    private void ShowZones(ZoneBreakdown? zones, string emptyMessage)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Zones.Clear();
            HasZones = zones != null;
            ZonesMessage = emptyMessage;
            if (zones == null) return;

            var max = zones.MaxHeartRate;
            int Bpm(double share) => (int)Math.Round(max * share);
            foreach (var (zone, name, color) in ZoneStyles)
            {
                var range = zone switch
                {
                    HeartRateZone.Easy => $"< {Bpm(TrainingAnalytics.FatBurnFrom)}",
                    HeartRateZone.FatBurn => $"{Bpm(TrainingAnalytics.FatBurnFrom)}–{Bpm(TrainingAnalytics.CardioFrom) - 1}",
                    HeartRateZone.Cardio => $"{Bpm(TrainingAnalytics.CardioFrom)}–{Bpm(TrainingAnalytics.PeakFrom) - 1}",
                    _ => $"{Bpm(TrainingAnalytics.PeakFrom)}+"
                };
                Zones.Add(new ZoneItem(name, range, $"{zones.Share(zone):P0}", color, zones.Share(zone)));
            }
            ZonesSubtitle = $"Time on your runs · {TrainingAnalytics.FormatTime(TimeSpan.FromSeconds(zones.TotalSeconds))} · max {max} bpm";
        });
    }

    private void UpdateActivity(List<RunSession> runs, List<RunSession> previous, List<RunSession> allRuns)
    {
        RunsText = runs.Count.ToString();
        DistanceText = runs.Sum(r => r.DistanceKm).ToString("0.##");

        var time = TimeSpan.FromSeconds(runs.Sum(r => r.Duration.TotalSeconds));
        ActiveTimeText = time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes}m" : $"{time.Minutes}m";

        var speed = AverageSpeed(runs);
        var previousSpeed = AverageSpeed(previous);
        AvgSpeedText = speed > 0 ? $"{speed:0.0}" : "--";
        if (speed > 0 && previousSpeed > 0)
        {
            var change = (speed - previousSpeed) / previousSpeed * 100;
            SpeedTrendUp = change >= 0;
            SpeedTrendText = $"{(change >= 0 ? "▲" : "▼")} {Math.Abs(change):0}% vs previous {(IsWeek ? "week" : "month")}";
        }
        else
        {
            SpeedTrendUp = true;
            SpeedTrendText = "";
        }

        var streak = CurrentStreak(allRuns);
        StreakText = streak == 1 ? "1 day" : $"{streak} days";

        var best = runs.OrderByDescending(r => r.DistanceMeters).FirstOrDefault();
        BestRunText = best != null
            ? $"{best.DistanceKm:0.##} km on {best.LocalStartTime:ddd, MMM d}"
            : "No runs yet";

        UpdateActivityDetails(runs);
    }

    private void UpdateActivityDetails(List<RunSession> runs)
    {
        var days = IsWeek ? 7 : 30;
        var km = runs.Sum(r => r.DistanceKm);
        var minutes = runs.Sum(r => r.Duration.TotalMinutes);

        ActivityStats.Clear();
        ActivityStats.Add(new("Avg distance per run", runs.Count > 0 ? $"{km / runs.Count:0.##} km" : "--"));
        ActivityStats.Add(new("Avg pace", km > 0 ? FormatPace(minutes / km) : "--"));
        ActivityStats.Add(new("Active days", $"{runs.Select(r => r.LocalStartTime.Date).Distinct().Count()} of {days}"));
        ActivityStats.Add(new("Calories burned", $"{runs.Sum(r => r.Calories):N0} kcal"));
        ActivityStats.Add(new("Steps", runs.Sum(r => r.Steps).ToString("N0")));

        ActivityRuns.Clear();
        foreach (var r in runs.OrderByDescending(r => r.LocalStartTime))
        {
            var pace = r.DistanceKm > 0 ? FormatPace(r.Duration.TotalMinutes / r.DistanceKm) : "--";
            ActivityRuns.Add(new(
                r.LocalStartTime.ToString("ddd, MMM d · h:mm tt"),
                $"{r.DistanceKm:0.##} km",
                $"{r.DurationFormatted} · {pace}",
                r.Id));
        }
    }

    // Minutes per km as m:ss /km
    private static string FormatPace(double minPerKm)
    {
        var pace = TimeSpan.FromMinutes(minPerKm);
        return $"{(int)pace.TotalMinutes}:{pace.Seconds:00} /km";
    }

    // Total distance over total time, so long runs count for more than short ones
    private static double AverageSpeed(List<RunSession> runs)
    {
        var hours = runs.Sum(r => r.Duration.TotalHours);
        return hours > 0 ? runs.Sum(r => r.DistanceKm) / hours : 0;
    }

    // Days in a row with at least one run, counting back from today (or yesterday if today has none yet)
    private static int CurrentStreak(List<RunSession> runs)
    {
        var runDays = runs.Select(r => r.LocalStartTime.Date).ToHashSet();
        var day = runDays.Contains(DateTime.Today) ? DateTime.Today : DateTime.Today.AddDays(-1);
        var streak = 0;
        while (runDays.Contains(day))
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    private void UpdateHeartRateFromRuns(List<RunSession> runs)
    {
        var avgs = runs.Where(r => r.AvgHeartRate.HasValue).Select(r => r.AvgHeartRate!.Value).ToList();
        var maxes = runs.Where(r => r.MaxHeartRate.HasValue).Select(r => r.MaxHeartRate!.Value).ToList();
        AvgRunBpmText = avgs.Count > 0 ? Math.Round(avgs.Average()).ToString("0") : "--";
        MaxBpmText = maxes.Count > 0 ? maxes.Max().ToString() : "--";

        HeartRuns.Clear();
        foreach (var r in runs.Where(r => r.AvgHeartRate.HasValue || r.MaxHeartRate.HasValue)
                              .OrderByDescending(r => r.LocalStartTime))
        {
            var parts = new List<string>();
            if (r.AvgHeartRate.HasValue) parts.Add($"Avg {r.AvgHeartRate}");
            if (r.MinHeartRate.HasValue) parts.Add($"Min {r.MinHeartRate}");
            parts.Add($"{r.DistanceKm:0.##} km");
            HeartRuns.Add(new(
                r.LocalStartTime.ToString("ddd, MMM d · h:mm tt"),
                r.MaxHeartRate.HasValue ? $"Max {r.MaxHeartRate} bpm" : $"{r.AvgHeartRate} bpm",
                string.Join(" · ", parts),
                r.Id));
        }
    }

    private void UpdateNutrition(List<double> eaten, List<double> burned)
    {
        var totalEaten = eaten.Sum();
        var totalBurned = burned.Sum();
        EatenText = totalEaten.ToString("N0");
        BurnedText = totalBurned.ToString("N0");
        NetText = (totalEaten - totalBurned).ToString("N0");

        // Average over the days that have meals logged, so empty days don't drag it down
        var logged = eaten.Where(e => e > 0).ToList();
        AvgEatenText = logged.Count > 0 ? logged.Average().ToString("N0") : "0";
    }

    private void UpdateCaloriesDetails(List<DateTime> dates, List<double> eaten, List<double> burned, List<RunSession> runs)
    {
        var loggedDays = eaten.Count(e => e > 0);
        var top = eaten.Count > 0 ? eaten.IndexOf(eaten.Max()) : -1;

        CaloriesStats.Clear();
        CaloriesStats.Add(new("Days with meals logged", $"{loggedDays} of {dates.Count}"));
        CaloriesStats.Add(new("Highest intake",
            top >= 0 && eaten[top] > 0 ? $"{eaten[top]:N0} kcal on {dates[top]:ddd, MMM d}" : "--"));
        CaloriesStats.Add(new("Avg burned per run", runs.Count > 0 ? $"{runs.Average(r => r.Calories):N0} kcal" : "--"));

        // Newest first, only days that have something to show
        CaloriesDays.Clear();
        for (var i = dates.Count - 1; i >= 0; i--)
        {
            if (eaten[i] <= 0 && burned[i] <= 0) continue;
            CaloriesDays.Add(new(
                dates[i].ToString("ddd, MMM d"),
                $"{eaten[i] - burned[i]:N0} net",
                $"Eaten {eaten[i]:N0} · Burned {burned[i]:N0}"));
        }
    }

    private static async Task<List<double>> LoadCaloriesEatenAsync(List<DateTime> dates)
    {
        if (MauiProgram.Services.GetService(typeof(MealStore)) is not MealStore store)
            return dates.Select(_ => 0.0).ToList();

        var totals = await Task.WhenAll(dates.Select(async d =>
        {
            try { return (double)await store.GetTotalCaloriesForDateAsync(d); }
            catch { return 0.0; }
        }));
        return totals.ToList();
    }

    private async Task LoadProfileAsync()
    {
        try
        {
            if (MauiProgram.Services.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth) return;
            var (ok, _, profile) = await auth.GetProfileAsync();
            if (!ok || profile == null) return;

            if (profile.DateOfBirth is DateTime dob)
            {
                var age = DateTime.Today.Year - dob.Year;
                if (dob.Date > DateTime.Today.AddYears(-age)) age--;
                _age = age > 0 ? age : null;
            }

            WeightText = profile.WeightKg is > 0 ? $"{profile.WeightKg:0.#} kg" : "--";
            HeightText = profile.HeightCm is > 0 ? $"{profile.HeightCm:0} cm" : "--";

            if (profile.WeightKg is > 0 && profile.HeightCm is > 0)
            {
                var heightM = profile.HeightCm.Value / 100.0;
                var bmi = profile.WeightKg.Value / (heightM * heightM);
                HasBmi = true;
                BmiText = bmi.ToString("0.0");
                (BmiCategory, BmiColor) = bmi switch
                {
                    < 18.5 => ("Underweight", Color.FromArgb("#4A9BF7")),
                    < 25 => ("Healthy weight", Color.FromArgb("#22B07D")),
                    < 30 => ("Overweight", Color.FromArgb("#F59E0B")),
                    _ => ("Obese", Color.FromArgb("#E5484D")),
                };

                // Weight range that puts BMI between 18.5 and 24.9 at this height
                var low = 18.5 * heightM * heightM;
                var high = 24.9 * heightM * heightM;
                var weight = profile.WeightKg.Value;
                BodyStats.Clear();
                BodyStats.Add(new("Healthy weight for your height", $"{low:0.#} – {high:0.#} kg"));
                BodyStats.Add(new("To reach healthy range",
                    weight > high ? $"Lose {weight - high:0.#} kg"
                    : weight < low ? $"Gain {low - weight:0.#} kg"
                    : "You're in range"));
                BodyStats.Add(new("Underweight", "below 18.5"));
                BodyStats.Add(new("Healthy", "18.5 – 24.9"));
                BodyStats.Add(new("Overweight", "25 – 29.9"));
                BodyStats.Add(new("Obese", "30 and above"));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Analytics profile error: {ex.Message}");
        }
    }

    private async Task LoadRestingHeartRateAsync()
    {
        try
        {
            if (!await _heartRate.CanReadAsync()) return;
            var start = DateTime.Today.AddDays(-((IsWeek ? 7 : 30) - 1));
            var readings = await _heartRate.ReadRestingHeartRateAsync(start, DateTime.Now);
            RestingBpmText = HeartRateService.AverageBpm(readings)?.ToString() ?? "--";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Analytics resting heart rate error: {ex.Message}");
        }
    }

    // ---------- PDF export ----------

    // Per-day series from the last load, kept for the report's charts
    private List<DateTime> _reportDates = new();
    private List<double> _reportDistance = new();
    private List<double> _reportEaten = new();
    private List<double> _reportBurned = new();
    private List<(int Index, string Text)> _reportAxis = new();

    public string ReportFileName =>
        $"RunWise_Analytics_{(IsWeek ? "Week" : "Month")}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";

    // A snapshot of everything on the page, copied so the PDF can be drawn off the UI thread
    public AnalyticsReport BuildReport()
    {
        static ReportRow Row(DetailRow r) => new(r.Title, r.Subtitle, r.Value);
        static ReportStat Stat(DetailRow r) => new(r.Title, r.Value);

        var start = _reportDates.Count > 0 ? _reportDates[0] : DateTime.Today.AddDays(-((IsWeek ? 7 : 30) - 1));
        var activity = new List<ReportStat>();
        if (SpeedTrendText.Length > 0) activity.Add(new("Speed trend", SpeedTrendText));
        activity.Add(new("Current streak", StreakText));
        activity.Add(new("Longest run", BestRunText));
        activity.AddRange(ActivityStats.Select(Stat));

        return new AnalyticsReport
        {
            RangeTitle = RangeTitle,
            PeriodText = $"{start:MMM d} – {DateTime.Today:MMM d, yyyy}",
            GeneratedAt = DateTime.Now,

            ActivityTiles = new()
            {
                new("Distance", $"{DistanceText} km"),
                new("Runs", RunsText),
                new("Active time", ActiveTimeText),
                new("Avg speed", AvgSpeedText == "--" ? "--" : $"{AvgSpeedText} km/h"),
            },
            ActivityStats = activity,
            AxisLabels = _reportAxis.ToList(),
            DistancePerDay = _reportDistance.ToList(),
            Runs = ActivityRuns.Select(Row).ToList(),

            WeeklyBars = WeeklyBars.Select(b => new ReportBar(b.Label, b.Value, b.Fill, b.Color)).ToList(),
            PaceChange = HasPaceTrend ? PaceChangeText : "",

            RiskTitle = HasRisk ? RiskTitle : null,
            RiskText = RiskText,
            RiskColor = RiskColor,
            RiskSoft = RiskSoft,

            NutritionTiles = new()
            {
                new("Eaten", $"{EatenText} kcal"),
                new("Burned on runs", $"{BurnedText} kcal"),
                new("Net", $"{NetText} kcal"),
                new("Avg eaten / day", $"{AvgEatenText} kcal"),
            },
            EatenPerDay = _reportEaten.ToList(),
            BurnedPerDay = _reportBurned.ToList(),
            CaloriesStats = CaloriesStats.Select(Stat).ToList(),
            CaloriesDays = CaloriesDays.Select(Row).ToList(),

            HeartTiles = new()
            {
                new("Avg on runs", AvgRunBpmText == "--" ? "--" : $"{AvgRunBpmText} bpm"),
                new("Max", MaxBpmText == "--" ? "--" : $"{MaxBpmText} bpm"),
                new("Resting", RestingBpmText == "--" ? "--" : $"{RestingBpmText} bpm"),
            },
            Zones = HasZones ? Zones.Select(z => new ReportZone(z.Name, z.Range, z.Share, z.Color)).ToList() : new(),
            ZonesNote = HasZones ? ZonesSubtitle : ZonesMessage,
            HeartRuns = HeartRuns.Select(Row).ToList(),

            BodyTiles = new()
            {
                new("BMI", BmiText),
                new("Weight", WeightText),
                new("Height", HeightText),
            },
            BmiCategory = BmiCategory,
            BmiColor = BmiColor,
            BodyStats = HasBmi ? BodyStats.Select(Stat).ToList() : new(),
        };
    }

    // Week: every day by name. Month: every 7th day by date, ending on today.
    private List<(int Index, string Text)> AxisLabels(List<DateTime> dates) =>
        IsWeek
            ? dates.Select((d, i) => (i, d.ToString("ddd"))).ToList()
            : dates.Select((d, i) => (i, d)).Where(p => (dates.Count - 1 - p.i) % 7 == 0)
                   .Select(p => (p.i, p.d.ToString("MMM d"))).ToList();
}
