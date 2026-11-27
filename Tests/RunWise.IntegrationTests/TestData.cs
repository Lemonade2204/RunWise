using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.IntegrationTests;

// Run histories as the app stores them (RunSession), relative to a fixed "today" so every test is repeatable
internal static class TestData
{
    public static readonly DateTime Today = new(2026, 6, 15);   // a Monday
    public static readonly DateTime NowUtc = DateTime.SpecifyKind(Today.AddHours(20), DateTimeKind.Utc);

    // A run saved by Run Tracking: started at 07:00 on that day
    public static RunSession Run(int daysAgo, double km, double paceMinPerKm = 6.0, int? avgHr = null) => new()
    {
        StartTime = DateTime.SpecifyKind(Today.AddDays(-daysAgo).AddHours(7), DateTimeKind.Utc),
        Duration = TimeSpan.FromMinutes(km * paceMinPerKm),
        DistanceMeters = km * 1000,
        Steps = (int)Math.Round(km * 1300),
        Calories = (int)Math.Round(km * 62),
        AvgHeartRate = avgHr
    };

    // 4 runs a week (days 0, 2, 4, 6 of each 7-day block) of `km`, from `fromDaysAgo` back to `toDaysAgo`
    public static List<RunSession> SteadyBase(int fromDaysAgo, int toDaysAgo = 41, double km = 5, double pace = 6.0, int? hr = null)
    {
        var runs = new List<RunSession>();
        for (int d = fromDaysAgo; d <= toDaysAgo; d++)
            if (d % 7 is 0 or 2 or 4 or 6)
                runs.Add(Run(d, km, pace, hr));
        return runs;
    }

    // Steady base, then 8 hard days in a row: a high injury risk pattern
    public static List<RunSession> OvertrainingHistory()
    {
        var runs = SteadyBase(7, hr: 145);
        for (int d = 0; d < 8; d++) runs.Add(Run(d, 9, 5.0, 170));
        return runs;
    }

    // The same path the app takes in InjuryRiskService: saved runs -> RunInputMapper -> sanitizer -> engine
    public static RiskAssessment AssessInjuryRisk(IEnumerable<RunSession> runs)
    {
        var inputs = runs.Select(RunInputMapper.From).OfType<RunInput>();
        var samples = RunSampleSanitizer.Clean(inputs, TimeZoneInfo.Utc, NowUtc);
        return new InjuryRiskEngine().Assess(samples, Today, NowUtc);
    }
}
