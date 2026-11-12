using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.Services;

// Spoken coaching during a run.
//  - Splits: distance, time, last split's pace and trend, heart rate. The numbers are worked out here,
//    never by the AI, so they're always right.
//  - One short tip after each split: from the AI when it answers within a few seconds, otherwise a
//    built-in tip picked for the situation (slowing down, speeding up, heart rate high, easy day).
//  - Warnings: heart rate very high, or a split far faster than usual on an easy day / raised risk.
// Everything goes through one queue so voices never overlap, and music is lowered while it speaks.
public sealed partial class VoiceCoach
{
    // ---------- Settings ----------

    private const string EnabledKey = "coach_enabled";
    private const string IntervalKey = "coach_interval_km";
    private const string AiTipsKey = "coach_ai_tips";

    public static bool Enabled
    {
        get => Get(() => Preferences.Default.Get(EnabledKey, true), true);
        set => Try(() => Preferences.Default.Set(EnabledKey, value));
    }

    // 0.5, 1 or 2 km between announcements
    public static double IntervalKm
    {
        get => Get(() => Preferences.Default.Get(IntervalKey, 1.0), 1.0) is var v && v is 0.5 or 1.0 or 2.0 ? v : 1.0;
        set => Try(() => Preferences.Default.Set(IntervalKey, value));
    }

    public static bool AiTips
    {
        get => Get(() => Preferences.Default.Get(AiTipsKey, true), true);
        set => Try(() => Preferences.Default.Set(AiTipsKey, value));
    }

    // ---------- Tuning ----------

    private static readonly TimeSpan AiTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(20);   // drop cues that waited too long
    private static readonly TimeSpan HeartRateWarningGap = TimeSpan.FromMinutes(3);
    private const double HighHeartRateShare = 0.92;      // of estimated max heart rate
    private const double MuchFasterShare = 0.80;         // split pace under 80% of usual = 20%+ faster
    private const double TrendSeconds = 8;               // pace changes smaller than this count as steady

    private readonly OpenRouterService _ai;
    private readonly InjuryRiskService _risk;
    private readonly SemaphoreSlim _speech = new(1, 1);
    private CancellationTokenSource _runCts = new();

    // Per run
    private double _intervalKm = 1;
    private double _nextSplitKm;
    private double _lastSplitKm;
    private TimeSpan _lastSplitTime;
    private double? _previousSplitPace;   // min/km
    private double? _usualPace;           // min/km, from earlier runs
    private int _maxHeartRate = 190;
    private bool _easySession;
    private bool _warnedFast;
    private DateTime _lastHeartRateWarning = DateTime.MinValue;

    public VoiceCoach(OpenRouterService ai, InjuryRiskService risk)
    {
        _ai = ai;
        _risk = risk;
    }

    // ---------- Run lifecycle ----------

    public void BeginRun(IEnumerable<RunSession> history, bool easySession)
    {
        _runCts.Cancel();
        _runCts = new CancellationTokenSource();

        _intervalKm = IntervalKm;
        _nextSplitKm = _intervalKm;
        _lastSplitKm = 0;
        _lastSplitTime = TimeSpan.Zero;
        _previousSplitPace = null;
        _easySession = easySession;
        _warnedFast = false;
        _lastHeartRateWarning = DateTime.MinValue;
        // Each run starts with all tips and themes available again
        _said.Clear();
        _recentThemes.Clear();

        // Usual pace: median of recent runs of 1 km or more
        var paces = history.Where(r => r.DistanceKm >= 1 && r.Duration.TotalMinutes > 0)
                           .OrderByDescending(r => r.LocalStartTime).Take(10)
                           .Select(r => r.Duration.TotalMinutes / r.DistanceKm)
                           .Where(p => p is > 2.5 and < 15).OrderBy(p => p).ToList();
        _usualPace = paces.Count >= 3 ? paces[paces.Count / 2] : null;

        var highest = history.Where(r => r.MaxHeartRate.HasValue).Select(r => r.MaxHeartRate!.Value).DefaultIfEmpty().Max();
        _maxHeartRate = TrainingAnalytics.EstimateMaxHeartRate(null, highest > 0 ? highest : null);
    }

    public void AnnounceStart() => Say(_easySession
        ? "Run started. Easy session today, keep a relaxed, conversational pace."
        : "Run started. Have a great run.");

    public void AnnouncePaused() => Say("Run paused.");

    public void AnnounceResumed() => Say("Resuming your run.");

    public void AnnounceFinish(double km, TimeSpan elapsed)
    {
        // Pending split cues are no longer useful once the run is over
        _runCts.Cancel();
        _runCts = new CancellationTokenSource();
        if (km < 0.05) { Say("Run stopped."); return; }
        var pace = elapsed.TotalMinutes / km;
        Say($"Run complete. {SpokenKm(km)} in {SpokenTime(elapsed)}. Average pace {SpokenPace(pace)}. Great work.");
    }

