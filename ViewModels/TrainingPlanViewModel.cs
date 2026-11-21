using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;
using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;

namespace RunWise.ViewModels;

// A goal card on the setup screen
public partial class PlanGoalOption : ObservableObject
{
    public PlanGoal Goal { get; init; }
    public string Title { get; init; } = "";
    public string Badge { get; init; } = "";        // "5 km"
    public string Description { get; init; } = "";
    [ObservableProperty] bool isSelected;
}

// A weekday circle on the setup screen (Mon..Sun)
public partial class PlanDayChip : ObservableObject
{
    public DayOfWeek Day { get; init; }
    public string Letter { get; init; } = "";
    [ObservableProperty] bool isSelected;
    [ObservableProperty] bool isLongRun;            // the last chosen day gets the long run
}

// A bar in the setup preview: one per week, height = planned distance
public sealed record PlanPreviewBar(double Height, Color Color, string Label);

// One day of the current week strip (Mon..Sun)
public sealed record PlanStripDay(string Letter, string DateText, string Mark, Color Fill, Color Stroke, Color TextColor, bool IsToday)
{
    public bool HasMark => Mark.Length > 0;   // ✓ over the date when it's done
}

// One planned session in "This week"
public sealed record PlanDayItem(string DayText, string Title, string KindText, Color KindColor, string StatusText,
    Color StatusColor, Color StatusSoft, bool IsToday);

// One row in "All weeks"
public sealed record PlanWeekItem(string Label, string Summary, string StatusText, Color StatusColor, double Done,
    Color BarColor, bool IsCurrent);

// Adaptive training plan: set up a goal, then follow today's session, this week and progress.
// Building and adapting is done by TrainingPlanner (unit-tested); this only loads data and formats it.
public partial class TrainingPlanViewModel : ObservableObject
{
    private static readonly Color Green = Color.FromArgb("#1E9E6A"), GreenSoft = Color.FromArgb("#E6F7EF");
    private static readonly Color Red = Color.FromArgb("#C62F3A"), RedSoft = Color.FromArgb("#FDECEC");
    private static readonly Color Blue = Color.FromArgb("#4A6CF7"), BlueSoft = Color.FromArgb("#E8EDFF");
    private static readonly Color Grey = Color.FromArgb("#7A8399"), GreySoft = Color.FromArgb("#F1F3F8");
    private static readonly Color Orange = Color.FromArgb("#E07A1F");
    private static readonly Color Teal = Color.FromArgb("#159A9C");
    private static readonly Color Gold = Color.FromArgb("#C99700");
    private static readonly Color Track = Color.FromArgb("#E6EAF3");

    private TrainingPlan? _plan;
    private List<RunSession> _runs = new();
    private RunnerProfile? _profile;
    private RiskAssessment? _risk;
    private PlanInputs _inputs = new(0, 0, ExperienceLevel.New);

