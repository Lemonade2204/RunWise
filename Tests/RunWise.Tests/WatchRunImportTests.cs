using RunWise.Models;
using RunWise.Services;
using Xunit;

namespace RunWise.Tests;

public class WatchRunImportTests
{
    private static readonly DateTime T0 = new(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc);

    private static WatchWorkout Workout(string id, DateTime start, TimeSpan length, double? meters = 5000,
        IReadOnlyList<RunSession.RoutePoint>? route = null) =>
        new(id, "com.sec.android.app.shealth", start, start + length, meters, null, null,
            route ?? new List<RunSession.RoutePoint>());

    private static RunSession StoredRun(DateTime utcStart, TimeSpan length) => new()
    {
        // runs come back from storage in local time
        StartTime = utcStart.ToLocalTime(),
        EndTime = (utcStart + length).ToLocalTime(),
        Duration = length,
        DistanceMeters = 5000
    };

    [Fact]
    public void RunId_IsStableGuid()
    {
        var a = WatchRunImport.RunIdFor("abc");
        Assert.Equal(a, WatchRunImport.RunIdFor("abc"));
        Assert.NotEqual(a, WatchRunImport.RunIdFor("abd"));
        Assert.True(Guid.TryParse(a, out _));
    }

    [Fact]
    public void WatchRunsAreToldApartFromRunWiseRuns()
    {
        Assert.True(WatchRunImport.IsWatchRun(WatchRunImport.RunIdFor("abc")));
        Assert.False(WatchRunImport.IsWatchRun(new RunSession().Id));
        Assert.False(WatchRunImport.IsWatchRun(Guid.NewGuid().ToString()));
        Assert.False(WatchRunImport.IsWatchRun("not-a-guid"));
    }

    [Fact]
    public void SkipsWorkoutOverlappingRunWiseRun()
    {
        var existing = new[] { StoredRun(T0, TimeSpan.FromMinutes(30)) };
        var workouts = new[]
        {
            Workout("same", T0.AddMinutes(1), TimeSpan.FromMinutes(30)),
            Workout("later", T0.AddHours(5), TimeSpan.FromMinutes(30))
        };

        var fresh = WatchRunImport.NewWorkouts(workouts, existing, new HashSet<string>());

        Assert.Equal(new[] { "later" }, fresh.Select(w => w.RecordId));
    }

    [Fact]
    public void SkipsAlreadyImportedAndDeleted()
    {
        var imported = WatchRunImport.ToRun(Workout("kept", T0, TimeSpan.FromMinutes(20)));
        var workouts = new[]
        {
            Workout("kept", T0, TimeSpan.FromMinutes(20)),
            Workout("deleted", T0.AddDays(1), TimeSpan.FromMinutes(20))
        };

        var fresh = WatchRunImport.NewWorkouts(workouts, new[] { imported }, new HashSet<string> { "deleted" });

        Assert.Empty(fresh);
    }

    [Fact]
    public void SameRunFromTwoApps_KeepsOne()
    {
        var workouts = new[]
        {
            Workout("watch", T0, TimeSpan.FromMinutes(40)),
            Workout("strava", T0.AddSeconds(20), TimeSpan.FromMinutes(40))
        };

        var fresh = WatchRunImport.NewWorkouts(workouts, Array.Empty<RunSession>(), new HashSet<string>());

        Assert.Single(fresh);
    }

    [Fact]
    public void ToRun_EstimatesMissingStepsAndCalories()
    {
        var run = WatchRunImport.ToRun(Workout("x", T0, TimeSpan.FromMinutes(25), meters: 5000));

        Assert.Equal(5000, run.DistanceMeters);
        Assert.Equal(TimeSpan.FromMinutes(25), run.Duration);
        Assert.Equal(6500, run.Steps);
        Assert.Equal(310, run.Calories);
        Assert.Equal(DateTimeKind.Utc, run.StartTime.Kind);
    }

    [Fact]
    public void ToRun_UsesRouteWhenNoDistanceRecorded()
    {
        // ~0.01 degrees of latitude = ~1.11 km
        var route = new List<RunSession.RoutePoint>
        {
            new() { Latitude = 50.000, Longitude = 8.0, Altitude = 100 },
            new() { Latitude = 50.005, Longitude = 8.0, Altitude = 110 },
            new() { Latitude = 50.010, Longitude = 8.0, Altitude = 105 }
        };

        var run = WatchRunImport.ToRun(Workout("x", T0, TimeSpan.FromMinutes(6), meters: null, route: route));

        Assert.InRange(run.DistanceMeters, 1100, 1125);
        Assert.Equal(3, run.RoutePoints.Count);
    }
}
