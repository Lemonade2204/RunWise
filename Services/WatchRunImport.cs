using System.Security.Cryptography;
using System.Text;
using RunWise.Models;

namespace RunWise.Services;

// A running workout another app (a watch's companion app: Samsung Health, Fitbit, Garmin, ...)
// wrote to Health Connect. Times are UTC. Anything the app didn't record is null / empty.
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
    bool RouteNeedsConsent = false);

// Turns watch workouts into RunWise runs. No MAUI or Android here, so it's unit tested.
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

    // True for runs imported from a watch, false for runs tracked in RunWise
    public static bool IsWatchRun(string runId) =>
        Guid.TryParse(runId, out var id) && id.Version == 3;

    // The workouts that aren't in the history yet and weren't imported before
    // (a run the user deleted after importing it stays deleted)
    public static List<WatchWorkout> NewWorkouts(
        IEnumerable<WatchWorkout> workouts, IEnumerable<RunSession> existing, ISet<string> importedBefore)
    {
        var runs = existing.ToList();
        var ids = runs.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<WatchWorkout>();
        foreach (var w in workouts.OrderBy(w => w.Start))
        {
            if (w.End <= w.Start) continue;
            if (importedBefore.Contains(w.RecordId) || ids.Contains(RunIdFor(w.RecordId))) continue;
            if (runs.Any(r => IsSameRun(w, r))) continue;
            // two apps can report the same run (watch app + Strava): keep the first
            if (result.Any(o => Overlap(w.Start, w.End, o.Start, o.End) >= SameRunOverlap)) continue;
            result.Add(w);
        }
        return result;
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
        var run = new RunSession
        {
            Id = RunIdFor(w.RecordId),
            StartTime = DateTime.SpecifyKind(w.Start, DateTimeKind.Utc),
            EndTime = DateTime.SpecifyKind(w.End, DateTimeKind.Utc),
            Duration = w.End - w.Start,
            DistanceMeters = Math.Round(distance, 1),
            // same estimates as runs tracked in RunWise when the watch didn't record them
            Steps = w.Steps is > 0 ? w.Steps.Value : (int)Math.Round(km * 1300.0),
            Calories = w.CaloriesKcal is > 0 ? (int)Math.Round(w.CaloriesKcal.Value) : (int)Math.Round(km * 62.0),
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
        _ => "your watch app"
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
