using RunWise.Services;
using Xunit;

namespace RunWise.Tests;

public class TrainingAnalyticsTests
{
    private static readonly DateTime T0 = new(2026, 11, 7, 6, 0, 0);

    [Theory]
    [InlineData(30, null, 187)]    // 208 − 0.7 × 30
    [InlineData(30, 198, 198)]     // a real reading above the estimate wins
    [InlineData(null, 185, 185)]
    [InlineData(null, null, 190)]
    [InlineData(null, 90, 190)]    // too low to be a real max
    public void MaxHeartRate_UsesAgeOrTheHighestSeen(int? age, int? seen, int expected) =>
        Assert.Equal(expected, TrainingAnalytics.EstimateMaxHeartRate(age, seen));

    [Theory]
    [InlineData(100, HeartRateZone.Easy)]      // 50%
    [InlineData(120, HeartRateZone.FatBurn)]   // 60%
    [InlineData(150, HeartRateZone.Cardio)]    // 75%
    [InlineData(170, HeartRateZone.Peak)]      // 85%
    public void Zones_FollowShareOfMax(int bpm, HeartRateZone zone) =>
        Assert.Equal(zone, TrainingAnalytics.ZoneFor(bpm, 200));

    [Fact]
    public void TimeInZones_WeightsByTime_AndCapsWatchGaps()
    {
        var run = new List<(DateTime, int)>
        {
            (T0, 110),                 // easy for 10 s
            (T0.AddSeconds(10), 150),  // cardio for 20 s
            (T0.AddSeconds(30), 175),  // peak: 10-minute gap capped at 30 s
            (T0.AddMinutes(10).AddSeconds(30), 130),   // fat burn, last reading = 5 s
        };
        var z = TrainingAnalytics.TimeInZones(new[] { run }, 200);
        Assert.Equal(10, z.Seconds[HeartRateZone.Easy]);
        Assert.Equal(20, z.Seconds[HeartRateZone.Cardio]);
        Assert.Equal(30, z.Seconds[HeartRateZone.Peak]);
        Assert.Equal(5, z.Seconds[HeartRateZone.FatBurn]);
        Assert.Equal(1.0, Enum.GetValues<HeartRateZone>().Sum(z.Share), 6);
    }

    [Fact]
    public void Weeks_AreSevenDayBlocksEndingToday_AndPaceChangeIsPositiveWhenFaster()
    {
        var today = T0.Date;
        var runs = new[]
        {
            new RunTotals(today.AddDays(-20), 5, TimeSpan.FromMinutes(33), 300),   // 6:36 /km, 3 weeks ago
            new RunTotals(today.AddDays(-6), 5, TimeSpan.FromMinutes(30), 300),    // this week
            new RunTotals(today, 5, TimeSpan.FromMinutes(30), 300),                // 6:00 /km this week
        };
        var weeks = TrainingAnalytics.Weeks(runs, today, 6);

        Assert.Equal(6, weeks.Count);
        Assert.Equal(today, weeks[^1].End);
        Assert.Equal(10, weeks[^1].DistanceKm);
        Assert.Equal(2, weeks[^1].Runs);
        Assert.Null(weeks[^2].PaceMinPerKm);
        Assert.Equal(1, weeks.Count(w => w.Runs == 1));

        var change = TrainingAnalytics.PaceChange(weeks);
        Assert.NotNull(change);
        Assert.Equal((6.6 - 6.0) / 6.6, change!.Value, 6);
    }

    [Fact]
    public void WeeklyPace_IgnoresGpsJumps_ButDistanceStillCounts()
    {
        var today = T0.Date;
        var runs = new[]
        {
            new RunTotals(today, 5, TimeSpan.FromMinutes(30), 300),                  // 6:00 /km
            new RunTotals(today.AddDays(-1), 20, TimeSpan.FromMinutes(13), 300),     // 0:39 /km: GPS jump
        };
        var week = TrainingAnalytics.Weeks(runs, today, 1)[0];
        Assert.Equal(25, week.DistanceKm);          // still counted as distance
        Assert.Equal(6.0, week.PaceMinPerKm!.Value, 6);   // but not in the pace

        var onlyBad = TrainingAnalytics.Weeks(new[] { runs[1] }, today, 1)[0];
        Assert.Null(onlyBad.PaceMinPerKm);
    }

    [Fact]
    public void Fill_ComparesWithTheBestWeek()
    {
        Assert.Equal(0.5, TrainingAnalytics.Fill(10, new[] { 10.0, 20, 0 }));
        Assert.Equal(1.0, TrainingAnalytics.Fill(20, new[] { 10.0, 20 }));
        Assert.Equal(0.9, TrainingAnalytics.Fill(6.0, new[] { 5.4, 6.0 }, lowerIsBetter: true), 6);   // pace
        Assert.Equal(0, TrainingAnalytics.Fill(0, new[] { 10.0 }));
    }
}
