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

    private static WatchWorkout Walk(string id, DateTime start, TimeSpan length, double? meters = 2000) =>
        Workout(id, start, length, meters) with { IsWalk = true };

    [Fact]
    public void WalkIds_AreStable_AndToldApartFromRuns()
    {
        var walkId = WatchRunImport.WalkIdFor("abc");
        Assert.Equal(walkId, WatchRunImport.WalkIdFor("abc"));
        Assert.NotEqual(WatchRunImport.RunIdFor("abc"), walkId);

        Assert.True(RunSession.IsWalkId(walkId));
        Assert.False(RunSession.IsWalkId(WatchRunImport.RunIdFor("abc")));
        Assert.False(RunSession.IsWalkId(new RunSession().Id));
        // still counts as imported from a watch
        Assert.True(WatchRunImport.IsWatchRun(walkId));
    }

    [Fact]
    public void Walk_BecomesAWalkSession_WithWalkingEstimates()
    {
        var run = WatchRunImport.ToRun(Walk("w", T0, TimeSpan.FromMinutes(30), 2000));
        Assert.True(run.IsWalk);
        Assert.Equal(2800, run.Steps);   // 1400 steps per km
        Assert.Equal(100, run.Calories); // 50 kcal per km
    }

    [Fact]
    public void Walk_KeepsWatchNumbers_WhenRecorded()
    {
        var walk = new WatchWorkout("w", "com.sec.android.app.shealth", T0, T0.AddMinutes(40), 3200, 4100, 180,
            new List<RunSession.RoutePoint>(), IsWalk: true);
        var run = WatchRunImport.ToRun(walk);
        Assert.Equal(3200, run.DistanceMeters, 1);
        Assert.Equal(4100, run.Steps);
        Assert.Equal(180, run.Calories);
    }

    [Fact]
    public void RunWins_WhenRunAndWalkOverlap()
    {
        var workouts = new[]
        {
            Walk("walk", T0, TimeSpan.FromMinutes(40)),
            Workout("run", T0.AddMinutes(5), TimeSpan.FromMinutes(30)),
            Walk("evening", T0.AddHours(10), TimeSpan.FromMinutes(30)),
        };
        var fresh = WatchRunImport.NewWorkouts(workouts, Array.Empty<RunSession>(), new HashSet<string>());
        Assert.Equal(new[] { "run", "evening" }, fresh.Select(w => w.RecordId));
    }

    private const string Samsung = "com.sec.android.app.shealth";
    private const string GoogleFit = "com.google.android.apps.fitness";
    private const string SomeApp = "com.example.tracker";

    private static (string, DateTime, int) Hr(string source, int minute, int bpm) => (source, T0.AddMinutes(minute), bpm);

    [Fact]
    public void HeartRate_UsesOneApp_WatchOverAggregator()
    {
        // Google Fit copied the watch's readings: they must not be counted twice
        var (source, readings) = WatchRunImport.PickHeartRateSource(new[]
        {
            Hr(GoogleFit, 0, 140), Hr(GoogleFit, 1, 141), Hr(GoogleFit, 2, 142),
            Hr(Samsung, 0, 140), Hr(Samsung, 1, 141),
        });
        Assert.Equal(Samsung, source);
        Assert.Equal(2, readings.Count);
    }

    [Fact]
    public void HeartRate_PreferredApp_Wins_WhenItHasReadings()
    {
        var samples = new[] { Hr(Samsung, 0, 140), Hr(SomeApp, 0, 150), Hr(SomeApp, 1, 151) };
        Assert.Equal(SomeApp, WatchRunImport.PickHeartRateSource(samples, SomeApp).Source);
        // the preferred app wrote nothing: falls back to the watch app
        Assert.Equal(Samsung, WatchRunImport.PickHeartRateSource(samples, "com.other").Source);
    }

    [Fact]
    public void HeartRate_UnknownApps_MostReadingsWins_AndRepeatsAreDropped()
    {
        var (source, readings) = WatchRunImport.PickHeartRateSource(new[]
        {
            Hr("com.a", 0, 120),
            Hr("com.b", 0, 130), Hr("com.b", 0, 130), Hr("com.b", 1, 131), Hr("com.b", 2, 132),
        });
        Assert.Equal("com.b", source);
        Assert.Equal(new[] { 130, 131, 132 }, readings.Select(r => r.Bpm));
    }

    [Fact]
    public void HeartRate_Nothing_ReturnsNoSource()
    {
        var (source, readings) = WatchRunImport.PickHeartRateSource(Array.Empty<(string, DateTime, int)>(), Samsung);
        Assert.Null(source);
        Assert.Empty(readings);
    }

    [Fact]
    public void WalkAlreadyImported_IsNotImportedAgain()
    {
        var existing = new[] { WatchRunImport.ToRun(Walk("walk", T0, TimeSpan.FromMinutes(30))) };
        var fresh = WatchRunImport.NewWorkouts(new[] { Walk("walk", T0.AddHours(30), TimeSpan.FromMinutes(30)) },
            existing, new HashSet<string>());
        Assert.Empty(fresh);
    }
}
