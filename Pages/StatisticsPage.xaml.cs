using System.Globalization;
using RunWise.Controls;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.Pages;

public partial class StatisticsPage : ContentPage
{
	private static readonly Color Primary = Color.FromArgb("#4A6CF7");
	private static readonly Color TabTextMuted = Color.FromArgb("#9AA3B5");

	private readonly BarChartDrawable _chart = new() { ValueFormat = "0.#" };
	private List<RunSession> _allRuns = new();

	// "week", "month", "year" or "all"
	private string _range = "week";
	// First day of the period being viewed (Monday, 1st of the month or 1 January)
	private DateTime _periodStart;

	public StatisticsPage()
	{
		InitializeComponent();
		ChartView.Drawable = _chart;
		_periodStart = CurrentPeriodStart(_range);
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();

		try
		{
			_allRuns = await new RunTrackerService().GetAllRunsAsync();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Failed to load runs: {ex}");
			_allRuns = new List<RunSession>();
		}

		Refresh();
	}

	private void OnRangeTapped(object? sender, TappedEventArgs e)
	{
		if (e.Parameter is not string range || range == _range)
			return;

		_range = range;
		_periodStart = CurrentPeriodStart(range);
		Refresh();
	}

	private void OnPrevTapped(object? sender, TappedEventArgs e)
	{
		if (!CanGoBack())
			return;

		_periodStart = Shift(_periodStart, -1);
		Refresh();
	}

	private void OnNextTapped(object? sender, TappedEventArgs e)
	{
		if (!CanGoForward())
			return;

		_periodStart = Shift(_periodStart, 1);
		Refresh();
	}

	private void Refresh()
	{
		UpdateTabs();
		UpdatePeriodNav();

		var runs = RunsInPeriod().ToList();
		UpdateSummary(runs);
		UpdateChart(runs);
		UpdateTiles(runs);
	}

	// ---------- Period helpers ----------

	private static DateTime StartOfWeek(DateTime date)
	{
		var start = date.Date;
		while (start.DayOfWeek != DayOfWeek.Monday) start = start.AddDays(-1);
		return start;
	}

	private static DateTime PeriodStartFor(string range, DateTime date) => range switch
	{
		"week" => StartOfWeek(date),
		"month" => new DateTime(date.Year, date.Month, 1),
		"year" => new DateTime(date.Year, 1, 1),
		_ => DateTime.MinValue
	};

	private static DateTime CurrentPeriodStart(string range) => PeriodStartFor(range, DateTime.Today);

	private DateTime Shift(DateTime start, int by) => _range switch
	{
		"week" => start.AddDays(7 * by),
		"month" => start.AddMonths(by),
		"year" => start.AddYears(by),
		_ => start
	};

	private DateTime PeriodEnd => Shift(_periodStart, 1);

	private bool CanGoForward() => _range != "all" && _periodStart < CurrentPeriodStart(_range);

	// Stop at the period holding the earliest run, so the user never pages through empty history
	private bool CanGoBack()
	{
		if (_range == "all" || _allRuns.Count == 0)
			return false;

		var earliest = PeriodStartFor(_range, _allRuns.Min(r => r.LocalStartTime));
		return _periodStart > earliest;
	}

	private IEnumerable<RunSession> RunsInPeriod()
	{
		if (_range == "all")
			return _allRuns;

		var end = PeriodEnd;
		return _allRuns.Where(r => r.LocalStartTime >= _periodStart && r.LocalStartTime < end);
	}

	// ---------- UI updates ----------

	private void UpdateTabs()
	{
		SetTab(WeekTab, WeekTabLabel, _range == "week");
		SetTab(MonthTab, MonthTabLabel, _range == "month");
		SetTab(YearTab, YearTabLabel, _range == "year");
		SetTab(AllTimeTab, AllTimeTabLabel, _range == "all");
	}

	private static void SetTab(Border tab, Label label, bool active)
	{
		tab.BackgroundColor = active ? Primary : Colors.Transparent;
		label.TextColor = active ? Colors.White : TabTextMuted;
	}

