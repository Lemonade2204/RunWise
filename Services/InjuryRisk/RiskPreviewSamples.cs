namespace RunWise.Services.InjuryRisk;

// Synthetic run histories that produce each risk level. Used by the debug preview page
// and by the UI state tests, so the previews always show what the tests check.
public static class RiskPreviewSamples
{
    public static RiskAssessment Low(DateTime today) => Assess(today, Base(today, hr: 148));

    public static RiskAssessment Moderate(DateTime today)
    {
        var runs = Base(today, fromDaysAgo: 7);
        foreach (var d in new[] { 0, 2, 4, 6 }) runs.Add(Run(today, d, 10, 6.0, null));
        return Assess(today, runs);
    }

    public static RiskAssessment High(DateTime today)
    {
        var runs = Base(today, fromDaysAgo: 7, hr: 145);
        for (int d = 0; d < 8; d++) runs.Add(Run(today, d, 9, 5.0, 170));
        return Assess(today, runs);
    }

    public static RiskAssessment NotEnoughData(DateTime today) =>
        Assess(today, new List<RunInput> { Run(today, 1, 4, 6.5, null), Run(today, 3, 4, 6.5, null) });

    // 4 runs a week of 5 km at 6:00 /km
    private static List<RunInput> Base(DateTime today, int fromDaysAgo = 0, int? hr = null)
    {
        var runs = new List<RunInput>();
        for (int d = fromDaysAgo; d <= 41; d++)
            if (d % 7 is 0 or 2 or 4 or 6) runs.Add(Run(today, d, 5, 6.0, hr));
        return runs;
    }

    private static RunInput Run(DateTime today, int daysAgo, double km, double pace, int? hr) =>
        new(DateTime.SpecifyKind(today.Date.AddDays(-daysAgo).AddHours(7), DateTimeKind.Utc), km, pace, hr);

    private static RiskAssessment Assess(DateTime today, List<RunInput> runs)
    {
        var now = DateTime.SpecifyKind(today.Date.AddHours(20), DateTimeKind.Utc);
        return new InjuryRiskEngine().Assess(RunSampleSanitizer.Clean(runs, TimeZoneInfo.Utc, now), today.Date, now);
    }
}