    [ObservableProperty] private bool isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPlan))]
    private bool hasPlan;
    public bool NoPlan => !HasPlan && !IsLoading;

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(NoPlan));

    public TrainingPlanViewModel()
    {
        Goals.Add(new PlanGoalOption { Goal = PlanGoal.FiveK, Title = "Run 5K", Badge = "5 km", Description = "Build up to 5 km without stopping" });
        Goals.Add(new PlanGoalOption { Goal = PlanGoal.TenK, Title = "Run 10K", Badge = "10 km", Description = "Go further, up to 10 km" });
        Goals.Add(new PlanGoalOption { Goal = PlanGoal.HalfMarathon, Title = "Half marathon", Badge = "21.1 km", Description = "For runners already doing 10 km" });
        Goals.Add(new PlanGoalOption { Goal = PlanGoal.Consistency, Title = "Run consistently", Badge = "Habit", Description = "Make running a regular habit" });

        foreach (var day in Enumerable.Range(0, 7).Select(i => (DayOfWeek)((i + 1) % 7)))   // Monday first
            DayChips.Add(new PlanDayChip { Day = day, Letter = day.ToString()[..1] });
        ApplyDays(TrainingPlanner.DefaultDays(RunsPerWeek));
        RefreshGoalCards();
    }

    // ---------- Setup ----------

    public ObservableCollection<PlanGoalOption> Goals { get; } = new();
    public ObservableCollection<PlanDayChip> DayChips { get; } = new();
    public ObservableCollection<PlanPreviewBar> PreviewBars { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetupPreview))]
    private PlanGoal selectedGoal = PlanGoal.FiveK;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThreeRuns), nameof(IsFourRuns), nameof(SetupPreview))]
    private int runsPerWeek = 3;

    public bool IsThreeRuns => RunsPerWeek == 3;
    public bool IsFourRuns => RunsPerWeek == 4;

    // Days: the runner taps exactly RunsPerWeek of them
    [ObservableProperty] private string daysHint = "";
    [ObservableProperty] private bool daysWarning;
    [ObservableProperty] private bool canCreate = true;

    private List<DayOfWeek> ChosenDays => DayChips.Where(c => c.IsSelected).Select(c => c.Day).ToList();

    [RelayCommand]
    private void ToggleDay(PlanDayChip chip)
    {
        if (chip == null) return;
        // already full: swap out the earliest other day, so tapping always does something
        if (!chip.IsSelected && ChosenDays.Count >= RunsPerWeek)
            DayChips.First(c => c.IsSelected).IsSelected = false;
        chip.IsSelected = !chip.IsSelected;
        RefreshDays();
    }

    private void ApplyDays(IEnumerable<DayOfWeek> days)
    {
        var set = days.ToHashSet();
        foreach (var c in DayChips) c.IsSelected = set.Contains(c.Day);
        RefreshDays();
    }

    private void RefreshDays()
    {
        var chosen = ChosenDays;
        var last = chosen.OrderBy(TrainingPlanner.WeekIndex).LastOrDefault();
        foreach (var c in DayChips) c.IsLongRun = chosen.Count == RunsPerWeek && c.IsSelected && c.Day == last;

        CanCreate = chosen.Count == RunsPerWeek;
        DaysWarning = false;
        if (chosen.Count < RunsPerWeek)
            DaysHint = $"Pick {RunsPerWeek - chosen.Count} more day{(RunsPerWeek - chosen.Count == 1 ? "" : "s")}.";
        else if (TrainingPlanner.HasBackToBackDays(chosen))
        {
            DaysHint = "Two runs on back-to-back days. Fine if you're used to it, but a rest day between runs lowers your injury risk.";
            DaysWarning = true;
        }
        else
            DaysHint = $"Long run on {last}. Rest days in between keep your legs fresh.";
        OnPropertyChanged(nameof(SetupPreview));
        BuildPreviewBars();
    }

    partial void OnRunsPerWeekChanged(int value)
    {
        ApplyDays(TrainingPlanner.DefaultDays(value));
        NotifySuggestion();
    }

    partial void OnSelectedGoalChanged(PlanGoal value)
    {
        RefreshGoalCards();
        BuildPreviewBars();
        NotifySuggestion();
    }

    private void RefreshGoalCards()
    {
        foreach (var g in Goals) g.IsSelected = g.Goal == SelectedGoal;
    }

    // Suggested plan from the last 4 weeks; hidden once the runner has picked exactly that
    private PlanSuggestion? _suggestion;
    [ObservableProperty] private string suggestionTitle = "";
    [ObservableProperty] private string suggestionReason = "";
    public bool ShowSuggestion => _suggestion != null;
    public bool SuggestionApplied => _suggestion != null && SelectedGoal == _suggestion.Goal && RunsPerWeek == _suggestion.RunsPerWeek;
    public bool SuggestionNotApplied => ShowSuggestion && !SuggestionApplied;

    private void NotifySuggestion()
    {
        OnPropertyChanged(nameof(ShowSuggestion));
        OnPropertyChanged(nameof(SuggestionApplied));
        OnPropertyChanged(nameof(SuggestionNotApplied));
    }

    [RelayCommand]
    private void UseSuggestion()
    {
        if (_suggestion == null) return;
        SelectedGoal = _suggestion.Goal;
        RunsPerWeek = _suggestion.RunsPerWeek;
    }

    private TrainingPlan PreviewPlan() =>
        TrainingPlanner.Create(SelectedGoal, RunsPerWeek, _inputs, DateTime.Today, CanCreate ? ChosenDays : null);

    // "8 weeks · goal run on Sun, Jan 10": what the chosen options would give
    public string SetupPreview
    {
        get
        {
            var preview = PreviewPlan();
            var end = preview.Sessions.Max(s => s.Date);
            return SelectedGoal == PlanGoal.Consistency
                ? $"{preview.Weeks} weeks · {RunsPerWeek} runs a week until {end:ddd, MMM d}"
                : $"{preview.Weeks} weeks · goal run on {end:ddd, MMM d}";
        }
    }

    [ObservableProperty] private string previewRange = "";

    // Weekly distance of the plan as bars: lighter weeks in a softer colour, the goal week in gold
    private void BuildPreviewBars()
    {
        var preview = PreviewPlan();
        var weeks = Enumerable.Range(1, preview.Weeks).Select(w => preview.PlannedKm(w)).ToList();
        var max = Math.Max(1, weeks.Max());
        PreviewBars.Clear();
        for (int i = 0; i < weeks.Count; i++)
        {
            var w = i + 1;
            var color = w == preview.Weeks && SelectedGoal != PlanGoal.Consistency ? Gold
                : w % 4 == 0 ? Color.FromArgb("#A9B9FB")
                : Blue;
            PreviewBars.Add(new PlanPreviewBar(Math.Max(6, weeks[i] / max * 70), color, w.ToString()));
        }
        PreviewRange = $"{weeks.First():0.#} km → {weeks.Max():0.#} km a week";
    }

    [RelayCommand] private void SelectGoal(PlanGoalOption goal) { if (goal != null) SelectedGoal = goal.Goal; }
    [RelayCommand] private void SelectRuns(string runs) => RunsPerWeek = int.Parse(runs);

    [RelayCommand]
    private async Task CreatePlan()
    {
        if (!CanCreate) return;
        _plan = TrainingPlanner.Create(SelectedGoal, RunsPerWeek, _inputs, DateTime.Today, ChosenDays);
        Show();
        await TrainingPlanStore.SaveAsync(_plan);
    }

    public async Task EndPlanAsync()
    {
        _plan = null;
        HasPlan = false;
        await TrainingPlanStore.DeleteAsync();
    }

    [RelayCommand]
    private async Task StartRun()
    {
        try { await Shell.Current.GoToAsync("//run"); } catch { }
    }

    // ---------- Plan display ----------

    [ObservableProperty] private string goalTitle = "";
    [ObservableProperty] private string weekText = "";
    [ObservableProperty] private string datesText = "";
    [ObservableProperty] private string progressText = "";
    [ObservableProperty] private double progress;
    [ObservableProperty] private string runsDoneText = "";
    [ObservableProperty] private string weekKmText = "";
    [ObservableProperty] private string daysLeftText = "";

    [ObservableProperty] private string todayLabel = "Today";
    [ObservableProperty] private string todayTitle = "";
    [ObservableProperty] private string todayDetail = "";
    [ObservableProperty] private string todayNote = "";
    [ObservableProperty] private bool hasTodayNote;
    [ObservableProperty] private bool todayIsRun;
    [ObservableProperty] private bool todayDone;
    [ObservableProperty] private string todayKind = "";
    [ObservableProperty] private Color todayKindColor = Grey;
    [ObservableProperty] private string nextText = "";
    [ObservableProperty] private bool isFinished;

    public ObservableCollection<PlanStripDay> WeekStrip { get; } = new();
    public ObservableCollection<PlanDayItem> ThisWeek { get; } = new();
    public ObservableCollection<PlanWeekItem> Weeks { get; } = new();

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var tracker = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            _runs = await tracker.GetAllRunsAsync();
            _profile = await RunnerProfileLoader.LoadAsync(_runs);
            _risk = await InjuryRiskService.Instance.GetCurrentAsync() ?? await InjuryRiskService.Instance.RecalculateAsync(_runs);

            // Starting point for a new plan: the last 4 weeks
            var since = DateTime.Today.AddDays(-27);
            var recent = _runs.Where(r => r.LocalStartTime.Date >= since && r.DistanceKm > 0.2).ToList();
            var weekly = recent.Sum(r => r.DistanceKm) / 4;
            var longest = recent.Count > 0 ? recent.Max(r => r.DistanceKm) : 0;
            _inputs = new PlanInputs(weekly, longest, _profile.Experience);
            _plan = await TrainingPlanStore.LoadAsync();

            // Suggest a plan and preselect it (only when setting up, so a choice isn't reset on every visit)
            var first = _suggestion == null;
            _suggestion = TrainingPlanner.Suggest(_inputs, recent.Count);
            SuggestionTitle = $"{TrainingPlanner.GoalTitle(_suggestion.Goal)} · {_suggestion.RunsPerWeek} runs a week";
            SuggestionReason = _suggestion.Reason;
            if (first && _plan == null) UseSuggestion();
            NotifySuggestion();
            OnPropertyChanged(nameof(SetupPreview));
            BuildPreviewBars();

            Show();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Training plan load failed: {ex}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static (string Text, Color Color) Kind(SessionKind kind, bool goal) => goal
        ? ("GOAL RUN", Gold)
        : kind switch
        {
            SessionKind.Long => ("LONG RUN", Blue),
            SessionKind.Tempo => ("TEMPO", Orange),
            SessionKind.Recovery => ("RECOVERY", Teal),
            SessionKind.Rest => ("REST", Grey),
            _ => ("EASY", Green),
        };

    private void Show()
    {
        HasPlan = _plan != null;
        if (_plan is not TrainingPlan plan) return;

        var today = DateTime.Today;
        var runs = _runs.Where(r => r.DistanceKm > 0.2).Select(r => (Day: r.LocalStartTime, Km: r.DistanceKm)).ToList();
        var risk = _risk;
        var done = TrainingPlanner.DoneSessions(plan, runs);

        GoalTitle = TrainingPlanner.GoalTitle(plan.Goal);
        IsFinished = plan.IsFinished(today);
        var week = today < plan.StartDate ? 1 : plan.WeekOf(today);
        WeekText = today < plan.StartDate ? $"Starts {plan.StartDate:ddd, MMM d}"
                 : IsFinished ? "Complete"
                 : $"Week {week} of {plan.Weeks}";
        DatesText = $"{plan.StartDate:MMM d} – {plan.EndDate:MMM d, yyyy} · {plan.RunsPerWeek} runs a week";

        var doneCount = plan.Sessions.Count(done.Contains);
        ProgressText = $"{doneCount} of {plan.Sessions.Count} runs done";
        Progress = plan.Sessions.Count > 0 ? (double)doneCount / plan.Sessions.Count : 0;
        RunsDoneText = $"{doneCount}/{plan.Sessions.Count}";
        var weekStart = plan.StartDate.AddDays((week - 1) * 7);
        var weekRanKm = runs.Where(r => r.Day.Date >= weekStart && r.Day.Date < weekStart.AddDays(7)).Sum(r => r.Km);
        WeekKmText = $"{weekRanKm:0.#}/{plan.PlannedKm(week):0.#}";
        var daysLeft = Math.Max(0, (plan.EndDate - today).Days);
        DaysLeftText = IsFinished ? "0" : daysLeft.ToString();

        // Today
        var todays = plan.Sessions.FirstOrDefault(s => s.Date.Date == today);
        if (IsFinished)
        {
            TodayLabel = "WELL DONE";
            TodayTitle = "You finished your plan";
            TodayDetail = $"You completed {doneCount} of {plan.Sessions.Count} runs. Start a new plan to keep building.";
            TodayIsRun = false;
            TodayDone = false;
            HasTodayNote = false;
            (TodayKind, TodayKindColor) = ("COMPLETE", Gold);
        }
        else if (todays != null)
        {
            var adapted = TrainingPlanner.Adapt(plan, todays, runs, today, risk, _profile);
            TodayLabel = "TODAY";
            TodayTitle = adapted.Title;
            TodayDetail = adapted.Detail;
            TodayNote = adapted.AdaptationNote ?? "";
            HasTodayNote = TodayNote.Length > 0;
            TodayDone = done.Contains(todays);
            TodayIsRun = adapted.Kind != SessionKind.Rest && !TodayDone;
            (TodayKind, TodayKindColor) = Kind(adapted.Kind, todays.IsGoalRun);
        }
        else
        {
            TodayLabel = "TODAY";
            TodayTitle = "Rest day";
            TodayDetail = "No run planned today. Rest, stretch or go for a gentle walk. Rest is when your body gets stronger.";
            TodayIsRun = false;
            TodayDone = false;
            HasTodayNote = false;
            (TodayKind, TodayKindColor) = ("REST", Grey);
        }

        var next = plan.Sessions.Where(s => s.Date.Date > today).OrderBy(s => s.Date).FirstOrDefault();
        NextText = next == null ? "" : $"Next: {next.Date:ddd, MMM d} · {TrainingPlanner.Adapt(plan, next, runs, today, risk, _profile).Title}";

        // This week: Mon..Sun strip, then the sessions
        WeekStrip.Clear();
        ThisWeek.Clear();
        var sessionsThisWeek = plan.InWeek(week).ToDictionary(s => s.Date.Date);
        for (int i = 0; i < 7; i++)
        {
            var day = weekStart.AddDays(i);
            var isToday = day == today;
            var letter = day.DayOfWeek.ToString()[..1];
            if (!sessionsThisWeek.TryGetValue(day, out var s))
            {
                WeekStrip.Add(new PlanStripDay(letter, day.Day.ToString(), "", Colors.Transparent,
                    isToday ? Blue : Colors.Transparent, isToday ? Blue : Grey, isToday));
                continue;
            }
            var status = TrainingPlanner.Status(s, done, today);
            WeekStrip.Add(status switch
            {
                SessionStatus.Done => new PlanStripDay(letter, day.Day.ToString(), "✓", Green, Green, Colors.White, isToday),
                SessionStatus.Missed => new PlanStripDay(letter, day.Day.ToString(), "", RedSoft, Red, Red, isToday),
                SessionStatus.Today => new PlanStripDay(letter, day.Day.ToString(), "", Blue, Blue, Colors.White, true),
                _ => new PlanStripDay(letter, day.Day.ToString(), "", BlueSoft, Color.FromArgb("#A9B9FB"), Blue, isToday),
            });

            var title = status is SessionStatus.Done or SessionStatus.Missed
                ? s.Title
                : TrainingPlanner.Adapt(plan, s, runs, today, risk, _profile).Title;
            var (kindText, kindColor) = Kind(s.Kind, s.IsGoalRun);
            var (text, color, soft) = status switch
            {
                SessionStatus.Done => ("Done", Green, GreenSoft),
                SessionStatus.Missed => ("Missed", Red, RedSoft),
                SessionStatus.Today => ("Today", Blue, BlueSoft),
                _ => ("Upcoming", Grey, GreySoft),
            };
            ThisWeek.Add(new PlanDayItem(s.Date.ToString("dddd, MMM d"), title, kindText, kindColor, text, color, soft,
                status == SessionStatus.Today));
        }

        // All weeks, with how much of each was done
        Weeks.Clear();
        for (int w = 1; w <= plan.Weeks; w++)
        {
            var sessions = plan.InWeek(w).ToList();
            var longRun = sessions.Max(s => s.Km);
            var lighter = w % 4 == 0 && w != plan.Weeks;
            var label = w == plan.Weeks && plan.Goal != PlanGoal.Consistency ? $"Week {w} · goal week"
                      : lighter ? $"Week {w} · lighter week"
                      : $"Week {w}";
            var weekDone = sessions.Count(done.Contains);
            var finished = sessions.Max(s => s.Date) < today;
            var share = sessions.Count == 0 ? 0 : (double)weekDone / sessions.Count;
            var (status, color, bar) = weekDone == sessions.Count ? ($"✓ {weekDone}/{sessions.Count}", Green, Green)
                                : finished ? ($"{weekDone}/{sessions.Count}", weekDone * 2 >= sessions.Count ? Grey : Red, weekDone * 2 >= sessions.Count ? Grey : Red)
                                : w == week ? ($"{weekDone}/{sessions.Count} · now", Blue, Blue)
                                : ("", Grey, Track);
            Weeks.Add(new PlanWeekItem(label, $"{plan.PlannedKm(w):0.#} km · longest {longRun:0.#} km", status, color, share, bar, w == week));
        }
    }
}
