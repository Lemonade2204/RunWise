using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;

namespace RunWise.ViewModels;

// One run card on the History page; the heart rate fills in after Health Connect is read
public partial class HistoryRunItem : ObservableObject
{
    public HistoryRunItem(RunSession run)
    {
        Run = run;
        // Show the saved value straight away; Health Connect may refine it later
        avgBpm = run.AvgHeartRate;
    }

    public RunSession Run { get; }

    public string DistanceText => Run.DistanceFormatted.ToString("0.##");
    public string DateText => Run.LocalStartTime.ToString("MMM dd, yyyy");
    public string DurationText => Run.DurationFormatted;
    public string SpeedText => $"{Run.AveragePaceKmh:0.#} km/h";
    public string CaloriesText => $"{Run.Calories} kcal";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvgBpmText))]
    int? avgBpm;

    public string AvgBpmText => AvgBpm.HasValue ? $"{AvgBpm} bpm" : "-- bpm";
}

public enum HistoryView { Runs, Weekly, Monthly }

// One week or month on the History page: totals of the runs that started in it
public sealed class HistoryPeriodItem
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool HasSubtitle => Subtitle.Length > 0;
    public string DistanceText { get; init; } = "0";
    public string RunsText { get; init; } = "";
    public string DurationText { get; init; } = "";
    public string SpeedText { get; init; } = "";
    public string CaloriesText { get; init; } = "";
    public string AvgBpmText { get; init; } = "";
    public string ChangeText { get; init; } = "";
    public bool HasChange => ChangeText.Length > 0;
    // Distance relative to the biggest period in the list, for the bar
    public double BarProgress { get; init; }
}

public partial class HistoryViewModel : ObservableObject
{
    private const string ViewPreferenceKey = "history_view";

    private readonly RunTrackerService _runTrackerService;
    private readonly HeartRateService _heartRate = new HeartRateService();
    private bool _bulkLoading;

    public HistoryViewModel()
    {
        _runTrackerService =
            IPlatformApplication.Current?.Services.GetService<RunTrackerService>()
            ?? new RunTrackerService();
        // update summary whenever collection changes
        RunHistory.CollectionChanged += (s, e) => { if (!_bulkLoading) UpdateSummary(); };

        try
        {
            if (Enum.TryParse(Preferences.Get(ViewPreferenceKey, nameof(HistoryView.Runs)), out HistoryView saved))
                SelectedView = saved;
        }
        catch { }
    }

    [ObservableProperty]
    ObservableCollection<HistoryRunItem> runHistory = new();

