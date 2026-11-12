# RunWise

## Injury Risk Assessment

RunWise looks at your run history for training patterns linked to overtraining and overuse injuries, and gives preventive alerts and guidance.

> RunWise provides general, non-clinical guidance and does not replace professional medical advice or certified coaching.

The feature never diagnoses anything. Every factor describes a training-load pattern that raises the *chance* of injury, and every surface that shows the risk (dashboard card, detail page, pre-run warning, notification) carries the disclaimer above.

### Inputs

Only four values per run are used, and no new data is collected:

| Input | Source |
|---|---|
| Date | `RunSession.StartTime` |
| Distance | `RunSession.DistanceMeters` |
| Average pace | `Duration / Distance` |
| Average heart rate (optional) | `RunSession.AvgHeartRate` (Health Connect / wearable) |

Everything else is derived from these: duration (distance × pace), weekly distance and duration, runs per week, consecutive run days, rest days, and a 28-day baseline pace and heart rate. **Heart rate is optional.** Without it the cardiac factor is skipped and confidence drops, but every other factor still works.

### How the score works

Each factor produces a severity from 0 to 1, which is multiplied by its **weight** (the most points it can add). The points are summed and capped at 100.

- **Below the start threshold:** 0 points.
- **Just over the start threshold:** 25% of the weight, so crossing a threshold always registers.
- **Between start and max:** grows linearly.
- **At or above max:** the full weight.

| Score | Level |
|---|---|
| 0–29 | LOW |
| 30–59 | MODERATE |
| 60–100 | HIGH |

Windows, with today as day 0:

| Window | Days | Used for |
|---|---|---|
| This week | −6 … 0 | weekly distance, recent pace, longest recent run |
| Last week | −13 … −7 | weekly spike |
| Chronic | −27 … 0 | acute:chronic ratio |
| Baseline | −34 … −7 (the 28 days before this week) | baseline pace, baseline HR, previous longest run |

### Factors

| Factor | What it checks | Starts counting | Full weight | Weight |
|---|---|---|---|---|
| **Weekly distance spike** | Last 7 days vs. the 7 before | +10% (and at least +3 km) | +50% | 25 |
| **Training load vs. your usual** (ACWR) | 7-day km ÷ 28-day average weekly km | ratio > 1.3 (needs ≥ 2 km/week chronic) | 2.0 | 25 |
| **Recovery days** | Consecutive run days ending today, or yesterday if you haven't run yet today | 5 days in a row | 8 days | 20 |
| **Pace jump** | Distance-weighted pace this week vs. median baseline pace | 5% faster (needs ≥ 2 baseline runs) | 15% faster | 10 |
| **Long-run spike** | Longest run this week vs. longest in the baseline window | +10% (and at least +2 km) | +50% | 15 |
| **Heart rate at your usual pace** *(HR only)* | (a) Average HR this week minus the average HR of baseline runs within ±7% pace, or (b) HR rising run after run over the last 3 similar-pace runs in 14 days | (a) +5 bpm, (b) +4 bpm total rise | (a) +15 bpm, (b) +12 bpm | 20 |

**Low-history guard:** with fewer than 3 runs, or less than 14 days between your first run and today, the assessment is "Not enough data yet". In that state only the recovery check runs, because it needs no baseline, and confidence is capped at Low.

**Confidence** starts at 1.0 and loses 0.25 without heart rate, 0.20 with under 28 days of history, and 0.15 with fewer than 6 runs in the last 28 days. Then:

| Confidence value | Shown as |
|---|---|
| ≥ 0.8 | High |
| ≥ 0.5 | Medium |
| below 0.5 | Low |

### Tuning

All thresholds and weights live in [Services/InjuryRisk/InjuryRiskConfig.cs](Services/InjuryRisk/InjuryRiskConfig.cs), an immutable record with one property per constant. To experiment, pass a modified copy instead of editing the defaults:

```csharp
var engine = new InjuryRiskEngine(InjuryRiskConfig.Default with { WeeklySpikeStartRatio = 0.15, HighThreshold = 65 });
```

Some guidelines:

- **Make a factor more or less influential:** change its `*Weight`.
- **Make it trigger earlier or later:** change its `*Start*` value.
- **Make it reach full weight faster or slower:** change its `*Max*` value.
- **Ignore tiny absolute changes:** use the `*MinIncreaseKm` floors (they stop jumps like 2 km → 3 km from counting).
- **Move the level boundaries:** use `ModerateThreshold` and `HighThreshold`.
- **Change what counts as an impossible value:** use the input-sanitising bounds (`MinPlausiblePaceMinPerKm`, `MaxReliablePaceMinPerKm`, HR range, duplicate window).

After changing a value, run the tests (`dotnet test Tests/RunWise.Tests`).

**Replacing it with an ML model:** the engine implements `IInjuryRiskModel`. A model that implements the same interface can be passed to `InjuryRiskService`, and `TrainingLoadMetrics` is already the feature vector it would need.

### Edge cases

`RunSampleSanitizer` cleans the runs before scoring:

| Situation | What happens |
|---|---|
| Duplicate runs (start within 5 min and distance within 3%) | Merged into one, keeping heart rate if either copy has it |
| Faster than 2:30 /km (GPS jump), under 0.2 km, over 120 km, NaN, or a start time in the future | Run dropped |
| Slower than 15 /km (GPS gap or a forgotten stop) | Distance kept for volume, pace ignored |
| Heart rate outside 35–230 bpm | Treated as missing |
| Time zones | Every run is bucketed into a calendar day of the phone's *current* time zone, so day boundaries stay consistent after travel |

