using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.ViewModels;

// One runner's km tile on the day map: tap to show / hide their routes
public partial class DayRunnerTile : ObservableObject
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public Color Color { get; init; } = Colors.Gray;
    public Color SoftColor { get; init; } = Colors.LightGray;
    [ObservableProperty] string kmText = "0 km";
    [ObservableProperty] string runsText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileOpacity))]
    bool isVisible = true;

    public double TileOpacity => IsVisible ? 1 : 0.45;
}

// A dot in the row under the day arrows: tap to jump to that day
public partial class SummaryDayDot : ObservableObject
{
    public int Index { get; init; }
    public Color Fill { get; init; } = Colors.Gray;
    [ObservableProperty] bool isCurrent;
}

// A filter chip on the comparison card ("All days", "Day 1", ... / "All runs", "Run 1", ...)
public partial class StatFilterChip : ObservableObject
{
    public string Label { get; init; } = "";
    public int Index { get; init; }          // -1 = all
    [ObservableProperty] bool isSelected;
}

// One value in a comparison row; the best ones get the runner's colour
public sealed class StatCell
{
    public string Text { get; init; } = "";
    public bool IsBest { get; init; }
    public Color Color { get; init; } = Colors.Gray;
    public Color SoftColor { get; init; } = Colors.Transparent;
    public Color TextColor => IsBest ? Color : Color.FromArgb("#1B2237");
    public Color Background => IsBest ? SoftColor : Colors.Transparent;
    public FontAttributes Weight => IsBest ? FontAttributes.Bold : FontAttributes.None;
}

public sealed class SummaryStatItem
{
    public string Label { get; init; } = "";
    public List<StatCell> Cells { get; init; } = new();
    // every other row is lightly shaded so long tables are easy to follow
    public Color RowBackground { get; init; } = Colors.Transparent;
}

// A runner in the final standings and the table header
public sealed class SummaryRunnerItem
{
    public string Name { get; init; } = "";
    public string ShortName { get; init; } = "";
    public string Initial { get; init; } = "";
    public Color Color { get; init; } = Colors.Gray;
    public Color SoftColor { get; init; } = Colors.LightGray;
    public string PlaceText { get; init; } = "";
    // 🥇🥈🥉 for the podium, otherwise empty (the place text shows instead)
    public string Medal { get; init; } = "";
    public bool HasMedal => Medal.Length > 0;
    public string KmText { get; init; } = "";
    public string Detail { get; init; } = "";
    public double Bar { get; init; }
    public bool IsMe { get; init; }
    public bool IsWinner { get; init; }
}

[QueryProperty(nameof(ChallengeId), "id")]
public partial class ChallengeSummaryViewModel : ObservableObject
{
    private readonly SupabaseDatabaseService? _db = IPlatformApplication.Current?.Services.GetService<SupabaseDatabaseService>();
    private bool _loaded;

    private List<ChallengeRunner> _runners = new();
    private List<ChallengeRun> _runs = new();
    private List<ChallengeDay> _days = new();
    private List<ChallengeStanding> _standings = new();
    private Challenge? _challenge;

    // ---------- Printable PDF ----------
    [ObservableProperty] bool isExporting;

    public string ReportFileName => $"RunWise-challenge-{_challenge?.StartsAt?.LocalDateTime:yyyy-MM-dd}.pdf";

