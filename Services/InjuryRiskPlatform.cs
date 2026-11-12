namespace RunWise.Services;

// Background scheduling and notifications for the injury risk feature.
// Android uses WorkManager and a notification channel; other platforms do nothing.
public static partial class InjuryRiskPlatform
{
    // Queues the once-a-day background check. Safe to call on every start.
    public static void ScheduleDailyCheck() => ScheduleDailyCheckCore();

    // False when the user turned notifications off for the app or the risk channel
    public static bool CanPostNotifications() => CanPostNotificationsCore();

    public static void ShowHighRiskNotification(string title, string body) => ShowHighRiskNotificationCore(title, body);

#if !ANDROID
    private static void ScheduleDailyCheckCore() { }
    private static bool CanPostNotificationsCore() => false;
    private static void ShowHighRiskNotificationCore(string title, string body) { }
#endif
}
