using RunWise.Models;

namespace RunWise.Services.InjuryRisk;

// The hand-off from a saved run (Run Tracking / Watch Import / History) to the injury risk engine.
// Kept outside InjuryRiskService (which needs MAUI) so the integration tests use this exact mapping.
public static class RunInputMapper
{
    // null for runs with no distance or no time (nothing the engine can use)
    public static RunInput? From(RunSession run)
    {
        if (run.DistanceKm <= 0 || run.Duration.TotalSeconds <= 0) return null;
        var startUtc = run.LocalStartTime.ToUniversalTime();
        return new RunInput(startUtc, run.DistanceKm, run.Duration.TotalMinutes / run.DistanceKm, run.AvgHeartRate);
    }
}
