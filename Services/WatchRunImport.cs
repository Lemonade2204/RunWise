using System.Security.Cryptography;
using System.Text;
using RunWise.Models;

namespace RunWise.Services;

// A running or walking workout another app (a watch's companion app: Samsung Health, Fitbit,
// Garmin, ...) wrote to Health Connect. Times are UTC. Anything the app didn't record is null / empty.
public sealed record WatchWorkout(
    string RecordId,
    string SourcePackage,
    DateTime Start,
    DateTime End,
    double? DistanceMeters,
    int? Steps,
    double? CaloriesKcal,
    IReadOnlyList<RunSession.RoutePoint> Route,
    // the workout has a route, but Health Connect wants the runner to allow it first (one by one)
    bool RouteNeedsConsent = false,
    // a walk or hike rather than a run
    bool IsWalk = false);

// Turns watch workouts into RunWise runs and walks. No MAUI or Android here, so it's unit tested.
public static class WatchRunImport
{
    // A workout counts as the same run when this much of the shorter one overlaps the other
    // (e.g. tracked in RunWise on the phone while the watch recorded it too)
    private const double SameRunOverlap = 0.5;

    // Same Health Connect record -> same RunWise id, so importing twice never duplicates.
    // It's a name-based UUID (version 3), while runs tracked in RunWise get random ones
    // (version 4), so the id itself tells where a run came from - see IsWatchRun.
    public static string RunIdFor(string recordId)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("healthconnect:" + recordId));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30); // version 3
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true).ToString();
    }

    // Walks get a version 5 UUID instead, so the same Health Connect record imported as a run and
    // as a walk can't collide, and RunSession.IsWalk can label them. Otherwise they count like runs.
    public static string WalkIdFor(string recordId)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes("healthconnect-walk:" + recordId))[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true).ToString();
    }

    public static string IdFor(WatchWorkout w) => w.IsWalk ? WalkIdFor(w.RecordId) : RunIdFor(w.RecordId);

    // True for runs and walks imported from a watch, false for runs tracked in RunWise
    public static bool IsWatchRun(string runId) =>
        Guid.TryParse(runId, out var id) && id.Version is 3 or 5;

    // The workouts that aren't in the history yet and weren't imported before
    // (a run the user deleted after importing it stays deleted)
    public static List<WatchWorkout> NewWorkouts(
        IEnumerable<WatchWorkout> workouts, IEnumerable<RunSession> existing, ISet<string> importedBefore)
    {
        var runs = existing.ToList();
        var ids = runs.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<WatchWorkout>();
        // runs first, so when a run and a walk were logged over the same time the run is kept
        foreach (var w in workouts.OrderBy(w => w.IsWalk).ThenBy(w => w.Start))
        {
            if (w.End <= w.Start) continue;
            if (importedBefore.Contains(w.RecordId) || ids.Contains(IdFor(w))) continue;
            if (runs.Any(r => IsSameRun(w, r))) continue;
            // two apps can report the same run (watch app + Strava): keep the first
            if (result.Any(o => Overlap(w.Start, w.End, o.Start, o.End) >= SameRunOverlap)) continue;
            result.Add(w);
        }
        return result.OrderBy(w => w.Start).ToList();
    }

    public static bool IsSameRun(WatchWorkout workout, RunSession run)
    {
        var (start, end) = UtcSpan(run);
        return Overlap(workout.Start, workout.End, start, end) >= SameRunOverlap;
    }

    public static RunSession ToRun(WatchWorkout w)
    {
        var distance = w.DistanceMeters is > 0 ? w.DistanceMeters.Value : RouteDistance(w.Route);
        var km = distance / 1000.0;
        // When the watch didn't record them: the same estimates as runs tracked in RunWise.
        // Walking takes shorter steps and burns a little less per km.
        var stepsPerKm = w.IsWalk ? 1400.0 : 1300.0;
        var kcalPerKm = w.IsWalk ? 50.0 : 62.0;
        var run = new RunSession
        {
            Id = IdFor(w),
            StartTime = DateTime.SpecifyKind(w.Start, DateTimeKind.Utc),
            EndTime = DateTime.SpecifyKind(w.End, DateTimeKind.Utc),
            Duration = w.End - w.Start,
            DistanceMeters = Math.Round(distance, 1),
            Steps = w.Steps is > 0 ? w.Steps.Value : (int)Math.Round(km * stepsPerKm),
            Calories = w.CaloriesKcal is > 0 ? (int)Math.Round(w.CaloriesKcal.Value) : (int)Math.Round(km * kcalPerKm),
            RoutePoints = w.Route.ToList()
        };
        run.CalculateElevation();
        run.CalculateMaxSpeed();
        return run;
    }

    // Length of a GPS route in metres
    public static double RouteDistance(IReadOnlyList<RunSession.RoutePoint> route)
    {
        double total = 0;
        for (int i = 1; i < route.Count; i++)
            total += Haversine(route[i - 1], route[i]);
        return total;
    }

    // Apps that copy other apps' data rather than record it themselves (so their heart rate is
    // usually a duplicate of the watch's)
    private static readonly HashSet<string> Aggregators = new() { "com.google.android.apps.fitness", "com.strava" };

    // Heart rate often arrives from more than one app for the same minutes (the watch's app, plus
    // Google Fit or another app copying it). Mixing them doubles the samples, so one app is used:
    // preferredSource when it has readings (the app that recorded the workout), otherwise a watch
    // app over an aggregator over anything else, then the one with the most readings.
    // Returns the chosen app (null when there was nothing) and its readings, one per timestamp.
    public static (string? Source, List<(DateTime Time, int Bpm)> Readings) PickHeartRateSource(
        IEnumerable<(string Source, DateTime Time, int Bpm)> samples, string? preferredSource = null)
    {
        var bySource = samples.GroupBy(s => s.Source).ToList();
        if (bySource.Count == 0) return (null, new());

        var chosen = bySource.FirstOrDefault(g => !string.IsNullOrEmpty(preferredSource) && g.Key == preferredSource)
                     ?? bySource
                         .OrderByDescending(g => IsKnownApp(g.Key) && !Aggregators.Contains(g.Key))
                         .ThenByDescending(g => Aggregators.Contains(g.Key))
                         .ThenByDescending(g => g.Count())
                         .First();
        var readings = chosen
            .GroupBy(s => s.Time).Select(t => t.First())   // the same sample written twice
            .OrderBy(s => s.Time)
            .Select(s => (s.Time, s.Bpm))
            .ToList();
        return (chosen.Key, readings);
    }

    private static bool IsKnownApp(string package) => SourceName(package) != UnknownSource;
    private const string UnknownSource = "your watch app";

    // A readable name for the app that recorded the workout
    public static string SourceName(string package) => package switch
    {
        "com.sec.android.app.shealth" => "Samsung Health",
        "com.fitbit.FitbitMobile" => "Fitbit",
        "com.google.android.apps.fitness" => "Google Fit",
        "com.google.android.apps.fitbit" => "Fitbit",
        "com.garmin.android.apps.connectmobile" => "Garmin Connect",
        "com.huawei.health" => "Huawei Health",
        "com.mi.health" or "com.xiaomi.wearable" => "Mi Fitness",
        "com.huami.watch.hmwatchmanager" => "Zepp",
        "com.polar.polarflow" => "Polar Flow",
        "com.coros.coach" => "COROS",
        "com.suunto.android" => "Suunto",
        "com.strava" => "Strava",
        "com.withings.wiscale2" => "Withings",
        "com.oneplus.health" => "OHealth",
        _ => UnknownSource
    };

    // Fraction of the shorter span that overlaps the other one (0..1)
    private static double Overlap(DateTime aStart, DateTime aEnd, DateTime bStart, DateTime bEnd)
    {
        var shorter = Math.Min((aEnd - aStart).TotalSeconds, (bEnd - bStart).TotalSeconds);
        if (shorter <= 0) return aStart <= bEnd && bStart <= aEnd ? 1 : 0;
        var from = aStart > bStart ? aStart : bStart;
        var to = aEnd < bEnd ? aEnd : bEnd;
        return Math.Max(0, (to - from).TotalSeconds) / shorter;
    }

    // A stored run's span in UTC (runs come back from storage in local time)
    private static (DateTime Start, DateTime End) UtcSpan(RunSession run)
    {
        var start = run.LocalStartTime.ToUniversalTime();
        DateTime end = run.EndTime is DateTime e
            ? (e.Kind == DateTimeKind.Local ? e.ToUniversalTime() : DateTime.SpecifyKind(e, DateTimeKind.Utc))
            : start + run.Duration;
        if (end <= start) end = start + run.Duration;
        return (start, end);
    }

    private static double Haversine(RunSession.RoutePoint a, RunSession.RoutePoint b)
    {
        const double R = 6371000;
        double ToRad(double d) => d * Math.PI / 180;
        var dLat = ToRad(b.Latitude - a.Latitude);
        var dLon = ToRad(b.Longitude - a.Longitude);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(ToRad(a.Latitude)) * Math.Cos(ToRad(b.Latitude)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
