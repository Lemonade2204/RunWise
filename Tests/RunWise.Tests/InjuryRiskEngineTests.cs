using RunWise.Services.InjuryRisk;
using Xunit;

namespace RunWise.Tests;

public class InjuryRiskEngineTests
{
    private static RiskFactor Factor(RiskAssessment a, RiskFactorId id) => a.Factors.Single(f => f.Id == id);

    [Fact]
    public void NoHistory_ReturnsNotEnoughDataWithLowRisk()
    {
        var a = new RunBuilder().Assess();

        Assert.False(a.HasEnoughData);
        Assert.Equal(RiskLevel.Low, a.Level);
        Assert.Equal(0, a.Score);
        Assert.Equal(ConfidenceLevel.Low, a.ConfidenceLevel);
        Assert.Equal("Not enough data yet", RiskGuidance.Headline(a));
    }

    [Fact]
    public void FewRuns_OrShortHistory_IsNotEnoughData()
    {
        Assert.False(new RunBuilder().Run(0, 5).Run(2, 5).Assess().HasEnoughData);          // 2 runs
        Assert.False(new RunBuilder().Run(0, 5).Run(2, 5).Run(5, 5).Run(9, 5).Assess().HasEnoughData); // 10 days
        Assert.True(new RunBuilder().Run(0, 5).Run(6, 5).Run(13, 5).Assess().HasEnoughData);
    }

    [Fact]
    public void SteadyTraining_IsLowWithNothingFlagged()
    {
        var a = new RunBuilder().SteadyBase(0, hr: 148).Assess();

        Assert.True(a.HasEnoughData);
        Assert.Equal(RiskLevel.Low, a.Level);
        Assert.Equal(0, a.Score);
        Assert.Empty(a.FlaggedFactors);
        Assert.True(a.UsedHeartRate);
        Assert.Equal(ConfidenceLevel.High, a.ConfidenceLevel);
        Assert.Equal(20, a.Metrics.ThisWeekKm, 3);
        Assert.Equal(20, a.Metrics.PreviousWeekKm, 3);
        Assert.Equal(120, a.Metrics.ThisWeekMinutes, 3); // duration = distance x pace
    }

    [Fact]
    public void SuddenWeeklySpike_FlagsWeeklySpikeOnly()
    {
        // 20 km/week, then 27.6 km this week (+38%) with no single run much longer than usual
        var a = new RunBuilder().SteadyBase(7)
            .Run(0, 6.9).Run(2, 6.9).Run(4, 6.9).Run(6, 6.9)
            .Assess();

        Assert.True(Factor(a, RiskFactorId.WeeklySpike).IsFlagged);
        Assert.False(Factor(a, RiskFactorId.LongRunSpike).IsFlagged);
        Assert.False(Factor(a, RiskFactorId.InsufficientRecovery).IsFlagged);
        Assert.True(a.Score > 0);
    }

    [Fact]
    public void LargeWeeklySpike_ReachesModerateOrHigher()
    {
        // 20 km/week, then 40 km (doubling) this week
        var a = new RunBuilder().SteadyBase(7)
            .Run(0, 10).Run(2, 10).Run(4, 10).Run(6, 10)
            .Assess();

        Assert.True(a.Level >= RiskLevel.Moderate);
        Assert.Equal(25, Factor(a, RiskFactorId.WeeklySpike).Points);
        Assert.True(Factor(a, RiskFactorId.AcuteChronicRatio).IsFlagged);
        Assert.Equal(RiskFactorId.WeeklySpike, a.FlaggedFactors.First().Id);
    }

    [Fact]
    public void SmallAbsoluteIncrease_IsNotASpike()
    {
        // 2 km -> 4 km is +100% but only +2 km
        var a = new RunBuilder()
            .Run(13, 1).Run(10, 1).Run(20, 1).Run(27, 1)
            .Run(5, 2).Run(1, 2)
            .Assess();

        Assert.False(Factor(a, RiskFactorId.WeeklySpike).IsFlagged);
    }

    [Fact]
    public void LongRunSpike_IsFlaggedWhenOneRunIsMuchLonger()
    {
        // Lower weekly distance than usual, but one 9 km run against a 5 km usual longest
        var a = new RunBuilder().SteadyBase(7)
            .Run(6, 4).Run(4, 4).Run(1, 9)
            .Assess();

        var longRun = Factor(a, RiskFactorId.LongRunSpike);
        Assert.Equal(longRun.MaxPoints, longRun.Points);
        Assert.False(Factor(a, RiskFactorId.WeeklySpike).IsFlagged);
        Assert.Equal(9, a.Metrics.LongestRecentRunKm);
        Assert.Equal(5, a.Metrics.LongestBaselineRunKm);
    }

