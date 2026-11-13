namespace RunWise.Services.InjuryRisk;

public enum RecommendedActionKind { RestDay, ReduceVolume, EasyPaceRun, Recovery, KeepGoing }

public sealed record RecommendedAction(RecommendedActionKind Kind, string Title, string Detail);

public sealed record TrainingAdjustment(
    RiskLevel Level,
    double VolumeMultiplier,       // scale planned distance/duration
    bool CapIntensityToEasy,       // no tempo/intervals
    bool SwapForRecoveryRun,       // replace the session with an easy recovery run
    bool SuggestRestDay);

public enum SessionKind { Normal, Easy, Recovery, Rest, Long, Tempo }

public sealed record SuggestedSession(SessionKind Kind, string Title, string Detail);

public sealed record RiskContext(RiskLevel Level, int Score, IReadOnlyList<RiskFactorId> Factors, bool HasEnoughData);

public static class RiskGuidance
{
    public const string Disclaimer =
        "RunWise provides general, non-clinical guidance and does not replace professional medical advice or certified coaching.";

    public static string LevelLabel(RiskLevel level) => level switch
    {
        RiskLevel.High => "High",
        RiskLevel.Moderate => "Moderate",
        _ => "Low"
    };

    public static string Headline(RiskAssessment a)
    {
        if (!a.HasEnoughData && a.Level == RiskLevel.Low) return "Not enough data yet";
        return a.Level switch
        {
            RiskLevel.High => "High injury risk pattern",
            RiskLevel.Moderate => "Moderate injury risk pattern",
            _ => "Low injury risk pattern"
        };
    }

    // One short preventive tip for the dashboard card
    public static string Tip(RiskAssessment a)
    {
        if (!a.HasEnoughData && a.Level == RiskLevel.Low)
            return "Log a few more runs over 2 weeks and RunWise will start spotting training patterns. Build up gradually in the meantime.";

        var top = a.FlaggedFactors.FirstOrDefault();
        if (top == null) return "Your training looks balanced. Keep most runs easy and keep at least one rest day a week.";

        var m = a.Metrics;
        var target = WeeklyTargetKm(a);
        return top.Id switch
        {
            RiskFactorId.InsufficientRecovery =>
                $"You've run {m.ConsecutiveRunDays} days in a row. Plan a rest day soon. Recovery is when your body adapts.",
            RiskFactorId.WeeklySpike when target is double t =>
                $"You ran {m.ThisWeekKm:0.#} km in the last 7 days, up from {m.PreviousWeekKm:0.#} km the week before. " +
                $"Keep the next 7 days to about {t:0} km.",
            RiskFactorId.AcuteChronicRatio when target is double t =>
                $"You ran {m.ThisWeekKm:0.#} km in the last 7 days, well above your usual {m.ChronicWeeklyKm:0.#} km a week. " +
                $"Keep the next 7 days to about {t:0} km.",
            RiskFactorId.LongRunSpike when m.LongestBaselineRunKm > 0 =>
                $"Your {m.LongestRecentRunKm:0.#} km run was well past your usual longest ({m.LongestBaselineRunKm:0.#} km). " +
                $"Keep your next long run under about {m.LongestBaselineRunKm * 1.1:0.#} km.",
            RiskFactorId.IntensityJump when m.RecentPaceMinPerKm is double recent && m.BaselinePaceMinPerKm is double usual =>
                $"Your pace this week ({FormatPace(recent)}) is much faster than your usual {FormatPace(usual)}. " +
                "Make your next run easy, at a pace where you can talk comfortably.",
            RiskFactorId.WeeklySpike or RiskFactorId.AcuteChronicRatio => "Ease back on distance. Aim for weekly increases of about 10% or less.",
            RiskFactorId.LongRunSpike => "Keep your next long run close to your usual longest run.",
            RiskFactorId.IntensityJump => "Make your next run easy, at a pace where you can talk comfortably.",
            RiskFactorId.CardiacStrain => "Take it easy today. Sleep, hydration and an easy pace help your body recover.",
            _ => "Listen to your body and keep your next run easy."
        };
    }

