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

        public Task<List<HeartRateReading>> ReadHeartRateAsync(DateTime start, DateTime end) =>
            ReadHeartRateCoreAsync(start, end);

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
        public Task<bool> RequestImportPermissionsAsync() => RequestImportPermissionsCoreAsync();

        // Running / treadmill workouts other apps saved between start and end (RunWise's own are left out)
        public Task<List<WatchWorkout>> ReadWatchWorkoutsAsync(DateTime start, DateTime end) =>
            ReadWatchWorkoutsCoreAsync(start, end);

        // Health Connect's "allow access to this route?" for one imported workout (phones without the
        // blanket "exercise routes" permission). The route, or null when declined.
        public Task<List<RunWise.Models.RunSession.RoutePoint>?> RequestWatchRouteAsync(string recordId) =>
            RequestWatchRouteCoreAsync(recordId);

        public static int? AverageBpm(List<HeartRateReading> readings) =>
            readings.Count > 0 ? (int)Math.Round(readings.Average(r => r.Bpm)) : null;

        // Copies avg / max / min bpm onto the run. Returns true when they changed and need saving.
        public static bool ApplyStats(RunWise.Models.RunSession run, List<HeartRateReading> readings)
        {
            if (readings.Count == 0) return false;
            var avg = AverageBpm(readings);
            var max = readings.Max(r => r.Bpm);
            var min = readings.Min(r => r.Bpm);
            if (run.AvgHeartRate == avg && run.MaxHeartRate == max && run.MinHeartRate == min) return false;
            run.AvgHeartRate = avg;
            run.MaxHeartRate = max;
            run.MinHeartRate = min;
            return true;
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
        private Task<List<HeartRateReading>> ReadHeartRateCoreAsync(DateTime start, DateTime end) =>
            Task.FromResult(new List<HeartRateReading>());
        private Task<List<HeartRateReading>> ReadRestingHeartRateCoreAsync(DateTime start, DateTime end) =>
            Task.FromResult(new List<HeartRateReading>());
        private Task<bool> RequestRunPermissionsCoreAsync() => Task.FromResult(false);
        private Task<bool> SaveRunCoreAsync(RunWise.Models.RunSession run) => Task.FromResult(false);
        private Task<bool> CanReadInBackgroundCoreAsync() => Task.FromResult(false);
        private Task<bool> CanImportRunsCoreAsync() => Task.FromResult(false);
        private Task<bool> RequestImportPermissionsCoreAsync() => Task.FromResult(false);
        private Task<List<WatchWorkout>> ReadWatchWorkoutsCoreAsync(DateTime start, DateTime end) =>
            Task.FromResult(new List<WatchWorkout>());
        private Task<List<RunWise.Models.RunSession.RoutePoint>?> RequestWatchRouteCoreAsync(string recordId) =>
            Task.FromResult<List<RunWise.Models.RunSession.RoutePoint>?>(null);
#endif
    }
}
