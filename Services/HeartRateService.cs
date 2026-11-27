namespace RunWise.Services
{
    public record HeartRateReading(DateTime Time, int Bpm);

    public enum HealthConnectStatus
    {
        Available,
        NotInstalled,
        UpdateRequired,
        NotSupported
    }

    // Reads heart rate data from Health Connect (Android). Other platforms report NotSupported.
    public partial class HeartRateService
    {
        public HealthConnectStatus GetStatus() => GetStatusCore();

        public Task<bool> HasPermissionsAsync() => HasPermissionsCoreAsync();

        // Shows the Health Connect permission dialog. Returns true if heart rate access was granted.
        public Task<bool> RequestPermissionsAsync() => RequestPermissionsCoreAsync();

        // Heart rate between start and end, from one app only: the watch's when several apps wrote
        // the same minutes (see WatchRunImport.PickHeartRateSource)
        public async Task<List<HeartRateReading>> ReadHeartRateAsync(DateTime start, DateTime end) =>
            (await ReadHeartRateCoreAsync(start, end, null)).Readings;

        // Same, but only the given app's readings (the app that recorded a watch workout).
        // Empty when that app wrote no heart rate in the window.
        public async Task<List<HeartRateReading>> ReadHeartRateFromAsync(string source, DateTime start, DateTime end)
        {
            var (chosen, readings) = await ReadHeartRateCoreAsync(start, end, source);
            return chosen == source ? readings : new List<HeartRateReading>();
        }

        public Task<List<HeartRateReading>> ReadRestingHeartRateAsync(DateTime start, DateTime end) =>
            ReadRestingHeartRateCoreAsync(start, end);

        // True when Health Connect is installed and heart rate access is granted
        public async Task<bool> CanReadAsync() =>
            GetStatus() == HealthConnectStatus.Available && await HasPermissionsAsync();

        // True when Health Connect also lets RunWise read while the app is closed (needed to attach
        // heart rate to runs from the background). Not every Health Connect version supports it.
        public Task<bool> CanReadInBackgroundAsync() => CanReadInBackgroundCoreAsync();

        // Heart rate samples recorded while the run was in progress
        public async Task<List<HeartRateReading>> ReadRunHeartRateAsync(RunWise.Models.RunSession run)
        {
            var start = run.LocalStartTime;
            var end = RunEnd(run);
            if (end <= start) return new List<HeartRateReading>();
            return await ReadHeartRateAsync(start, end);
        }

        // Local end time of a run. EndTime includes pauses, which Duration leaves out.
        public static DateTime RunEnd(RunWise.Models.RunSession run)
        {
            var start = run.LocalStartTime;
            var end = run.EndTime is DateTime e
                ? (e.Kind == DateTimeKind.Local ? e : DateTime.SpecifyKind(e, DateTimeKind.Utc).ToLocalTime())
                : start + run.Duration;
            return end > start ? end : start + run.Duration;
        }

        // The newest reading from the last few minutes, for the live readout while running.
        // Watches sync to Health Connect in batches, so this can lag behind by a minute or more.
        public async Task<HeartRateReading?> ReadLatestHeartRateAsync(TimeSpan maxAge)
        {
            var now = DateTime.Now;
            var readings = await ReadHeartRateAsync(now - maxAge, now.AddMinutes(1));
            return readings.LastOrDefault();
        }

        // Asks for heart rate read access plus permission to save runs as exercise sessions
        public Task<bool> RequestRunPermissionsAsync() => RequestRunPermissionsCoreAsync();

        // Saves the run to Health Connect as a running session with its distance, so it shows up
        // in Health Connect / Fit next to the heart rate your watch recorded. Returns false when
        // Health Connect isn't available or write access wasn't granted.
        public Task<bool> SaveRunAsync(RunWise.Models.RunSession run) => SaveRunCoreAsync(run);

        // True when RunWise may read workouts other apps (watch apps) saved to Health Connect
        public Task<bool> CanImportRunsAsync() => CanImportRunsCoreAsync();

        // Shows the Health Connect dialog for reading workouts, distance, steps, calories and routes
        // (and reading in the background, where supported)
        public Task<bool> RequestImportPermissionsAsync() => RequestImportPermissionsCoreAsync();

        // True when Health Connect supports background reading but RunWise wasn't allowed it yet,
        // so watch workouts are only imported while the app is open
        public Task<bool> NeedsBackgroundAccessAsync() => NeedsBackgroundAccessCoreAsync();

        // True when Health Connect shares every workout's route ("Exercise routes: Always allow"),
        // so watch runs get their maps without asking route by route
        public Task<bool> HasRouteAccessAsync() => HasRouteAccessCoreAsync();

        // Opens RunWise's permissions in Health Connect (to set "Exercise routes" to "Always allow")
        public Task<bool> OpenHealthPermissionsAsync() => OpenHealthPermissionsCoreAsync();

        // Running / treadmill and walking / hiking workouts other apps saved between start and end
        // (RunWise's own are left out). Walks have IsWalk set.
        public Task<List<WatchWorkout>> ReadWatchWorkoutsAsync(DateTime start, DateTime end) =>
            ReadWatchWorkoutsCoreAsync(start, end);

        // Health Connect's "allow access to this route?" for one imported workout (phones without the
        // blanket "exercise routes" permission). The route, or null when declined.
        public Task<List<RunWise.Models.RunSession.RoutePoint>?> RequestWatchRouteAsync(string recordId) =>
            RequestWatchRouteCoreAsync(recordId);

        public static int? AverageBpm(List<HeartRateReading> readings) =>
            readings.Count > 0 ? (int)Math.Round(readings.Average(r => r.Bpm)) : null;

        // Copies avg / max / min bpm and the graph's samples onto the run. Returns true when they
        // changed and need saving.
        public static bool ApplyStats(RunWise.Models.RunSession run, List<HeartRateReading> readings)
        {
            if (readings.Count == 0) return false;
            var avg = AverageBpm(readings);
            var max = readings.Max(r => r.Bpm);
            var min = readings.Min(r => r.Bpm);
            var series = ToSeries(run, readings);
            var seriesChanged = series.Count != run.HeartRateSeries.Count
                || series.Zip(run.HeartRateSeries).Any(p => p.First.S != p.Second.S || p.First.Bpm != p.Second.Bpm);
            if (run.AvgHeartRate == avg && run.MaxHeartRate == max && run.MinHeartRate == min && !seriesChanged) return false;
            run.AvgHeartRate = avg;
            run.MaxHeartRate = max;
            run.MinHeartRate = min;
            run.HeartRateSeries = series;
            return true;
        }

        // The readings as seconds-since-start, averaged into equal time slices so a long run keeps
        // at most RunSession.MaxHeartRatePoints points
        public static List<RunWise.Models.RunSession.HeartRatePoint> ToSeries(RunWise.Models.RunSession run, List<HeartRateReading> readings)
        {
            var start = run.LocalStartTime;
            var points = readings
                .Select(r => (Seconds: ((r.Time.Kind == DateTimeKind.Utc ? r.Time.ToLocalTime() : r.Time) - start).TotalSeconds, r.Bpm))
                .Where(p => p.Seconds >= -60)
                .OrderBy(p => p.Seconds)
                .ToList();
            if (points.Count == 0) return new();

            var span = Math.Max(run.Duration.TotalSeconds, points[^1].Seconds);
            var slice = Math.Max(1, Math.Ceiling(span / RunWise.Models.RunSession.MaxHeartRatePoints));
            return points
                .GroupBy(p => (int)Math.Floor(Math.Max(0, p.Seconds) / slice))
                .Select(g => new RunWise.Models.RunSession.HeartRatePoint
                {
                    S = (int)Math.Round(g.Average(p => Math.Max(0, p.Seconds))),
                    Bpm = (int)Math.Round(g.Average(p => p.Bpm))
                })
                .ToList();
        }

        // Opens the Play Store so the user can install or update Health Connect
        public async Task OpenHealthConnectStoreAsync()
        {
            try
            {
                await Launcher.OpenAsync("market://details?id=com.google.android.apps.healthdata&url=healthconnect%3A%2F%2Fonboarding");
            }
            catch
            {
                await Launcher.OpenAsync("https://play.google.com/store/apps/details?id=com.google.android.apps.healthdata");
            }
        }

#if !ANDROID
        private HealthConnectStatus GetStatusCore() => HealthConnectStatus.NotSupported;
        private Task<bool> HasPermissionsCoreAsync() => Task.FromResult(false);
        private Task<bool> RequestPermissionsCoreAsync() => Task.FromResult(false);
        private Task<(string? Source, List<HeartRateReading> Readings)> ReadHeartRateCoreAsync(DateTime start, DateTime end, string? preferredSource) =>
            Task.FromResult<(string?, List<HeartRateReading>)>((null, new List<HeartRateReading>()));
        private Task<List<HeartRateReading>> ReadRestingHeartRateCoreAsync(DateTime start, DateTime end) =>
            Task.FromResult(new List<HeartRateReading>());
        private Task<bool> RequestRunPermissionsCoreAsync() => Task.FromResult(false);
        private Task<bool> SaveRunCoreAsync(RunWise.Models.RunSession run) => Task.FromResult(false);
        private Task<bool> CanReadInBackgroundCoreAsync() => Task.FromResult(false);
        private Task<bool> CanImportRunsCoreAsync() => Task.FromResult(false);
        private Task<bool> RequestImportPermissionsCoreAsync() => Task.FromResult(false);
        private Task<bool> NeedsBackgroundAccessCoreAsync() => Task.FromResult(false);
        private Task<bool> HasRouteAccessCoreAsync() => Task.FromResult(false);
        private Task<bool> OpenHealthPermissionsCoreAsync() => Task.FromResult(false);
        private Task<List<WatchWorkout>> ReadWatchWorkoutsCoreAsync(DateTime start, DateTime end) =>
            Task.FromResult(new List<WatchWorkout>());
        private Task<List<RunWise.Models.RunSession.RoutePoint>?> RequestWatchRouteCoreAsync(string recordId) =>
            Task.FromResult<List<RunWise.Models.RunSession.RoutePoint>?>(null);
#endif
    }
}
