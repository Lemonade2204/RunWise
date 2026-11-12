using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.ViewModels
{
    public enum HeartRateRange
    {
        Day,
        Week,
        Month
    }

    // One bar of the chart: the lowest, highest and average bpm seen in that hour / day
    public record HeartRateBar(int Min, int Max, double Avg);

    public class HeartRateRow
    {
        public HeartRateRow(HeartRateReading reading, HeartRateRange range)
        {
            BpmText = $"{reading.Bpm} bpm";
            TimeText = range == HeartRateRange.Day
                ? reading.Time.ToString("h:mm tt")
                : reading.Time.ToString("MMM d, h:mm tt");
        }

        public string BpmText { get; }
        public string TimeText { get; }
    }

    public class HeartRateRunRow
    {
        public HeartRateRunRow(RunSession run, DateTime start, int? averageBpm)
        {
            RunId = run.Id;
            if (start.Date == DateTime.Today) TitleText = $"Today, {start:h:mm tt}";
            else if (start.Date == DateTime.Today.AddDays(-1)) TitleText = $"Yesterday, {start:h:mm tt}";
            else TitleText = start.ToString("ddd, MMM d, h:mm tt");

            var duration = run.Duration.TotalHours >= 1
                ? run.Duration.ToString(@"h\:mm\:ss")
                : run.Duration.ToString(@"mm\:ss");
            DetailText = $"{run.DistanceKm:0.0} km · {duration}";
            AvgBpmText = averageBpm?.ToString() ?? "--";
        }

        public string RunId { get; }
        public string TitleText { get; }
        public string DetailText { get; }
        public string AvgBpmText { get; }
    }

    public class HeartRateViewModel : INotifyPropertyChanged
    {
        private static readonly Color ActiveTabBackground = Color.FromArgb("#E5484D");
        private static readonly Color ActiveTabText = Colors.White;
        private static readonly Color InactiveTabText = Color.FromArgb("#9AA3B5");

        private const int MaxRecentReadings = 20;
        private const int MaxRecentRuns = 3;

        private readonly HeartRateService _service = new HeartRateService();
        private readonly RunTrackerService _runTracker =
            IPlatformApplication.Current?.Services.GetService<RunTrackerService>() ?? new RunTrackerService();
        private bool _isLoadingRuns;
        private bool _isLinking;
        private bool _hasRuns;
        private HeartRateRange _range = HeartRateRange.Day;
        private DateTime _selectedDate = DateTime.Today;
        private bool _isBusy;
        private bool _isRefreshing;
        private bool _reloadPending;
        private bool _needsConnection;
        private string _statusMessage = "";
        private string _connectButtonText = "Connect Health Connect";
        private bool _hasData;
        private string _latestBpm = "--";
        private string _latestTimeText = "";
        private string _restingText = "--";
        private string _averageText = "--";
        private string _rangeText = "--";

        public HeartRateViewModel()
        {
            SelectRangeCommand = new Command<string>(async r =>
            {
                if (Enum.TryParse<HeartRateRange>(r, out var range) && range != _range)
                {
                    _range = range;
                    OnRangeChanged();
                    await LoadAsync();
                }
            });
            PrevCommand = new Command(async () => { Shift(-1); await LoadAsync(); });
            NextCommand = new Command(async () => { Shift(1); await LoadAsync(); }, () => CanGoNext);
            ConnectCommand = new Command(async () => await ConnectAsync());
            RefreshCommand = new Command(async () =>
            {
                await LoadAsync();
                await LoadRunsAsync();
                IsRefreshing = false;
            });
            SeeAllRunsCommand = new Command(async () => await Shell.Current.GoToAsync("//history"));
            LinkRunsCommand = new Command(async () => await LinkRunsAsync(), () => !IsLinking);
            OpenRunCommand = new Command<HeartRateRunRow>(async row =>
            {
                if (row != null) await Shell.Current.GoToAsync($"rundetails?runId={Uri.EscapeDataString(row.RunId)}");
            });
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ICommand SelectRangeCommand { get; }
        public ICommand PrevCommand { get; }
        public Command NextCommand { get; }
        public ICommand ConnectCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand SeeAllRunsCommand { get; }
        public ICommand OpenRunCommand { get; }
        public Command LinkRunsCommand { get; }

        public bool IsLinking
        {
            get => _isLinking;
            private set
            {
                if (!Set(ref _isLinking, value)) return;
                OnPropertyChanged(nameof(LinkButtonText));
                LinkRunsCommand.ChangeCanExecute();
            }
        }
        public string LinkButtonText => _isLinking ? "Connecting…" : "Connect heart rate to run";

        // Bound two-way to the RefreshView's pull-to-refresh spinner
        public bool IsRefreshing { get => _isRefreshing; set => Set(ref _isRefreshing, value); }

        public ObservableCollection<HeartRateRow> RecentReadings { get; } = new ObservableCollection<HeartRateRow>();
        public ObservableCollection<HeartRateRunRow> RecentRuns { get; } = new ObservableCollection<HeartRateRunRow>();

        public bool HasRuns
        {
            get => _hasRuns;
            private set { if (Set(ref _hasRuns, value)) OnPropertyChanged(nameof(NoRuns)); }
        }
        public bool NoRuns => !_hasRuns;

        // Chart data, read by HeartRateChartDrawable
        public List<HeartRateBar?> Bars { get; private set; } = new List<HeartRateBar?>();
        public (int Index, string Text)[] AxisLabels { get; private set; } = Array.Empty<(int, string)>();

        public HeartRateRange Range => _range;

        public Color DayTabBackground => _range == HeartRateRange.Day ? ActiveTabBackground : Colors.Transparent;
        public Color WeekTabBackground => _range == HeartRateRange.Week ? ActiveTabBackground : Colors.Transparent;
        public Color MonthTabBackground => _range == HeartRateRange.Month ? ActiveTabBackground : Colors.Transparent;
        public Color DayTabText => _range == HeartRateRange.Day ? ActiveTabText : InactiveTabText;
        public Color WeekTabText => _range == HeartRateRange.Week ? ActiveTabText : InactiveTabText;
        public Color MonthTabText => _range == HeartRateRange.Month ? ActiveTabText : InactiveTabText;

        public string PeriodText
        {
            get
            {
                var (start, end) = GetPeriod();
                switch (_range)
                {
                    case HeartRateRange.Week:
                        var last = end.AddDays(-1);
                        return start.Month == last.Month
                            ? $"{start:MMM d} – {last:%d}"
                            : $"{start:MMM d} – {last:MMM d}";
                    case HeartRateRange.Month:
                        return start.ToString("MMMM yyyy");
                    default:
                        if (_selectedDate == DateTime.Today) return $"Today, {_selectedDate:MMM d}";
                        if (_selectedDate == DateTime.Today.AddDays(-1)) return $"Yesterday, {_selectedDate:MMM d}";
                        return _selectedDate.ToString("ddd, MMM d");
                }
            }
        }

        public bool CanGoNext => GetPeriod().End <= DateTime.Today;

        public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
        public bool NeedsConnection
        {
            get => _needsConnection;
            private set { if (Set(ref _needsConnection, value)) OnPropertyChanged(nameof(IsConnected)); }
        }
        public bool IsConnected => !_needsConnection;
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
        public string ConnectButtonText { get => _connectButtonText; private set => Set(ref _connectButtonText, value); }
        public bool HasData
        {
            get => _hasData;
            private set { if (Set(ref _hasData, value)) OnPropertyChanged(nameof(IsEmpty)); }
        }
        public bool IsEmpty => !_hasData;
        public string LatestBpm { get => _latestBpm; private set => Set(ref _latestBpm, value); }
        public string LatestTimeText { get => _latestTimeText; private set => Set(ref _latestTimeText, value); }
        public string RestingText { get => _restingText; private set => Set(ref _restingText, value); }
        public string AverageText { get => _averageText; private set => Set(ref _averageText, value); }
        public string RangeText { get => _rangeText; private set => Set(ref _rangeText, value); }

        public async Task LoadAsync()
        {
            // A tap during a load (e.g. switching Day -> Week) reloads once the current load ends
            if (IsBusy) { _reloadPending = true; return; }
            IsBusy = true;
            try
            {
                _reloadPending = false;
                if (!await CheckConnectionAsync())
                {
                    ShowReadings(new List<HeartRateReading>(), new List<HeartRateReading>());
                    return;
                }

                var (start, end) = GetPeriod();
                var readings = await _service.ReadHeartRateAsync(start, end);
                var resting = await _service.ReadRestingHeartRateAsync(start, end);
                ShowReadings(readings, resting);
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't read heart rate: " + ex.Message;
            }
            finally
            {
                IsBusy = false;
            }
            if (_reloadPending) await LoadAsync();
        }

        // Latest runs with the average heart rate Health Connect recorded while each was running
        public async Task LoadRunsAsync()
        {
            if (_isLoadingRuns) return;
            _isLoadingRuns = true;
            try
            {
                var runs = (await _runTracker.GetAllRunsAsync())
                    .OrderByDescending(r => r.LocalStartTime)
                    .Take(MaxRecentRuns)
                    .ToList();

                bool canReadHeartRate = await _service.CanReadAsync();

                var rows = new List<HeartRateRunRow>();
                foreach (var run in runs)
                {
                    int? avg = run.AvgHeartRate;
                    if (canReadHeartRate)
                    {
                        try { avg = HeartRateService.AverageBpm(await _service.ReadRunHeartRateAsync(run)) ?? avg; }
                        catch { }
                    }
                    rows.Add(new HeartRateRunRow(run, run.LocalStartTime, avg));
                }

                RecentRuns.Clear();
                foreach (var row in rows) RecentRuns.Add(row);
                HasRuns = RecentRuns.Count > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Load runs error: {ex.Message}");
            }
            finally
            {
                _isLoadingRuns = false;
            }
        }

        // Matches the Health Connect readings to each run in the shown period by time,
        // and saves the run's avg / max / min bpm to the database
        private async Task LinkRunsAsync()
        {
            if (IsLinking) return;
            if (!await _service.CanReadAsync())
            {
                await ConnectAsync();
                return;
            }

            IsLinking = true;
            string title, message;
            try
            {
                var (start, end) = GetPeriod();
                var runs = (await _runTracker.GetAllRunsAsync() ?? new List<RunSession>())
                    .Where(r => r.LocalStartTime >= start && r.LocalStartTime < end)
                    .ToList();

                int linked = 0, failed = 0;
                foreach (var run in runs)
                {
                    var readings = await _service.ReadRunHeartRateAsync(run);
                    if (readings.Count == 0) continue;
                    // Already saved with the same values counts as linked too
                    if (HeartRateService.ApplyStats(run, readings) && !await _runTracker.SaveHeartRateAsync(run))
                        failed++;
                    else
                        linked++;
                }

                var period = _range == HeartRateRange.Day ? "this day" : $"this {_range.ToString().ToLowerInvariant()}";
                if (runs.Count == 0)
                    (title, message) = ("No runs", $"There are no runs {period} to connect heart rate to.");
                else if (failed > 0)
                    (title, message) = ("Couldn't save", $"Heart rate was found for {linked + failed} run(s), but {failed} couldn't be saved. Check your connection and try again.");
                else if (linked == 0)
                    (title, message) = ("No heart rate", "Health Connect has no heart rate readings during your runs yet. If your watch hasn't synced, try again later.");
                else
                    (title, message) = ("Heart rate connected", $"Saved heart rate for {linked} of {runs.Count} run(s) {period}.");
            }
            catch (Exception ex)
            {
                (title, message) = ("Couldn't connect heart rate", ex.Message);
            }
            finally
            {
                IsLinking = false;
            }

            await LoadRunsAsync();
            await Shell.Current.DisplayAlert(title, message, "OK");
        }

        private async Task ConnectAsync()
        {
            var status = _service.GetStatus();
            if (status == HealthConnectStatus.NotInstalled || status == HealthConnectStatus.UpdateRequired)
            {
                await _service.OpenHealthConnectStoreAsync();
                return;
            }
            if (status == HealthConnectStatus.NotSupported) return;

            bool granted;
            try
            {
                granted = await _service.RequestPermissionsAsync();
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't request permission: " + ex.Message;
                return;
            }

            if (granted) { await LoadAsync(); await LoadRunsAsync(); }
            else StatusMessage = "Heart rate permission was not granted. Tap Connect to try again, or allow it in the Health Connect app.";
        }

        // Returns true when Health Connect is installed and heart rate access is granted
        private async Task<bool> CheckConnectionAsync()
        {
            switch (_service.GetStatus())
            {
                case HealthConnectStatus.NotSupported:
                    NeedsConnection = true;
                    StatusMessage = "Heart rate from Health Connect is only available on Android.";
                    ConnectButtonText = "";
                    return false;
                case HealthConnectStatus.NotInstalled:
                    NeedsConnection = true;
                    StatusMessage = "Install Health Connect to see heart rate from your watch or fitness apps.";
                    ConnectButtonText = "Install Health Connect";
                    return false;
                case HealthConnectStatus.UpdateRequired:
                    NeedsConnection = true;
                    StatusMessage = "Health Connect needs an update before RunWise can read your heart rate.";
                    ConnectButtonText = "Update Health Connect";
                    return false;
            }

            if (!await _service.HasPermissionsAsync())
            {
                NeedsConnection = true;
                StatusMessage = "Allow RunWise to read your heart rate from Health Connect.";
                ConnectButtonText = "Connect Health Connect";
                return false;
            }

            NeedsConnection = false;
            StatusMessage = "";
            return true;
        }

        private void ShowReadings(List<HeartRateReading> readings, List<HeartRateReading> resting)
        {
            HasData = readings.Count > 0;

            var latest = readings.LastOrDefault();
            LatestBpm = latest != null ? latest.Bpm.ToString() : "--";
            LatestTimeText = latest != null
                ? (_range == HeartRateRange.Day
                    ? $"Latest reading at {latest.Time:h:mm tt}"
                    : $"Latest reading {latest.Time:MMM d, h:mm tt}")
                : (NeedsConnection ? "" : "No readings for this period");

            AverageText = readings.Count > 0 ? Math.Round(readings.Average(r => r.Bpm)).ToString("0") : "--";
            RangeText = readings.Count > 0 ? $"{readings.Min(r => r.Bpm)}–{readings.Max(r => r.Bpm)}" : "--";
            RestingText = resting.Count > 0
                ? Math.Round(resting.Average(r => r.Bpm)).ToString("0")
                : EstimateResting(readings);

            RecentReadings.Clear();
            foreach (var r in Enumerable.Reverse(readings).Take(MaxRecentReadings))
                RecentReadings.Add(new HeartRateRow(r, _range));

            BuildChart(readings);
        }

        // Without a resting heart rate record, use the average of the lowest 10% of readings
        private static string EstimateResting(List<HeartRateReading> readings)
        {
            if (readings.Count == 0) return "--";
            var lowest = readings.Select(r => r.Bpm).OrderBy(b => b).Take(Math.Max(1, readings.Count / 10));
            return Math.Round(lowest.Average()).ToString("0");
        }

        private void BuildChart(List<HeartRateReading> readings)
        {
            var (start, end) = GetPeriod();
            int buckets;
            Func<HeartRateReading, int> bucketOf;

            if (_range == HeartRateRange.Day)
            {
                buckets = 24;
                bucketOf = r => r.Time.Hour;
                AxisLabels = new[] { (0, "12 AM"), (6, "6 AM"), (12, "12 PM"), (18, "6 PM") };
            }
            else
            {
                buckets = (end - start).Days;
                bucketOf = r => (r.Time.Date - start).Days;
                AxisLabels = _range == HeartRateRange.Week
                    ? Enumerable.Range(0, 7).Select(i => (i, start.AddDays(i).ToString("ddd")[..1])).ToArray()
                    : new[] { 1, 8, 15, 22, 29 }.Where(d => d <= buckets).Select(d => (d - 1, d.ToString())).ToArray();
            }

            var bars = new List<HeartRateBar?>(new HeartRateBar?[buckets]);
            foreach (var group in readings.GroupBy(bucketOf))
            {
                if (group.Key < 0 || group.Key >= buckets) continue;
                bars[group.Key] = new HeartRateBar(group.Min(r => r.Bpm), group.Max(r => r.Bpm), group.Average(r => r.Bpm));
            }
            Bars = bars;
            OnPropertyChanged(nameof(Bars));
        }

        private (DateTime Start, DateTime End) GetPeriod()
        {
            switch (_range)
            {
                case HeartRateRange.Week:
                    // Week ending on the selected day, like the Fit app's rolling week
                    var weekStart = _selectedDate.AddDays(-6);
                    return (weekStart, _selectedDate.AddDays(1));
                case HeartRateRange.Month:
                    var monthStart = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
                    return (monthStart, monthStart.AddMonths(1));
                default:
                    return (_selectedDate, _selectedDate.AddDays(1));
            }
        }

        private void Shift(int direction)
        {
            var next = _range switch
            {
                HeartRateRange.Week => _selectedDate.AddDays(7 * direction),
                HeartRateRange.Month => _selectedDate.AddMonths(direction),
                _ => _selectedDate.AddDays(direction)
            };
            _selectedDate = next > DateTime.Today ? DateTime.Today : next;
            OnPeriodChanged();
        }

        private void OnRangeChanged()
        {
            _selectedDate = DateTime.Today;
            OnPropertyChanged(nameof(DayTabBackground));
            OnPropertyChanged(nameof(WeekTabBackground));
            OnPropertyChanged(nameof(MonthTabBackground));
            OnPropertyChanged(nameof(DayTabText));
            OnPropertyChanged(nameof(WeekTabText));
            OnPropertyChanged(nameof(MonthTabText));
            OnPeriodChanged();
        }

        private void OnPeriodChanged()
        {
            OnPropertyChanged(nameof(PeriodText));
            OnPropertyChanged(nameof(CanGoNext));
            NextCommand.ChangeCanExecute();
        }

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
