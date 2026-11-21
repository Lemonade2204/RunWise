using RunWise.Models;
using Xunit;

namespace RunWise.Tests;

public class ChallengeNudgeTests
{
    // 6 pm, day 2 of a 3-day challenge
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.FromHours(8));
    private static readonly DateTimeOffset Evening = new(2026, 11, 21, 18, 0, 0, TimeSpan.FromHours(8));

    private static Challenge Active() => new()
    {
        Id = Guid.NewGuid(), Status = "active", DurationDays = 3, StartsAt = Start, EndsAt = Start.AddDays(3)
    };

    private static List<ChallengeStanding> Runners(double me, double alex, bool meHost = true) => new()
    {
        new() { UserId = Guid.NewGuid(), DisplayName = "Me", IsMe = true, IsHost = meHost, DistanceKm = me, JoinedAt = Start },
        new() { UserId = Guid.NewGuid(), DisplayName = "Alex", IsHost = !meHost, DistanceKm = alex, JoinedAt = Start.AddMinutes(1) },
    };

    private static readonly Func<string, bool> NothingSent = _ => false;

    [Fact]
    public void Nudge_InTheEvening_WhenYouHaventRunToday()
    {
        var notices = ChallengeNudge.Decide(Active(), Runners(2, 3.2), Evening, ranToday: false, NothingSent);

        var nudge = Assert.Single(notices);
        Assert.Equal("You're 2nd, 1.2 km behind Alex. A run today closes the gap.", nudge.Body);
        Assert.Equal("2 days left in your challenge", nudge.Title);
    }

    [Fact]
    public void NoNudge_WhenYouRanToday_OutsideTheWindow_OrAlreadySent()
    {
        Assert.Empty(ChallengeNudge.Decide(Active(), Runners(2, 3), Evening, ranToday: true, NothingSent));
        Assert.Empty(ChallengeNudge.Decide(Active(), Runners(2, 3), Evening.AddHours(-6), ranToday: false, NothingSent));
        Assert.Empty(ChallengeNudge.Decide(Active(), Runners(2, 3), Evening, ranToday: false, _ => true));
    }

    [Fact]
    public void Nudge_WordsTheLeadAndTheLastDay()
    {
        var c = Active();
        var lastEvening = Evening.AddDays(1);   // ends the next morning

        var nudge = Assert.Single(ChallengeNudge.Decide(c, Runners(5, 4.2), lastEvening, false, NothingSent));

        Assert.Equal("Last day of your challenge!", nudge.Title);
        Assert.Equal("You lead by 0.8 km over Alex. A run today keeps the gap.", nudge.Body);
    }

    [Fact]
    public void Ended_IsSentOnce_WithTheResult()
    {
        var c = Active();
        var after = Start.AddDays(3).AddMinutes(30);

        var end = Assert.Single(ChallengeNudge.Decide(c, Runners(6, 4), after, false, NothingSent));
        Assert.Equal("You won the challenge!", end.Title);
        Assert.Equal("Final: You 6.0 km · Alex 4.0 km. Tap to see the summary.", end.Body);
        Assert.Equal($"challengesummary?id={c.Id}", end.Route);

        Assert.Empty(ChallengeNudge.Decide(c, Runners(6, 4), after, false, key => key == ChallengeNudge.EndKey(c.Id)));
        // old results aren't announced
        Assert.Empty(ChallengeNudge.Decide(c, Runners(6, 4), after.AddDays(4), false, NothingSent));
        Assert.Equal("Alex won the challenge", ChallengeNudge.Decide(c, Runners(3, 4), after, false, NothingSent)[0].Title);
    }

    [Fact]
    public void Started_TellsTheOthersButNotTheHost()
    {
        var c = Active();
        var justAfter = Start.AddHours(1);

        var started = Assert.Single(ChallengeNudge.Decide(c, Runners(0, 0, meHost: false), justAfter, false, NothingSent));
        Assert.Equal("Your challenge has started!", started.Title);
        Assert.Empty(ChallengeNudge.Decide(c, Runners(0, 0, meHost: true), justAfter, false, NothingSent));
    }
}