    // ---------- During the run ----------

    // Called on every location update; announces a split when the next interval is reached
    public void OnProgress(double km, TimeSpan elapsed, int? heartRate)
    {
        if (!Enabled || km < _nextSplitKm - 0.0001) return;

        var splitKm = km - _lastSplitKm;
        var splitPace = splitKm > 0.05 ? (elapsed - _lastSplitTime).TotalMinutes / splitKm : (double?)null;
        var trend = Trend(splitPace, _previousSplitPace);
        var hadPrevious = _previousSplitPace != null;   // the first split has nothing to compare with

        var mark = _nextSplitKm;
        _lastSplitKm = km;
        _lastSplitTime = elapsed;
        _previousSplitPace = splitPace ?? _previousSplitPace;
        while (_nextSplitKm <= km + 0.0001) _nextSplitKm += _intervalKm;

        // The numbers, worked out here
        var parts = new List<string> { $"{SpokenKm(mark)}.", $"Time {SpokenTime(elapsed)}." };
        if (splitPace is double p && p is > 2 and < 30)
        {
            var label = _intervalKm == 1 ? "Last kilometre" : "Last split";
            parts.Add($"{label} {SpokenPace(p)}{TrendWords(trend, hadPrevious)}.");
        }
        if (heartRate is int bpm) parts.Add($"Heart rate {bpm}.");

        var token = _runCts.Token;
        _ = SpeakSplitAsync(string.Join(" ", parts), mark, splitPace, trend, heartRate, token);
    }

    // Called whenever a fresh heart rate reading arrives
    public void OnHeartRate(int bpm)
    {
        if (!Enabled || bpm < HighHeartRateShare * _maxHeartRate) return;
        if (DateTime.UtcNow - _lastHeartRateWarning < HeartRateWarningGap) return;
        _lastHeartRateWarning = DateTime.UtcNow;
        Say("Your heart rate is very high. Ease off for a moment and let your breathing settle.");
    }

    private async Task SpeakSplitAsync(string numbers, double km, double? splitPace, int trend, int? heartRate, CancellationToken token)
    {
        await SpeakAsync(numbers, token);

        // Much faster than usual on a day that should be easy: say so instead of a tip
        var raisedRisk = _risk.Current is { HasEnoughData: true, Level: RiskLevel.High or RiskLevel.Moderate };
        if (!_warnedFast && splitPace is double p && _usualPace is double usual && p < usual * MuchFasterShare
            && (_easySession || raisedRisk))
        {
            _warnedFast = true;
            await SpeakAsync("That was much faster than your usual pace. Ease back, today is about staying injury free.", token);
            return;
        }

        var tip = await TipAsync(km, trend, heartRate, raisedRisk, token);
        if (!string.IsNullOrWhiteSpace(tip)) await SpeakAsync(tip, token);
    }

    // ---------- Tips ----------

    // A different angle for each tip, so the AI doesn't keep giving the same kind of cue
    private static readonly string[] Themes =
    {
        "breathing rhythm",
        "running tall with good posture",
        "relaxed arm swing",
        "quick, light steps (cadence)",
        "relaxing the face, hands and shoulders",
        "staying present and focused on this moment",
        "pure encouragement and praise, no technique",
        "celebrating how far they've already come",
        "looking ahead to the next stretch with confidence",
        "landing softly under the hips",
        "enjoying the run and the surroundings",
        "mental toughness and self-belief",
    };

    private readonly Random _random = new();
    private readonly List<string> _said = new();       // tips spoken this run
    private readonly Queue<int> _recentThemes = new();

