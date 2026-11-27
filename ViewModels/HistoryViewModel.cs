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

    // Imported from a smartwatch through Health Connect (vs tracked in RunWise)
    public bool IsFromWatch => WatchRunImport.IsWatchRun(Run.Id);
    // A walk / hike from the watch rather than a run
    public bool IsWalk => Run.IsWalk;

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

// Which runs History shows: all, only ones tracked in RunWise, or only ones imported from a watch
public enum HistorySource { All, RunWise, Watch }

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
    private const string SourcePreferenceKey = "history_source";

    private readonly RunTrackerService _runTrackerService;
    private readonly HeartRateService _heartRate = new HeartRateService();
    private bool _bulkLoading;
    // Every loaded run; RunHistory holds the ones the source filter lets through
    private List<HistoryRunItem> _allItems = new();

    public HistoryViewModel()
    {
        _runTrackerService =
            IPlatformApplication.Current?.Services.GetService<RunTrackerService>()
            ?? new RunTrackerService();
        // update summary whenever collection changes
        RunHistory.CollectionChanged += (s, e) => { if (!_bulkLoading) UpdateSummary(); };

        // Watch runs imported automatically (app reopened, background job): show them right away
        WatchRunImporter.Imported += _ => MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await LoadRunsAsync();
                RefreshPendingMaps();
            }
            catch (Exception ex) { Console.WriteLine($"History refresh after import failed: {ex.Message}"); }
        });

        // Runs saved offline just reached the server: reload so History shows the server's copy
        OfflineSync.Synced += _ => MainThread.BeginInvokeOnMainThread(async () =>
        {
            try { await LoadRunsAsync(); }
            catch (Exception ex) { Console.WriteLine($"History refresh after sync failed: {ex.Message}"); }
        });

        // Maps that arrived on their own (Health Connect started sharing routes)
        WatchRunImporter.MapsAdded += _ => MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await LoadRunsAsync();
                RefreshPendingMaps();
            }
            catch (Exception ex) { Console.WriteLine($"History refresh after maps failed: {ex.Message}"); }
        });

        try
        {
            if (Enum.TryParse(Preferences.Get(ViewPreferenceKey, nameof(HistoryView.Runs)), out HistoryView saved))
                SelectedView = saved;
            if (Enum.TryParse(Preferences.Get(SourcePreferenceKey, nameof(HistorySource.All)), out HistorySource source))
                SelectedSource = source;
        }
        catch { }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSource), nameof(IsRunWiseSource), nameof(IsWatchSource), nameof(EmptyTitle), nameof(EmptyHint))]
    HistorySource selectedSource = HistorySource.All;

    public bool IsAllSource => SelectedSource == HistorySource.All;
    public bool IsRunWiseSource => SelectedSource == HistorySource.RunWise;
    public bool IsWatchSource => SelectedSource == HistorySource.Watch;

    public string EmptyTitle => SelectedSource switch
    {
        HistorySource.Watch => "No watch runs yet",
        HistorySource.RunWise => "No RunWise runs yet",
        _ => "No runs yet!"
    };

    public string EmptyHint => SelectedSource == HistorySource.Watch
        ? "Tap \"Import from watch\" to bring in runs from your smartwatch"
        : "Tap the play button to start your first run";

    partial void OnSelectedSourceChanged(HistorySource value)
    {
        try { Preferences.Set(SourcePreferenceKey, value.ToString()); } catch { }
        FillRunHistory();
        UpdateSummary();
    }

    [RelayCommand]
    void ShowSource(HistorySource source) => SelectedSource = source;

    private bool Matches(HistoryRunItem item) => SelectedSource switch
    {
        HistorySource.Watch => item.IsFromWatch,
        HistorySource.RunWise => !item.IsFromWatch,
        _ => true
    };

    private void FillRunHistory()
    {
        _bulkLoading = true;
        try
        {
            RunHistory.Clear();
            foreach (var item in _allItems.Where(Matches))
                RunHistory.Add(item);
        }
        finally { _bulkLoading = false; }
    }

    [ObservableProperty]
    ObservableCollection<HistoryRunItem> runHistory = new();

    [ObservableProperty]
    ObservableCollection<HistoryPeriodItem> periods = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunsView), nameof(IsWeeklyView), nameof(IsMonthlyView), nameof(IsPeriodView), nameof(ShowPendingMaps))]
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
        await LoadRunsAsync();
        // Runs the watch recorded since last time (only once Health Connect access was given)
        if (await WatchRunImporter.AutoImportAsync() > 0)
            await LoadRunsAsync();
        RefreshPendingMaps();
        await LoadHeartRatesAsync();
        await OfferAutomaticMapsOnceAsync();
    }

    private const string AutoMapsOfferedKey = "watch_route_auto_offered";
    private const string MapIcon = "M9 4 L3 6.5 V20 L9 17.5 L15 20 L21 17.5 V4 L15 6.5 Z M9 4 V17.5 M15 6.5 V20";

    // The first time watch runs are waiting for their maps, offer the automatic way on its own
    // (asked once; the "Add maps" banner stays for later)
    private async Task OfferAutomaticMapsOnceAsync()
    {
        try
        {
            if (!HasPendingMaps || Preferences.Get(AutoMapsOfferedKey, false)) return;
            if (await _heartRate.HasRouteAccessAsync()) return;
            var page = Shell.Current?.CurrentPage;
            if (page == null) return;
            Preferences.Set(AutoMapsOfferedKey, true);
            await AskForAutomaticMapsAsync(page, "One by one later");
        }
        catch (Exception ex) { Console.WriteLine($"Automatic maps offer failed: {ex.Message}"); }
    }

    // "Exercise routes: Always allow" in Health Connect: every route is shared, and the next import
    // adds all the maps (and future ones) by itself, with a notification. False when declined.
    private async Task<bool> AskForAutomaticMapsAsync(Page page, string declineText)
    {
        if (!await RunWise.Controls.AppSheet.ConfirmAsync(page, "Add maps automatically?",
                "In Health Connect, open \"Exercise routes\" and choose \"Always allow\". RunWise then adds the maps of your watch runs and walks by itself, these ones and every future one, and lets you know when a run gets its map.",
                "Open Health Connect", declineText, icon: MapIcon))
            return false;

        // back in RunWise, the import runs straight away and picks up the routes
        WatchRunImporter.ImportSoon();
        if (!await _heartRate.OpenHealthPermissionsAsync())
            await RunWise.Controls.AppSheet.AlertAsync(page, "Couldn't open Health Connect",
                "Open the Health Connect app, go to App permissions → RunWise → Exercise routes and choose \"Always allow\".");
        return true;
    }

    [ObservableProperty]
    bool isImporting;

    // Watch runs whose map Health Connect will share once the runner allows it (route by route)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPendingMaps))]
    bool hasPendingMaps;

    // The "Add maps" banner: only on the Runs view
    public bool ShowPendingMaps => HasPendingMaps && IsRunsView;
    [ObservableProperty] string pendingMapsText = "";

    private void RefreshPendingMaps()
    {
        var count = WatchRunImporter.PendingRouteCount;
        HasPendingMaps = count > 0;
        PendingMapsText = count == 1 ? "1 watch run can get its map" : $"{count} watch runs can get their maps";
    }

    [RelayCommand]
    async Task AddMaps()
    {
        var page = Shell.Current?.CurrentPage;
        var count = WatchRunImporter.PendingRouteCount;
        if (page == null || count == 0) return;

        // The automatic way first
        if (!await _heartRate.HasRouteAccessAsync() && await AskForAutomaticMapsAsync(page, "One by one instead"))
            return;

        if (!await RunWise.Controls.AppSheet.ConfirmAsync(page, "Add maps to your watch runs?",
                $"Health Connect will ask you to allow each route{(count == 1 ? "" : $", one at a time ({count} runs)")}. Routes you don't allow stay private.",
                "Continue", "Not now", icon: MapIcon))
            return;

        var added = await WatchRunImporter.AddPendingMapsAsync();
        RefreshPendingMaps();
        if (added > 0)
        {
            await LoadRunsAsync();
            await RunWise.Controls.AppSheet.AlertAsync(page, added == 1 ? "Map added" : $"{added} maps added",
                "Open the run to see where you went.");
        }
    }

    [RelayCommand]
    async Task ImportFromWatch()
    {
        if (IsImporting) return;
        IsImporting = true;
        try
        {
            var result = await WatchRunImporter.ImportAsync();
            // later imports happen in the background and are announced with a notification
            if (result.Outcome is WatchRunImporter.Outcome.Imported or WatchRunImporter.Outcome.NothingNew)
                await NotificationService.RequestPermissionOnceAsync();
            var page = Shell.Current?.CurrentPage;
            if (page == null) return;
            const string watchIcon = "M9 3 H15 L15.5 6.5 M9 3 L8.5 6.5 M8.5 17.5 L9 21 H15 L15.5 17.5 M8 6.5 H16 A2 2 0 0 1 18 8.5 V15.5 A2 2 0 0 1 16 17.5 H8 A2 2 0 0 1 6 15.5 V8.5 A2 2 0 0 1 8 6.5 Z M12 9.5 V12 L13.5 13.2";

            switch (result.Outcome)
            {
                case WatchRunImporter.Outcome.Imported:
                    await LoadRunsAsync();
                    await LoadHeartRatesAsync();
                    await RunWise.Controls.AppSheet.AlertAsync(page,
                        result.Count == 1 ? "1 run imported" : $"{result.Count} runs imported",
                        $"Added from {result.Source}. You'll find {(result.Count == 1 ? "it" : "them")} in your history with a Watch badge.");
                    break;
                case WatchRunImporter.Outcome.NothingNew:
                    await RunWise.Controls.AppSheet.AlertAsync(page, "You're all caught up",
                        "There are no new runs from your watch. If you just finished one, give your watch's app a moment to sync it to Health Connect.",
                        ok: "Got it");
                    break;
                case WatchRunImporter.Outcome.NeedsPermission:
                    await RunWise.Controls.AppSheet.AlertAsync(page, "Access needed",
                        "Allow RunWise to read exercise data in Health Connect to bring in your watch runs.", error: true);
                    break;
                case WatchRunImporter.Outcome.HealthConnectMissing:
                    if (await RunWise.Controls.AppSheet.ConfirmAsync(page, "Health Connect needed",
                            "Watch runs come in through Health Connect. Install or update it from the Play Store?",
                            "Open Play Store", "Not now", icon: watchIcon))
                        await _heartRate.OpenHealthConnectStoreAsync();
                    break;
                case WatchRunImporter.Outcome.NotSupported:
                    await RunWise.Controls.AppSheet.AlertAsync(page, "Not available",
                        "Importing watch runs needs an Android phone with Health Connect.", error: true);
                    break;
                default:
                    await RunWise.Controls.AppSheet.AlertAsync(page, "Import failed",
                        "Couldn't read your workouts from Health Connect. Try again in a moment.", error: true);
                    break;
            }
        }
        finally
        {
            IsImporting = false;
        }

        // Routes this phone only shares one by one: offer them straight after the import
        RefreshPendingMaps();
        if (HasPendingMaps) await AddMaps();
    }

    private async Task LoadRunsAsync()
    {
        IsLoading = true;
        try
        {
            var records = await _runTrackerService.GetAllRunsAsync();
            _allItems = records.OrderByDescending(r => r.LocalStartTime).Select(r => new HistoryRunItem(r)).ToList();
            FillRunHistory();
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
    }

    // Cards show first; the bpm badges fill in as Health Connect answers
    private async Task LoadHeartRatesAsync()
    {
        try
        {
            if (!await _heartRate.CanReadAsync()) return;
            foreach (var item in _allItems.ToList())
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
        _allItems.Remove(item);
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
