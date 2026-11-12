using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;
using RunWise.Services.InjuryRisk;

namespace RunWise.ViewModels;

public enum StretchKind
{
    PreRun,
    PostRun,
}

public partial class StretchRoutineViewModel : ObservableObject
{
    // UI level name -> level key understood by ExercisesViewModel.CreateRoutineAsync
    private static readonly Dictionary<string, string> LevelKeys = new()
    {
        ["Easy"] = "beginner",
        ["Intermediate"] = "intermediate",
        ["Hard"] = "advance",
    };

    private readonly ExercisesViewModel _exercises;
    private readonly RunTrackerService? _runs;
    private bool _userPickedLevel;

    public ObservableCollection<StretchMoveItem> Moves { get; } = new();
    public List<Exercise> Routine { get; private set; } = new();

    public StretchKind Kind { get; }
    public bool IsPostRun => Kind == StretchKind.PostRun;

    // Copy and colours that differ between the warm-up and the cool-down
    public string PageTitle => IsPostRun ? "Post Run Stretch" : "Pre Run Stretch";
    public string HeroEyebrow => IsPostRun ? "POST-RUN COOL-DOWN" : "PRE-RUN WARM-UP";
    public string HeroTitle => IsPostRun ? "Ease out your legs" : "Wake up your legs";
    public string StartText => IsPostRun ? "Start Cool-Down" : "Start Warm-Up";
    public string ListTitle => IsPostRun ? "After you run" : "Before you run";
    public string ListHint => IsPostRun ? "Hold, don't bounce" : "Keep moving";
    public Color HeroStartColor => IsPostRun ? Color.FromArgb("#4A2BCB") : Color.FromArgb("#5B3CDD");
    public Color HeroEndColor => IsPostRun ? Color.FromArgb("#2B2580") : Color.FromArgb("#4A2BCB");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEasy), nameof(IsIntermediate), nameof(IsHard))]
    private string _selectedLevel = "Intermediate";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEasyRecommended), nameof(IsIntermediateRecommended), nameof(IsHardRecommended))]
    private string _recommendedLevel = "Intermediate";

    [ObservableProperty]
    private string _recommendationText = "Checking your recent runs...";

    [ObservableProperty]
    private string _durationText = string.Empty;

    [ObservableProperty]
    private string _movesText = string.Empty;

    public bool IsEasy => SelectedLevel == "Easy";
    public bool IsIntermediate => SelectedLevel == "Intermediate";
    public bool IsHard => SelectedLevel == "Hard";

    public bool IsEasyRecommended => RecommendedLevel == "Easy";
    public bool IsIntermediateRecommended => RecommendedLevel == "Intermediate";
    public bool IsHardRecommended => RecommendedLevel == "Hard";

    public string SelectedLevelKey => LevelKeys[SelectedLevel];

    // ---------- Injury risk ----------

    // Shown above the routine when the injury risk changed it
    [ObservableProperty] private bool _hasRiskNote;
    [ObservableProperty] private string _riskNoteTitle = string.Empty;
    [ObservableProperty] private string _riskNoteText = string.Empty;
    [ObservableProperty] private Color _riskNoteColor = Color.FromArgb("#8A5300");
    [ObservableProperty] private Color _riskNoteSoft = Color.FromArgb("#FFF3D6");

    private RiskAssessment? _risk;

    private bool RiskIsHigh => _risk is { HasEnoughData: true, Level: RiskLevel.High };
    private bool RiskIsModerate => _risk is { HasEnoughData: true, Level: RiskLevel.Moderate };

    // Explosive or bouncing moves that add load: swapped for a gentle move while the risk is raised
    private static readonly Dictionary<string, Exercise> GentleSwaps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Jump Squats"] = new() { Title = "Bodyweight Squat", Focus = "Quads, glutes and hips", Description = "10 reps", Tips = "Slow and controlled, no jumping. Feet shoulder-width, hips back, chest up." },
        ["Bodyweight Swing Lunge"] = new() { Title = "Forward Lunges", Focus = "Quads and hip flexors, alternating", Description = "8 reps", Tips = "Step forward slowly and lower until both knees are about 90 degrees." },
        ["Deadlift Bounces Stretch"] = new() { Title = "Half Kneeling Hip Hinge", Focus = "Hamstrings and glutes", Description = "8 reps", Tips = "Smooth hinge from half-kneeling, no bouncing." },
    };

    private static Exercise Targeted(string title, string focus, string amount, string tips) =>
        new() { Title = title, Focus = $"{focus} · for your injury risk", Description = amount, Tips = tips };

    // Extra moves aimed at whatever the risk check flagged
    private List<Exercise> TargetedMoves()
    {
        var moves = new List<Exercise>();
        if (_risk is not { HasEnoughData: true }) return moves;
        var flagged = _risk.FlaggedFactors.Select(f => f.Id).ToHashSet();

        // More distance than usual loads the calves, Achilles and shins first
        if (flagged.Contains(RiskFactorId.WeeklySpike) || flagged.Contains(RiskFactorId.AcuteChronicRatio) || flagged.Contains(RiskFactorId.LongRunSpike))
            moves.Add(IsPostRun
                ? Targeted("Bent-Knee Calf Stretch", "Lower calf and Achilles", "30s each leg", "Like the wall calf stretch but bend the back knee slightly. Keep the heel down.")
                : Targeted("Ankle Circles", "Ankles and Achilles", "10 each leg", "Slow, full circles in both directions to warm up the ankle and Achilles."));

        // A sudden jump in pace works the hips and glutes harder
        if (flagged.Contains(RiskFactorId.IntensityJump))
            moves.Add(IsPostRun
                ? Targeted("Kneeling Hip Flexor Stretch", "Hip flexors and quads", "30s each leg", "Kneel in a lunge, tuck your pelvis and shift hips gently forward.")
                : Targeted("Glute Bridges", "Glutes and hips", "10 reps", "Lie on your back, knees bent, lift your hips and squeeze your glutes at the top."));

        // Too few rest days or a raised heart rate: help the body recover after the run
        if (IsPostRun && (flagged.Contains(RiskFactorId.InsufficientRecovery) || flagged.Contains(RiskFactorId.CardiacStrain) || RiskIsHigh))
            moves.Add(Targeted("Legs Up the Wall", "Recovery and relaxation", "60s", "Lie on your back with your legs resting up a wall. Breathe slowly and relax."));

        return moves;
    }

    private void UpdateRiskNote()
    {
        if (!RiskIsHigh && !RiskIsModerate)
        {
            HasRiskNote = false;
            return;
        }

        var (accent, soft) = RiskPresentation.Colors(_risk!.Level);
        RiskNoteColor = Color.FromArgb(accent);
        RiskNoteSoft = Color.FromArgb(soft);
        RiskNoteTitle = RiskIsHigh ? "Your injury risk is high" : "Your injury risk is moderate";
        RiskNoteText = IsPostRun
            ? "We added moves for the areas your training is loading most. Take your time with each hold."
            : RiskIsHigh
                ? "Gentle warm-up only today: no jumping or bouncing moves. Keep your run easy, or rest."
                : "Explosive moves are swapped for controlled ones, and we added moves for the areas under the most load.";
        HasRiskNote = true;
    }

    public StretchRoutineViewModel(StretchKind kind = StretchKind.PreRun)
    {
        Kind = kind;
        _exercises = MauiProgram.Services.GetService(typeof(ExercisesViewModel)) as ExercisesViewModel ?? new ExercisesViewModel();
        _runs = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService;
        _ = LoadRoutineAsync();
    }

    [RelayCommand]
    private async Task SelectLevel(string level)
    {
        if (!LevelKeys.ContainsKey(level)) return;
        _userPickedLevel = true;
        SelectedLevel = level;
        await LoadRoutineAsync();
    }

    public async Task LoadRecommendationAsync()
    {
        try { _risk = await InjuryRiskService.Instance.GetCurrentAsync(); } catch { _risk = null; }
        UpdateRiskNote();

        var (level, text) = await ComputeRecommendationAsync();

        // The warm-up level never goes above what the injury risk allows
        if (!IsPostRun && RiskIsHigh && level != "Easy")
            (level, text) = ("Easy", "Your injury risk is high, so Easy is the safest warm-up today.");
        else if (!IsPostRun && RiskIsModerate && level == "Hard")
            (level, text) = ("Intermediate", "Your injury risk is moderate, so Intermediate is a safer warm-up today.");

        RecommendedLevel = level;
        RecommendationText = text;

        if (!_userPickedLevel && SelectedLevel != level)
            SelectedLevel = level;
        // Rebuild even when the level didn't change: the risk may swap or add moves
        await LoadRoutineAsync();
    }

    private async Task<(string Level, string Text)> ComputeRecommendationAsync()
    {
        try
        {
            if (_runs == null)
                return ("Easy", "Easy is a gentle place to start.");

            var runs = await _runs.GetAllRunsAsync();

            // After a run, size the cool-down to the run that was just finished.
            if (IsPostRun)
            {
                var last = runs.Where(r => r.StartTime >= DateTime.Now.AddHours(-4))
                               .OrderByDescending(r => r.StartTime)
                               .FirstOrDefault();
                if (last != null)
                {
                    var km = last.DistanceMeters / 1000.0;
                    var fit = km >= 8 ? "Hard" : km >= 3 ? "Intermediate" : "Easy";
                    return (fit, $"After your {km:0.0} km run, {fit} will help you recover.");
                }
            }

            var cutoff = DateTime.Now.AddDays(-21);
            var recent = runs.Where(r => r.StartTime >= cutoff).ToList();
            if (recent.Count == 0)
                return ("Easy", "No recent runs yet, so Easy is a gentle place to start.");

            var avgKm = recent.Average(r => r.DistanceMeters) / 1000.0;
            string level;
            if (avgKm >= 8 || (recent.Count >= 6 && avgKm >= 5))
                level = "Hard";
            else if (avgKm >= 3 || recent.Count >= 3)
                level = "Intermediate";
            else
                level = "Easy";

            return (level, $"Based on your recent runs, {level} is a good fit.");
        }
        catch
        {
            return ("Intermediate", "Intermediate is a good all-round fit.");
        }
    }

    private async Task LoadRoutineAsync()
    {
        var routine = await _exercises.CreateRoutineAsync(IsPostRun ? "post" : "pre", SelectedLevelKey);

        // Raised injury risk: no explosive moves, plus moves for the flagged areas
        if (RiskIsHigh || RiskIsModerate)
        {
            routine = routine
                .Select(e => GentleSwaps.TryGetValue(e.Title.Trim(), out var gentle)
                    ? new Exercise { Title = gentle.Title, Focus = gentle.Focus, Description = gentle.Description, Tips = gentle.Tips, Difficulty = e.Difficulty }
                    : e)
                .ToList();
        }
        foreach (var extra in TargetedMoves())
            if (routine.All(e => !string.Equals(e.Title, extra.Title, StringComparison.OrdinalIgnoreCase)))
                routine.Add(extra);

        // The same move can end up twice after a swap (e.g. two squats): keep the first
        Routine = routine.GroupBy(e => e.Title.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

        Moves.Clear();
        for (var i = 0; i < Routine.Count; i++)
            Moves.Add(new StretchMoveItem(Routine[i], i));

        var totalSeconds = Routine.Sum(e => StretchTiming.MoveSeconds(e) + StretchTiming.TransitionSeconds);
        DurationText = $"{Math.Max(1, (int)Math.Ceiling(totalSeconds / 60.0))} min";
        MovesText = $"{Routine.Count} {(IsPostRun ? "stretches" : "moves")}";
    }
}