### When it runs

| Trigger | Where |
|---|---|
| After every completed run | `RunViewModel.StopTracking` |
| On every dashboard load (picks up edits, deletes and synced runs) | `HomeViewModel.LoadDashboard` |
| Once a day in the background (WorkManager, battery not low), so the risk drops after rest days | `InjuryRiskDailyWorker` |
| When the detail page opens on a new day | `InjuryRiskService.GetCurrentAsync` |

### Alerts and UI

| Surface | What it does |
|---|---|
| Dashboard card | Level, score, top 3 factors, one tip and the disclaimer. Tapping it opens the detail page. |
| Detail page (`injuryrisk`) | Full factor breakdown, 4-week trend chart, today's suggested session, recommended actions and settings |
| Notification | Sent when the level becomes HIGH. At most one every 72 h. Respects the in-app toggle and Android notification settings. |
| Pre-run warning | Shown when the risk is HIGH: switch to an easy run, skip today, or continue as planned |

### Today's suggested session

The rules build a list of sessions that are safe today, each with its distance (`RiskGuidance.SessionOptions`). When sharing with the AI coach is on, the AI chooses one of them and writes why. Otherwise the rule pick below is shown. "Typical run" is the median run distance of the last 28 days.

| Risk | Sessions the AI may choose from |
|---|---|
| Not enough data | Easy run, Rest day |
| High | Recovery run, Rest day |
| Moderate | Easy run, Recovery run, Rest day |
| Low | Long run and Tempo run (when the conditions below hold), Your usual run, Easy run, Rest day |

Rule pick (also the first option):

| Situation | Session | Distance |
|---|---|---|
| Moderate or High risk with few rest days | Rest day | none |
| High risk | Recovery run | 60% of typical |
| Moderate risk | Easy run | 85% of typical |
| Low risk, no run this week as long as your longest of the 4 weeks before, not 2+ days in a row, and the extra distance keeps the weekly checks quiet | Long run | longest earlier run × 1.1, rounded down to 0.5 km |
| Low risk, the pace check ran and found nothing, this week wasn't faster than usual, at least 2 runs this week, not 2+ days in a row | Tempo run | typical |
| Otherwise | Your usual run | typical |
| Not enough data yet | Easy run | typical |

The AI (`InjuryRiskService.GetAiSessionAsync`) gets the risk level, pattern names, the option list and four yes/no facts (rested yesterday, long run done this week, faster than usual this week, few rest days). No distances, paces or dates. It answers in JSON, and `RiskGuidance.ParseSessionChoice` accepts only a session from the list. The distance in the title always comes from the rules. If the call fails or the answer is anything else, the rule pick stays. The choice is cached until the assessment changes.

### Integration points (`InjuryRiskService`)

| Consumer | API |
|---|---|
| Adaptive training plan | `GetTrainingAdjustment()`: volume multiplier, cap intensity to easy, swap for a recovery run, suggest a rest day |
| Recommendation system | `GetRecommendationContext()`: level, score and flagged factor ids. No personal data. |
| AI voice coach | `GetCoachPromptContext()`: one line added to the live prompt asking for calm, easy-pace cues. Empty when the risk is low or the user turned sharing off. |
| Anything else | `AssessmentChanged` event and `Current` |

### Privacy (RA 10173)

- **On-device only.** Risk is computed on the phone.
- **Data minimisation.** Only the four inputs are stored, as a minimal copy of the run history.
- **Encryption at rest.** Assessments are stored in `injury_risk.dat`, encrypted with AES-256-CBC + HMAC-SHA256. The key is kept in `SecureStorage` (Android Keystore).
- **Retention.** Data is kept for 90 days and deleted on log out.
- **Transparency and consent.** The only thing that leaves the device is the risk level, score, pattern names (e.g. "few rest days"), the session types that are safe today and four yes/no training facts, used in the voice coach, "Coach's take" and suggestion AI prompts. The detail page explains this and has a toggle to turn it off. No runs, dates, location or account details are sent.

### Tests

```
dotnet test Tests/RunWise.Tests
```

The test project is a plain `net10.0` xUnit project that links the MAUI-free engine files in `Services/InjuryRisk/`. It covers:

- No history and low history
- Steady training
- Weekly spike, including small absolute increases
- Long-run spike
- Consecutive days
- Pace jump
- HR elevated at the same pace, and a rising HR trend
- Missing HR
- Score cap and configurable thresholds
- Sanitising: duplicates, impossible values, time zones
- JSON round-trip of what the store saves
- UI states for LOW / MODERATE / HIGH: labels, colours, WCAG AA contrast, disclaimer, accessibility text, plan and coach adjustments

## AI setup

The app never holds an AI key. AI prompts (voice coach, "Coach's take", today's suggestion) go through the `ai-chat` Supabase Edge Function in [supabase/functions/ai-chat/index.ts](supabase/functions/ai-chat/index.ts), which checks that the caller is signed in and calls Groq with a key stored as a Supabase secret.

One-time setup (or after changing the key):

```sh
npx supabase login
npx supabase secrets set GROQ_API_KEY=gsk_your_key --project-ref msfowrhtwzlltjszjcqg
npx supabase functions deploy ai-chat --project-ref msfowrhtwzlltjszjcqg --no-verify-jwt
```

`--no-verify-jwt` is intended: the function checks the user itself with `supabase.auth.getUser`. To rotate the key, run `secrets set` again; no app update is needed.
