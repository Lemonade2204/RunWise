using CommunityToolkit.Mvvm.ComponentModel;
using RunWise.Controls;
using RunWise.Services;
using RunWise.Services.InjuryRisk;
using System.Collections.ObjectModel;

namespace RunWise.ViewModels;

public partial class InjuryRiskViewModel : ObservableObject
{
    private const int TrendDays = 28;
    private readonly InjuryRiskService _risk = InjuryRiskService.Instance;
    private bool _loading;

    public RiskCardViewModel Card { get; } = new(null, tappable: false);
    public ObservableCollection<RiskFactorItem> Factors { get; } = new();
    public ObservableCollection<RecommendedAction> Actions { get; } = new();
    public RiskTrendChartDrawable TrendChart { get; } = new();

    public event Action? ChartUpdated;

    public string Disclaimer => RiskGuidance.Disclaimer;

    [ObservableProperty] private string updatedText = "";
    [ObservableProperty] private string trendDescription = "";
    [ObservableProperty] private bool showHeartRateHint;
    [ObservableProperty] private bool showNotEnoughData;
    [ObservableProperty] private bool notificationsEnabled;
    [ObservableProperty] private bool notificationsBlocked;
    [ObservableProperty] private bool shareWithCoach;

    // Today's suggested session (from the risk-based training adjustment)
    [ObservableProperty] private string suggestionTitle = "";
    [ObservableProperty] private string suggestionDetail = "";
    [ObservableProperty] private Color suggestionAccent = Color.FromArgb("#4A6CF7");
    [ObservableProperty] private Color suggestionSoft = Color.FromArgb("#E8EDFF");
    [ObservableProperty] private bool suggestionByAi;
    [ObservableProperty] private bool suggestionLoading;
    private IReadOnlyList<SuggestedSession>? _options;

    // AI summary card
    [ObservableProperty] private bool showAiSummary;
    [ObservableProperty] private bool aiSummaryLoading;
    [ObservableProperty] private string aiSummary = "";

    private static OpenRouterService? _ai;

    public async Task LoadAsync()
    {
        _loading = true;
        try
        {
            var tracker = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            var runs = await tracker.GetAllRunsAsync();
            var current = await _risk.GetCurrentAsync();
            if (current == null)
            {
                // First visit: build the assessment from the run history
                current = await _risk.RecalculateAsync(runs);
            }

            // Personalised by experience (run history) and heart-rate targets (age / past runs)
            _profile = await BuildProfileAsync(runs);
            var options = RiskGuidance.SessionOptions(current, TypicalRunKm(runs), _profile);

            var history = await _risk.GetHistoryAsync(TrendDays);

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                Card.Apply(current);
                UpdatedText = $"Updated {current.TimestampUtc.ToLocalTime():MMM d, h:mm tt}";
                ShowNotEnoughData = !current.HasEnoughData;
                ShowHeartRateHint = current.HasEnoughData && !current.UsedHeartRate;

                Factors.Clear();
                foreach (var f in current.Factors.OrderByDescending(f => f.Points))
                    Factors.Add(ToItem(f, current.Metrics));

                Actions.Clear();
                foreach (var a in RiskGuidance.Actions(current)) Actions.Add(a);

                TrendChart.FirstDay = DateTime.Today.AddDays(-(TrendDays - 1));
                TrendChart.Days = TrendDays;
                TrendChart.Points = history.Select(h => (h.Day, h.Score, h.Level)).ToList();
                TrendDescription = TrendChart.Describe();
                ChartUpdated?.Invoke();

                NotificationsEnabled = _risk.NotificationsEnabled;
                NotificationsBlocked = NotificationsEnabled && !InjuryRiskPlatform.CanPostNotifications() && DeviceInfo.Platform == DevicePlatform.Android;
                ShareWithCoach = _risk.ShareWithCoach;

                _options = options;
                ShowSuggestion(options[0], byAi: false);
            });

