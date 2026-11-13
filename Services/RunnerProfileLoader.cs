using RunWise.Models;
using RunWise.Services.InjuryRisk;

namespace RunWise.Services;

// Builds the RunnerProfile (experience + max heart rate) from the run history and the profile's
// date of birth. Shared by the Injury Risk page and the Training Plan.
public static class RunnerProfileLoader
{
    public static async Task<RunnerProfile> LoadAsync(IReadOnlyList<RunSession> runs)
    {
        int? age = null;
        try
        {
            if (MauiProgram.Services.GetService(typeof(SupabaseAuthService)) is SupabaseAuthService auth)
            {
                var (ok, _, profile) = await auth.GetProfileAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (ok && profile?.DateOfBirth is DateTime dob)
                {
                    var years = DateTime.Today.Year - dob.Year;
                    if (dob.Date > DateTime.Today.AddYears(-years)) years--;
                    age = years > 0 ? years : null;
                }
            }
        }
        catch (Exception ex)
        {
            // Offline or not signed in: experience still works, heart-rate targets fall back to past runs
            System.Diagnostics.Debug.WriteLine($"Profile unavailable: {ex.Message}");
        }

        var real = runs.Where(r => r.DistanceKm > 0.2).ToList();
        var highest = real.Where(r => r.MaxHeartRate.HasValue).Select(r => r.MaxHeartRate!.Value).DefaultIfEmpty().Max();
        DateTime? first = real.Count > 0 ? real.Min(r => r.LocalStartTime) : null;
        return RunnerProfile.From(real.Count, first, DateTime.Today, age, highest > 0 ? highest : null);
    }
}
