using RunWise.Models;

namespace RunWise.Services;

// Run Together notifications, from the same background job as the other reminders:
// the challenge started / ended, and an evening "time to run" while it runs (ChallengeNudge decides).
public static partial class NotificationService
{
    private const string ChallengeSentKey = "notif_challenge_sent";
    private const string ChallengeCheckedKey = "notif_challenge_checked";
    private static readonly TimeSpan ChallengeCheckEvery = TimeSpan.FromMinutes(55);
    private const int ChallengeSentKeep = 60;

    private static bool ChallengeCheckDue(DateTime now)
    {
        var last = Get(() => Preferences.Default.Get(ChallengeCheckedKey, ""), "");
        return !DateTime.TryParse(last, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
               || now - at >= ChallengeCheckEvery
               // the evening window is short: don't let the hourly throttle skip it
               || now.Hour == ChallengeNudge.NudgeFromHour && at.Hour < ChallengeNudge.NudgeFromHour;
    }

    // Returns true when it sent tonight's "time to run" (so the general run reminder stays quiet)
    private static async Task<bool> ChallengeChecksAsync(List<CachedRun> runs, DateTime now)
    {
        Try(() => Preferences.Default.Set(ChallengeCheckedKey, now.ToString("o")));
        try
        {
            if (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth ||
                MauiProgram.Services?.GetService(typeof(SupabaseDatabaseService)) is not SupabaseDatabaseService db)
                return false;

            // In the background the app may not have opened: sign back in from the saved session
            if (string.IsNullOrEmpty(auth.UserId))
                await auth.RestoreSessionAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (string.IsNullOrEmpty(auth.UserId)) return false;

            var (ok, _, challenge) = await db.GetLatestChallengeAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (!ok || challenge == null) return false;
            var (ok2, _, standings) = await db.GetChallengeStandingsAsync(challenge.Id).WaitAsync(TimeSpan.FromSeconds(20));
            if (!ok2 || standings == null) return false;

            var ranToday = runs.Any(r => r.StartUtc.ToLocalTime().Date == now.Date);
            var sent = LoadChallengeSent();
            var notices = ChallengeNudge.Decide(challenge, standings, DateTimeOffset.Now, ranToday, sent.Contains);

            foreach (var n in notices)
            {
                Show(AppNotification.Challenge, n.Icon, n.Title, n.Body, n.Route);
                sent.Add(n.Key);
            }
            SaveChallengeSent(sent);
            return notices.Any(n => n.Key.StartsWith("challenge-nudge-", StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Challenge notification check failed: {ex.Message}");
            return false;
        }
    }

    // The app showed the final result on screen: no need to announce it again
    public static void ChallengeResultSeen(Guid challengeId)
    {
        var sent = LoadChallengeSent();
        if (sent.Add(ChallengeNudge.EndKey(challengeId))) SaveChallengeSent(sent);
    }

    private static HashSet<string> LoadChallengeSent()
    {
        var raw = Get(() => Preferences.Default.Get(ChallengeSentKey, ""), "");
        return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    private static void SaveChallengeSent(HashSet<string> keys)
    {
        // only the newest matter (old challenges and days never come back)
        var keep = keys.Count > ChallengeSentKeep ? keys.Skip(keys.Count - ChallengeSentKeep) : keys;
        Try(() => Preferences.Default.Set(ChallengeSentKey, string.Join('\n', keep)));
    }
}