    // One short line per factor for the collapsed breakdown row; the full Explanation shows when expanded
    public static string FactorSummary(RiskFactor f, TrainingLoadMetrics m)
    {
        if (!f.Scored) return "Not enough history to check yet";
        return f.Id switch
        {
            RiskFactorId.AcuteChronicRatio => f.IsFlagged && m.AcuteChronicRatio is double r
                ? $"{r:0.0}× your usual weekly distance" : "Close to your usual weekly distance",
            RiskFactorId.WeeklySpike => f.IsFlagged && m.PreviousWeekKm > 0
                ? $"{m.ThisWeekKm:0.#} km vs {m.PreviousWeekKm:0.#} km the week before" : "Similar to the week before",
            RiskFactorId.LongRunSpike => f.IsFlagged
                ? $"{m.LongestRecentRunKm:0.#} km vs your usual longest {m.LongestBaselineRunKm:0.#} km" : "In line with recent weeks",
            RiskFactorId.InsufficientRecovery => f.IsFlagged
                ? $"{m.ConsecutiveRunDays} days in a row without rest"
                : $"{m.RestDaysLast14} rest {(m.RestDaysLast14 == 1 ? "day" : "days")} in the last 2 weeks",
            RiskFactorId.IntensityJump => f.IsFlagged && m.RecentPaceMinPerKm is double recent && m.BaselinePaceMinPerKm is double usual
                ? $"{(usual - recent) / usual:P0} faster than your usual pace" : "Close to your usual pace",
            RiskFactorId.CardiacStrain => f.IsFlagged ? "Heart rate higher than usual at your pace" : "Heart rate normal for your pace",
            _ => f.IsFlagged ? "Flagged" : "Looks fine"
        };
    }