    [Fact]
    public void TooManyConsecutiveDays_FlagsRecovery()
    {
        var builder = new RunBuilder().SteadyBase(14);
        for (int d = 0; d < 8; d++) builder.Run(d, 3);
        var a = builder.Assess();

        Assert.Equal(8, a.Metrics.ConsecutiveRunDays);
        var recovery = Factor(a, RiskFactorId.InsufficientRecovery);
        Assert.Equal(recovery.MaxPoints, recovery.Points);
        Assert.Contains(RiskGuidance.Actions(a), x => x.Kind == RecommendedActionKind.RestDay);
    }

    [Fact]
    public void FourDaysInARow_IsNotFlagged_AndTodayWithoutARunDoesNotBreakTheStreakYet()
    {
        var four = new RunBuilder().SteadyBase(14).Run(1, 3).Run(2, 3).Run(3, 3).Run(4, 3).Assess();
        Assert.Equal(4, four.Metrics.ConsecutiveRunDays);
        Assert.False(Factor(four, RiskFactorId.InsufficientRecovery).IsFlagged);
    }

    [Fact]
    public void RecoveryIsCheckedEvenWithoutEnoughHistory()
    {
        var builder = new RunBuilder();
        for (int d = 0; d < 7; d++) builder.Run(d, 3);
        var a = builder.Assess();

        Assert.False(a.HasEnoughData);
        Assert.True(Factor(a, RiskFactorId.InsufficientRecovery).IsFlagged);
        Assert.Single(a.Factors);
    }

    [Fact]
    public void PaceJump_FlagsIntensity()
    {
        // Usual 6:00 /km, this week everything at 5:00 /km (17% faster)
        var a = new RunBuilder().SteadyBase(7)
            .Run(0, 5, 5.0).Run(2, 5, 5.0).Run(4, 5, 5.0).Run(6, 5, 5.0)
            .Assess();

        var intensity = Factor(a, RiskFactorId.IntensityJump);
        Assert.Equal(intensity.MaxPoints, intensity.Points);
        Assert.Equal(6.0, a.Metrics.BaselinePaceMinPerKm);
        Assert.False(Factor(a, RiskFactorId.WeeklySpike).IsFlagged);
    }

    [Fact]
    public void SlightlyFasterPace_IsNotFlagged()
    {
        var a = new RunBuilder().SteadyBase(7)
            .Run(0, 5, 5.85).Run(2, 5, 5.85).Run(4, 5, 5.85).Run(6, 5, 5.85)
            .Assess();

        Assert.False(Factor(a, RiskFactorId.IntensityJump).IsFlagged);
    }

    [Fact]
    public void HeartRateElevatedAtSamePace_FlagsCardiacStrain()
    {
        var a = new RunBuilder().SteadyBase(7, hr: 145)
            .Run(0, 5, 6.0, 158).Run(2, 5, 6.0, 159).Run(4, 5, 6.0, 157).Run(6, 5, 6.0, 158)
            .Assess();

        var cardiac = Factor(a, RiskFactorId.CardiacStrain);
        Assert.True(cardiac.IsFlagged);
        Assert.True(a.UsedHeartRate);
        Assert.Contains("13 bpm", cardiac.Explanation);
    }

    [Fact]
    public void HeartRateRisingAcrossRecentRunsAtSamePace_FlagsCardiacStrain()
    {
        // Baseline at 150 bpm; last three runs at the same pace climb 150 -> 155 -> 160
        var a = new RunBuilder().SteadyBase(7, hr: 150)
            .Run(6, 5, 6.0, 150).Run(4, 5, 6.0, 150).Run(2, 5, 6.0, 155).Run(0, 5, 6.0, 160)
            .Assess();

        Assert.True(Factor(a, RiskFactorId.CardiacStrain).IsFlagged);
    }

    [Fact]
    public void HeartRateAtFasterPace_IsNotComparedWithSlowerBaseline()
    {
        // Higher HR on runs that are 15% faster isn't "higher HR at the same pace"
        var a = new RunBuilder().SteadyBase(7, hr: 145)
            .Run(0, 5, 5.1, 165).Run(4, 5, 5.1, 166)
            .Assess();

        var cardiac = a.Factors.SingleOrDefault(f => f.Id == RiskFactorId.CardiacStrain);
        Assert.True(cardiac == null || !cardiac.IsFlagged);
    }

    [Fact]
    public void MissingHeartRate_StillAssessesWithLowerConfidence()
    {
        var withHr = new RunBuilder().SteadyBase(0, hr: 148).Assess();
        var withoutHr = new RunBuilder().SteadyBase(0).Assess();

        Assert.True(withoutHr.HasEnoughData);
        Assert.False(withoutHr.UsedHeartRate);
        Assert.DoesNotContain(withoutHr.Factors, f => f.Id == RiskFactorId.CardiacStrain);
        Assert.True(withoutHr.Confidence < withHr.Confidence);
        Assert.Equal(ConfidenceLevel.Medium, withoutHr.ConfidenceLevel);
    }

    [Fact]
    public void MissingHeartRate_StillDetectsSpikes()
    {
        var a = new RunBuilder().SteadyBase(7)
            .Run(0, 10).Run(2, 10).Run(4, 10).Run(6, 10)
            .Assess();

        Assert.False(a.UsedHeartRate);
        Assert.True(a.Level >= RiskLevel.Moderate);
    }

