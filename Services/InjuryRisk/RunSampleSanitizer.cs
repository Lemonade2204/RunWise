namespace RunWise.Services.InjuryRisk;

// Turns raw run inputs into samples the engine can trust:
// drops impossible runs and duplicates, blanks out implausible pace / heart rate,
// and puts every run on a calendar day of one time zone.
public static class RunSampleSanitizer
{
    public static List<RunSample> Clean(IEnumerable<RunInput> inputs, TimeZoneInfo zone, DateTime nowUtc, InjuryRiskConfig? config = null)
    {
        var c = config ?? InjuryRiskConfig.Default;
        var cleaned = new List<RunSample>();

        foreach (var r in inputs.OrderBy(r => r.StartUtc))
        {
            var start = r.StartUtc.Kind == DateTimeKind.Utc ? r.StartUtc : DateTime.SpecifyKind(r.StartUtc, DateTimeKind.Utc);
            // A run "in the future" means a wrong clock; it would skew the windows
            if (start > nowUtc.AddHours(1)) continue;
            //anything over 120km and below 0.1km
            if (!double.IsFinite(r.DistanceKm) || r.DistanceKm < c.MinDistanceKm || r.DistanceKm > c.MaxDistanceKm) continue;
            //8km in 10 min 
            if (!double.IsFinite(r.PaceMinPerKm) || r.PaceMinPerKm < c.MinPlausiblePaceMinPerKm) continue;
            //3km in 1 hour
            double? pace = r.PaceMinPerKm <= c.MaxReliablePaceMinPerKm ? r.PaceMinPerKm : null;
            //heartrate 250 up
            int? hr = r.AvgHeartRate is int bpm && bpm >= c.MinPlausibleHr && bpm <= c.MaxPlausibleHr ? bpm : null;

            var sample = new RunSample(start, TimeZoneInfo.ConvertTimeFromUtc(start, zone).Date, r.DistanceKm, pace, hr);

            // Same run saved twice (local + synced copy, double tap on stop)
            var dupIndex = cleaned.FindLastIndex(p =>
                (start - p.StartUtc).TotalMinutes <= c.DuplicateWindowMinutes &&
                Math.Abs(p.DistanceKm - r.DistanceKm) <= Math.Max(p.DistanceKm, r.DistanceKm) * c.DuplicateDistanceTolerance);
            if (dupIndex >= 0)
            {
                var prev = cleaned[dupIndex];
                cleaned[dupIndex] = prev with
                {
                    PaceMinPerKm = prev.PaceMinPerKm ?? sample.PaceMinPerKm,
                    AvgHeartRate = prev.AvgHeartRate ?? sample.AvgHeartRate
                };
                continue;
            }

            cleaned.Add(sample);
        }

        return cleaned;
    }
}