    // Everything for the PDF. Downloads the route maps, so it runs off the UI thread.
    public async Task<ChallengeReport> BuildReportAsync()
    {
        var colors = ChallengeScore.Colors(_standings);
        var ids = _runners.Select(r => r.UserId).ToList();
        var anyKm = _standings.Any(s => s.DistanceKm > 0);

        var standings = ChallengeScore.Rank(_standings).Select(p =>
        {
            var s = p.Runner;
            return new ChallengeReport.Standing(
                ChallengeScore.Ordinal(p.Place),
                s.IsMe ? "You" : s.DisplayName,
                s.RunCount == 0 ? "No runs"
                    : $"{s.RunCount} run{(s.RunCount == 1 ? "" : "s")} · {ChallengeSummaryBuilder.Duration(s.DurationSeconds)}",
                $"{ChallengeScore.Km(s.DistanceKm)} km",
                ChallengeScore.Bar(s, _standings),
                colors[s.UserId],
                s.IsMe,
                anyKm && p.Place == 1 && s.DistanceKm > 0);
        }).ToList();

        var days = _days.Select(d =>
        {
            var winner = _runners.FirstOrDefault(r => r.UserId == d.WinnerId(ids));
            return new ChallengeReport.DayLine(
                $"Day {d.Number}",
                d.Start.LocalDateTime.ToString("ddd d MMM"),
                _runners.Select(r => d.RunsOf(r.UserId).Count == 0 ? "–" : $"{ChallengeScore.Km(d.KmOf(r.UserId))} km").ToList(),
                !d.HasRuns ? "Rest day" : winner == null ? "Level" : winner.Name,
                winner?.Color ?? "#7A8399");
        }).ToList();

        var notSharing = _runners.Where(r => !r.SharesRoutes).Select(r => r.Name).ToList();
        var maps = await ChallengeReport.BuildMapsAsync(_runners, _days);
        var mapsNote = notSharing.Count == 0 ? ""
            : notSharing.Count == _runners.Count ? "Nobody shared their routes in this challenge, so there are no maps."
            : $"Routes not shared: {string.Join(", ", notSharing)}.";
        if (maps.Count == 0 && mapsNote.Length == 0 && _runs.Any(r => r.Route != null))
            mapsNote = "The maps couldn't be downloaded (no internet connection), so they aren't included.";

        return new ChallengeReport
        {
            Headline = Headline,
            DateText = DatesText,
            DetailText = DetailText,
            GeneratedAt = DateTime.Now,
            Totals = new List<ReportStat>
            {
                new("Km together", $"{TotalKmText} km"),
                new("Runs", TotalRunsText),
                new("Days", DaysPlayedText),
                new("Runners", _runners.Count.ToString()),
            },
            Standings = standings,
            Runners = _runners.Select(r => (r.Name, r.Color)).ToList(),
            Compare = ChallengeSummaryBuilder.Compare(_runners, _runs, _days),
            Days = days,
            Maps = maps,
            MapsNote = mapsNote,
        };
    }

    public string ChallengeId { get; set; } = "";

    [ObservableProperty] bool isLoading;
    [ObservableProperty] bool hasData;
    [ObservableProperty] bool hasError;
    [ObservableProperty] string errorText = "";

    [ObservableProperty] string headline = "";
    [ObservableProperty] string datesText = "";
    [ObservableProperty] string detailText = "";

    // the strip under the headline: everyone together
    [ObservableProperty] string totalKmText = "0";
    [ObservableProperty] string totalRunsText = "0";
    [ObservableProperty] string daysPlayedText = "0";
    [ObservableProperty] string dayCounterText = "";

    // final ranking (also the column headers of the comparison table, in table order)
    public ObservableCollection<SummaryRunnerItem> Ranking { get; } = new();
    public ObservableCollection<SummaryRunnerItem> Columns { get; } = new();

    public ObservableCollection<SummaryStatItem> Stats { get; } = new();
    public ObservableCollection<SummaryDayDot> DayDots { get; } = new();
    public ObservableCollection<DayRunnerTile> DayTiles { get; } = new();

    // ---------- Comparison filters: whole challenge / one day / one run of that day ----------
    public ObservableCollection<StatFilterChip> StatDayChips { get; } = new();
    public ObservableCollection<StatFilterChip> StatRunChips { get; } = new();
    [ObservableProperty] bool hasRunChips;
    [ObservableProperty] string statsScope = "Whole challenge";
    private int _statDay = -1;
    private int _statRun = -1;

    [RelayCommand]
    void SelectStatDay(StatFilterChip chip)
    {
        if (chip == null) return;
        _statDay = chip.Index;
        _statRun = -1;
        BuildRunChips();
        RebuildStats();
    }

    [RelayCommand]
    void SelectStatRun(StatFilterChip chip)
    {
        if (chip == null) return;
        _statRun = chip.Index;
        RebuildStats();
    }

    private void BuildStatChips()
    {
        StatDayChips.Clear();
        StatDayChips.Add(new StatFilterChip { Label = "All days", Index = -1 });
        // only days someone ran on
        for (int i = 0; i < _days.Count; i++)
            if (_days[i].HasRuns)
                StatDayChips.Add(new StatFilterChip { Label = $"Day {_days[i].Number}", Index = i });
        BuildRunChips();
    }

    // "Run 1" = each runner's first run that day, "Run 2" their second, ...
    private void BuildRunChips()
    {
        StatRunChips.Clear();
        var most = _statDay >= 0 ? _days[_statDay].MostRuns : 0;
        HasRunChips = most > 1;
        if (!HasRunChips) return;
        StatRunChips.Add(new StatFilterChip { Label = "All runs", Index = -1 });
        for (int i = 0; i < most; i++)
            StatRunChips.Add(new StatFilterChip { Label = $"Run {i + 1}", Index = i });
    }

