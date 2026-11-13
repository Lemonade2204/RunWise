using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;
using RunWise.Services.InjuryRisk;
using RunWise.Services.Training;

namespace RunWise.ViewModels;

// One day in "This week"
public sealed record PlanDayItem(string DayText, string Title, string StatusText, Color StatusColor, Color StatusSoft, bool IsToday);

// One row in "All weeks"
public sealed record PlanWeekItem(string Label, string Summary, string StatusText, Color StatusColor, bool IsCurrent);

// Adaptive training plan: set up a goal, then follow today's session, this week and progress.
// Building and adapting is done by TrainingPlanner (unit-tested); this only loads data and formats it.
public partial class TrainingPlanViewModel : ObservableObject
{
    private static readonly Color Green = Color.FromArgb("#1E9E6A"), GreenSoft = Color.FromArgb("#E6F7EF");
    private static readonly Color Red = Color.FromArgb("#C62F3A"), RedSoft = Color.FromArgb("#FDECEC");
    private static readonly Color Blue = Color.FromArgb("#4A6CF7"), BlueSoft = Color.FromArgb("#E8EDFF");
    private static readonly Color Grey = Color.FromArgb("#7A8399"), GreySoft = Color.FromArgb("#F1F3F8");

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

    // ---------- Setup ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is5K), nameof(Is10K), nameof(IsConsistency), nameof(SetupPreview))]
    private PlanGoal selectedGoal = PlanGoal.FiveK;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThreeRuns), nameof(IsFourRuns), nameof(SetupPreview))]
    private int runsPerWeek = 3;

    public bool Is5K => SelectedGoal == PlanGoal.FiveK;
    public bool Is10K => SelectedGoal == PlanGoal.TenK;
    public bool IsConsistency => SelectedGoal == PlanGoal.Consistency;
    public bool IsThreeRuns => RunsPerWeek == 3;
    public bool IsFourRuns => RunsPerWeek == 4;


    // Suggested plan from the last 4 weeks; hidden once the runner has picked exactly that
    private PlanSuggestion? _suggestion;
    [ObservableProperty] private string suggestionTitle = "";
    [ObservableProperty] private string suggestionReason = "";
    public bool ShowSuggestion => _suggestion != null;
    public bool SuggestionApplied => _suggestion != null && SelectedGoal == _suggestion.Goal && RunsPerWeek == _suggestion.RunsPerWeek;
    public bool SuggestionNotApplied => ShowSuggestion && !SuggestionApplied;

    partial void OnSelectedGoalChanged(PlanGoal value) => NotifySuggestion();
    partial void OnRunsPerWeekChanged(int value) => NotifySuggestion();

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

    // "8 weeks · goal run on Sun, Jan 10": what the chosen options would give
    public string SetupPreview
    {
        get
        {
            var preview = TrainingPlanner.Create(SelectedGoal, RunsPerWeek, _inputs, DateTime.Today);
            var end = preview.Sessions.Max(s => s.Date);
            return SelectedGoal == PlanGoal.Consistency
                ? $"{preview.Weeks} weeks · {RunsPerWeek} runs a week until {end:ddd, MMM d}"
                : $"{preview.Weeks} weeks · goal run on {end:ddd, MMM d}";
        }
    }

    [RelayCommand] private void SelectGoal(string goal) => SelectedGoal = Enum.Parse<PlanGoal>(goal);
    [RelayCommand] private void SelectRuns(string runs) => RunsPerWeek = int.Parse(runs);

    [RelayCommand]
    private async Task CreatePlan()
    {
        _plan = TrainingPlanner.Create(SelectedGoal, RunsPerWeek, _inputs, DateTime.Today);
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

    [ObservableProperty] private string todayLabel = "Today";
    [ObservableProperty] private string todayTitle = "";
    [ObservableProperty] private string todayDetail = "";
    [ObservableProperty] private string todayNote = "";
    [ObservableProperty] private bool hasTodayNote;
    [ObservableProperty] private bool todayIsRun;
    [ObservableProperty] private bool todayDone;
    [ObservableProperty] private string nextText = "";
    [ObservableProperty] private bool isFinished;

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

    private void Show()
    {
        HasPlan = _plan != null;
        if (_plan is not TrainingPlan plan) return;

        var today = DateTime.Today;
        var runs = _runs.Where(r => r.DistanceKm > 0.2).Select(r => (Day: r.LocalStartTime, Km: r.DistanceKm)).ToList();
        var risk = _risk;

        GoalTitle = TrainingPlanner.GoalTitle(plan.Goal);
        IsFinished = plan.IsFinished(today);
        var week = today < plan.StartDate ? 1 : plan.WeekOf(today);
        WeekText = today < plan.StartDate ? $"Starts {plan.StartDate:ddd, MMM d}"
                 : IsFinished ? "Plan complete"
                 : $"Week {week} of {plan.Weeks}";
        DatesText = $"{plan.StartDate:MMM d} – {plan.EndDate:MMM d, yyyy} · {plan.RunsPerWeek} runs a week";

        var done = plan.Sessions.Count(s => TrainingPlanner.IsDone(s, runs));
        ProgressText = $"{done} of {plan.Sessions.Count} runs done";
        Progress = plan.Sessions.Count > 0 ? (double)done / plan.Sessions.Count : 0;

        // Today
        var todays = plan.Sessions.FirstOrDefault(s => s.Date.Date == today);
        if (IsFinished)
        {
            TodayLabel = "Well done";
            TodayTitle = "You finished your plan 🎉";
            TodayDetail = $"You completed {done} of {plan.Sessions.Count} runs. Start a new plan to keep building.";
            TodayIsRun = false;
            TodayDone = false;
            HasTodayNote = false;
        }
        else if (todays != null)
        {
            var adapted = TrainingPlanner.Adapt(plan, todays, runs, today, risk, _profile);
            TodayLabel = "Today";
            TodayTitle = adapted.Title;
            TodayDetail = adapted.Detail;
            TodayNote = adapted.AdaptationNote ?? "";
            HasTodayNote = TodayNote.Length > 0;
            TodayDone = TrainingPlanner.IsDone(todays, runs);
            TodayIsRun = adapted.Kind != SessionKind.Rest && !TodayDone;
        }
        else
        {
            TodayLabel = "Today";
            TodayTitle = "Rest day";
            TodayDetail = "No run planned today. Rest, stretch or go for a gentle walk.";
            TodayIsRun = false;
            TodayDone = false;
            HasTodayNote = false;
        }

        var next = plan.Sessions.Where(s => s.Date.Date > today).OrderBy(s => s.Date).FirstOrDefault();
        NextText = next == null ? "" : $"Next: {next.Date:ddd, MMM d} · {TrainingPlanner.Adapt(plan, next, runs, today, risk, _profile).Title}";

        // This week
        ThisWeek.Clear();
        foreach (var s in plan.InWeek(week).OrderBy(s => s.Date))
        {
            var status = TrainingPlanner.Status(s, runs, today);
            var title = status is SessionStatus.Done or SessionStatus.Missed
                ? s.Title
                : TrainingPlanner.Adapt(plan, s, runs, today, risk, _profile).Title;
            var (text, color, soft) = status switch
            {
                SessionStatus.Done => ("✓ Done", Green, GreenSoft),
                SessionStatus.Missed => ("Missed", Red, RedSoft),
                SessionStatus.Today => ("Today", Blue, BlueSoft),
                _ => ("Upcoming", Grey, GreySoft),
            };
            ThisWeek.Add(new PlanDayItem(s.Date.ToString("ddd, MMM d"), title, text, color, soft, status == SessionStatus.Today));
        }

        // All weeks
        Weeks.Clear();
        for (int w = 1; w <= plan.Weeks; w++)
        {
            var sessions = plan.InWeek(w).ToList();
            var longRun = sessions.Max(s => s.Km);
            var lighter = w % 4 == 0 && w != plan.Weeks;
            var label = w == plan.Weeks && plan.Goal != PlanGoal.Consistency ? $"Week {w} · goal week"
                      : lighter ? $"Week {w} · lighter week"
                      : $"Week {w}";
            var weekDone = sessions.Count(s => TrainingPlanner.IsDone(s, runs));
            var finished = sessions.Max(s => s.Date) < today;
            var (status, color) = weekDone == sessions.Count ? ($"✓ {weekDone}/{sessions.Count}", Green)
                                : finished ? ($"{weekDone}/{sessions.Count}", weekDone * 2 >= sessions.Count ? Grey : Red)
                                : w == week ? ($"{weekDone}/{sessions.Count} · now", Blue)
                                : ("", Grey);
            Weeks.Add(new PlanWeekItem(label, $"{plan.PlannedKm(w):0.#} km · longest {longRun:0.#} km", status, color, w == week));
        }
    }
}
