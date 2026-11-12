using RunWise.Services.InjuryRisk;
using Xunit;

namespace RunWise.Tests;

// UI state tests for the dashboard card and guidance in the LOW / MODERATE / HIGH states
public class RiskPresentationTests
{
    // Same samples the debug preview page renders
    private static RiskAssessment Low() => RiskPreviewSamples.Low(RunBuilder.Today);
    private static RiskAssessment Moderate() => RiskPreviewSamples.Moderate(RunBuilder.Today);
    private static RiskAssessment High() => RiskPreviewSamples.High(RunBuilder.Today);

    public static IEnumerable<object[]> States() => new[]
    {
        new object[] { RiskLevel.Low },
        new object[] { RiskLevel.Moderate },
        new object[] { RiskLevel.High },
    };

    private static RiskAssessment For(RiskLevel level) => level switch
    {
        RiskLevel.High => High(),
        RiskLevel.Moderate => Moderate(),
        _ => Low()
    };

    [Theory]
    [MemberData(nameof(States))]
    public void Card_MatchesLevel_AndAlwaysCarriesTheDisclaimer(RiskLevel level)
    {
        var a = For(level);
        Assert.Equal(level, a.Level);

        var card = RiskPresentation.Card(a);
        Assert.Equal(RiskGuidance.LevelLabel(level), card.LevelText);
        Assert.Equal(RiskPresentation.Colors(level).Accent, card.AccentHex);
        Assert.Equal(RiskGuidance.Disclaimer, card.Disclaimer);
        Assert.Contains(RiskGuidance.Disclaimer, card.AccessibilityDescription);
        Assert.Contains($"{a.Score} out of 100", card.AccessibilityDescription);
        Assert.False(string.IsNullOrWhiteSpace(card.Tip));
        Assert.True(card.TopFactors.Count <= RiskPresentation.MaxCardFactors);
        Assert.NotEmpty(RiskGuidance.Actions(a));
    }

    [Fact]
    public void LowCard_HasNoFactors_ModerateAndHighDo()
    {
        Assert.Empty(RiskPresentation.Card(Low()).TopFactors);
        Assert.NotEmpty(RiskPresentation.Card(Moderate()).TopFactors);
        Assert.Equal(RiskPresentation.MaxCardFactors, RiskPresentation.Card(High()).TopFactors.Count);
    }

    [Fact]
    public void NoAssessment_ShowsNotEnoughData()
    {
        var card = RiskPresentation.Card(null);
        Assert.Equal("Not enough data yet", card.Headline);
        Assert.Contains(RiskGuidance.Disclaimer, card.AccessibilityDescription);
    }

    [Fact]
    public void NewRunner_ShowsNotEnoughDataWithoutAScore()
    {
        var card = RiskPresentation.Card(RiskPreviewSamples.NotEnoughData(RunBuilder.Today));
        Assert.Equal("Not enough data yet", card.Headline);
        Assert.Equal("", card.ScoreText);
        Assert.False(card.HasEnoughData);
    }

    [Theory]
    [InlineData("#1E7A48", "#E4F7EC")]
    [InlineData("#8A5300", "#FFF3D6")]
    [InlineData("#B42318", "#FDECEC")]
    public void LevelColours_MeetWcagAAOnTheirBackgroundAndWhite(string accent, string soft)
    {
        Assert.True(Contrast(accent, soft) >= 4.5, $"{accent} on {soft}");
        Assert.True(Contrast(accent, "#FFFFFF") >= 4.5, $"{accent} on white");
    }

    [Fact]
    public void HighRisk_AsksThePlanToSwapForRecovery_AndCoachToEaseOff()
    {
        var a = High();
        var adj = RiskGuidance.Adjustment(a);
        Assert.True(adj.SwapForRecoveryRun);
        Assert.True(adj.CapIntensityToEasy);
        Assert.True(adj.VolumeMultiplier < 1);

        var prompt = RiskGuidance.CoachPromptContext(RiskGuidance.Context(a), easySessionChosen: false);
        Assert.Contains("HIGH", prompt);
        Assert.Contains("easy", prompt);
    }

