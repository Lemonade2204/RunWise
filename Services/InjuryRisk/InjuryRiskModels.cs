using System.Text.Json.Serialization;

namespace RunWise.Services.InjuryRisk;

public enum RiskLevel { Low, Moderate, High }

public enum ConfidenceLevel { Low, Medium, High }

public enum RiskFactorId
{
    WeeklySpike,
    AcuteChronicRatio,
    InsufficientRecovery,
    IntensityJump,
    LongRunSpike,
    CardiacStrain
}

// The only four inputs the feature uses. Duration and everything else is derived.
public sealed record RunInput(DateTime StartUtc, double DistanceKm, double PaceMinPerKm, int? AvgHeartRate);

// A cleaned run, bucketed into a calendar day of the device's time zone
public sealed record RunSample(
    DateTime StartUtc,
    DateTime Day,
    double DistanceKm,
    double? PaceMinPerKm,   // null when the pace isn't trustworthy (GPS gap, forgotten stop)
    int? AvgHeartRate)
{
    [JsonIgnore]
    public double DurationMinutes => DistanceKm * (PaceMinPerKm ?? 0);
}

public sealed record RiskFactor(
    RiskFactorId Id,
    string Name,
    double Points,      // what this factor added to the score
    double MaxPoints,   // the configured weight
    string Explanation,
    bool Scored = true) // false when there wasn't enough data to check this factor
{
    [JsonIgnore]
    public double Severity => MaxPoints > 0 ? Points / MaxPoints : 0;
    [JsonIgnore]
    public bool IsFlagged => Points > 0;
}

// Derived numbers the engine looked at. Also the feature set a future ML model would use.
public sealed record TrainingLoadMetrics
{
    public double ThisWeekKm { get; init; }
    public double PreviousWeekKm { get; init; }
    public double ThisWeekMinutes { get; init; }
    public int RunsThisWeek { get; init; }
    public double ChronicWeeklyKm { get; init; }
    public double? AcuteChronicRatio { get; init; }
    public int ConsecutiveRunDays { get; init; }   // also "days since the last rest day"
    public int RestDaysLast14 { get; init; }
    public double? BaselinePaceMinPerKm { get; init; }
    public double? RecentPaceMinPerKm { get; init; }
    public double? BaselineHeartRate { get; init; }
    public double LongestRecentRunKm { get; init; }
    public double LongestBaselineRunKm { get; init; }
    public int HistoryDays { get; init; }
    public int TotalRuns { get; init; }
    public int RunsWithHeartRate { get; init; }
}

public sealed record RiskAssessment
{
    public int Score { get; init; }
    public RiskLevel Level { get; init; }
    public IReadOnlyList<RiskFactor> Factors { get; init; } = Array.Empty<RiskFactor>();
    public double Confidence { get; init; }
    public ConfidenceLevel ConfidenceLevel { get; init; }
    public bool HasEnoughData { get; init; }
    public bool UsedHeartRate { get; init; }
    public DateTime Day { get; init; }            // local calendar day assessed
    public DateTime TimestampUtc { get; init; }
    public TrainingLoadMetrics Metrics { get; init; } = new();

    [JsonIgnore]
    public IEnumerable<RiskFactor> FlaggedFactors => Factors.Where(f => f.IsFlagged).OrderByDescending(f => f.Points);
}

// Swap point for an ML model: anything that turns cleaned runs into an assessment
public interface IInjuryRiskModel
{
    RiskAssessment Assess(IReadOnlyList<RunSample> runs, DateTime today, DateTime nowUtc);
}
