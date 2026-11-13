using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.Services;

// App-facing entry point for the injury risk feature: feeds runs into the engine, keeps the
// assessments on the device, raises HIGH alerts and hands the current risk to the training
// plan, recommendations and voice coach. All guidance is non-clinical.
public class InjuryRiskService
{
    public const string NotificationsPreferenceKey = "injury_risk_notifications";
    private const string NotificationPermissionAskedKey = "injury_risk_notification_permission_asked";

    private readonly IInjuryRiskModel _model;
    private readonly InjuryRiskConfig _config;
    private readonly InjuryRiskStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public InjuryRiskService() : this(new InjuryRiskEngine(), InjuryRiskConfig.Default, new InjuryRiskStore()) { }

    public InjuryRiskService(IInjuryRiskModel model, InjuryRiskConfig config, InjuryRiskStore store)
    {
        _model = model;
        _config = config;
        _store = store;
    }

    // Shared instance for code that isn't created through DI (view models built with `new`, the background worker)
    public static InjuryRiskService Instance =>
        MauiProgram.Services?.GetService(typeof(InjuryRiskService)) as InjuryRiskService ?? _fallback.Value;
    private static readonly Lazy<InjuryRiskService> _fallback = new(() => new InjuryRiskService());

    public RiskAssessment? Current { get; private set; }

    public event Action<RiskAssessment>? AssessmentChanged;

    public bool NotificationsEnabled
    {
        get => Preferences.Default.Get(NotificationsPreferenceKey, true);
        set => Preferences.Default.Set(NotificationsPreferenceKey, value);
    }

    // The AI coach prompts include the risk level. Always on now that the setting was removed
    // from the Injury risk page (an old "off" choice is ignored, so the AI features keep working).
    // Only the level and pattern names are ever sent, never runs, dates or identity.
    public bool ShareWithCoach
    {
        get => true;
        set { }
    }
    public const string ShareWithCoachPreferenceKey = "injury_risk_share_with_coach";

    // ---------- Recalculation ----------

    // After a run is saved, edited or deleted, or the history is (re)loaded
    public async Task<RiskAssessment> RecalculateAsync(IEnumerable<RunSession> runs)
    {
        var runList = runs.ToList();
        // Reminders read this copy in the background, when the server may be out of reach
        NotificationService.RememberRuns(runList);
        var inputs = runList.Select(ToInput).Where(r => r != null).Select(r => r!).ToList();
        await _gate.WaitAsync();
        try
        {
            var state = await _store.LoadAsync();
            state.Runs = inputs;
            return await AssessAndSaveAsync(state);
        }
        finally { _gate.Release(); }
    }