    [Fact]
    public void LowRisk_LeavesPlanAndCoachUnchanged()
    {
        var a = Low();
        Assert.Equal(1.0, RiskGuidance.Adjustment(a).VolumeMultiplier);
        Assert.Equal("", RiskGuidance.CoachPromptContext(RiskGuidance.Context(a), false));
    }

    [Fact]
    public void SuggestedRun_LowRisk_SteadyEasyRunner_GetsATempoRunAtTheUsualDistance()
    {
        var s = RiskGuidance.SuggestedRun(Low(), typicalKm: 10);
        Assert.Equal(SessionKind.Tempo, s.Kind);
        Assert.Contains("about 10 km", s.Title);
    }

    [Fact]
    public void SuggestedRun_LowRisk_NoLongRunThisWeek_GetsALongRunWithinTenPercent()
    {
        // Usual week: 4 × 5 km plus a 10 km long run. This week: 3 short runs, no run today.
        var b = new RunBuilder().SteadyBase(7);
        foreach (var d in new[] { 8, 15, 22, 29, 36 }) b.Run(d, 10);
        foreach (var d in new[] { 1, 3, 5 }) b.Run(d, 5);
        var a = b.Assess();
        Assert.Equal(RiskLevel.Low, a.Level);

        var s = RiskGuidance.SuggestedRun(a, typicalKm: 5);
        Assert.Equal(SessionKind.Long, s.Kind);
        Assert.Contains("about 11 km", s.Title);   // 10 km longest × 1.1, never more
    }

    [Fact]
    public void SuggestedRun_LowRisk_AfterAFastWeek_IsNotAnotherTempo()
    {
        var a = new RunBuilder().SteadyBase(7).Run(0, 5, 5.4).Run(2, 5, 5.4).Run(4, 5, 5.4).Run(6, 5, 5.4).Assess();
        Assert.Equal(RiskLevel.Low, a.Level);
        Assert.True(a.Factors.Single(f => f.Id == RiskFactorId.IntensityJump).IsFlagged);
        Assert.Equal(SessionKind.Normal, RiskGuidance.SuggestedRun(a, typicalKm: 5).Kind);
    }

    [Fact]
    public void BigWeeklyJump_TipActionsAndSuggestion_AllAgreeOnOneWeeklyLimit()
    {
        // Like a real case: very little running, then ~71 km in the last 7 days
        var b = new RunBuilder().Run(27, 4).Run(24, 4).Run(20, 5);
        for (int d = 0; d < 7; d++) b.Run(d, d == 3 ? 15 : 9.3);
        var a = b.Assess();

        var target = RiskGuidance.WeeklyTargetKm(a);
        Assert.NotNull(target);
        Assert.True(target < a.Metrics.ThisWeekKm / 2);
        var limit = $"about {target:0} km";

        Assert.Contains(limit, RiskGuidance.Tip(a));
        var reduce = RiskGuidance.Actions(a).Single(x => x.Kind == RecommendedActionKind.ReduceVolume);
        Assert.Contains(limit, reduce.Detail);
        Assert.DoesNotContain("steady", reduce.Detail);

        // No offered run takes more than a third of the weekly limit
        foreach (var s in RiskGuidance.SessionOptions(a, typicalKm: 10))
        {
            var m = System.Text.RegularExpressions.Regex.Match(s.Title, @"about ([\d.]+) km");
            if (m.Success) Assert.True(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= target / 3, s.Title);
            if (s.Kind != SessionKind.Rest) Assert.Contains(limit, s.Detail);
        }

        var prompt = RiskGuidance.SessionChoicePrompt(a, RiskGuidance.SessionOptions(a, 10));
        Assert.Contains("never suggest holding or increasing distance", prompt);
        Assert.DoesNotContain(" km", prompt);
    }