    [Fact]
    public void ManyFactorsTogether_AreHighAndCappedAt100()
    {
        var builder = new RunBuilder().SteadyBase(7, hr: 145);
        for (int d = 0; d < 8; d++) builder.Run(d, 9, 5.0, 170);
        var a = builder.Assess();

        Assert.Equal(RiskLevel.High, a.Level);
        Assert.True(a.Score <= 100);
    }

    [Fact]
    public void Thresholds_AreConfigurable()
    {
        var builder = new RunBuilder().SteadyBase(7).Run(0, 6.9).Run(2, 6.9).Run(4, 6.9).Run(6, 6.9);
        var strict = builder.Assess(InjuryRiskConfig.Default with { WeeklySpikeStartRatio = 0.5, WeeklySpikeMaxRatio = 0.9 });

        Assert.False(strict.Factors.Single(f => f.Id == RiskFactorId.WeeklySpike).IsFlagged);
    }

    [Fact]
    public void Assessment_RoundTripsThroughJson_AsTheStoreSavesIt()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
        var a = RiskPreviewSamples.High(RunBuilder.Today);
        var inputs = new List<RunInput> { new(RunBuilder.NowUtc, 5, 6, null), new(RunBuilder.NowUtc, 8, 5.5, 151) };

        var back = System.Text.Json.JsonSerializer.Deserialize<RiskAssessment>(System.Text.Json.JsonSerializer.Serialize(a, options), options)!;
        var backInputs = System.Text.Json.JsonSerializer.Deserialize<List<RunInput>>(System.Text.Json.JsonSerializer.Serialize(inputs, options), options)!;

        Assert.Equal(a.Score, back.Score);
        Assert.Equal(a.Level, back.Level);
        Assert.Equal(a.Factors.Count, back.Factors.Count);
        Assert.Equal(a.FlaggedFactors.Select(f => f.Id), back.FlaggedFactors.Select(f => f.Id));
        Assert.Equal(a.Metrics, back.Metrics);
        Assert.Equal(inputs, backInputs);
    }

    [Fact]
    public void FutureRuns_AreIgnored()
    {
        var samples = new RunBuilder().SteadyBase(0).Samples();
        var a = new InjuryRiskEngine().Assess(samples, RunBuilder.Today.AddDays(-14), RunBuilder.NowUtc);

        Assert.All(samples.Where(s => s.Day > RunBuilder.Today.AddDays(-14)), s => Assert.True(s.Day > a.Day));
        Assert.Equal(RunBuilder.Today.AddDays(-14), a.Day);
    }
}

public class RunSampleSanitizerTests
{
    private static readonly DateTime Now = RunBuilder.NowUtc;
    private static DateTime At(int daysAgo, int hour = 7) => DateTime.SpecifyKind(RunBuilder.Today.AddDays(-daysAgo).AddHours(hour), DateTimeKind.Utc);

    [Fact]
    public void Duplicates_AreMerged_KeepingHeartRate()
    {
        var samples = RunSampleSanitizer.Clean(new[]
        {
            new RunInput(At(1), 5.00, 6, null),
            new RunInput(At(1).AddMinutes(1), 5.05, 6, 150),
        }, TimeZoneInfo.Utc, Now);

        var s = Assert.Single(samples);
        Assert.Equal(150, s.AvgHeartRate);
    }

    [Fact]
    public void ImplausibleValues_AreDroppedOrBlanked()
    {
        var samples = RunSampleSanitizer.Clean(new[]
        {
            new RunInput(At(1), 5, 1.2, 150),          // 50 km/h: GPS jump, dropped
            new RunInput(At(2), 0.05, 6, 150),         // too short, dropped
            new RunInput(At(3), double.NaN, 6, 150),   // broken, dropped
            new RunInput(At(4), 5, 6, 300),            // impossible HR, kept without HR
            new RunInput(At(5), 3, 40, 120),           // 40 min/km: GPS gap, distance kept, pace ignored
            new RunInput(At(-3), 5, 6, 150),           // in the future, dropped
        }, TimeZoneInfo.Utc, Now);

        Assert.Equal(2, samples.Count);
        Assert.Null(samples.Single(s => s.Day == RunBuilder.Today.AddDays(-4)).AvgHeartRate);
        Assert.Null(samples.Single(s => s.Day == RunBuilder.Today.AddDays(-5)).PaceMinPerKm);
    }

    [Fact]
    public void Days_FollowTheGivenTimeZone()
    {
        // 23:30 UTC is already the next morning in UTC+8
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var start = DateTime.SpecifyKind(RunBuilder.Today.AddDays(-2).AddHours(23).AddMinutes(30), DateTimeKind.Utc);

        var s = Assert.Single(RunSampleSanitizer.Clean(new[] { new RunInput(start, 5, 6, null) }, zone, Now));
        Assert.Equal(RunBuilder.Today.AddDays(-1), s.Day);
    }
}