    private async Task<string?> TipAsync(double km, int trend, int? heartRate, bool raisedRisk, CancellationToken token)
    {
        var effort = heartRate is int bpm ? Effort(bpm) : null;

        if (AiTips)
        {
            try
            {
                var theme = NextTheme();
                var recent = _said.TakeLast(4).ToList();
                var prompt =
                    "You are a warm, upbeat running coach speaking into the runner's earphones mid-run. " +
                    $"They have just passed {km:0.#} km. Their pace is {TrendPlain(trend)}" +
                    (effort != null ? $" and their effort feels {effort}" : "") + ". " +
                    (_easySession ? "Today is an easy session. " : "") +
                    $"Give ONE fresh spoken cue of at most 15 words, focused on: {theme}. " +
                    "Vary your wording and sentence style; be specific, not generic. " +
                    (recent.Count > 0
                        ? "Do NOT repeat or rephrase any of these earlier cues: " + string.Join(" | ", recent) + ". "
                        : "") +
                    "Speak to them as \"you\". No numbers, no names, no emojis, no quotes, no lists.";
                var context = _risk.GetCoachPromptContext();
                if (context.Length > 0) prompt += " " + context;

                var aiTask = _ai.GetCoachingCueAsync(prompt);
                var finished = await Task.WhenAny(aiTask, Task.Delay(AiTimeout, token));
                // An answer that's close to something already said this run is skipped
                if (finished == aiTask && Clean(await aiTask) is { Length: > 0 } cue && !TooSimilar(cue))
                    return Remember(cue);
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Coach AI tip failed: {ex.Message}"); }
        }

        return Remember(BuiltInTip(trend, effort, raisedRisk));
    }

    // Random theme, avoiding the last few used
    private string NextTheme()
    {
        var options = Enumerable.Range(0, Themes.Length).Where(i => !_recentThemes.Contains(i)).ToList();
        var pick = options[_random.Next(options.Count)];
        _recentThemes.Enqueue(pick);
        while (_recentThemes.Count > 5) _recentThemes.Dequeue();
        return Themes[pick];
    }

    private string Remember(string tip)
    {
        _said.Add(tip);
        return tip;
    }

    // Shares most of its words with a tip already spoken this run
    private bool TooSimilar(string cue)
    {
        var words = Words(cue);
        if (words.Count == 0) return true;
        return _said.Any(s =>
        {
            var other = Words(s);
            var overlap = words.Intersect(other).Count();
            return overlap / (double)Math.Max(1, Math.Min(words.Count, other.Count)) >= 0.6;
        });
    }

    private static HashSet<string> Words(string text) =>
        text.ToLowerInvariant()
            .Split(new[] { ' ', ',', '.', '!', '?', ';', ':', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 3)     // ignore "you", "and", "the"…
            .ToHashSet();

    // Built-in tips for when the AI is off, offline or slow. Random, never the same one twice in a run.
    private string BuiltInTip(int trend, string? effort, bool raisedRisk)
    {
        var pool =
            effort is "very hard" ? HardEffortTips
            : _easySession || raisedRisk ? EasyDayTips
            : trend > 0 ? SlowingTips
            : trend < 0 ? FasterTips
            : SteadyTips;

        // Half the time, mix in plain encouragement so it isn't always technique
        if (effort is not "very hard" && _random.Next(2) == 0) pool = pool.Concat(EncouragementTips).ToArray();

        var fresh = pool.Where(t => !_said.Contains(t)).ToList();
        if (fresh.Count == 0) fresh = EncouragementTips.Where(t => !_said.Contains(t)).ToList();
        if (fresh.Count == 0) fresh = pool.ToList();   // a very long run has heard them all
        return fresh[_random.Next(fresh.Count)];
    }

    private static readonly string[] HardEffortTips =
    {
        "Breathe out fully and let your shoulders drop.",
        "Ease off a little. Smooth and controlled beats fast and tense.",
        "Back off the pace until your breathing settles.",
        "Slow down for a minute. There's no prize for redlining.",
        "Relax your jaw and hands, and let the effort come down.",
        "Take a few deep breaths and shorten your stride.",
    };

    private static readonly string[] EasyDayTips =
    {
        "Keep it easy. You should be able to talk in full sentences.",
        "Relaxed effort today. Let the run feel comfortable.",
        "Easy days build the engine. Hold back and enjoy it.",
        "If you're breathing hard, slow down. Easy is the goal today.",
        "Gentle pace, happy legs. That's exactly right today.",
        "Run like you could keep going all day.",
        "Save the speed for another day. Today is about recovery.",
    };

    private static readonly string[] SlowingTips =
    {
        "Shorten your stride and keep your arms relaxed to hold your rhythm.",
        "Stay tall, light quick steps. You've got this.",
        "Drive your arms a little and your legs will follow.",
        "Lift your chest and look ahead, not down.",
        "Find your rhythm again: breathe in for three steps, out for three.",
        "Small, quick steps. Let the ground roll under you.",
        "Tired is normal. Stay smooth and keep moving forward.",
    };

    private static readonly string[] FasterTips =
    {
        "Strong split. Keep it controlled so you finish well.",
        "Nice pick-up. Stay relaxed through your shoulders.",
        "Great speed. Make sure you can hold it.",
        "Looking fast. Keep your breathing steady.",
        "Good push. Stay light and don't overstride.",
        "That's a strong kilometre. Settle into it.",
    };

    private static readonly string[] SteadyTips =
    {
        "Nice and steady. Stay tall and light on your feet.",
        "Good rhythm. Keep your breathing calm and even.",
        "Looking good. Relax your hands and keep moving forward.",
        "Steady pace, steady mind. You're running well.",
        "Let your arms swing forward and back, not across your body.",
        "Land softly, right under your hips.",
        "Check in: shoulders down, hands loose, face relaxed.",
        "Consistent and controlled. That's how runs are built.",
    };

    private static readonly string[] EncouragementTips =
    {
        "You're doing great. Keep it going.",
        "Every step is making you stronger.",
        "Be proud of this run. You showed up.",
        "You've got more in you than you think.",
        "This is your run. Own it.",
        "Look how far you've come already.",
        "Strong legs, strong mind. Keep going.",
        "One step at a time. You're nailing it.",
        "Future you will thank you for this run.",
        "Smile for a second. It really does make running feel easier.",
    };

    // Heart rate as a feeling, for the AI prompt and built-in tips
    private string Effort(int bpm)
    {
        var share = (double)bpm / _maxHeartRate;
        return share >= 0.9 ? "very hard"
             : share >= TrainingAnalytics.PeakFrom ? "hard"
             : share >= TrainingAnalytics.CardioFrom ? "moderate"
             : "easy";
    }

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Replace("*", "").Replace("\"", "").Replace("\n", " ").Trim();
        return t.Length > 160 ? null : t;   // a rambling answer isn't a mid-run cue
    }

    // ---------- Speech ----------

    private void Say(string text)
    {
        if (!Enabled) return;
        _ = SpeakAsync(text, _runCts.Token);
    }

    public static async Task TestAsync()
    {
        var coach = new VoiceCoach(new OpenRouterService(), InjuryRiskService.Instance);
        await coach.SpeakAsync("Two kilometres. Time 12 minutes 30 seconds. Last kilometre 6 minutes 5 seconds per kilometre, 8 seconds faster. Nice and steady.", CancellationToken.None);
    }

    private async Task SpeakAsync(string text, CancellationToken token)
    {
        var queuedAt = DateTime.UtcNow;
        try
        {
            await _speech.WaitAsync(token);
        }
        catch (OperationCanceledException) { return; }

        try
        {
            if (token.IsCancellationRequested || DateTime.UtcNow - queuedAt > StaleAfter) return;
            DuckMusic();
            await TextToSpeech.Default.SpeakAsync(text, new SpeechOptions { Volume = 1.0f }, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Coach speech failed: {ex.Message}"); }
        finally
        {
            RestoreMusic();
            _speech.Release();
        }
    }

    // Lower other audio (music, podcasts) while speaking: Android only
    static partial void DuckMusic();
    static partial void RestoreMusic();

    // ---------- Spoken numbers ----------

    // -1 faster, +1 slower, 0 steady (pace is min/km, so a bigger number is slower)
    private static int Trend(double? pace, double? previous)
    {
        if (pace is not double p || previous is not double q) return 0;
        var diffSeconds = (p - q) * 60;
        return Math.Abs(diffSeconds) < TrendSeconds ? 0 : Math.Sign(diffSeconds);
    }

    private static string TrendWords(int trend, bool hadPrevious) =>
        !hadPrevious ? ""
        : trend == 0 ? ", steady"
        : trend < 0 ? ", faster than the one before"
        : ", a bit slower than the one before";

    private static string TrendPlain(int trend) => trend switch
    {
        < 0 => "getting faster",
        > 0 => "slowing down a little",
        _ => "steady",
    };

    private static string SpokenKm(double km) =>
        Math.Abs(km - Math.Round(km)) < 0.05
            ? $"{Math.Round(km):0} {(Math.Round(km) == 1 ? "kilometre" : "kilometres")}"
            : $"{km:0.#} kilometres";

    private static string SpokenTime(TimeSpan t)
    {
        var parts = new List<string>();
        if (t.Hours > 0) parts.Add($"{t.Hours} {(t.Hours == 1 ? "hour" : "hours")}");
        if (t.Minutes > 0) parts.Add($"{t.Minutes} {(t.Minutes == 1 ? "minute" : "minutes")}");
        if (t.Hours == 0 && t.Seconds > 0) parts.Add($"{t.Seconds} {(t.Seconds == 1 ? "second" : "seconds")}");
        return parts.Count > 0 ? string.Join(" ", parts) : "0 seconds";
    }

    private static string SpokenPace(double minPerKm)
    {
        var t = TimeSpan.FromMinutes(minPerKm);
        var minutes = (int)t.TotalMinutes;
        return t.Seconds == 0
            ? $"{minutes} minutes per kilometre"
            : $"{minutes} minutes {t.Seconds} seconds per kilometre";
    }

    private static T Get<T>(Func<T> read, T fallback)
    {
        try { return read(); } catch { return fallback; }
    }

    private static void Try(Action action)
    {
        try { action(); } catch { }
    }
}