public class StretchMoveItem
{
    public StretchMoveItem(Exercise exercise, int index)
    {
        Exercise = exercise;
        Index = index;
    }

    public Exercise Exercise { get; }
    public int Index { get; }
    public int Number => Index + 1;
    public bool IsFirst => Index == 0;
    public string Title => Exercise.Title;
    public string Focus => Exercise.Focus;

    // "30s" -> "30 sec", "30s each leg" -> "30 sec / leg", "8 each leg" -> "8 / leg", "10 reps" -> "10 reps"
    public string AmountText
    {
        get
        {
            var d = Exercise.Description.Trim();
            var m = Regex.Match(d, "^(\\d+)\\s*s$", RegexOptions.IgnoreCase);
            if (m.Success) return $"{m.Groups[1].Value} sec";
            m = Regex.Match(d, "^(\\d+)\\s*s\\s+each\\s+(\\w+)$", RegexOptions.IgnoreCase);
            if (m.Success) return $"{m.Groups[1].Value} sec / {m.Groups[2].Value}";
            m = Regex.Match(d, "^(\\d+)\\s*each\\s+(\\w+)$", RegexOptions.IgnoreCase);
            if (m.Success) return $"{m.Groups[1].Value} / {m.Groups[2].Value}";
            return d;
        }
    }
}

public static class StretchTiming
{
    public const int TransitionSeconds = 15;

    // Timed holds start with a number of seconds, e.g. "30s" or "45s each leg".
    public static bool IsTimed(Exercise e) => Regex.IsMatch(e.Description.Trim(), @"^\d+\s*s\b", RegexOptions.IgnoreCase);

    public static bool IsRepBased(Exercise e)
    {
        if (IsTimed(e)) return false;
        var amount = e.Description.ToLowerInvariant();
        return amount.Contains("rep") || amount.Contains("each");
    }

    // Timed holds done once per side ("30s each leg") - the session switches sides halfway.
    public static bool IsPerSideHold(Exercise e) => IsTimed(e) && e.Description.ToLowerInvariant().Contains("each");

    // Seconds a move takes: timed holds use their duration, reps take ~3s each (doubled for "each leg").
    public static int MoveSeconds(Exercise e)
    {
        var amount = e.Description.ToLowerInvariant();
        var n = int.TryParse(Regex.Match(amount, @"\d+").Value, out var v) ? v : 0;
        var sides = amount.Contains("each") ? 2 : 1;

        if (IsRepBased(e))
            return Math.Max(10, n * 3 * sides);
        return Math.Max(10, n * sides);
    }
}