    [Fact]
    public void FactorRows_HaveAShortSummary_AndBigJumpsReadAsTimesNotThousandsOfPercent()
    {
        // 1.2 km longest before, then a 13.7 km run: was "1,089% longer"
        var b = new RunBuilder().Run(27, 1.2).Run(24, 1.2).Run(20, 1.2);
        for (int d = 0; d < 7; d++) b.Run(d, d == 3 ? 13.7 : 9.6);
        var a = b.Assess();

        foreach (var f in a.Factors)
        {
            var summary = RiskGuidance.FactorSummary(f, a.Metrics);
            Assert.False(string.IsNullOrWhiteSpace(summary));
            Assert.True(summary.Length <= 50, $"{f.Name}: {summary}");
            Assert.DoesNotContain(",", f.Explanation.Split('(')[0].Replace(", ", " "));   // no "1,089%"
        }

        var longRun = a.Factors.Single(f => f.Id == RiskFactorId.LongRunSpike);
        Assert.Contains("11× as long as", longRun.Explanation);
        Assert.Equal("13.7 km vs your usual longest 1.2 km", RiskGuidance.FactorSummary(longRun, a.Metrics));
        Assert.Equal("Not enough history to check yet",
            RiskGuidance.FactorSummary(a.Factors.Single(f => f.Id == RiskFactorId.WeeklySpike), a.Metrics));
    }

    [Fact]
    public void Tip_UsesTheRunnersOwnNumbers()
    {
        var a = Moderate();
        Assert.Contains(a.FlaggedFactors.First().Id,
            new[] { RiskFactorId.WeeklySpike, RiskFactorId.AcuteChronicRatio, RiskFactorId.LongRunSpike });
        Assert.Contains(" km", RiskGuidance.Tip(a));
    }

    [Theory]
    [MemberData(nameof(States))]
    public void SessionOptions_StartWithTheRulePick_AndNeverOfferHardSessionsAboveLowRisk(RiskLevel level)
    {
        var a = For(level);
        var options = RiskGuidance.SessionOptions(a, typicalKm: 10);
        Assert.Equal(RiskGuidance.SuggestedRun(a, 10), options[0]);
        Assert.Equal(options.Count, options.Select(o => o.Kind).Distinct().Count());
        Assert.Contains(options, o => o.Kind == SessionKind.Rest);
        if (level != RiskLevel.Low)
            Assert.DoesNotContain(options, o => o.Kind is SessionKind.Tempo or SessionKind.Long or SessionKind.Normal);
    }

    [Fact]
    public void SessionChoicePrompt_ListsOnlyTheOptions_AndSendsNoNumbers()
    {
        var a = Moderate();
        var options = RiskGuidance.SessionOptions(a, typicalKm: 10);
        var prompt = RiskGuidance.SessionChoicePrompt(a, options);
        Assert.Contains("MODERATE", prompt);
        foreach (var o in options) Assert.Contains($"- {RiskGuidance.SessionId(o.Kind)}:", prompt);
        Assert.DoesNotContain("- tempo:", prompt);
        Assert.DoesNotContain(" km", prompt);
        Assert.DoesNotContain($"{a.Score}", prompt);
    }

    [Fact]
    public void ParseSessionChoice_AcceptsAnOfferedSession_WithTheRuleDistance()
    {
        var options = RiskGuidance.SessionOptions(Moderate(), typicalKm: 10);
        var choice = RiskGuidance.ParseSessionChoice(
            "Sure! {\"session\": \"recovery\", \"reason\": \"Your load is up, so keep it **very** gentle today.\"}", options);
        Assert.NotNull(choice);
        Assert.Equal(SessionKind.Recovery, choice!.Kind);
        Assert.Equal(options.Single(o => o.Kind == SessionKind.Recovery).Title, choice.Title);   // distance unchanged
        Assert.Equal("Your load is up, so keep it very gentle today.", choice.Detail);
    }