    private static string FormatPace(double minPerKm)
    {
        var t = TimeSpan.FromMinutes(minPerKm);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00} /km";
    }

    // The one 7-day distance limit that the tip, the actions and today's suggestion all use when
    // weekly distance is the problem: about 10% above last week or your usual week, whichever is lower.
    // Null when neither weekly check is flagged.
    public static double? WeeklyTargetKm(RiskAssessment? a)
    {
        if (a == null || !a.HasEnoughData) return null;
        var m = a.Metrics;
        var flagged = a.FlaggedFactors.Select(f => f.Id).ToHashSet();
        var targets = new List<double>();
        if (flagged.Contains(RiskFactorId.WeeklySpike) && m.PreviousWeekKm > 0) targets.Add(m.PreviousWeekKm * 1.1);
        if (flagged.Contains(RiskFactorId.AcuteChronicRatio) && m.ChronicWeeklyKm > 0) targets.Add(m.ChronicWeeklyKm * 1.1);
        return targets.Count == 0 ? null : Math.Round(targets.Min());
    }

    // Longest single run that still fits the weekly limit, assuming about 3 runs in the next 7 days
    private static double? PerRunCapKm(RiskAssessment? a) =>
        WeeklyTargetKm(a) is double t ? Math.Max(1, Math.Floor(t / 3 * 2) / 2) : null;

    public static IReadOnlyList<RecommendedAction> Actions(RiskAssessment a)
    {
        var actions = new List<RecommendedAction>();
        var flagged = a.FlaggedFactors.Select(f => f.Id).ToHashSet();
        var m = a.Metrics;

        if (a.Level == RiskLevel.High || flagged.Contains(RiskFactorId.InsufficientRecovery))
            actions.Add(new(RecommendedActionKind.RestDay, "Take a rest day",
                "A full day off, or gentle walking, lets tissues recover and adapt."));

        if (WeeklyTargetKm(a) is double target)
            actions.Add(new(RecommendedActionKind.ReduceVolume, "Reduce volume",
                $"You ran {m.ThisWeekKm:0.#} km in the last 7 days. Keep the next 7 days to about {target:0} km, " +
                $"with no single run over about {PerRunCapKm(a):0.#} km. After that, add no more than about 10% a week."));
        else if (flagged.Contains(RiskFactorId.LongRunSpike) && m.LongestBaselineRunKm > 0)
            actions.Add(new(RecommendedActionKind.ReduceVolume, "Shorten your long run",
                $"Keep your next long run under about {m.LongestBaselineRunKm * 1.1:0.#} km, then build it up by no more than 10% at a time."));

        if (a.Level != RiskLevel.Low || flagged.Contains(RiskFactorId.IntensityJump))
            actions.Add(new(RecommendedActionKind.EasyPaceRun, "Run at an easy pace",
                "Keep your next runs conversational. Save speed work for when the risk is low again."));

        if (flagged.Contains(RiskFactorId.CardiacStrain) || a.Level == RiskLevel.High)
            actions.Add(new(RecommendedActionKind.Recovery, "Focus on recovery",
                "Prioritise sleep, hydration, food and light stretching. If you feel pain, dizziness or chest discomfort, stop and talk to a health professional."));

        if (actions.Count == 0)
            actions.Add(new(RecommendedActionKind.KeepGoing, "Keep it up",
                "Build gradually, keep most runs easy and keep at least one rest day a week."));

        return actions;
    }

    public static TrainingAdjustment Adjustment(RiskAssessment? a)
    {
        if (a == null) return new(RiskLevel.Low, 1.0, false, false, false);
        var recoveryFlag = a.FlaggedFactors.Any(f => f.Id == RiskFactorId.InsufficientRecovery);
        return a.Level switch
        {
            RiskLevel.High => new(RiskLevel.High, 0.6, true, true, recoveryFlag),
            RiskLevel.Moderate => new(RiskLevel.Moderate, 0.85, true, false, recoveryFlag),
            _ => new(RiskLevel.Low, 1.0, false, false, false)
        };
    }

    // The rule-based pick for today: the first of the safe options
    public static SuggestedSession SuggestedRun(RiskAssessment? a, double typicalKm, RunnerProfile? profile = null) =>
        SessionOptions(a, typicalKm, profile)[0];

    // Every session that is safe today, with its distance worked out by the rules. The first one is
    // the rule-based pick; the AI may choose any of them but nothing outside this list.
    // typicalKm is the runner's usual run distance (median of recent runs); 0 when unknown, then no distance is shown.
    // profile (optional) personalises it: new runners and beginners get no tempo / long runs, and every
    // session gets a heart-rate target when the max heart rate is known (from age or past runs).
    public static IReadOnlyList<SuggestedSession> SessionOptions(RiskAssessment? a, double typicalKm, RunnerProfile? profile = null)
    {
        var p = profile ?? RunnerProfile.Unknown;

        // When weekly distance is flagged, every run is also capped so it fits the same 7-day limit the tip shows
        var cap = PerRunCapKm(a);
        var budget = WeeklyTargetKm(a) is double t ? $" This fits your limit of about {t:0} km over the next 7 days." : "";
        string Km(double factor, double minKm, double capShare = 1.0)
        {
            if (typicalKm <= 0) return "";
            var km = Math.Round(typicalKm * factor * 2, MidpointRounding.AwayFromZero) / 2;   // nearest 0.5 km
            if (cap is double c) km = Math.Min(km, Math.Floor(c * capShare * 2) / 2);
            return $" · about {Math.Max(minKm, km):0.#} km";
        }

        var options = new List<SuggestedSession>();
        void Add(SessionKind kind, string title, string detail)
        {
            // Every running session gets a personal heart-rate target when the max heart rate is known
            if (options.All(o => o.Kind != kind)) options.Add(new(kind, title, detail + p.HeartRateTarget(kind)));
        }
        void Rest(string why) => Add(SessionKind.Rest, "Rest day", $"Take today off, or go for a gentle walk. {why}");

        if (a == null || !a.HasEnoughData)
        {
            if (p.IsNew)
                Add(SessionKind.Easy, "Easy run-walk" + Km(1.0, 1),
                    "New to running? Alternate 1 minute of gentle running with 1–2 minutes of walking for 20–30 minutes. " +
                    "As it gets easier, run a little longer each time.");
            else
                Add(SessionKind.Easy, "Easy run" + Km(1.0, 1),
                    "Run at a comfortable pace you could hold a conversation at. Build up gradually while RunWise learns your usual training.");
            Rest("Regular rest days help your body adapt as you build up.");
            return options;
        }

        var adj = Adjustment(a);
        if (adj.SuggestRestDay)
            Rest("You've had few rest days lately, and rest is when your body adapts.");

        if (a.Level == RiskLevel.High)
        {
            Add(SessionKind.Recovery, "Recovery run" + Km(adj.VolumeMultiplier, 1, 0.75),
                "Shorter than usual and very easy, no faster than a relaxed jog. Stop if anything hurts." + budget);
            Rest("Your training load is high right now, and rest is when your body adapts.");
            return options;
        }
        if (a.Level == RiskLevel.Moderate)
        {
            Add(SessionKind.Easy, "Easy run" + Km(adj.VolumeMultiplier, 1),
                "A bit shorter than usual, at a conversational pace. Skip intervals and tempo runs until the risk is low again." + budget);
            Add(SessionKind.Recovery, "Recovery run" + Km(0.6, 1, 0.75),
                "Short and very easy, no faster than a relaxed jog." + budget);
            Rest("A day off now helps your risk drop back to low.");
            return options;
        }

        // Low risk: room to progress, but only in steps the risk checks won't flag.
        // New runners don't get long runs yet; only regular runners get tempo (speed) sessions.
        if (!p.IsNew && LongRunKm(a, typicalKm) is double longKm)
            Add(SessionKind.Long, $"Long run · about {longKm:0.#} km",
                $"Your risk is low, so it's a good day to go a little further. Keep it easy and conversational, " +
                $"and stay within about 10% of your longest recent run ({a.Metrics.LongestBaselineRunKm:0.#} km).");
        if (p.IsRegular && TempoIsSafe(a))
            Add(SessionKind.Tempo, "Tempo run" + Km(1.0, 3),
                "Warm up with 10 minutes of easy running, then 15–20 minutes at a comfortably hard pace where you can only speak in short phrases. " +
                "Cool down with 10 easy minutes. Keep your other runs this week easy.");
        Add(SessionKind.Normal, "Your usual run" + Km(1.0, 1),
            p.IsRegular
                ? "Your training looks balanced. Any session is fine; keep most runs easy and keep at least one rest day a week."
                : "You're still building up, so keep it easy and add distance slowly, about 10% a week. Speed work can wait until running feels routine.");
        Add(SessionKind.Easy, "Easy run" + Km(1.0, 1),
            "An easy, conversational run. Most of your running should feel like this.");
        Rest("Even when training is going well, a rest day each week keeps it that way.");
        return options;
    }

    // A long run when there hasn't been one in the last 7 days, sized so neither the long-run check
    // (+10%) nor the weekly load checks would flag it. Null when that leaves no meaningful long run.
    private static double? LongRunKm(RiskAssessment a, double typicalKm)
    {
        var m = a.Metrics;
        var c = InjuryRiskConfig.Default;
        if (typicalKm <= 0 || m.LongestBaselineRunKm <= 0 || m.ChronicWeeklyKm <= 0) return null;
        if (m.ConsecutiveRunDays >= 2) return null;                         // not on tired legs
        if (m.LongestRecentRunKm >= m.LongestBaselineRunKm) return null;   // already did one this week

        var km = Math.Floor(m.LongestBaselineRunKm * c.LongRunStartRatio * 2) / 2;   // round down to 0.5 km
        if (km < typicalKm * 1.2) return null;                              // barely longer than usual: not worth it

        // Swapping a usual run for this one adds (km - typical) to the week
        var weekAfter = m.ThisWeekKm + km;
        if (weekAfter / m.ChronicWeeklyKm >= c.AcwrStart - 0.1) return null;
        if (m.PreviousWeekKm > 0 && weekAfter > Math.Max(m.PreviousWeekKm * (1 + c.WeeklySpikeStartRatio), m.PreviousWeekKm + c.WeeklySpikeMinIncreaseKm))
            return null;
        return km;
    }

    // One quality session when the pace check ran, found nothing, and this week hasn't already been fast
    private static bool TempoIsSafe(RiskAssessment a)
    {
        var m = a.Metrics;
        if (m.RunsThisWeek < 2 || m.ConsecutiveRunDays >= 2) return false;
        var pace = a.Factors.FirstOrDefault(f => f.Id == RiskFactorId.IntensityJump);
        if (pace is not { Scored: true, IsFlagged: false }) return false;
        return m.RecentPaceMinPerKm is double recent && m.BaselinePaceMinPerKm is double usual && recent >= usual * 0.97;
    }

    public static RiskContext Context(RiskAssessment? a) => a == null
        ? new(RiskLevel.Low, 0, Array.Empty<RiskFactorId>(), false)
        : new(a.Level, a.Score, a.FlaggedFactors.Select(f => f.Id).ToList(), a.HasEnoughData);

    // Line added to voice coach prompts. Contains no personal data.
    public static string CoachPromptContext(RiskContext ctx, bool easySessionChosen)
    {
        var parts = new List<string>();
        if (ctx.HasEnoughData && ctx.Level != RiskLevel.Low)
        {
            var reasons = ctx.Factors.Count > 0 ? $" (patterns: {string.Join(", ", ctx.Factors.Select(FactorPhrase))})" : "";
            parts.Add($"The runner's current training-load injury-risk level is {LevelLabel(ctx.Level).ToUpperInvariant()}{reasons}. " +
                      "Be calm and safety-oriented: encourage an easy, conversational pace and relaxed form. Do not push for speed or extra distance. Do not diagnose anything.");
        }
        if (easySessionChosen)
            parts.Add("The runner chose an easy session today, so keep cues about staying relaxed and easy.");
        return string.Join(" ", parts);
    }

    // Prompt for the AI summary on the injury risk page. Same privacy rule as the coach prompt:
    // only the level, score and pattern names, never runs, dates, location or identity.
    public static string SummaryPrompt(RiskContext ctx, bool cutBackDistance = false)
    {
        var patterns = ctx.Factors.Count > 0 ? string.Join(", ", ctx.Factors.Select(FactorPhrase)) : "none";
        return "You are a supportive running coach inside a running app. In 2 or 3 short sentences (under 60 words), " +
               $"explain to a recreational runner why their training-load injury risk is {LevelLabel(ctx.Level).ToUpperInvariant()} " +
               $"(score {ctx.Score} out of 100). Training patterns flagged: {patterns}. " +
               "Use plain, encouraging language and end with one practical suggestion for this week. " +
               (cutBackDistance
                   ? "The app has told them to cut their distance over the next 7 days well below this week's; your suggestion must agree " +
                     "and never suggest holding or increasing distance. "
                   : "") +
               "This is about training load only: do not diagnose, do not mention specific injuries or medical conditions, " +
               "do not mention points or formulas. Plain text only, no markdown, no lists.";
    }

    public static string SessionId(SessionKind kind) => kind switch
    {
        SessionKind.Normal => "usual",
        _ => kind.ToString().ToLowerInvariant()
    };

    private static string SessionDescription(SessionKind kind) => kind switch
    {
        SessionKind.Rest => "rest day, no running (a gentle walk is fine)",
        SessionKind.Recovery => "short, very easy recovery run",
        SessionKind.Easy => "easy run at a conversational pace",
        SessionKind.Long => "long run at an easy pace, a little longer than their recent longest run",
        SessionKind.Tempo => "tempo run: easy warm-up, 15-20 minutes comfortably hard, easy cool-down",
        _ => "their usual run"
    };

    // Prompt asking the AI to choose today's session from the safe options. Same privacy rule as the
    // other prompts: risk level, pattern names and a few yes/no training facts. No distances, paces,
    // dates, location or identity.
    // profile adds only the experience level (never age or heart rate).
    public static string SessionChoicePrompt(RiskAssessment a, IReadOnlyList<SuggestedSession> options, RunnerProfile? profile = null)
    {
        var ctx = Context(a);
        var m = a.Metrics;
        var patterns = ctx.Factors.Count > 0 ? string.Join(", ", ctx.Factors.Select(FactorPhrase)) : "none";
        var facts = new List<string>
        {
            m.ConsecutiveRunDays >= 3 ? "has run several days in a row"
                : m.ConsecutiveRunDays >= 1 ? "ran yesterday or today" : "rested yesterday",
            m.LongestBaselineRunKm > 0 && m.LongestRecentRunKm >= m.LongestBaselineRunKm * 0.9
                ? "has already done a long run this week" : "has not done a long run this week",
            a.Factors.Any(f => f.Id == RiskFactorId.IntensityJump && f.IsFlagged)
                ? "has been running faster than usual this week" : "has run at their usual pace this week",
            m.RestDaysLast14 <= 2 ? "has taken few rest days in the last two weeks" : "has taken regular rest days"
        };
        if (profile != null) facts.Insert(0, profile.ExperiencePhrase);
        // The tip and the action cards tell the runner to cut back; the AI's reason must agree
        var guidance = WeeklyTargetKm(a) != null
            ? "The app has told the runner to cut their distance over the next 7 days well below this week's, with short runs only. " +
              "Your reason must support that advice and never suggest holding or increasing distance.\n"
            : "";
        var list = string.Join("\n", options.Select(o => $"- {SessionId(o.Kind)}: {SessionDescription(o.Kind)}"));

        return "You are a supportive running coach inside a running app. Choose today's session for a recreational runner.\n" +
               $"Training-load injury risk: {LevelLabel(ctx.Level).ToUpperInvariant()}. Patterns flagged: {patterns}.\n" +
               $"The runner {string.Join(", ", facts)}.\n" +
               guidance +
               $"Choose exactly one of these sessions (all are safe for today):\n{list}\n" +
               "Reply with JSON only, no markdown: {\"session\": \"<id from the list>\", \"reason\": \"<2 short sentences, under 45 words: " +
               "why this session fits today and one practical tip for doing it well>\"}. " +
               "In the reason, do not mention distances, points or formulas, do not suggest anything outside the chosen session, " +
               "and do not diagnose or mention injuries or medical conditions.";
    }

    // Reads the AI's choice. Null unless it picked one of the offered options and gave a reason,
    // so the AI can never suggest a session the rules didn't allow.
    public static SuggestedSession? ParseSessionChoice(string? response, IReadOnlyList<SuggestedSession> options)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        int start = response.IndexOf('{'), end = response.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(response[start..(end + 1)]);
            var root = doc.RootElement;
            var id = root.TryGetProperty("session", out var s) ? s.GetString()?.Trim().ToLowerInvariant() : null;
            var reason = root.TryGetProperty("reason", out var r) ? r.GetString()?.Replace("**", "").Replace("*", "").Trim() : null;
            var chosen = options.FirstOrDefault(o => SessionId(o.Kind) == id);
            if (chosen == null || string.IsNullOrWhiteSpace(reason)) return null;
            return chosen with { Detail = reason };
        }
        catch (System.Text.Json.JsonException) { return null; }
        catch (InvalidOperationException) { return null; }   // "session" or "reason" wasn't a string
    }

    public static string FactorPhrase(RiskFactorId id) => id switch
    {
        RiskFactorId.WeeklySpike => "weekly distance jump",
        RiskFactorId.AcuteChronicRatio => "load above usual",
        RiskFactorId.InsufficientRecovery => "few rest days",
        RiskFactorId.IntensityJump => "pace jump",
        RiskFactorId.LongRunSpike => "long-run jump",
        RiskFactorId.CardiacStrain => "elevated heart rate",
        _ => id.ToString()
    };
}
