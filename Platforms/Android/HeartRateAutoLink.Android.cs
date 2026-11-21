using Android.Content;
using Android.Runtime;
using AndroidX.Work;

namespace RunWise.Services
{
    public static partial class HeartRateAutoLink
    {
        // Checks after a run, spread out because watches sync at different times
        private static readonly (string Name, TimeSpan Delay)[] BackgroundChecks =
        {
            ("heart_rate_link_15m", TimeSpan.FromMinutes(15)),
            ("heart_rate_link_1h", TimeSpan.FromHours(1)),
            ("heart_rate_link_3h", TimeSpan.FromHours(3)),
        };

        private static void ScheduleBackgroundCore()
        {
            try
            {
                var manager = WorkManager.GetInstance(Android.App.Application.Context);
                foreach (var (name, delay) in BackgroundChecks)
                {
                    var request = OneTimeWorkRequest.Builder.From<HeartRateLinkWorker>()
                        .SetInitialDelay(delay)
                        .Build();
                    // Replace: a newer run restarts the countdown, and one pass handles every pending run
                    manager.EnqueueUniqueWork(name, ExistingWorkPolicy.Replace!, request);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Heart rate checks not scheduled: {ex.Message}");
            }
        }
    }

    // Attaches heart rate to recent runs from the background, even when the app is closed
    [Register("com.larpstone.runwise.HeartRateLinkWorker")]
    public class HeartRateLinkWorker : Worker
    {
        public HeartRateLinkWorker(Context context, WorkerParameters workerParams) : base(context, workerParams) { }

        public override Result DoWork()
        {
            try
            {
                HeartRateAutoLink.LinkPendingAsync(inBackground: true).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Heart rate background check failed: {ex}");
            }
            // The later checks (and opening the app) try again anyway
            return Result.InvokeSuccess()!;
        }
    }
}
