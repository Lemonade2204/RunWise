using Android.App;
using Android.Content;
using Android.Runtime;
using AndroidX.Core.App;
using AndroidX.Work;

namespace RunWise.Services
{
    public static partial class InjuryRiskPlatform
    {
        private const string ChannelId = "injury_risk";
        private const string DailyWorkName = "injury_risk_daily";
        private const int HighRiskNotificationId = 4101;

        private static Context Context => Android.App.Application.Context;

        private static void ScheduleDailyCheckCore()
        {
            try
            {
                var constraints = new Constraints.Builder()
                    .SetRequiresBatteryNotLow(true)
                    .Build();
                var request = PeriodicWorkRequest.Builder.From<InjuryRiskDailyWorker>(TimeSpan.FromHours(24))
                    .SetConstraints(constraints)
                    .Build();
                // Keep: an already scheduled check isn't restarted on every app launch
                WorkManager.GetInstance(Context)
                    .EnqueueUniquePeriodicWork(DailyWorkName, ExistingPeriodicWorkPolicy.Keep!, request);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Injury risk daily check not scheduled: {ex.Message}");
            }
        }

        private static bool CanPostNotificationsCore()
        {
            var manager = NotificationManagerCompat.From(Context);
            if (manager == null) return false;
            if (!manager.AreNotificationsEnabled()) return false;
            EnsureChannel();
            var channel = manager.GetNotificationChannel(ChannelId);
            return channel == null || channel.Importance != (int)NotificationImportance.None;
        }

        private static void ShowHighRiskNotificationCore(string title, string body)
        {
            try
            {
                EnsureChannel();
                var open = Context.PackageManager?.GetLaunchIntentForPackage(Context.PackageName!);
                var pending = open == null ? null : PendingIntent.GetActivity(Context, 0, open,
                    PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

                var builder = new NotificationCompat.Builder(Context, ChannelId);
                builder.SetSmallIcon(NotificationService.SmallIcon);
                builder.SetContentTitle(title);
                builder.SetContentText(body.Split('\n')[0]);
                builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(body));
                builder.SetPriority(NotificationCompat.PriorityDefault);
                builder.SetCategory(NotificationCompat.CategoryRecommendation);
                builder.SetContentIntent(pending);
                builder.SetAutoCancel(true);

                NotificationManagerCompat.From(Context)?.Notify(HighRiskNotificationId, builder.Build());
            }
            catch (Exception ex)
            {
                // Missing POST_NOTIFICATIONS permission ends up here on Android 13+
                System.Diagnostics.Debug.WriteLine($"Injury risk notification not shown: {ex.Message}");
            }
        }

        private static void EnsureChannel()
        {
            var manager = (NotificationManager?)Context.GetSystemService(Context.NotificationService);
            if (manager == null || manager.GetNotificationChannel(ChannelId) != null) return;
            var channel = new NotificationChannel(ChannelId, "Injury risk alerts", NotificationImportance.Default)
            {
                Description = "Preventive alerts when your training pattern shows a high injury risk. Non-clinical guidance."
            };
            manager.CreateNotificationChannel(channel);
        }
    }

    // Re-checks the injury risk once a day so it updates after rest days
    [Register("com.larpstone.runwise.InjuryRiskDailyWorker")]
    public class InjuryRiskDailyWorker : Worker
    {
        public InjuryRiskDailyWorker(Context context, WorkerParameters workerParams) : base(context, workerParams) { }

        public override Result DoWork()
        {
            try
            {
                InjuryRiskService.Instance.EvaluateDailyAsync().GetAwaiter().GetResult();
                return Result.InvokeSuccess()!;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Injury risk daily check failed: {ex}");
                return Result.InvokeRetry()!;
            }
        }
    }
}