    // Once a day from the background, so the risk drops after rest days without opening the app
    public async Task<RiskAssessment?> EvaluateDailyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var state = await _store.LoadAsync();
            if (state.Runs.Count == 0 && state.History.Count == 0) return null;
            return await AssessAndSaveAsync(state);
        }
        finally { _gate.Release(); }
    }

    public async Task<RiskAssessment?> GetCurrentAsync()
    {
        if (Current != null && Current.Day == DateTime.Today) return Current;
        var state = await _store.LoadAsync();
        // A stale assessment from an earlier day gets re-run against today's date
        if (state.History.Count > 0 && state.History[^1].Day != DateTime.Today)
            return await EvaluateDailyAsync();
        Current = state.History.LastOrDefault();
        _easySessionToday = state.EasySessionDay == DateTime.Today;
        return Current;
    }

    // Oldest first, for the trend chart
    public async Task<IReadOnlyList<RiskAssessment>> GetHistoryAsync(int days)
    {
        var state = await _store.LoadAsync();
        var from = DateTime.Today.AddDays(-(days - 1));
        return state.History.Where(h => h.Day >= from).OrderBy(h => h.Day).ToList();
    }


    // On sign out: nothing about the previous user's training stays on the device
    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _store.Delete();
            Preferences.Default.Remove(AiSummaryCacheKey);
            Preferences.Default.Remove(AiSuggestionCacheKey);
            Current = null;
        }
        finally { _gate.Release(); }
    }

    private async Task<RiskAssessment> AssessAndSaveAsync(InjuryRiskState state)
    {
        var nowUtc = DateTime.UtcNow;
        var today = DateTime.Today;

        // Retention: keep only what the engine and the trend chart need
        var keepFrom = nowUtc.AddDays(-_config.HistoryRetentionDays);
        state.Runs = state.Runs.Where(r => r.StartUtc >= keepFrom).ToList();
        state.History = state.History.Where(h => h.Day >= today.AddDays(-_config.HistoryRetentionDays)).ToList();

        var samples = RunSampleSanitizer.Clean(state.Runs, TimeZoneInfo.Local, nowUtc, _config);
        var assessment = _model.Assess(samples, today, nowUtc);

        var previous = state.History.LastOrDefault();

        state.History.RemoveAll(h => h.Day == today);
        state.History.Add(assessment);

        if (assessment.Level == RiskLevel.High && previous?.Level != RiskLevel.High)
            MaybeNotifyHigh(state, assessment, nowUtc);

        await _store.SaveAsync(state);

        Current = assessment;
        _easySessionToday = state.EasySessionDay == today;
        try { AssessmentChanged?.Invoke(assessment); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        return assessment;
    }

    // ---------- Alerts ----------

    private void MaybeNotifyHigh(InjuryRiskState state, RiskAssessment a, DateTime nowUtc)
    {
        if (!NotificationsEnabled) return;
        if (state.LastHighAlertUtc is DateTime last && (nowUtc - last).TotalHours < _config.HighAlertCooldownHours) return;
        if (!InjuryRiskPlatform.CanPostNotifications()) return;

        var reasons = a.FlaggedFactors.Take(2).Select(f => f.Name.ToLowerInvariant()).ToList();
        var body = "Your recent training shows patterns linked to a higher chance of overuse injury" +
                   (reasons.Count > 0 ? $" ({string.Join(", ", reasons)})" : "") +
                   ". Consider a rest day or an easy run.\n\n" + RiskGuidance.Disclaimer;
        InjuryRiskPlatform.ShowHighRiskNotification("Injury risk is high", body);
        NotificationInbox.Add("⚠️", "Injury risk is high", body, "//injuryrisk");
        state.LastHighAlertUtc = nowUtc;
    }

    // Asks for the Android 13+ notification permission once, from a screen that explains why
    public async Task RequestNotificationPermissionOnceAsync()
    {
        try
        {
            if (!NotificationsEnabled || Preferences.Default.Get(NotificationPermissionAskedKey, false)) return;
            Preferences.Default.Set(NotificationPermissionAskedKey, true);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                await Permissions.RequestAsync<Permissions.PostNotifications>();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Notification permission error: {ex.Message}");
        }
    }

    public async Task<bool> EnableNotificationsAsync(bool enabled)
    {
        NotificationsEnabled = enabled;
        if (!enabled || !OperatingSystem.IsAndroidVersionAtLeast(33)) return enabled;
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<Permissions.PostNotifications>();
            return status == PermissionStatus.Granted;
        }
        catch { return false; }
    }

    // ---------- Pre-run ----------

    public async Task MarkEasySessionAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var state = await _store.LoadAsync();
            state.EasySessionDay = DateTime.Today;
            await _store.SaveAsync(state);
            _easySessionToday = true;
        }
        finally { _gate.Release(); }
    }

    private bool _easySessionToday;
    public bool EasySessionChosenToday => _easySessionToday;

    // ---------- Integrations ----------

    // Adaptive training plan: how to scale / swap the next planned session
    public TrainingAdjustment GetTrainingAdjustment() => RiskGuidance.Adjustment(Current);

    // Recommendation system: level + contributing factors, no personal data
    public RiskContext GetRecommendationContext() => RiskGuidance.Context(Current);

    // Voice coach: one line to add to the live prompt (empty when risk is low)
    public string GetCoachPromptContext() =>
        ShareWithCoach ? RiskGuidance.CoachPromptContext(RiskGuidance.Context(Current), _easySessionToday) : "";

    // AI summary for the injury risk page. Cached per assessment (day + score + patterns), so the
    // AI is called at most once each time the risk actually changes. Null when sharing with the AI
    // is off, there isn't enough data yet, or the AI couldn't be reached.
    private const string AiSummaryCacheKey = "injury_risk_ai_summary";
    public async Task<string?> GetAiSummaryAsync(OpenRouterService ai)
    {
        var a = Current;
        if (a == null || !a.HasEnoughData || !ShareWithCoach) return null;

        var ctx = RiskGuidance.Context(a);
        // "v2": answers saved before the shared weekly limit was added are asked again
        var cacheId = $"v2|{a.Day:yyyy-MM-dd}|{a.Score}|{string.Join(",", ctx.Factors)}";
        var cached = Preferences.Default.Get(AiSummaryCacheKey, "");
        if (cached.StartsWith(cacheId + "\n")) return cached[(cacheId.Length + 1)..];

        var text = (await ai.GetCoachingCueAsync(RiskGuidance.SummaryPrompt(ctx, RiskGuidance.WeeklyTargetKm(a) != null)))?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Replace("**", "").Replace("*", "");   // in case the model adds markdown anyway
        Preferences.Default.Set(AiSummaryCacheKey, cacheId + "\n" + text);
        return text;
    }

    // AI pick for today's session, chosen from the rule-checked safe options (distances stay
    // rule-based). Cached per assessment and option set, so the pick doesn't change on every visit.
    // Null when sharing is off, there isn't enough data, the AI couldn't be reached, or it answered
    // with something that isn't one of the options.
    private const string AiSuggestionCacheKey = "injury_risk_ai_suggestion";
    public async Task<SuggestedSession?> GetAiSessionAsync(OpenRouterService ai, IReadOnlyList<SuggestedSession> options, RunnerProfile? profile = null)
    {
        var a = Current;
        if (a == null || !a.HasEnoughData || !ShareWithCoach || options.Count == 0) return null;

        var ctx = RiskGuidance.Context(a);
        // "v3": includes the experience level, so a beginner who becomes a regular runner gets a fresh pick
        var cacheId = $"v3|{a.Day:yyyy-MM-dd}|{a.Score}|{string.Join(",", ctx.Factors)}|{string.Join(",", options.Select(o => o.Kind))}|{profile?.Experience}";
        var cached = Preferences.Default.Get(AiSuggestionCacheKey, "");
        if (cached.StartsWith(cacheId + "\n"))
            return RiskGuidance.ParseSessionChoice(cached[(cacheId.Length + 1)..], options);

        var response = await ai.GetCoachingCueAsync(RiskGuidance.SessionChoicePrompt(a, options, profile));
        var choice = RiskGuidance.ParseSessionChoice(response, options);
        if (choice == null) return null;
        Preferences.Default.Set(AiSuggestionCacheKey, cacheId + "\n" + response);
        return choice;
    }

    // ---------- Mapping ----------

    private static RunInput? ToInput(RunSession run)
    {
        if (run.DistanceKm <= 0 || run.Duration.TotalSeconds <= 0) return null;
        var startUtc = run.LocalStartTime.ToUniversalTime();
        return new RunInput(startUtc, run.DistanceKm, run.Duration.TotalMinutes / run.DistanceKm, run.AvgHeartRate);
    }
}
