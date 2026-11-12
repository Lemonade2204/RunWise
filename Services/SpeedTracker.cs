namespace RunWise.Services;

// Tracks the top speed of a run from GPS speed readings.
// A single GPS reading can spike well above the real speed, so the max is taken from a
// short rolling average and readings that are impossible on foot are thrown away.
public class SpeedTracker
{
    // readings with a worse horizontal accuracy than this (metres) are ignored
    public const double MaxHorizontalAccuracyMeters = 25;

    // faster than any runner, so treated as a GPS glitch (km/h)
    private const double MaxPlausibleKmh = 40;

    // number of readings averaged before taking the max
    private const int WindowSize = 3;

    private readonly Queue<double> _window = new();

    public double MaxKmh { get; private set; }

    public static bool IsUsable(double? speedKmh, double? horizontalAccuracy) =>
        speedKmh is double s && !double.IsNaN(s) && s >= 0 && s <= MaxPlausibleKmh
        && (horizontalAccuracy is not double acc || acc <= MaxHorizontalAccuracyMeters);

    public void Add(double? speedKmh)
    {
        if (speedKmh is not double s || double.IsNaN(s)) return;

        _window.Enqueue(s);
        if (_window.Count > WindowSize) _window.Dequeue();
        if (_window.Count < WindowSize) return;

        var average = _window.Average();
        if (average > MaxKmh) MaxKmh = average;
    }

    public void Reset()
    {
        _window.Clear();
        MaxKmh = 0;
    }

    public static double Calculate(IEnumerable<double?> speeds)
    {
        var tracker = new SpeedTracker();
        foreach (var s in speeds) tracker.Add(s);
        return tracker.MaxKmh;
    }
}
