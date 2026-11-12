namespace RunWise.Services.InjuryRisk;

// Every threshold and weight the injury risk engine uses, in one place.
// A factor's "weight" is the most points it can add to the 0-100 score; its severity (0..1)
// scales that. Weights add up to more than 100 on purpose so two strong factors can reach HIGH,
// and the total is capped at 100. See the README "Injury Risk Assessment" section for tuning notes.
public sealed record InjuryRiskConfig
{
    public static InjuryRiskConfig Default { get; } = new();

    // ---------- Windows ----------
    public int AcuteWindowDays { get; init; } = 7;      // "this week" = the last 7 days including today
    public int BaselineWindowDays { get; init; } = 28;  // baseline / chronic window

    // ---------- Low-history guard ----------
    public int MinRunsForAssessment { get; init; } = 3;
    public int MinHistoryDays { get; init; } = 14;

    // ---------- Weekly distance spike (this 7 days vs the 7 before) ----------
    public double WeeklySpikeWeight { get; init; } = 25;
    public double WeeklySpikeStartRatio { get; init; } = 0.10;  // +10%: starts to count
    public double WeeklySpikeMaxRatio { get; init; } = 0.50;    // +50%: full weight
    public double WeeklySpikeMinIncreaseKm { get; init; } = 3;  // ignore 2 km -> 3 km style jumps

    // ---------- Acute:chronic workload ratio (7-day km vs 28-day weekly average) ----------
    public double AcwrWeight { get; init; } = 25;
    public double AcwrStart { get; init; } = 1.3;  // 0.8-1.3 is the usual "sweet spot"
    public double AcwrMax { get; init; } = 2.0;
    public double AcwrMinChronicWeeklyKm { get; init; } = 2;

    // ---------- Insufficient recovery (consecutive run days) ----------
    public double RecoveryWeight { get; init; } = 20;
    public int ConsecutiveDaysStart { get; init; } = 5;  // 5 days in a row starts to count
    public int ConsecutiveDaysMax { get; init; } = 8;    // 8+ days without a rest day: full weight

    // ---------- Abrupt intensity jump (recent pace vs baseline pace) ----------
    public double IntensityWeight { get; init; } = 10;   // pace is noisy (hills, races, GPS), so it counts for less
    public double IntensityStartFaster { get; init; } = 0.05;  // 5% faster than baseline
    public double IntensityMaxFaster { get; init; } = 0.15;    // 15% faster: full weight
    public int MinBaselineRunsForPace { get; init; } = 2;

    // ---------- Long-run spike (longest recent run vs longest in the previous 28 days) ----------
    public double LongRunWeight { get; init; } = 15;
    public double LongRunStartRatio { get; init; } = 1.10;
    public double LongRunMaxRatio { get; init; } = 1.50;
    public double LongRunMinIncreaseKm { get; init; } = 2;

    // ---------- Cardiac strain (only with heart rate) ----------
    public double CardiacWeight { get; init; } = 20;
    public double SimilarPaceTolerance { get; init; } = 0.07;  // +-7% pace counts as "similar"
    public int MinBaselineRunsForHr { get; init; } = 2;
    public double HrElevationStartBpm { get; init; } = 5;
    public double HrElevationMaxBpm { get; init; } = 15;
    public int HrTrendRuns { get; init; } = 3;                 // last N similar-pace runs
    public int HrTrendWindowDays { get; init; } = 14;
    public double HrTrendStartBpm { get; init; } = 4;          // total rise across the trend
    public double HrTrendMaxBpm { get; init; } = 12;

    // ---------- Levels ----------
    public int ModerateThreshold { get; init; } = 30;
    public int HighThreshold { get; init; } = 60;

    // ---------- Confidence ----------
    public double ConfidencePenaltyNoHr { get; init; } = 0.25;
    public double ConfidencePenaltyShortHistory { get; init; } = 0.20;  // under BaselineWindowDays
    public double ConfidencePenaltyFewRuns { get; init; } = 0.15;
    public int ConfidenceFewRunsThreshold { get; init; } = 6;           // runs in the baseline window

    // ---------- Input sanitising ----------
    public double MinDistanceKm { get; init; } = 0.2;
    public double MaxDistanceKm { get; init; } = 120;
    public double MinPlausiblePaceMinPerKm { get; init; } = 2.5;   // faster = GPS jump, run dropped
    public double MaxReliablePaceMinPerKm { get; init; } = 15;     // slower = GPS gap / forgot to stop; km kept, pace ignored
    public int MinPlausibleHr { get; init; } = 35;
    public int MaxPlausibleHr { get; init; } = 230;
    public double DuplicateWindowMinutes { get; init; } = 5;
    public double DuplicateDistanceTolerance { get; init; } = 0.03;

    // ---------- Alerts ----------
    public double HighAlertCooldownHours { get; init; } = 72;
    public int HistoryRetentionDays { get; init; } = 90;
}