    private void RebuildStats()
    {
        List<ChallengeStatRow> rows;
        if (_statDay < 0)
        {
            rows = ChallengeSummaryBuilder.Compare(_runners, _runs, _days);
            StatsScope = "Whole challenge";
        }
        else
        {
            var day = _days[_statDay];
            var date = day.Start.LocalDateTime.ToString("ddd d MMM");
            if (_statRun < 0)
            {
                rows = ChallengeSummaryBuilder.CompareDay(_runners, day);
                StatsScope = $"Day {day.Number} · {date}";
            }
            else
            {
                rows = ChallengeSummaryBuilder.CompareRun(_runners, day, _statRun);
                StatsScope = $"Day {day.Number} · Run {_statRun + 1}";
            }
        }

        Stats.Clear();
        var shade = Color.FromArgb("#F6F7FB");
        foreach (var (row, index) in rows.Select((r, i) => (r, i)))
            Stats.Add(new SummaryStatItem
            {
                Label = row.Label,
                RowBackground = index % 2 == 0 ? shade : Colors.Transparent,
                Cells = row.Values.Select((v, i) => new StatCell
                {
                    Text = v,
                    IsBest = row.Best[i],
                    Color = ColorOf(i),
                    SoftColor = SoftColorOf(i)
                }).ToList()
            });

        foreach (var chip in StatDayChips) chip.IsSelected = chip.Index == _statDay;
        foreach (var chip in StatRunChips) chip.IsSelected = chip.Index == _statRun;
    }

    private Color ColorOf(int i) => Color.FromArgb(_runners[i].Color);
    private Color SoftColorOf(int i) => Color.FromArgb(_runners[i].Color).WithAlpha(0.15f);

