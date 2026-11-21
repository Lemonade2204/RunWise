using RunWise.Services;
using Xunit;

namespace RunWise.Tests;

public class GpsSignalTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 9, 0, 0, TimeSpan.Zero);

    private static LocationFix Fix(double? accuracy, double secondsAgo) =>
        new(52.5, 13.4, accuracy, null, null, null, null, Now.AddSeconds(-secondsAgo));

    [Fact]
    public void NotListening_IsOff() =>
        Assert.Equal(GpsSignalLevel.Off, GpsSignal.Evaluate(false, Fix(5, 0), Now));

    [Fact]
    public void NoFixOrOldFix_IsSearching()
    {
        Assert.Equal(GpsSignalLevel.Searching, GpsSignal.Evaluate(true, null, Now));
        Assert.Equal(GpsSignalLevel.Searching, GpsSignal.Evaluate(true, Fix(5, 30), Now));
    }

    [Fact]
    public void Accuracy_DecidesWeakOrGood()
    {
        // the same limit the run's GPS filter uses
        Assert.Equal(GpsSignalLevel.Good, GpsSignal.Evaluate(true, Fix(GpsFilter.MaxAccuracyMeters, 1), Now));
        Assert.Equal(GpsSignalLevel.Weak, GpsSignal.Evaluate(true, Fix(60, 1), Now));
        Assert.Equal(GpsSignalLevel.Weak, GpsSignal.Evaluate(true, Fix(null, 1), Now));
    }

    [Fact]
    public void Text_ShowsAccuracy()
    {
        Assert.Equal("GPS ready · ±6 m", GpsSignal.Text(GpsSignalLevel.Good, Fix(5.6, 0)));
        Assert.Equal("Weak GPS · ±48 m", GpsSignal.Text(GpsSignalLevel.Weak, Fix(48.2, 0)));
        Assert.Equal("Searching for GPS…", GpsSignal.Text(GpsSignalLevel.Searching, null));
    }
}
