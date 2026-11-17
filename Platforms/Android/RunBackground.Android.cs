using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using AndroidX.Core.App;

namespace RunWise.Services
{
    public static partial class RunBackground
    {
        internal const string ChannelId = "run_tracking";
        internal const int NotificationId = 7100;
        internal const string TextExtra = "runwise_run_text";

        private static Context Context => Android.App.Application.Context;
        private static bool _running;

        private static void StartCore(string text)
        {
            try
            {
                var intent = new Intent(Context, typeof(RunTrackingService)).PutExtra(TextExtra, text);
                if (Build.VERSION.SdkInt >= BuildVersionCodes.O) Context.StartForegroundService(intent);
                else Context.StartService(intent);
                _running = true;
            }
            catch (Exception ex)
            {
                // The run still works while the app is open; only background tracking is lost
                System.Diagnostics.Debug.WriteLine($"Run service not started: {ex.Message}");
            }
        }

        private static void UpdateCore(string text)
        {
            if (!_running) return;
            try { NotificationManagerCompat.From(Context)?.Notify(NotificationId, BuildNotification(Context, text)); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Run notification not updated: {ex.Message}"); }
        }

        private static void StopCore()
        {
            _running = false;
            try { Context.StopService(new Intent(Context, typeof(RunTrackingService))); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Run service not stopped: {ex.Message}"); }
        }

        // Silent, ongoing notification; tapping it opens the Run page
        internal static Notification BuildNotification(Context context, string text)
        {
            var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (manager != null && Build.VERSION.SdkInt >= BuildVersionCodes.O && manager.GetNotificationChannel(ChannelId) == null)
                manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Run in progress", NotificationImportance.Low)
                {
                    Description = "Shown while a run is being recorded, so it keeps tracking with the screen off.",
                });

            var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
            PendingIntent? pending = null;
            if (open != null)
            {
                open.PutExtra(NotificationService.RouteExtra, "//run");
                open.AddFlags(ActivityFlags.SingleTop);
                pending = PendingIntent.GetActivity(context, 7101, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
            }

            var builder = new NotificationCompat.Builder(context, ChannelId);
            builder.SetSmallIcon(NotificationService.SmallIcon);
            builder.SetColor(unchecked((int)0xFF4A6CF7));
            builder.SetContentTitle("Run in progress 🏃");
            builder.SetContentText(text);
            builder.SetOngoing(true);
            builder.SetOnlyAlertOnce(true);
            builder.SetSilent(true);
            builder.SetShowWhen(false);
            builder.SetCategory("workout");
            builder.SetPriority(NotificationCompat.PriorityLow);
            builder.SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate);
            builder.SetContentIntent(pending);
            return builder.Build()!;
        }
    }

    // Foreground service of type "location": while it runs, Android treats the app as in use, so the
    // GPS listener keeps getting updates and the process isn't killed when the screen is off.
    [Service(Exported = false, ForegroundServiceType = ForegroundService.TypeLocation)]
    [Register("com.larpstone.runwise.RunTrackingService")]
    public class RunTrackingService : Service
    {
        public override IBinder? OnBind(Intent? intent) => null;

        public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
        {
            var text = intent?.GetStringExtra(RunBackground.TextExtra) ?? "Recording your run";
            var notification = RunBackground.BuildNotification(this, text);
            try
            {
                if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
                    StartForeground(RunBackground.NotificationId, notification, ForegroundService.TypeLocation);
                else
                    StartForeground(RunBackground.NotificationId, notification);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"StartForeground failed: {ex.Message}");
                StopSelf();
            }
            // If Android kills the app the run is gone with it, so don't restart an empty service
            return StartCommandResult.NotSticky;
        }

        public override void OnDestroy()
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.N) StopForeground(StopForegroundFlags.Remove);
            base.OnDestroy();
        }
    }
}