	private void UpdatePeriodNav()
	{
		PeriodNav.IsVisible = _range != "all";
		if (_range == "all")
			return;

		var culture = CultureInfo.CurrentCulture;
		var isCurrent = _periodStart == CurrentPeriodStart(_range);
		var isPrevious = Shift(_periodStart, 1) == CurrentPeriodStart(_range);

		switch (_range)
		{
			case "week":
				var weekEnd = _periodStart.AddDays(6);
				PeriodLabel.Text = _periodStart.Month == weekEnd.Month
					? $"{_periodStart:%d} – {weekEnd.ToString("d MMM yyyy", culture)}"
					: $"{_periodStart.ToString("d MMM", culture)} – {weekEnd.ToString("d MMM yyyy", culture)}";
				PeriodSubLabel.Text = isCurrent ? "This week" : isPrevious ? "Last week" : string.Empty;
				break;
			case "month":
				PeriodLabel.Text = _periodStart.ToString("MMMM yyyy", culture);
				PeriodSubLabel.Text = isCurrent ? "This month" : isPrevious ? "Last month" : string.Empty;
				break;
			case "year":
				PeriodLabel.Text = _periodStart.Year.ToString();
				PeriodSubLabel.Text = isCurrent ? "This year" : isPrevious ? "Last year" : string.Empty;
				break;
		}
		PeriodSubLabel.IsVisible = PeriodSubLabel.Text.Length > 0;

		PrevButton.Opacity = CanGoBack() ? 1 : 0.35;
		NextButton.Opacity = CanGoForward() ? 1 : 0.35;
	}

	private void UpdateSummary(List<RunSession> runs)
	{
		HeroDistance.Text = $"{runs.Sum(r => r.DistanceKm):0.00} km";

		if (runs.Count == 0)
		{
			HeroDetails.Text = "No runs in this period";
			return;
		}

		var seconds = (int)Math.Round(runs.Sum(r => r.Duration.TotalSeconds));
		HeroDetails.Text = $"{runs.Count} {(runs.Count == 1 ? "run" : "runs")} · {SecondsToHMS(seconds)}";
	}

	// Distance per day (week/month), per month (year) or per year (all time)
	private void UpdateChart(List<RunSession> runs)
	{
		double[] values;
		var labels = new List<(int, string)>();

		switch (_range)
		{
			case "week":
				values = new double[7];
				foreach (var r in runs)
					values[(r.LocalStartTime.Date - _periodStart).Days] += r.DistanceKm;
				for (int i = 0; i < 7; i++)
					labels.Add((i, _periodStart.AddDays(i).ToString("ddd", CultureInfo.CurrentCulture)));
				break;

			case "month":
				var days = DateTime.DaysInMonth(_periodStart.Year, _periodStart.Month);
				values = new double[days];
				foreach (var r in runs)
					values[r.LocalStartTime.Day - 1] += r.DistanceKm;
				foreach (var day in new[] { 1, 8, 15, 22, 29 }.Where(d => d <= days))
					labels.Add((day - 1, day.ToString()));
				break;

			case "year":
				values = new double[12];
				foreach (var r in runs)
					values[r.LocalStartTime.Month - 1] += r.DistanceKm;
				for (int i = 0; i < 12; i++)
					labels.Add((i, CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(i + 1)[..1]));
				break;

			default:
				var firstYear = runs.Count > 0 ? runs.Min(r => r.LocalStartTime.Year) : DateTime.Today.Year;
				var years = DateTime.Today.Year - firstYear + 1;
				values = new double[years];
				foreach (var r in runs)
					values[r.LocalStartTime.Year - firstYear] += r.DistanceKm;
				var every = years > 6 ? 2 : 1;
				for (int i = 0; i < years; i += every)
					labels.Add((i, (firstYear + i).ToString()));
				break;
		}

		_chart.Series = new[] { new BarSeries(Primary, values) };
		_chart.AxisLabels = labels;
		ChartView.Invalidate();
		_chartValues = values.ToList();
		_chartLabels = labels;
	}

	// ---------- PDF export ----------

	private List<double> _chartValues = new();
	private List<(int, string)> _chartLabels = new();
	private bool _exporting;

	private async void OnExportTapped(object? sender, TappedEventArgs e)
	{
		if (_exporting) return;
		_exporting = true;
		ExportButton.Opacity = 0.5;
		try
		{
			var report = BuildReport();
			var period = _range == "all" ? "AllTime" : $"{char.ToUpper(_range[0])}{_range[1..]}_{_periodStart:yyyyMMdd}";
			await ReportFileService.ExportAsync(this, $"Export {RangeTitle.ToLowerInvariant()} statistics",
				$"RunWise_Statistics_{period}.pdf", "RunWise Statistics",
				path => AnalyticsPdfReport.WriteStatistics(report, path));
		}
		finally
		{
			_exporting = false;
			ExportButton.Opacity = 1;
		}
	}

	private string RangeTitle => _range switch
	{
		"week" => "Week",
		"month" => "Month",
		"year" => "Year",
		_ => "All time"
	};

