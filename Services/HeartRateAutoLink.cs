using RunWise.Models;

namespace RunWise.Services;

// Attaches the heart rate a watch recorded to finished runs, without the user tapping anything.
// Watches sync to Health Connect in batches, so right after a run there's often nothing yet.
// It tries again a few times while the app is open, from a background job (WorkManager, needs
// Health Connect's background read permission) and whenever the app comes back to the screen,
// and sends a notification once a run gets its heart rate.
public static partial class HeartRateAutoLink
{
    // runs older than this are left alone
    private static readonly TimeSpan LookBack = TimeSpan.FromDays(7);
    // watch runs can be imported days after they happened, so they're looked after for longer
    private static readonly TimeSpan WatchRunLookBack = TimeSpan.FromDays(30);
    private const int MaxRunsPerPass = 10;

    // Heart rate counts as fully synced once readings reach this close to the run's end...
    private static readonly TimeSpan EndTolerance = TimeSpan.FromMinutes(3);
    // ...or once this long has passed since the run: whatever synced by then is all there is
    public static readonly TimeSpan SettleTime = TimeSpan.FromHours(2);

    // while the app stays open after a run
    private static readonly TimeSpan[] InAppRetries =
        { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10) };

    // when the app comes back to the screen, at most one check per this long
    private static readonly TimeSpan ResumeThrottle = TimeSpan.FromMinutes(2);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastPass = DateTime.MinValue;

    // Raised (on any thread) with the runs that just got their heart rate
    public static event Action<IReadOnlyList<RunSession>>? Linked;

    public readonly record struct Result(int Linked, int Waiting);

    // True when the readings cover the whole run, or the watch has had plenty of time to sync
    public static bool IsComplete(RunSession run, IReadOnlyList<HeartRateReading> readings, DateTime now)
    {
        if (readings.Count == 0) return false;
        var end = HeartRateService.RunEnd(run);
        return readings[^1].Time >= end - EndTolerance || now - end >= SettleTime;
    }

    // Right after a run is saved without heart rate
    public static void AfterRun()
    {
        ScheduleBackgroundCore();
        _ = RetryWhileOpenAsync();
    }

    // When the app opens or returns to the screen
    public static void OnAppVisible()
    {
        if (DateTime.Now - _lastPass < ResumeThrottle) return;
        _ = LinkPendingAsync();
    }

    private static async Task RetryWhileOpenAsync()
    {
        foreach (var delay in InAppRetries)
        {
            await Task.Delay(delay);
            var result = await LinkPendingAsync();
            if (result.Waiting == 0) return;
        }
    }

    // Finds recent runs without heart rate, reads Health Connect for each and saves the stats.
    // inBackground: called from the background job, where reads need the background permission.
    public static async Task<Result> LinkPendingAsync(bool inBackground = false)
    {
        // Another pass is already doing the work
        if (!await Gate.WaitAsync(0)) return new Result(0, 1);
        try
        {
            _lastPass = DateTime.Now;
            var heartRate = new HeartRateService();
            if (!await heartRate.CanReadAsync()) return new Result(0, 0);
            if (inBackground && !await heartRate.CanReadInBackgroundAsync()) return new Result(0, 0);

            var tracker = MauiProgram.Services?.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            var now = DateTime.Now;
            var pending = (await tracker.GetAllRunsAsync().WaitAsync(TimeSpan.FromSeconds(30)))
                .Where(r => r.AvgHeartRate == null
                            && r.LocalStartTime >= now - (WatchRunImport.IsWatchRun(r.Id) ? WatchRunLookBack : LookBack)
                            && HeartRateService.RunEnd(r) <= now)
                .OrderByDescending(r => r.LocalStartTime)
                .Take(MaxRunsPerPass)
                .ToList();

            var linked = new List<RunSession>();
            int waiting = 0;
            foreach (var run in pending)
            {
                var readings = await heartRate.ReadRunHeartRateAsync(run);
                if (!IsComplete(run, readings, now))
                {
                    // Still within the sync window: worth trying again later
                    if (now - HeartRateService.RunEnd(run) < SettleTime) waiting++;
                    continue;
                }

                HeartRateService.ApplyStats(run, readings);
                if (await tracker.SaveHeartRateAsync(run)) linked.Add(run);
                else waiting++;
            }

            if (linked.Count > 0)
            {
                NotificationService.HeartRateLinked(linked);
                Linked?.Invoke(linked);
            }
            return new Result(linked.Count, waiting);
        }
        catch (Exception ex)
        {
            // e.g. Health Connect refuses reads while the app is in the background
            System.Diagnostics.Debug.WriteLine($"Heart rate auto-link failed: {ex.Message}");
            return new Result(0, 1);
        }
        finally
        {
            Gate.Release();
        }
    }

#if !ANDROID
    private static void ScheduleBackgroundCore() { }
#endif
}
