using RunWise.Services.InjuryRisk;
using Xunit;

namespace RunWise.Tests;

// The recommendation uses the runner's profile: experience from the run history and
// heart-rate targets from age or the highest heart rate seen on runs.
public class RunnerProfileTests
{
    private static readonly DateTime Today = RunBuilder.Today;

    // ---------- Experience level ----------

    [Theory]
    [InlineData(0, 0, ExperienceLevel.New)]
    [InlineData(4, 30, ExperienceLevel.New)]          // under 5 runs, however long ago
    [InlineData(5, 70, ExperienceLevel.Beginner)]     // 5+ runs but under 20
    [InlineData(25, 21, ExperienceLevel.Beginner)]    // plenty of runs, but only 3 weeks of running
    [InlineData(20, 56, ExperienceLevel.Regular)]     // 20 runs over 8 weeks
    public void Experience_FromRunCountAndWeeksRunning(int runs, int daysSinceFirstRun, ExperienceLevel expected)
    {
        DateTime? first = runs > 0 ? Today.AddDays(-daysSinceFirstRun) : null;
        Assert.Equal(expected, RunnerProfile.From(runs, first, Today, age: null, highestHeartRate: null).Experience);
    }

    // ---------- Max heart rate ----------

    [Fact]
    public void MaxHeartRate_FromAge()
    {
        // 208 - 0.7 × 30 = 187
        Assert.Equal(187, RunnerProfile.From(30, Today.AddDays(-90), Today, age: 30, highestHeartRate: null).MaxHeartRate);
    }

    [Fact]
    public void MaxHeartRate_UsesTheHigherOfAgeEstimateAndWhatWasSeenOnRuns()
    {
        Assert.Equal(195, RunnerProfile.From(30, Today.AddDays(-90), Today, age: 30, highestHeartRate: 195).MaxHeartRate);
    }

    [Fact]
    public void MaxHeartRate_UnknownWithoutAgeOrHeartRate_SoNoTargetsAreShown()
    {
        var p = RunnerProfile.From(30, Today.AddDays(-90), Today, age: null, highestHeartRate: null);
        Assert.Null(p.MaxHeartRate);
        Assert.Equal("", p.HeartRateTarget(SessionKind.Easy));
    }

    [Fact]
    public void MaxHeartRate_IgnoresImplausibleReadings()
    {
        Assert.Null(RunnerProfile.From(30, Today.AddDays(-90), Today, age: null, highestHeartRate: 250).MaxHeartRate);
    }

    [Fact]
    public void HeartRateTargets_RoundedToFiveBpm()
    {
        var p = new RunnerProfile(ExperienceLevel.Regular, 187);
        Assert.Contains("under about 120 bpm", p.HeartRateTarget(SessionKind.Recovery));   // 65% = 121.6
        Assert.Contains("under about 135 bpm", p.HeartRateTarget(SessionKind.Easy));       // 72% = 134.6
        Assert.Contains("150–165 bpm", p.HeartRateTarget(SessionKind.Tempo));              // 80–87%
        Assert.Equal("", p.HeartRateTarget(SessionKind.Rest));
    }

    // ---------- Session options ----------

    [Fact]
    public void LowRisk_RegularRunner_CanStillGetATempoRun()
    {
        var regular = new RunnerProfile(ExperienceLevel.Regular, null);
        Assert.Equal(SessionKind.Tempo, RiskGuidance.SuggestedRun(RiskPreviewSamples.Low(Today), 10, regular).Kind);
    }

    [Fact]
    public void LowRisk_Beginner_GetsNoTempoRun()
    {
        var beginner = new RunnerProfile(ExperienceLevel.Beginner, null);
        var options = RiskGuidance.SessionOptions(RiskPreviewSamples.Low(Today), 10, beginner);
        Assert.DoesNotContain(options, o => o.Kind == SessionKind.Tempo);
        Assert.Contains("still building up", options.First(o => o.Kind == SessionKind.Normal).Detail);
    }

    [Fact]
    public void LowRisk_NewRunner_GetsNoLongRunOrTempo()
    {
        // Same history that gives a regular runner a long run
        var b = new RunBuilder().SteadyBase(7);
        foreach (var d in new[] { 8, 15, 22, 29, 36 }) b.Run(d, 10);
        foreach (var d in new[] { 1, 3, 5 }) b.Run(d, 5);
        var a = b.Assess();

        Assert.Equal(SessionKind.Long, RiskGuidance.SuggestedRun(a, 5, new RunnerProfile(ExperienceLevel.Regular, null)).Kind);
        var options = RiskGuidance.SessionOptions(a, 5, new RunnerProfile(ExperienceLevel.New, null));
        Assert.DoesNotContain(options, o => o.Kind is SessionKind.Long or SessionKind.Tempo);
    }

    [Fact]
    public void NotEnoughData_NewRunner_GetsARunWalk()
    {
        var s = RiskGuidance.SuggestedRun(RiskPreviewSamples.NotEnoughData(Today), 0, new RunnerProfile(ExperienceLevel.New, null));
        Assert.Equal(SessionKind.Easy, s.Kind);
        Assert.Contains("run-walk", s.Title);
    }

    [Fact]
    public void EverySession_GetsAHeartRateTarget_WhenMaxHeartRateIsKnown()
    {
        var p = new RunnerProfile(ExperienceLevel.Regular, 187);
        foreach (var o in RiskGuidance.SessionOptions(RiskPreviewSamples.Moderate(Today), 8, p))
        {
            if (o.Kind == SessionKind.Rest) Assert.DoesNotContain("bpm", o.Detail);
            else Assert.Contains("bpm", o.Detail);
        }
    }

    [Fact]
    public void NoProfile_BehavesExactlyAsBefore()
    {
        var a = RiskPreviewSamples.Low(Today);
        Assert.Equal(
            RiskGuidance.SessionOptions(a, 10).Select(o => (o.Kind, o.Title, o.Detail)),
            RiskGuidance.SessionOptions(a, 10, RunnerProfile.Unknown).Select(o => (o.Kind, o.Title, o.Detail)));
    }

    // ---------- AI prompt ----------

    [Fact]
    public void AiPrompt_GetsExperienceButNeverAgeOrHeartRate()
    {
        var a = RiskPreviewSamples.Low(Today);
        var p = new RunnerProfile(ExperienceLevel.Beginner, 187);
        var prompt = RiskGuidance.SessionChoicePrompt(a, RiskGuidance.SessionOptions(a, 10, p), p);
        Assert.Contains("beginner", prompt);
        Assert.DoesNotContain("187", prompt);
        Assert.DoesNotContain("bpm", prompt);
    }
}
