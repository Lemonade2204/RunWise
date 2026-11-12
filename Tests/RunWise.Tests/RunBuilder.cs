using RunWise.Services.InjuryRisk;

namespace RunWise.Tests;

// Builds run histories relative to a fixed "today" so every test is deterministic
internal sealed class RunBuilder
{
    public static readonly DateTime Today = new(2026, 6, 15);
    public static readonly DateTime NowUtc = DateTime.SpecifyKind(Today.AddHours(20), DateTimeKind.Utc);

    private readonly List<RunInput> _runs = new();

    public RunBuilder Run(int daysAgo, double km, double pace = 6.0, int? hr = null)
    {
        var start = DateTime.SpecifyKind(Today.AddDays(-daysAgo).AddHours(7), DateTimeKind.Utc);
        _runs.Add(new RunInput(start, km, pace, hr));
        return this;
    }

    // 4 runs a week (days 0, 2, 4, 6 of each 7-day block) of `km`, from `fromDaysAgo` back to `toDaysAgo`
    public RunBuilder SteadyBase(int fromDaysAgo, int toDaysAgo = 41, double km = 5, double pace = 6.0, int? hr = null)
    {
        for (int d = fromDaysAgo; d <= toDaysAgo; d++)
            if (d % 7 is 0 or 2 or 4 or 6)
                Run(d, km, pace, hr);
        return this;
    }

    public List<RunSample> Samples() => RunSampleSanitizer.Clean(_runs, TimeZoneInfo.Utc, NowUtc);

    public RiskAssessment Assess(InjuryRiskConfig? config = null) =>
        new InjuryRiskEngine(config).Assess(Samples(), Today, NowUtc);
}
