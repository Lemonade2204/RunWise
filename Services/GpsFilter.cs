namespace RunWise.Services;

// One raw fix from the phone's GPS
public readonly record struct GpsFix(
    double Latitude, double Longitude, double? AccuracyMeters, DateTimeOffset Time);

// What the filter made of a fix.
// Accepted: the fix was good enough to use (live speed, elevation).
// Moved: the smoothed position moved far enough to count as running; DistanceMeters is the step
// and Latitude/Longitude is the point to add to the route.
public readonly record struct GpsStep(
    bool Accepted, bool Moved, double Latitude, double Longitude, double DistanceMeters, double? ImpliedSpeedMps)
{
    public static readonly GpsStep Rejected = new(false, false, 0, 0, 0, null);
}

// Cleans up GPS fixes before they become distance and route:
// - drops fixes that are too inaccurate or too old
// - drops jumps that would be faster than anyone can run
// - smooths positions with a simple Kalman filter, weighted by each fix's accuracy
// - only counts a step once the smoothed position has moved more than the remaining jitter,
//   so standing still at a crossing doesn't add distance
public sealed class GpsFilter
{
    // fixes less accurate than this (metres) are ignored
    public const double MaxAccuracyMeters = 25;

    // fixes older than this when they arrive are ignored (cached / delayed fixes)
    public static readonly TimeSpan MaxFixAge = TimeSpan.FromSeconds(30);

    // 11 m/s = ~40 km/h, faster than any runner, so the jump is a GPS glitch
    public const double MaxPlausibleSpeedMps = 11;

    // how fast a runner can plausibly change position between fixes; higher follows turns
    // more closely, lower smooths more
    public const double ProcessNoiseMps = 2;

    // the smallest step counted; a step must also beat a share of the current accuracy
    public const double MinStepMeters = 2;
    public const double MaxStepThresholdMeters = 8;
    public const double StepAccuracyShare = 0.5;

    // after this many rejected jumps in a row, trust the new position (the first fix was bad,
    // or the GPS came back somewhere else after losing signal)
    public const int MaxRejectedJumps = 5;

    // used when the phone doesn't report an accuracy
    private const double DefaultAccuracyMeters = 10;

    private double _lat, _lon, _variance = -1;
    private DateTimeOffset _lastTime;
    private double _anchorLat, _anchorLon;
    private int _rejectedJumps;

    public bool HasFix => _variance >= 0;

    // Forget the current position, e.g. on resume, so movement during a pause isn't counted
    public void Reset()
    {
        _variance = -1;
        _rejectedJumps = 0;
    }

    public GpsStep Add(GpsFix fix, DateTimeOffset now)
    {
        if (double.IsNaN(fix.Latitude) || double.IsNaN(fix.Longitude)) return GpsStep.Rejected;
        if (fix.Latitude is < -90 or > 90 || fix.Longitude is < -180 or > 180) return GpsStep.Rejected;
        if (fix.Latitude == 0 && fix.Longitude == 0) return GpsStep.Rejected;

        var accuracy = fix.AccuracyMeters is double a && a > 0 && !double.IsNaN(a) ? a : DefaultAccuracyMeters;
        if (accuracy > MaxAccuracyMeters) return GpsStep.Rejected;
        if (now - fix.Time > MaxFixAge) return GpsStep.Rejected;

        if (!HasFix)
        {
            Start(fix, accuracy);
            return new GpsStep(true, false, _lat, _lon, 0, null);
        }

        var seconds = (fix.Time - _lastTime).TotalSeconds;
        if (seconds <= 0) return GpsStep.Rejected; // duplicate or out of order

        var jump = DistanceMeters(_lat, _lon, fix.Latitude, fix.Longitude);
        // the jump may be partly the smoothed position's own error, so allow for the accuracy
        var impliedSpeed = Math.Max(0, jump - accuracy) / seconds;
        if (impliedSpeed > MaxPlausibleSpeedMps)
        {
            if (++_rejectedJumps < MaxRejectedJumps) return GpsStep.Rejected;
            Start(fix, accuracy);
            return new GpsStep(true, false, _lat, _lon, 0, null);
        }
        _rejectedJumps = 0;

        // Kalman update: uncertainty grows with time, then the fix pulls the position
        // towards it in proportion to how much more certain it is than the estimate
        _variance += seconds * ProcessNoiseMps * ProcessNoiseMps;
        var gain = _variance / (_variance + accuracy * accuracy);
        _lat += gain * (fix.Latitude - _lat);
        _lon += gain * (fix.Longitude - _lon);
        _variance *= 1 - gain;
        _lastTime = fix.Time;

        var speed = jump / seconds;

        var step = DistanceMeters(_anchorLat, _anchorLon, _lat, _lon);
        var threshold = Math.Clamp(accuracy * StepAccuracyShare, MinStepMeters, MaxStepThresholdMeters);
        if (step < threshold) return new GpsStep(true, false, _lat, _lon, 0, speed);

        _anchorLat = _lat;
        _anchorLon = _lon;
        return new GpsStep(true, true, _lat, _lon, step, speed);
    }

    private void Start(GpsFix fix, double accuracy)
    {
        _lat = _anchorLat = fix.Latitude;
        _lon = _anchorLon = fix.Longitude;
        _variance = accuracy * accuracy;
        _lastTime = fix.Time;
        _rejectedJumps = 0;
    }

    // Great-circle distance in metres (haversine)
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000;
        double dLat = (lat2 - lat1) * Math.PI / 180.0;
        double dLon = (lon2 - lon1) * Math.PI / 180.0;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return R * 2 * Math.Atan2(Math.Sqrt(h), Math.Sqrt(1 - h));
    }
}
