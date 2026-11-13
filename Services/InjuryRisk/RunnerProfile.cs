namespace RunWise.Services.InjuryRisk;

public enum ExperienceLevel { New, Beginner, Regular }

// What the recommendation knows about the runner beyond this week's training: how experienced they
// are (from their run history) and, when known, their maximum heart rate (from age or the highest
// heart rate seen on runs). Plain numbers only, so it works the same in the app and in the tests.
public sealed record RunnerProfile(ExperienceLevel Experience, int? MaxHeartRate)
{
    public const int NewRunnerBelowRuns = 5;
    public const int RegularFromRuns = 20;
    public const int RegularFromWeeks = 8;

    public static RunnerProfile Unknown { get; } = new(ExperienceLevel.Regular, null);

    // totalRuns / firstRun: the whole run history. age: from the profile's date of birth.
    // highestHeartRate: highest max heart rate recorded on any run.
    public static RunnerProfile From(int totalRuns, DateTime? firstRun, DateTime today, int? age, int? highestHeartRate)
    {
        var weeks = firstRun is DateTime f ? (today.Date - f.Date).TotalDays / 7 : 0;
        var experience =
            totalRuns < NewRunnerBelowRuns ? ExperienceLevel.New
            : totalRuns < RegularFromRuns || weeks < RegularFromWeeks ? ExperienceLevel.Beginner
            : ExperienceLevel.Regular;

        // Same estimate the analytics heart-rate zones use (208 - 0.7 × age), raised to the highest
        // heart rate actually seen on runs. Unknown when there's neither.
        int? fromAge = age is > 0 and < 120 ? (int)Math.Round(208 - 0.7 * age.Value) : null;
        int? seen = highestHeartRate is >= 120 and <= 230 ? highestHeartRate : null;
        int? max = fromAge is null && seen is null ? null : Math.Max(fromAge ?? 0, seen ?? 0);

        return new RunnerProfile(experience, max);
    }

    public bool IsNew => Experience == ExperienceLevel.New;
    public bool IsRegular => Experience == ExperienceLevel.Regular;

    // Upper heart-rate limit for a session, as a share of max heart rate.
    // Recovery ~65%, easy and long ~70-75%, tempo a band of ~80-87%.
    public string HeartRateTarget(SessionKind kind)
    {
        if (MaxHeartRate is not int max) return "";
        int Bpm(double share) => (int)(Math.Round(max * share / 5) * 5);   // nearest 5 bpm, easier to follow
        return kind switch
        {
            SessionKind.Recovery => $" Keep your heart rate under about {Bpm(0.65)} bpm.",
            SessionKind.Easy or SessionKind.Normal => $" Keep your heart rate under about {Bpm(0.72)} bpm.",
            SessionKind.Long => $" Keep your heart rate under about {Bpm(0.75)} bpm the whole way.",
            SessionKind.Tempo => $" In the comfortably hard part, aim for about {Bpm(0.80)}–{Bpm(0.87)} bpm.",
            _ => "",
        };
    }

    // For the AI prompt: experience only, never age or heart rate (privacy)
    public string ExperiencePhrase => Experience switch
    {
        ExperienceLevel.New => "is new to running (only a few runs so far)",
        ExperienceLevel.Beginner => "is still building up as a beginner",
        _ => "is an experienced, regular runner",
    };
}