	// Snapshot of what's on screen, so the PDF can be drawn off the UI thread
	private StatisticsReport BuildReport()
	{
		var runs = RunsInPeriod().OrderByDescending(r => r.LocalStartTime).ToList();

		string periodText;
		if (_range == "all")
			periodText = _allRuns.Count > 0
				? $"{_allRuns.Min(r => r.LocalStartTime):MMM d, yyyy} – {DateTime.Today:MMM d, yyyy}"
				: "No runs yet";
		else
			periodText = PeriodSubLabel.Text.Length > 0 ? $"{PeriodLabel.Text} ({PeriodSubLabel.Text})" : PeriodLabel.Text;

		return new StatisticsReport
		{
			RangeTitle = RangeTitle,
			PeriodText = periodText,
			GeneratedAt = DateTime.Now,
			TotalDistance = HeroDistance.Text,
			SummaryDetails = HeroDetails.Text,
			ChartTitle = _range switch
			{
				"week" or "month" => "Distance per day (km)",
				"year" => "Distance per month (km)",
				_ => "Distance per year (km)"
			},
			AxisLabels = _chartLabels.ToList(),
			ChartValues = _chartValues.ToList(),
			Tiles = new()
			{
				new("Runs", StatTotalRuns.Text),
				new("Total time", StatTotalHours.Text),
				new("Avg speed", StatAvgPace.Text),
				new("Best speed", StatBestPace.Text),
				new("Avg distance / run", StatAvgKmPerRun.Text),
				new("Avg time / run", StatAvgHoursPerRun.Text),
				new("Longest run", StatLongestRun.Text),
				new("Longest duration", StatLongestDuration.Text),
				new("Calories", StatTotalCalories.Text),
				new("Active days", StatActiveDays.Text),
				new("Total steps", StatTotalSteps.Text),
				new("Avg steps / run", StatAvgStepsPerRun.Text),
			},
			Runs = runs.Select(r => new ReportRow(
				r.LocalStartTime.ToString("ddd, MMM d, yyyy · h:mm tt", CultureInfo.CurrentCulture),
				$"{r.DurationFormatted} · {RunSession.FormatPace(r.DistanceKm, r.Duration)} /km · {r.Calories:N0} kcal",
				$"{r.DistanceKm:0.##} km")).ToList(),
		};
	}

	private void UpdateTiles(List<RunSession> runList)
	{
		var count = runList.Count;
		StatTotalRuns.Text = $"{count}";

		if (count == 0)
		{
			foreach (var label in new[] { StatTotalHours, StatAvgPace, StatBestPace, StatAvgKmPerRun, StatAvgHoursPerRun,
				StatLongestRun, StatLongestDuration, StatTotalCalories, StatActiveDays, StatTotalSteps, StatAvgStepsPerRun })
			{
				label.Text = "-";
			}
			return;
		}

		var totalKm = runList.Sum(r => r.DistanceKm);
		var totalSeconds = runList.Sum(r => r.Duration.TotalSeconds);
		var totalHours = totalSeconds / 3600.0;
		StatTotalHours.Text = SecondsToHMS((int)Math.Round(totalSeconds));

		// Average speed = total distance / total hours (km/h)
		var avgSpeed = totalHours > 0 ? (totalKm / totalHours) : 0;
		StatAvgPace.Text = $"{avgSpeed:0.##} km/h";

		var timedRuns = runList.Where(r => r.Duration.TotalHours > 0).ToList();
		StatBestPace.Text = timedRuns.Count > 0 ? $"{timedRuns.Max(r => r.AveragePaceKmh):0.##} km/h" : "-";

		StatAvgKmPerRun.Text = $"{totalKm / count:0.##} km";
		StatAvgHoursPerRun.Text = SecondsToHMS((int)Math.Round(totalSeconds / count));

		StatLongestRun.Text = $"{runList.Max(r => r.DistanceKm):0.##} km";
		StatLongestDuration.Text = runList.OrderByDescending(r => r.Duration.TotalSeconds).First().DurationFormatted;

		var totalSteps = runList.Sum(r => r.Steps);
		StatTotalCalories.Text = $"{runList.Sum(r => r.Calories):N0} kcal";
		StatActiveDays.Text = $"{runList.Select(r => r.LocalStartTime.Date).Distinct().Count()}";
		StatTotalSteps.Text = $"{totalSteps:N0}";
		StatAvgStepsPerRun.Text = $"{(double)totalSteps / count:N0}";
	}

	private static string SecondsToHMS(int seconds)
	{
		if (seconds == 0)
			return "-";
		var ts = TimeSpan.FromSeconds(seconds);
		return string.Format("{0:D2}:{1:D2}:{2:D2}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
	}
}
