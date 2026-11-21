using RunWise.Services;
using Xunit;

namespace RunWise.Tests;

public class GpsFilterTests
{
    private const double Lat = 14.5995, Lon = 120.9842;
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 6, 0, 0, TimeSpan.Zero);

    // metres north of the start, as degrees of latitude
    private static double North(double metres) => Lat + metres / 111_195.0;

    private static GpsFix Fix(double lat, double lon, double accuracy, int second) =>
        new(lat, lon, accuracy, T0.AddSeconds(second));

    private static double Run(GpsFilter filter, IEnumerable<GpsFix> fixes) =>
        fixes.Sum(f => filter.Add(f, f.Time).DistanceMeters);

    [Fact]
    public void Straight_run_distance_is_close_to_real()
    {
        // 3 m/s for 10 minutes = 1800 m, with ±3 m east-west noise
        var rng = new Random(1);
        var fixes = Enumerable.Range(0, 601).Select(s =>
            Fix(North(s * 3.0 + (rng.NextDouble() - 0.5) * 2), Lon + (rng.NextDouble() - 0.5) * 6 / 107_000, 5, s));

        var distance = Run(new GpsFilter(), fixes);

        Assert.InRange(distance, 1800 * 0.97, 1800 * 1.03);
    }

    [Fact]
    public void Slow_walk_is_still_counted()
    {
        // 1 m/s for 5 minutes = 300 m, fixes with 10 m accuracy
        var rng = new Random(3);
        var fixes = Enumerable.Range(0, 301).Select(s =>
            Fix(North(s * 1.0 + (rng.NextDouble() - 0.5) * 2), Lon + (rng.NextDouble() - 0.5) * 4 / 107_000, 10, s));

        var distance = Run(new GpsFilter(), fixes);

        Assert.InRange(distance, 300 * 0.93, 300 * 1.07);
    }

    [Fact]
    public void Standing_still_with_jitter_adds_almost_nothing()
    {
        var rng = new Random(2);
        var fixes = Enumerable.Range(0, 120).Select(s =>
            Fix(North((rng.NextDouble() - 0.5) * 8), Lon + (rng.NextDouble() - 0.5) * 8 / 107_000, 8, s));

        var distance = Run(new GpsFilter(), fixes);

        Assert.True(distance < 15, $"standing still added {distance:0} m");
    }

    [Fact]
    public void Inaccurate_fixes_are_rejected()
    {
        var filter = new GpsFilter();
        var step = filter.Add(Fix(Lat, Lon, 60, 0), T0);

        Assert.False(step.Accepted);
        Assert.False(filter.HasFix);
    }

    [Fact]
    public void Old_fixes_are_rejected()
    {
        var filter = new GpsFilter();
        var step = filter.Add(Fix(Lat, Lon, 5, 0), T0.AddMinutes(5));

        Assert.False(step.Accepted);
    }

    [Fact]
    public void A_single_glitch_jump_is_ignored()
    {
        var filter = new GpsFilter();
        filter.Add(Fix(Lat, Lon, 5, 0), T0);
        var jump = filter.Add(Fix(North(500), Lon, 5, 1), T0.AddSeconds(1));

        Assert.False(jump.Accepted);
        Assert.Equal(0, jump.DistanceMeters);
    }

    [Fact]
    public void Filter_recovers_when_the_position_really_moved()
    {
        // e.g. the first fix was wrong: after a few consistent fixes elsewhere, it follows them
        var filter = new GpsFilter();
        filter.Add(Fix(Lat, Lon, 5, 0), T0);
        GpsStep last = default;
        for (var s = 1; s <= GpsFilter.MaxRejectedJumps; s++)
            last = filter.Add(Fix(North(500), Lon, 5, s), T0.AddSeconds(s));

        Assert.True(last.Accepted);
        Assert.Equal(0, last.DistanceMeters);

        var next = filter.Add(Fix(North(510), Lon, 5, 10), T0.AddSeconds(10));
        Assert.True(next.Accepted);
    }

    [Fact]
    public void Reset_does_not_count_the_gap()
    {
        var filter = new GpsFilter();
        filter.Add(Fix(Lat, Lon, 5, 0), T0);
        filter.Reset();
        var step = filter.Add(Fix(North(200), Lon, 5, 120), T0.AddSeconds(120));

        Assert.True(step.Accepted);
        Assert.Equal(0, step.DistanceMeters);
    }

    [Fact]
    public void Haversine_matches_known_distance()
    {
        // one degree of latitude is about 111.2 km
        Assert.InRange(GpsFilter.DistanceMeters(0, 0, 1, 0), 111_100, 111_300);
    }
}
