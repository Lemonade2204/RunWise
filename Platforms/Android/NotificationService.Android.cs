using Android.App;
using Android.Content;
using Android.Runtime;
using AndroidX.Core.App;
using AndroidX.Work;

namespace RunWise.Services
{
    public static partial class NotificationService
    {
        public const string RouteExtra = "runwise_route";

        private const string RemindersChannelId = "reminders";
        private const string ProgressChannelId = "progress";
        private const string WorkName = "runwise_reminders";

        private static Context Context => Android.App.Application.Context;

        private static void ScheduleCore()
        {
            try
            {
                // Every 30 min; each check exits early unless one of the reminder windows is open
                var request = PeriodicWorkRequest.Builder.From<RemindersWorker>(TimeSpan.FromMinutes(30)).Build();
                WorkManager.GetInstance(Context)
                    .EnqueueUniquePeriodicWork(WorkName, ExistingPeriodicWorkPolicy.Keep!, request);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Reminders not scheduled: {ex.Message}");
            }
        }

        private static bool CanPostCore()
        {
            try { return NotificationManagerCompat.From(Context)?.AreNotificationsEnabled() == true; }
            catch { return false; }
        }

        private static void ShowCore(AppNotification type, string title, string body, string? route)
        {
            try
            {
                EnsureChannels();
                var channel = type is AppNotification.WeeklySummary or AppNotification.PersonalBest or AppNotification.Achievement
                    or AppNotification.HeartRateLinked
                    ? ProgressChannelId : RemindersChannelId;

                var open = Context.PackageManager?.GetLaunchIntentForPackage(Context.PackageName!);
                PendingIntent? pending = null;
                if (open != null)
                {
                    if (route != null) open.PutExtra(RouteExtra, route);
                    open.AddFlags(ActivityFlags.SingleTop);
                    // One request code per type so each notification keeps its own route
                    pending = PendingIntent.GetActivity(Context, 5000 + (int)type, open,
                        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
                }

                var builder = new NotificationCompat.Builder(Context, channel);
                builder.SetSmallIcon(SmallIcon);
                builder.SetColor(unchecked((int)0xFF4A6CF7));
                builder.SetContentTitle(title);
                builder.SetContentText(body.Split('\n')[0]);
                builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(body));
                builder.SetPriority(NotificationCompat.PriorityDefault);
                builder.SetCategory(type is AppNotification.PersonalBest or AppNotification.Achievement or AppNotification.HeartRateLinked
                    ? NotificationCompat.CategoryStatus : NotificationCompat.CategoryReminder);
                builder.SetContentIntent(pending);
                builder.SetAutoCancel(true);

                NotificationManagerCompat.From(Context)?.Notify(6000 + (int)type, builder.Build());
            }
            catch (Exception ex)
            {
                // Missing POST_NOTIFICATIONS permission ends up here on Android 13+
                System.Diagnostics.Debug.WriteLine($"Notification not shown: {ex.Message}");
            }
        }

        // Monochrome status bar icon; falls back to a system icon if the drawable is missing
        internal static int SmallIcon
        {
            get
            {
                var id = Context.Resources?.GetIdentifier("ic_stat_runwise", "drawable", Context.PackageName) ?? 0;
                return id != 0 ? id : Android.Resource.Drawable.IcDialogInfo;
            }
        }

        private static void EnsureChannels()
        {
            var manager = (NotificationManager?)Context.GetSystemService(Context.NotificationService);
            if (manager == null) return;
            if (manager.GetNotificationChannel(RemindersChannelId) == null)
                manager.CreateNotificationChannel(new NotificationChannel(RemindersChannelId, "Reminders", NotificationImportance.Default)
                {
                    Description = "Run reminders after a few days off and an evening reminder to log your meals."
                });
            if (manager.GetNotificationChannel(ProgressChannelId) == null)
                manager.CreateNotificationChannel(new NotificationChannel(ProgressChannelId, "Progress", NotificationImportance.Default)
                {
                    Description = "Your weekly running summary, new personal bests, achievements and heart rate added to your runs."
                });
        }
    }

    // Runs the reminder checks in the background, even when the app is closed
    [Register("com.larpstone.runwise.RemindersWorker")]
    public class RemindersWorker : Worker
    {
        public RemindersWorker(Context context, WorkerParameters workerParams) : base(context, workerParams) { }

        public override Result DoWork()
        {
            try
            {
                NotificationService.RunScheduledChecksAsync(DateTime.Now).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Reminder check failed: {ex}");
            }
            // Never retry: the next periodic run checks again anyway
            return Result.InvokeSuccess()!;
        }
    }
}