    [Theory]
    [InlineData("{\"session\": \"tempo\", \"reason\": \"Go fast!\"}")]   // not offered at moderate risk
    [InlineData("{\"session\": \"easy\"}")]                              // no reason
    [InlineData("{\"session\": 3, \"reason\": \"x\"}")]                  // wrong type
    [InlineData("Have an easy run today.")]                              // not JSON
    [InlineData("")]
    public void ParseSessionChoice_RejectsAnythingElse(string response)
    {
        Assert.Null(RiskGuidance.ParseSessionChoice(response, RiskGuidance.SessionOptions(Moderate(), typicalKm: 10)));
    }

    [Fact]
    public void SuggestedRun_ModerateRisk_IsShorterAndEasy()
    {
        var a = Moderate();
        var s = RiskGuidance.SuggestedRun(a, typicalKm: 10);
        if (RiskGuidance.Adjustment(a).SuggestRestDay)
            Assert.Equal(SessionKind.Rest, s.Kind);
        else
        {
            Assert.Equal(SessionKind.Easy, s.Kind);
            var km = double.Parse(System.Text.RegularExpressions.Regex.Match(s.Title, @"about ([\d.]+) km").Groups[1].Value,
                                  System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(km <= 8.5, s.Title);   // at most 85% of 10 km…
            if (RiskGuidance.WeeklyTargetKm(a) is double target)
                Assert.True(km <= target / 3, s.Title);   // …and within the shared weekly limit
        }
    }

    [Fact]
    public void SuggestedRun_HighRisk_IsRestOrAShortRecoveryRun()
    {
        var a = High();
        var s = RiskGuidance.SuggestedRun(a, typicalKm: 10);
        if (RiskGuidance.Adjustment(a).SuggestRestDay)
            Assert.Equal(SessionKind.Rest, s.Kind);
        else
        {
            Assert.Equal(SessionKind.Recovery, s.Kind);
            Assert.Contains("about 6 km", s.Title);     // 60% of 10 km
        }
    }

    [Fact]
    public void SuggestedRun_WithoutHistory_IsEasy_AndUnknownDistanceIsLeftOut()
    {
        var s = RiskGuidance.SuggestedRun(RiskPreviewSamples.NotEnoughData(RunBuilder.Today), typicalKm: 0);
        Assert.Equal(SessionKind.Easy, s.Kind);
        Assert.DoesNotContain("km", s.Title);
        Assert.Equal(SessionKind.Easy, RiskGuidance.SuggestedRun(null, 0).Kind);
    }

    [Fact]
    public void SuggestedRun_NeverGoesBelowOneKilometre()
    {
        var a = High();
        var s = RiskGuidance.SuggestedRun(a, typicalKm: 1.2);
        if (s.Kind != SessionKind.Rest) Assert.Contains("about 1 km", s.Title);
    }

    [Fact]
    public void SummaryPrompt_CarriesLevelAndPatterns_AndAsksForNoDiagnosis()
    {
        var a = High();
        var prompt = RiskGuidance.SummaryPrompt(RiskGuidance.Context(a));
        Assert.Contains("HIGH", prompt);
        Assert.Contains($"score {a.Score} out of 100", prompt);
        foreach (var f in a.FlaggedFactors) Assert.Contains(RiskGuidance.FactorPhrase(f.Id), prompt);
        Assert.Contains("do not diagnose", prompt);
        Assert.DoesNotContain(" km", prompt);   // no raw training numbers leave the phone
    }

    private static double Contrast(string a, string b)
    {
        static double L(string hex)
        {
            double C(int i) { var v = Convert.ToInt32(hex.Substring(i, 2), 16) / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * C(1) + 0.7152 * C(3) + 0.0722 * C(5);
        }
        var (l1, l2) = (L(a), L(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }
}
