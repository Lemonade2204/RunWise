namespace RunWise.Services;

// Which way the runner is facing, in degrees clockwise from north, for the map's direction cone.
//  - Moving: the GPS course (direction of travel). Reliable once you're moving, and not thrown off
//    by how the phone is held.
//  - Standing or walking slowly: the phone's compass.
// Updates are thinned out (small changes and very frequent readings are skipped) so the map stays smooth.
public sealed class HeadingTracker
{
    private const double MovingSpeedMs = 1.2;        // ~4.3 km/h: below this the GPS course is unreliable
    private const double GpsFreshSeconds = 5;        // prefer a GPS course this recent over the compass
    private const double MinChangeDegrees = 3;
    private const int MinIntervalMs = 150;

    private double? _gpsCourse;
    private DateTime _gpsAt;
    private double? _lastSent;
    private DateTime _lastSentAt;
    private bool _startedCompass;
    private bool _running;

    // Raised on the main thread
    public event Action<double>? HeadingChanged;

    public void Start()
    {
        if (_running) return;
        _running = true;
        // Doesn't switch GPS on itself: it uses whatever the Run page / run are already receiving
        LocationHub.FixReceived += OnLocationChanged;
        try
        {
            if (Compass.Default.IsSupported)
            {
                Compass.Default.ReadingChanged += OnCompassChanged;
                if (!Compass.Default.IsMonitoring)
                {
                    Compass.Default.Start(SensorSpeed.UI, applyLowPassFilter: true);
                    _startedCompass = true;
                }
            }
        }
        catch (Exception ex)
        {
            // No compass (or it couldn't start): the GPS course still works while moving
            System.Diagnostics.Debug.WriteLine($"Compass unavailable: {ex.Message}");
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        LocationHub.FixReceived -= OnLocationChanged;
        try
        {
            Compass.Default.ReadingChanged -= OnCompassChanged;
            if (_startedCompass && Compass.Default.IsMonitoring) Compass.Default.Stop();
        }
        catch { }
        _startedCompass = false;
        _lastSent = null;
    }

    private void OnLocationChanged(LocationFix l)
    {
        if (l.Course is double course && !double.IsNaN(course) && l.SpeedMps is double speed && speed >= MovingSpeedMs)
        {
            _gpsCourse = course;
            _gpsAt = DateTime.UtcNow;
            Emit(course, force: true);
        }
    }

    private void OnCompassChanged(object? sender, CompassChangedEventArgs e)
    {
        // While moving, the GPS course wins
        if (_gpsCourse != null && (DateTime.UtcNow - _gpsAt).TotalSeconds < GpsFreshSeconds) return;
        Emit(e.Reading.HeadingMagneticNorth, force: false);
    }

    private void Emit(double heading, bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && (now - _lastSentAt).TotalMilliseconds < MinIntervalMs) return;
        if (_lastSent is double last && Math.Abs(Difference(heading, last)) < MinChangeDegrees) return;

        _lastSent = heading;
        _lastSentAt = now;
        MainThread.BeginInvokeOnMainThread(() => HeadingChanged?.Invoke(heading));
    }

    // Shortest signed angle from b to a, in -180..180
    private static double Difference(double a, double b) => ((a - b) % 360 + 540) % 360 - 180;
}
