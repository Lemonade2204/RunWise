using RunWise.Models;
using Xunit;

namespace RunWise.Tests;

public class ChallengeTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);

    private static Challenge Active(int days = 7) => new()
    {
        Status = "active",
        DurationDays = days,
        StartsAt = Start,
        EndsAt = Start.AddDays(days)
    };

    private static int _joinOrder;

    private static ChallengeStanding Runner(string name, double km, bool me = false) =>
        new() { UserId = Guid.NewGuid(), DisplayName = name, DistanceKm = km, IsMe = me, JoinedAt = Start.AddMinutes(_joinOrder++) };

    [Fact]
    public void State_FollowsStatusAndEndTime()
    {
        Assert.Equal(ChallengeState.Waiting, new Challenge { Status = "waiting" }.StateAt(Start));
        Assert.Equal(ChallengeState.Cancelled, new Challenge { Status = "cancelled" }.StateAt(Start));
        Assert.Equal(ChallengeState.Active, Active().StateAt(Start.AddDays(3)));
        Assert.Equal(ChallengeState.Finished, Active().StateAt(Start.AddDays(7)));
        Assert.Equal(ChallengeState.Finished, Active(3).StateAt(Start.AddDays(3)));
    }

    [Fact]
    public void TimeLeft_RoundsUpDaysThenHoursThenMinutes()
    {
        var c = Active(30);
        Assert.Equal("30 days left", c.TimeLeftText(Start.AddMinutes(1)));
        Assert.Equal("1 day left", c.TimeLeftText(Start.AddDays(29)));
        Assert.Equal("5 h left", c.TimeLeftText(Start.AddDays(30).AddHours(-5)));
        Assert.Equal("10 min left", c.TimeLeftText(Start.AddDays(30).AddMinutes(-10)));
        Assert.Equal("Finished", c.TimeLeftText(Start.AddDays(31)));
        Assert.Equal("1 day", new Challenge { DurationDays = 1 }.LengthText);
        Assert.Equal("14 days", new Challenge { DurationDays = 14 }.LengthText);
    }

    [Fact]
    public void EndedEarly_IsFinishedWithItsOwnLabel()
    {
        var c = Active();
        c.EndsAt = Start.AddDays(2);
        c.EndedEarly = true;

        Assert.Equal(ChallengeState.Finished, c.StateAt(Start.AddDays(2)));
        Assert.Equal("Ended early", c.TimeLeftText(Start.AddDays(2)));
        Assert.True(c.IsHost(c.CreatorId));
    }

    // Right after "End now" the server's end time can be a moment ahead of the phone's clock
    [Fact]
    public void EndedEarly_IsFinishedEvenBeforeThePhoneReachesTheEndTime()
    {
        var c = Active();
        c.EndsAt = Start.AddDays(2);
        c.EndedEarly = true;

        var phoneNow = Start.AddDays(2).AddSeconds(-1);
        Assert.Equal(ChallengeState.Finished, c.StateAt(phoneNow));
        Assert.Equal("Ended early", c.TimeLeftText(phoneNow));
    }

    [Fact]
    public void TwoRunners_KeepTheOneVsOneWording()
    {
        var me = Runner("Me", 5.2, me: true);
        var alex = Runner("Alex", 3.0);

        Assert.Equal("You're ahead by 2.2 km", ChallengeScore.Headline(new[] { me, alex }, finished: false));
        Assert.Equal("You won by 2.2 km", ChallengeScore.Headline(new[] { me, alex }, finished: true));
        me.DistanceKm = 1;
        Assert.Equal("2.0 km behind Alex", ChallengeScore.Headline(new[] { me, alex }, finished: false));
        Assert.Equal("Alex won by 2.0 km", ChallengeScore.Headline(new[] { me, alex }, finished: true));
        me.DistanceKm = 3.003;
        Assert.Equal("It's a tie!", ChallengeScore.Headline(new[] { me, alex }, finished: true));
    }

    [Fact]
    public void Groups_TalkAboutPlaces()
    {
        var me = Runner("Me", 4, me: true);
        var alex = Runner("Alex", 6);
        var sam = Runner("Sam", 2);
        var group = new[] { me, alex, sam };

        Assert.Equal("2nd · 2.0 km behind Alex", ChallengeScore.Headline(group, finished: false));
        Assert.Equal("Alex won · you were 2nd", ChallengeScore.Headline(group, finished: true));
        Assert.Equal(-1, ChallengeScore.Result(group));

        me.DistanceKm = 7;
        Assert.Equal("You're 1st · 1.0 km ahead", ChallengeScore.Headline(group, finished: false));
        Assert.Equal(1, ChallengeScore.Result(group));

        me.DistanceKm = 6;
        Assert.Equal("Tied for 1st!", ChallengeScore.Headline(group, finished: true));
        Assert.Equal(0, ChallengeScore.Result(group));
    }

    [Fact]
    public void Rank_SharesPlacesForTies()
    {
        var a = Runner("A", 5);
        var b = Runner("B", 5.005);
        var c = Runner("C", 2);

        var places = ChallengeScore.Rank(new[] { a, b, c }).Select(p => (p.Runner.DisplayName, p.Place, p.Tied)).ToList();

        Assert.Equal(1, places[0].Place);
        Assert.Equal(1, places[1].Place);
        Assert.True(places[0].Tied);
        Assert.Equal(("C", 3, false), places[2]);
    }

    [Fact]
    public void Colors_YouAreBlue_OthersByJoinOrder()
    {
        var host = Runner("Host", 0);
        var me = Runner("Me", 0, me: true);
        var late = Runner("Late", 0);

        var colors = ChallengeScore.Colors(new[] { late, me, host });

        Assert.Equal(ChallengeScore.MeColor, colors[me.UserId]);
        Assert.Equal(ChallengeScore.OtherColors[0], colors[host.UserId]);
        Assert.Equal(ChallengeScore.OtherColors[1], colors[late.UserId]);
    }

    [Fact]
    public void DateRange_IsCompact()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("20 Nov 2026", ChallengeScore.DateRange(new(2026, 11, 20, 8, 0, 0), new(2026, 11, 20, 20, 0, 0)));
            Assert.Equal("20–27 Nov 2026", ChallengeScore.DateRange(new(2026, 11, 20), new(2026, 11, 27)));
            Assert.Equal("28 Nov – 4 Dec 2026", ChallengeScore.DateRange(new(2026, 11, 28), new(2026, 12, 4)));
            Assert.Equal("30 Dec 2026 – 5 Jan 2027", ChallengeScore.DateRange(new(2026, 12, 30), new(2027, 1, 5)));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void Ordinals()
    {
        Assert.Equal("1st", ChallengeScore.Ordinal(1));
        Assert.Equal("2nd", ChallengeScore.Ordinal(2));
        Assert.Equal("3rd", ChallengeScore.Ordinal(3));
        Assert.Equal("4th", ChallengeScore.Ordinal(4));
        Assert.Equal("11th", ChallengeScore.Ordinal(11));
    }

    [Fact]
    public void Names_AreCapitalised()
    {
        Assert.Equal("Alex Smith", ChallengeScore.Name("  alex smith "));
        Assert.Equal("McLaren", ChallengeScore.Name("McLaren"));
        Assert.Equal("Runner", ChallengeScore.Name(""));
        Assert.Equal("Alex", new ChallengeStanding { DisplayName = "alex" }.DisplayName);
    }

    [Fact]
    public void Record_CountsWinsLossesTies()
    {
        Assert.Equal("2 wins · 1 loss", ChallengeScore.Record(new[] { 1, 1, -1 }));
        Assert.Equal("1 win · 0 losses · 2 ties", ChallengeScore.Record(new[] { 1, 0, 0 }));
    }

    [Fact]
    public void Bar_IsRelativeToTheLeader()
    {
        var a = Runner("A", 2);
        var b = Runner("B", 8);
        Assert.Equal(0.25, ChallengeScore.Bar(a, new[] { a, b }), 3);
        Assert.Equal(1.0, ChallengeScore.Bar(b, new[] { a, b }), 3);
        Assert.Equal(0, ChallengeScore.Bar(Runner("C", 0), new[] { Runner("D", 0) }));
    }
}