            _ = LoadAiSummaryAsync();
            _ = LoadAiSuggestionAsync();
            await _risk.RequestNotificationPermissionOnceAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Injury risk page failed to load: {ex}");
        }
        finally
        {
            _loading = false;
        }
    }

    async partial void OnNotificationsEnabledChanged(bool value)
    {
        if (_loading) return;
        var allowed = await _risk.EnableNotificationsAsync(value);
        NotificationsBlocked = value && (!allowed || !InjuryRiskPlatform.CanPostNotifications()) && DeviceInfo.Platform == DevicePlatform.Android;
    }

    partial void OnShareWithCoachChanged(bool value)
    {
        if (_loading) return;
        _risk.ShareWithCoach = value;
        _ = LoadAiSummaryAsync();   // turning it off hides the AI summary, turning it on fetches it
        _ = LoadAiSuggestionAsync();
    }

    // Lets the AI choose today's session from the safe options when sharing is on. The rule-based
    // pick shows first and stays if sharing is off or the AI fails or answers with anything else.
    private async Task LoadAiSuggestionAsync()
    {
        var options = _options;
        if (options == null || options.Count == 0) return;

        var eligible = _risk.Current is { HasEnoughData: true } && _risk.ShareWithCoach;
        await MainThread.InvokeOnMainThreadAsync(() => SuggestionLoading = eligible);

        SuggestedSession? choice = null;
        if (eligible)
        {
            try { choice = await _risk.GetAiSessionAsync(_ai ??= new OpenRouterService(), options, _profile); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AI suggestion failed: {ex.Message}"); }
        }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (!ReferenceEquals(options, _options)) return;   // page reloaded meanwhile
            SuggestionLoading = false;
            ShowSuggestion(choice ?? options[0], byAi: choice != null);
        });
    }

    // ---------- Runner profile ----------

    private RunnerProfile? _profile;

    // Experience from the run history; max heart rate from the profile's date of birth and/or the
    // highest heart rate recorded on runs (shared with the Training Plan)
    private static Task<RunnerProfile> BuildProfileAsync(List<RunWise.Models.RunSession> runs) =>
        RunnerProfileLoader.LoadAsync(runs);

    private void ShowSuggestion(SuggestedSession s, bool byAi)
    {
        SuggestionTitle = s.Title;
        SuggestionDetail = s.Detail;
        SuggestionByAi = byAi;
        var (accent, soft) = s.Kind switch
        {
            SessionKind.Rest => ("#1E7A48", "#E4F7EC"),
            SessionKind.Recovery or SessionKind.Easy => ("#8A5300", "#FFF3D6"),
            _ => ("#4A6CF7", "#E8EDFF")
        };
        SuggestionAccent = Color.FromArgb(accent);
        SuggestionSoft = Color.FromArgb(soft);
    }

    private async Task LoadAiSummaryAsync()
    {
        var current = _risk.Current;
        var eligible = current is { HasEnoughData: true } && _risk.ShareWithCoach;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            ShowAiSummary = eligible;
            AiSummaryLoading = eligible;
        });
        if (!eligible) return;

        string? text = null;
        try { text = await _risk.GetAiSummaryAsync(_ai ??= new OpenRouterService()); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AI risk summary failed: {ex.Message}"); }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            AiSummaryLoading = false;
            // No AI answer (offline, rate limit): hide the card, the rule-based sections still explain the score
            ShowAiSummary = !string.IsNullOrWhiteSpace(text);
            AiSummary = text ?? "";
        });
    }

    // Median distance of the runs in the last 28 days, ignoring GPS glitches; 0 when there are none
    private static double TypicalRunKm(IEnumerable<RunWise.Models.RunSession> runs)
    {
        var since = DateTime.Today.AddDays(-28);
        var km = runs
            .Where(r => r.LocalStartTime >= since && r.DistanceKm >= 0.2 && r.DistanceKm <= 120 && r.Duration.TotalMinutes > 0)
            .Where(r => r.Duration.TotalMinutes / r.DistanceKm >= 2.5)   // faster than 2.5 min/km = GPS jump
            .Select(r => r.DistanceKm).OrderBy(d => d).ToList();
        if (km.Count == 0) return 0;
        return km.Count % 2 == 1 ? km[km.Count / 2] : (km[km.Count / 2 - 1] + km[km.Count / 2]) / 2;
    }

    private static RiskFactorItem ToItem(RiskFactor f, TrainingLoadMetrics m)
    {
        var level = f.Severity >= 0.66 ? RiskLevel.High : f.IsFlagged ? RiskLevel.Moderate : RiskLevel.Low;
        var (accent, soft) = f.Scored ? RiskPresentation.Colors(level) : ("#5B6275", "#F1F3F8");
        var status = !f.Scored ? "No data" : f.IsFlagged ? "Flagged" : "OK";
        var summary = RiskGuidance.FactorSummary(f, m);
        return new RiskFactorItem
        {
            Name = f.Name,
            Summary = summary,
            Explanation = f.Explanation,
            PointsText = $"{f.Points:0} of {f.MaxPoints:0} points",
            Progress = f.Severity,
            StatusText = status,
            StatusColor = Color.FromArgb(accent),
            StatusBackground = Color.FromArgb(soft),
            AccessibilityText = $"{f.Name}: {status}. {summary}."
        };
    }
}

// One row of the factor breakdown: name, status and a one-line summary; tap to show the details
public sealed partial class RiskFactorItem : ObservableObject
{
    public required string Name { get; init; }
    public required string Summary { get; init; }
    public required string Explanation { get; init; }
    public required string PointsText { get; init; }
    public required double Progress { get; init; }
    public required string StatusText { get; init; }
    public required Color StatusColor { get; init; }
    public required Color StatusBackground { get; init; }
    public required string AccessibilityText { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron))]
    private bool isExpanded;

    public string Chevron => IsExpanded ? "▴" : "▾";

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;
}
