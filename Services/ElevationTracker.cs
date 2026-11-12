namespace RunWise.Services;

// Turns noisy GPS altitude readings into elevation gain/loss.
// GPS altitude jumps around by several metres even when standing still, so readings are
// smoothed first and a climb only counts once it passes a small threshold.
public class ElevationTracker
{
    // readings with a worse vertical accuracy than this (metres) are ignored
    public const double MaxVerticalAccuracyMeters = 20;

    // change in smoothed altitude (metres) needed before it counts as gain or loss
    private const double ThresholdMeters = 4;

    // weight of each new reading in the moving average (lower = smoother)
    private const double SmoothingFactor = 0.25;

    private double? _smoothed;
    private double _anchor;

    public double GainMeters { get; private set; }
    public double LossMeters { get; private set; }
    public double? CurrentAltitude => _smoothed;

    public static bool IsUsable(double? altitude, double? verticalAccuracy) =>
        altitude is double a && !double.IsNaN(a)
        && (verticalAccuracy is not double acc || acc <= MaxVerticalAccuracyMeters);

    public void Add(double? altitude)
    {
        if (altitude is not double a || double.IsNaN(a)) return;

        if (_smoothed is not double s)
        {
            _smoothed = a;
            _anchor = a;
            return;
        }

        s += SmoothingFactor * (a - s);
        _smoothed = s;

        var change = s - _anchor;
        if (change >= ThresholdMeters)
        {
            GainMeters += change;
            _anchor = s;
        }
        else if (change <= -ThresholdMeters)
        {
            LossMeters -= change;
            _anchor = s;
        }
    }

    public void Reset()
    {
        _smoothed = null;
        _anchor = 0;
        GainMeters = 0;
        LossMeters = 0;
    }

    public static (double Gain, double Loss) Calculate(IEnumerable<double?> altitudes)
    {
        var tracker = new ElevationTracker();
        foreach (var a in altitudes) tracker.Add(a);
        return (tracker.GainMeters, tracker.LossMeters);
    }
}
