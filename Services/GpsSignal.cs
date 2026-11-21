namespace RunWise.Services;

// One position from the phone (fused location or plain GPS), whichever provider produced it
public sealed record LocationFix(
    double Latitude,
    double Longitude,
    double? AccuracyMeters,
    double? Altitude,
    double? VerticalAccuracyMeters,
    double? SpeedMps,
    double? Course,
    DateTimeOffset Time);

public enum GpsSignalLevel { Off, Searching, Weak, Good }

// How ready GPS is for a run, for the status pill on the Run page.
// Good = accurate enough for GpsFilter to use (it ignores fixes worse than its MaxAccuracyMeters).
public static class GpsSignal
{
    // a fix older than this means the signal was lost (tunnel, indoors)
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(10);

    public static GpsSignalLevel Evaluate(bool listening, LocationFix? latest, DateTimeOffset now)
    {
        if (!listening) return GpsSignalLevel.Off;
        if (latest == null || now - latest.Time > StaleAfter) return GpsSignalLevel.Searching;
        var accuracy = latest.AccuracyMeters ?? double.MaxValue;
        return accuracy <= GpsFilter.MaxAccuracyMeters ? GpsSignalLevel.Good : GpsSignalLevel.Weak;
    }

    public static string Text(GpsSignalLevel level, LocationFix? latest) => level switch
    {
        GpsSignalLevel.Good => latest?.AccuracyMeters is double a ? $"GPS ready · ±{Math.Max(1, Math.Round(a)):0} m" : "GPS ready",
        GpsSignalLevel.Weak => latest?.AccuracyMeters is double a ? $"Weak GPS · ±{Math.Round(a):0} m" : "Weak GPS",
        GpsSignalLevel.Searching => "Searching for GPS…",
        _ => "GPS off"
    };
}
