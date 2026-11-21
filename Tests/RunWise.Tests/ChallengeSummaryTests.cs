using RunWise.Models;
using Xunit;

namespace RunWise.Tests;

public class ChallengeSummaryTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 18, 0, 0, TimeSpan.Zero);

    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Alex = Guid.NewGuid();
    private static readonly Guid Sam = Guid.NewGuid();

    private static readonly List<ChallengeRunner> Runners = new()
    {
        new(Me, "You", true, ChallengeScore.MeColor, true),
        new(Alex, "Alex", false, ChallengeScore.OtherColors[0], true),
        new(Sam, "Sam", false, ChallengeScore.OtherColors[1], false),
    };

    private static ChallengeRun Run(Guid user, double hoursIn, double km, int seconds = 1800) => new()
    {
        UserId = user,
        IsMe = user == Me,
        StartedAt = Start.AddHours(hoursIn),
        DistanceKm = km,
        DurationSeconds = seconds
    };

    [Fact]
    public void Days_FollowTheChosenLength()
    {
        var runs = new[]
        {
            Run(Me, 1, 5),
            Run(Alex, 23.9, 3),          // still day 1
            Run(Me, 24.1, 4),            // day 2
            Run(Sam, 24 * 13 + 5, 2),    // day 14
            Run(Me, 24 * 14 + 1, 9)      // after the end: ignored
        };

        var days = ChallengeSummaryBuilder.BuildDays(runs, Start, Start.AddDays(14));

        Assert.Equal(14, days.Count);
        Assert.Equal(5, days[0].KmOf(Me));
        Assert.Equal(3, days[0].KmOf(Alex));
        Assert.Equal(Me, days[0].WinnerId(Runners.Select(r => r.UserId)));
        Assert.Equal(4, days[1].KmOf(Me));
        Assert.Equal(2, days[13].KmOf(Sam));
        Assert.False(days[3].HasRuns);
        Assert.Null(days[3].WinnerId(Runners.Select(r => r.UserId)));
    }

    [Fact]
    public void EndedEarly_OnlyShowsTheDaysPlayed()
    {
        var days = ChallengeSummaryBuilder.BuildDays(new[] { Run(Me, 50, 4) }, Start, Start.AddHours(60));

        Assert.Equal(3, days.Count);
        Assert.Equal(4, days[2].KmOf(Me));
    }

    [Fact]
    public void Compare_HasOneValuePerRunner_AndMarksTheBest()
    {
        var runs = new List<ChallengeRun>
        {
            Run(Me, 1, 5, 1800),     // 10 km/h
            Run(Me, 30, 3, 1200),
            Run(Alex, 2, 6, 3600),   // 6 km/h
            Run(Sam, 3, 1, 600),
        };
        var days = ChallengeSummaryBuilder.BuildDays(runs, Start, Start.AddDays(7));

        var rows = ChallengeSummaryBuilder.Compare(Runners, runs, days).ToDictionary(r => r.Label);

        var total = rows["Total distance"];
        Assert.Equal(new[] { "8.0 km", "6.0 km", "1.0 km" }, total.Values);
        Assert.Equal(new[] { true, false, false }, total.Best);
        Assert.Equal(new[] { false, true, false }, rows["Longest run"].Best);
        Assert.Equal(new[] { true, false, false }, rows["Days active"].Best);   // 2 vs 1 vs 1
    }

    [Fact]
    public void Best_HighlightsSharedTopButNotEveryoneLevel()
    {
        Assert.Equal(new[] { true, true, false }, ChallengeSummaryBuilder.BestOf(new double?[] { 5, 5, 2 }, 0.01));
        Assert.Equal(new[] { false, false }, ChallengeSummaryBuilder.BestOf(new double?[] { 3, 3 }, 0.01));
        Assert.Equal(new[] { false, false }, ChallengeSummaryBuilder.BestOf(new double?[] { 0, 0 }, 0.01));
        Assert.Equal(new[] { true, false }, ChallengeSummaryBuilder.BestOf(new double?[] { 3, null }, 0.01));
    }

    [Fact]
    public void CompareDay_UsesOnlyThatDaysRuns()
    {
        var runs = new[] { Run(Me, 1, 5), Run(Me, 2, 1), Run(Alex, 3, 4), Run(Alex, 30, 20) };
        var days = ChallengeSummaryBuilder.BuildDays(runs, Start, Start.AddDays(7));

        var rows = ChallengeSummaryBuilder.CompareDay(Runners, days[0]).ToDictionary(r => r.Label);

        Assert.Equal(new[] { "6.0 km", "4.0 km", "0.0 km" }, rows["Total distance"].Values);   // day 2's 20 km isn't counted
        Assert.Equal(new[] { true, false, false }, rows["Runs"].Best);
        Assert.False(rows.ContainsKey("Days won"));
    }

    [Fact]
    public void CompareRun_PicksEachRunnersNthRun()
    {
        var runs = new[] { Run(Me, 1, 3), Run(Me, 2, 1), Run(Alex, 3, 2) };
        var days = ChallengeSummaryBuilder.BuildDays(runs, Start, Start.AddDays(7));

        var second = ChallengeSummaryBuilder.CompareRun(Runners, days[0], 1).ToDictionary(r => r.Label);

        Assert.Equal(new[] { "1.0 km", "—", "—" }, second["Distance"].Values);
        Assert.Equal(new[] { true, false, false }, second["Distance"].Best);
        Assert.Equal(2, days[0].MostRuns);
    }

    [Fact]
    public void Duration_ShowsSecondsUnderAnHour()
    {
        Assert.Equal("5m 12s", ChallengeSummaryBuilder.Duration(312));
        Assert.Equal("5m", ChallengeSummaryBuilder.Duration(300));
        Assert.Equal("25s", ChallengeSummaryBuilder.Duration(25));
        Assert.Equal("1h 5m", ChallengeSummaryBuilder.Duration(3912));
    }
}
