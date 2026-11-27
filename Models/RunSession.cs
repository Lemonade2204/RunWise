namespace RunWise.Models;


//This is like run records Model 
public class RunSession
{


    
    public class RoutePoint
    {   
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        // GPS altitude in metres, null when the fix had none or it was too inaccurate
        public double? Altitude { get; set; }
        // GPS speed in km/h at this point, null when it was missing or unreliable
        public double? Speed { get; set; }
    }
    //This is like list of route points for continuous tracking while running good for trails
    public List<RoutePoint> RoutePoints { get; set; } = new();


    public string Id { get; set; } = Guid.NewGuid().ToString();

    // A walk or hike imported from a watch, not a run. Told apart by its id (a version 5 UUID,
    // see WatchRunImport.WalkIdFor), so it needs no extra column in the database.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsWalk => IsWalkId(Id);

    public static bool IsWalkId(string id) => Guid.TryParse(id, out var g) && g.Version == 5;
    public DateTime StartTime { get; set; } = DateTime.UtcNow;
    // optional owner id (supabase user id) - helps filter local runs per user
    public string? UserId { get; set; }
    public DateTime? EndTime { get; set; }
    public TimeSpan Duration { get; set; }
    public double DistanceMeters { get; set; }
    // estimated steps for this run (approx steps per km)
    public int Steps { get; set; } = 0;
    // calories burned for this run (integer, stored as kcal)
    public int Calories { get; set; } = 0;
    // heart rate during the run from Health Connect, null when nothing was recorded
    public int? AvgHeartRate { get; set; }
    public int? MaxHeartRate { get; set; }
    public int? MinHeartRate { get; set; }

    // Heart rate during the run for the graph on Run details, kept with the run (Health Connect
    // may not have the samples later: another phone, a reinstall, older runs). S = seconds since
    // the start. Thinned out to at most MaxHeartRatePoints.
    public class HeartRatePoint
    {
        public int S { get; set; }
        public int Bpm { get; set; }
    }
    public List<HeartRatePoint> HeartRateSeries { get; set; } = new();
    public const int MaxHeartRatePoints = 300;


    // Start time in the phone's time zone (Supabase/JSON may hand back UTC or unspecified times)
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LocalStartTime => StartTime.Kind == DateTimeKind.Local
        ? StartTime
        : DateTime.SpecifyKind(StartTime, DateTimeKind.Utc).ToLocalTime();

    // elevation gain/loss in metres, null when the run has no altitude data
    public double? ElevationGainMeters { get; set; }
    public double? ElevationLossMeters { get; set; }

    // top speed in km/h, null when the run has no speed data
    public double? MaxSpeedKmh { get; set; }

    // Works out the top speed from the route point speeds (if any were recorded)
    public void CalculateMaxSpeed()
    {
        if (!RoutePoints.Any(p => p.Speed != null)) return;
        MaxSpeedKmh = Math.Round(RunWise.Services.SpeedTracker.Calculate(RoutePoints.Select(p => p.Speed)), 1);
    }

    // Works out elevation gain/loss from the route point altitudes (if any were recorded)
    public void CalculateElevation()
    {
        if (!RoutePoints.Any(p => p.Altitude != null)) return;
        var (gain, loss) = RunWise.Services.ElevationTracker.Calculate(RoutePoints.Select(p => p.Altitude));
        ElevationGainMeters = Math.Round(gain, 1);
        ElevationLossMeters = Math.Round(loss, 1);
    }

    public string DurationFormatted
    {
        get { return Duration.ToString(@"hh\:mm\:ss"); }
    }

    public double DistanceKm
    {
        get { return DistanceMeters / 1000.0; }
    }

    // Under 50 m: a test run, or GPS had no signal. Not saved by default, and History offers to remove them.
    public const double EmptyRunMeters = 50;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => DistanceMeters < EmptyRunMeters;

    public double DistanceFormatted
    {
        get { return Math.Round(DistanceKm, 2); }
    }

    public double AveragePaceKmh
    {
        get
        {
            return Duration.TotalSeconds > 0 ? (DistanceKm / Duration.TotalHours) : 0;
        }
    }

    public string AveragePaceFormatted
    {
        get { return Math.Round(AveragePaceKmh, 2) + " km/h"; }
    }

    // Pace as minutes per km, e.g. "5:32 /km"
    public string AveragePaceMinPerKmFormatted
    {
        get { return FormatPace(DistanceKm, Duration) + " /km"; }
    }

    // "m:ss" per km, or "--:--" before there is enough distance to make sense
    public static string FormatPace(double distanceKm, TimeSpan duration)
    {
        if (distanceKm < 0.01 || duration.TotalSeconds <= 0) return "--:--";
        var secondsPerKm = duration.TotalSeconds / distanceKm;
        if (secondsPerKm >= 60 * 60) return "--:--";
        var pace = TimeSpan.FromSeconds(Math.Round(secondsPerKm));
        return $"{(int)pace.TotalMinutes}:{pace.Seconds:00}";
    }
}
