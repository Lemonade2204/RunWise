using System;

namespace RunWise.Services;

public class RunData
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public double DistanceKm { get; set; }
    public int Steps { get; set; }
    public int Calories { get; set; }
    public int DurationSeconds { get; set; }
    public DateTime CreatedAt { get; set; }
    public int? AvgHeartRate { get; set; }
    public int? MaxHeartRate { get; set; }
    public int? MinHeartRate { get; set; }
    public double? ElevationGain { get; set; }
    public double? ElevationLoss { get; set; }
    public double? MaxSpeed { get; set; }
    public List<RoutePointDto>? RoutePoints { get; set; }
    // heart_rate_series: [{ "s": seconds since start, "bpm": 142 }, ...]
    public List<RunWise.Models.RunSession.HeartRatePoint>? HeartRateSeries { get; set; }
}

public class RoutePointDto
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Altitude { get; set; }
    public double? Speed { get; set; }
}