    [ObservableProperty]
    ObservableCollection<HistoryPeriodItem> periods = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunsView), nameof(IsWeeklyView), nameof(IsMonthlyView), nameof(IsPeriodView))]
    HistoryView selectedView = HistoryView.Runs;

    public bool IsRunsView => SelectedView == HistoryView.Runs;
    public bool IsWeeklyView => SelectedView == HistoryView.Weekly;
    public bool IsMonthlyView => SelectedView == HistoryView.Monthly;
    public bool IsPeriodView => SelectedView != HistoryView.Runs;

    partial void OnSelectedViewChanged(HistoryView value)
    {
        try { Preferences.Set(ViewPreferenceKey, value.ToString()); } catch { }
        RebuildPeriods();
    }

    [RelayCommand]
    void ShowView(HistoryView view) => SelectedView = view;

    private int _totalRuns = 0;
    public int TotalRuns
    {
        get => _totalRuns;
        set => SetProperty(ref _totalRuns, value);
    }

    private double _totalDistanceKm = 0.0;
    public double TotalDistanceKm
    {
        get => _totalDistanceKm;
        set => SetProperty(ref _totalDistanceKm, value);
    }

    private int _totalCalories = 0;
    public int TotalCalories
    {
        get => _totalCalories;
        set => SetProperty(ref _totalCalories, value);
    }

    private string _overallAvgBpmText = "--";
    public string OverallAvgBpmText
    {
        get => _overallAvgBpmText;
        set => SetProperty(ref _overallAvgBpmText, value);
    }

    [ObservableProperty]
    bool isLoading = false;

    [RelayCommand]
    async Task LoadHistory()
    {
        IsLoading = true;
        try
        {
            var records = await _runTrackerService.GetAllRunsAsync();
            _bulkLoading = true;
            try
            {
                RunHistory.Clear();
                foreach (var record in records.OrderByDescending(r => r.LocalStartTime))
                    RunHistory.Add(new HistoryRunItem(record));
            }
            finally { _bulkLoading = false; }
            UpdateSummary();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Load error: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }

        await LoadHeartRatesAsync();
    }

    // Cards show first; the bpm badges fill in as Health Connect answers
    private async Task LoadHeartRatesAsync()
    {
        try
        {
            if (!await _heartRate.CanReadAsync()) return;
            foreach (var item in RunHistory.ToList())
            {
                try
                {
                    // Don't wipe the saved value when Health Connect has no samples for this run
                    if (HeartRateService.AverageBpm(await _heartRate.ReadRunHeartRateAsync(item.Run)) is int bpm)
                        item.AvgBpm = bpm;
                }
                catch (Exception ex) { Console.WriteLine($"Heart rate read failed for run {item.Run.Id}: {ex.Message}"); }
            }
            UpdateSummary();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Heart rate load error: {ex.Message}");
        }
    }

    [RelayCommand]
    async Task DeleteRun(HistoryRunItem item)
    {
        if (item == null) return;

        bool confirm = await Shell.Current.DisplayAlert(
            "Delete Run",
            $"Delete run from {item.Run.LocalStartTime:MMM dd, yyyy}?",
            "Delete", "Cancel");

        if (!confirm) return;

        await _runTrackerService.DeleteRunAsync(item.Run.Id);
        RunHistory.Remove(item);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        TotalRuns = RunHistory.Count;
        TotalDistanceKm = Math.Round(RunHistory.Sum(r => r.Run.DistanceKm), 2);
        TotalCalories = RunHistory.Sum(r => r.Run.Calories);

        // Average of the runs that have heart rate data
        var bpms = RunHistory.Where(r => r.AvgBpm.HasValue).Select(r => r.AvgBpm!.Value).ToList();
        OverallAvgBpmText = bpms.Count > 0 ? Math.Round(bpms.Average()).ToString("0") : "--";

        RebuildPeriods();
    }

    // ---------- Weekly / monthly ----------

    private void RebuildPeriods()
    {
        if (SelectedView == HistoryView.Runs || RunHistory.Count == 0)
        {
            if (Periods.Count > 0) Periods = new();
            return;
        }

        bool weekly = SelectedView == HistoryView.Weekly;
        var firstDay = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        DateTime PeriodStart(DateTime d) => weekly
            ? d.Date.AddDays(-(((int)d.DayOfWeek - (int)firstDay + 7) % 7))
            : new DateTime(d.Year, d.Month, 1);
        DateTime Next(DateTime p) => weekly ? p.AddDays(7) : p.AddMonths(1);

        var groups = RunHistory
            .GroupBy(r => PeriodStart(r.Run.LocalStartTime))
            .ToDictionary(g => g.Key, g => g.ToList());

        var current = PeriodStart(DateTime.Now);
        var oldest = groups.Keys.Min();
        var newest = groups.Keys.Max() > current ? groups.Keys.Max() : current;

        // Every period from the first run to now, including empty ones, so gaps show up
        var starts = new List<DateTime>();
        for (var p = oldest; p <= newest; p = Next(p)) starts.Add(p);

        double Km(DateTime p) => groups.TryGetValue(p, out var g) ? g.Sum(r => r.Run.DistanceKm) : 0;
        var maxKm = starts.Max(Km);

        var items = new List<HistoryPeriodItem>();
        for (int i = starts.Count - 1; i >= 0; i--)
        {
            var start = starts[i];
            var runs = groups.TryGetValue(start, out var g) ? g : new List<HistoryRunItem>();
            var km = Km(start);
            var time = TimeSpan.FromTicks(runs.Sum(r => r.Run.Duration.Ticks));
            var bpms = runs.Where(r => r.AvgBpm.HasValue).Select(r => r.AvgBpm!.Value).ToList();
            var prevKm = i > 0 ? Km(starts[i - 1]) : (double?)null;

            items.Add(new HistoryPeriodItem
            {
                Title = weekly ? WeekTitle(start) : MonthTitle(start),
                Subtitle = RelativeName(start, current, weekly),
                DistanceText = km.ToString("0.##"),
                RunsText = runs.Count == 1 ? "1 run" : $"{runs.Count} runs",
                DurationText = FormatTotal(time),
                SpeedText = time.TotalHours > 0 ? $"{km / time.TotalHours:0.#} km/h" : "--",
                CaloriesText = $"{runs.Sum(r => r.Run.Calories):N0} kcal",
                AvgBpmText = bpms.Count > 0 ? $"{Math.Round(bpms.Average()):0} bpm" : "-- bpm",
                ChangeText = ChangeVsPrevious(km, prevKm, weekly),
                BarProgress = maxKm > 0 ? km / maxKm : 0
            });
        }

        Periods = new ObservableCollection<HistoryPeriodItem>(items);
    }

    private static string WeekTitle(DateTime start)
    {
        var end = start.AddDays(6);
        var year = end.Year != DateTime.Now.Year ? $", {end.Year}" : "";
        return start.Month == end.Month
            ? $"{start:MMM d} – {end:%d}{year}"
            : $"{start:MMM d} – {end:MMM d}{year}";
    }

    private static string MonthTitle(DateTime start) => start.ToString("MMMM yyyy");

    private static string RelativeName(DateTime start, DateTime current, bool weekly)
    {
        if (start == current) return weekly ? "This week" : "This month";
        var previous = weekly ? current.AddDays(-7) : current.AddMonths(-1);
        if (start == previous) return weekly ? "Last week" : "Last month";
        return "";
    }

    private static string ChangeVsPrevious(double km, double? prevKm, bool weekly)
    {
        if (prevKm is not double prev) return "";
        var label = weekly ? "vs previous week" : "vs previous month";
        if (prev <= 0) return km > 0 ? $"+{km:0.#} km {label}" : "";
        var change = (km - prev) / prev;
        if (Math.Abs(change) < 0.005) return $"Same as previous {(weekly ? "week" : "month")}";
        return $"{(change > 0 ? "▲" : "▼")} {Math.Abs(change):P0} {label}";
    }

    // "5h 12m" / "48m" — totals can pass 24 hours, which hh:mm:ss can't show
    private static string FormatTotal(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "0m";
        var hours = (int)t.TotalHours;
        return hours > 0 ? $"{hours}h {t.Minutes:00}m" : $"{t.Minutes}m";
    }
}