    // ---------- The selected day (arrows / dots) ----------
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious), nameof(CanGoNext))]
    int dayIndex;

    [ObservableProperty] string dayTitle = "";
    [ObservableProperty] string dayDate = "";
    [ObservableProperty] string dayResult = "";
    [ObservableProperty] Color dayResultColor = Color.FromArgb("#7C8496");
    [ObservableProperty] string mapNote = "";
    [ObservableProperty] bool hasMapNote;
    [ObservableProperty] bool showNoRoutes;
    [ObservableProperty] string noRoutesText = "";

    public bool CanGoPrevious => DayIndex > 0;
    public bool CanGoNext => DayIndex < _days.Count - 1;

    // Raised when the map needs redrawing (day changed or filter changed); the page runs the JS
    public event Action<string>? MapScript;

    [RelayCommand]
    void PreviousDay() { if (CanGoPrevious) SelectDay(DayIndex - 1); }

    [RelayCommand]
    void NextDay() { if (CanGoNext) SelectDay(DayIndex + 1); }

    [RelayCommand]
    void GoToDay(SummaryDayDot dot) { if (dot != null) SelectDay(dot.Index); }

    [RelayCommand]
    void ToggleRunner(DayRunnerTile tile)
    {
        if (tile == null) return;
        tile.IsVisible = !tile.IsVisible;
        UpdateNoRoutes();
        MapScript?.Invoke($"setVisible([{string.Join(",", DayTiles.Select(t => t.IsVisible ? "true" : "false"))}]);");
    }

    private void SelectDay(int index)
    {
        if (index < 0 || index >= _days.Count) return;
        DayIndex = index;
        var day = _days[index];
        var ids = _runners.Select(r => r.UserId).ToList();
        var winner = day.WinnerId(ids);
        var winnerRunner = _runners.FirstOrDefault(r => r.UserId == winner);

        DayTitle = $"Day {day.Number}";
        DayDate = day.Start.LocalDateTime.ToString("ddd d MMM");
        DayCounterText = $"{day.Number} of {_days.Count}";
        DayResult = !day.HasRuns ? "Rest day for everyone"
            : winnerRunner == null ? "Level at the top"
            : winnerRunner.IsMe ? "You won the day" : $"{winnerRunner.Name} won the day";
        DayResultColor = winnerRunner != null ? Color.FromArgb(winnerRunner.Color) : Color.FromArgb("#7C8496");

        for (int i = 0; i < _runners.Count && i < DayTiles.Count; i++)
        {
            var runs = day.RunsOf(_runners[i].UserId);
            DayTiles[i].KmText = $"{ChallengeScore.Km(runs.Sum(r => r.DistanceKm))} km";
            DayTiles[i].RunsText = runs.Count == 0 ? "Rest" : $"{runs.Count} run{(runs.Count == 1 ? "" : "s")}";
        }

        MapNote = Note(day);
        HasMapNote = MapNote.Length > 0;
        UpdateNoRoutes();
        foreach (var dot in DayDots) dot.IsCurrent = dot.Index == index;
        OnPropertyChanged(nameof(CanGoNext));
        MapScript?.Invoke(DayJs());
    }

    private void UpdateNoRoutes()
    {
        if (DayIndex < 0 || DayIndex >= _days.Count) return;
        var day = _days[DayIndex];
        var anyRoute = false;
        var anyVisibleRoute = false;
        for (int i = 0; i < _runners.Count; i++)
        {
            var has = day.RunsOf(_runners[i].UserId).Any(r => r.RoutePoints.Count >= 2);
            anyRoute |= has;
            anyVisibleRoute |= has && i < DayTiles.Count && DayTiles[i].IsVisible;
        }
        ShowNoRoutes = !anyVisibleRoute;
        NoRoutesText = !day.HasRuns ? "Rest day for everyone"
            : !anyRoute ? "No routes to show for this day"
            : "Tap a km tile to show its routes";
    }

    // The JS that draws the selected day (called again once the map page has loaded)
    public string DayJs()
    {
        if (DayIndex < 0 || DayIndex >= _days.Count) return "";
        var day = _days[DayIndex];
        var layers = new StringBuilder("[");
        for (int i = 0; i < _runners.Count; i++)
        {
            if (i > 0) layers.Append(',');
            var routes = day.RunsOf(_runners[i].UserId).Select(r => r.RoutePoints).Where(p => p.Count >= 2);
            var visible = i >= DayTiles.Count || DayTiles[i].IsVisible;
            layers.Append("{color:'").Append(_runners[i].Color).Append("',visible:").Append(visible ? "true" : "false")
                  .Append(",routes:").Append(RoutesJson(routes)).Append('}');
        }
        return $"showDay({layers.Append(']')});";
    }

    private static string RoutesJson(IEnumerable<IReadOnlyList<(double Lat, double Lon)>> routes)
    {
        var sb = new StringBuilder("[");
        var firstRoute = true;
        foreach (var route in routes)
        {
            if (!firstRoute) sb.Append(',');
            firstRoute = false;
            sb.Append('[');
            for (int i = 0; i < route.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('[').Append(route[i].Lat.ToString("0.#####", CultureInfo.InvariantCulture))
                  .Append(',').Append(route[i].Lon.ToString("0.#####", CultureInfo.InvariantCulture)).Append(']');
            }
            sb.Append(']');
        }
        return sb.Append(']').ToString();
    }

    // ---------- Loading ----------

    [RelayCommand]
    async Task Load()
    {
        if (_loaded || _db == null || !Guid.TryParse(ChallengeId, out var id)) return;
        IsLoading = true;
        HasError = false;
        try
        {
            var (ok, err, challenge) = await _db.GetChallengeAsync(id);
            if (!ok || challenge?.StartsAt is not { } startsAt) { ShowError(err); return; }
            var (ok2, err2, standings) = await _db.GetChallengeStandingsAsync(id);
            if (!ok2 || standings == null) { ShowError(err2); return; }
            var (ok3, err3, runs) = await _db.GetChallengeSummaryAsync(id);
            if (!ok3 || runs == null) { ShowError(err3); return; }
            _loaded = true;
            _challenge = challenge;
            _standings = standings;

            // table columns: you first, then the others in the order they joined
            var colors = ChallengeScore.Colors(standings);
            _runners = standings
                .OrderByDescending(s => s.IsMe).ThenBy(s => s.JoinedAt)
                .Select(s => new ChallengeRunner(s.UserId, s.IsMe ? "You" : s.DisplayName, s.IsMe, colors[s.UserId], s.SharesRoutes))
                .ToList();
            _runs = runs;

            Headline = ChallengeScore.Headline(standings, finished: true);
            DatesText = challenge.EndsAt is { } endsAt
                ? ChallengeScore.DateRange(startsAt.LocalDateTime, endsAt.LocalDateTime)
                : "";
            var details = new List<string> { $"{challenge.DurationDays}-day challenge", $"{standings.Count} runners" };
            if (challenge.EndedEarly) details.Add("ended early by the host");
            DetailText = string.Join(" · ", details);

            _days = ChallengeSummaryBuilder.BuildDays(runs, startsAt, challenge.EndsAt);
            TotalKmText = ChallengeScore.Km(standings.Sum(s => s.DistanceKm));
            TotalRunsText = standings.Sum(s => s.RunCount).ToString();
            DaysPlayedText = _days.Count.ToString();

            Ranking.Clear();
            var anyKm = standings.Any(s => s.DistanceKm > 0);
            foreach (var p in ChallengeScore.Rank(standings))
            {
                var name = p.Runner.IsMe ? "You" : p.Runner.DisplayName;
                var color = Color.FromArgb(colors[p.Runner.UserId]);
                Ranking.Add(new SummaryRunnerItem
                {
                    Name = name,
                    Initial = Initial(p.Runner.DisplayName),
                    Color = color,
                    SoftColor = color.WithAlpha(0.15f),
                    PlaceText = ChallengeScore.Ordinal(p.Place),
                    Medal = anyKm && p.Runner.DistanceKm > 0 ? p.Place switch { 1 => "🥇", 2 => "🥈", 3 => "🥉", _ => "" } : "",
                    KmText = $"{ChallengeScore.Km(p.Runner.DistanceKm)} km",
                    Detail = p.Runner.RunCount == 0 ? "No runs"
                        : $"{p.Runner.RunCount} run{(p.Runner.RunCount == 1 ? "" : "s")} · {ChallengeSummaryBuilder.Duration(p.Runner.DurationSeconds)}",
                    Bar = ChallengeScore.Bar(p.Runner, standings),
                    IsMe = p.Runner.IsMe,
                    IsWinner = anyKm && p.Place == 1
                });
            }

            Columns.Clear();
            foreach (var r in _runners)
            {
                var standing = standings.First(s => s.UserId == r.UserId);
                Columns.Add(new SummaryRunnerItem
                {
                    Name = r.Name,
                    ShortName = ShortName(r.Name),
                    Initial = Initial(standing.DisplayName),
                    Color = Color.FromArgb(r.Color),
                    SoftColor = Color.FromArgb(r.Color).WithAlpha(0.15f)
                });
            }
            var ids = _runners.Select(r => r.UserId).ToList();

            DayTiles.Clear();
            for (int i = 0; i < _runners.Count; i++)
                DayTiles.Add(new DayRunnerTile { Index = i, Name = _runners[i].Name, Color = ColorOf(i), SoftColor = SoftColorOf(i) });

            DayDots.Clear();
            for (int i = 0; i < _days.Count; i++)
            {
                var winner = _runners.FirstOrDefault(r => r.UserId == _days[i].WinnerId(ids));
                DayDots.Add(new SummaryDayDot
                {
                    Index = i,
                    // who won the day in their colour, grey for level / rest days
                    Fill = Color.FromArgb(winner?.Color ?? "#C9CEDA")
                });
            }

            _statDay = -1;
            _statRun = -1;
            BuildStatChips();
            RebuildStats();
            HasData = true;

            // open on the first day anyone ran
            var first = _days.FindIndex(d => d.HasRuns);
            SelectDay(first >= 0 ? first : 0);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Challenge summary failed: {ex}");
            ShowError("No connection. Check your internet and try again.");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    async Task Back() => await Shell.Current.GoToAsync("..");

    // Why someone who ran that day has no line on the map
    private string Note(ChallengeDay day)
    {
        var parts = new List<string>();
        foreach (var r in _runners)
        {
            var runs = day.RunsOf(r.UserId);
            if (runs.Count == 0 || runs.Any(x => x.RoutePoints.Count >= 2)) continue;
            parts.Add(!r.SharesRoutes
                ? (r.IsMe ? "You keep your routes private" : $"{r.Name} keeps their routes private")
                : (r.IsMe ? "Your run had no GPS route" : $"{r.Name}'s run had no GPS route"));
        }
        return string.Join(" · ", parts);
    }

    private static string Initial(string name) =>
        string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpperInvariant(name.Trim()[0]).ToString();

    // "Alexander" -> "Alexan…" so five columns fit on a phone
    private static string ShortName(string name) => name.Length <= 7 ? name : name[..6] + "…";

    private void ShowError(string? message)
    {
        ErrorText = message ?? "Couldn't load the summary.";
        HasError = true;
    }
}
