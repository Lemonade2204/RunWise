using RunWise.Models;

namespace RunWise.Services;

// Pulls runs a watch recorded (synced to Health Connect by Samsung Health, Fitbit, Garmin, ...)
// into the RunWise history, with their heart rate, so they count in stats and injury risk.
public static class WatchRunImporter
{
    private const string ImportedIdsKey = "watch_import_ids";
    private const int MaxRememberedIds = 1000;
    private static readonly TimeSpan LookBack = TimeSpan.FromDays(90);
    // the quiet import when History opens runs at most this often
    private static readonly TimeSpan AutoThrottle = TimeSpan.FromMinutes(5);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastAuto = DateTime.MinValue;

    public enum Outcome { Imported, NothingNew, NeedsPermission, HealthConnectMissing, NotSupported, Failed }

    public readonly record struct Result(Outcome Outcome, int Count, string Source, IReadOnlyList<RunSession>? Runs = null);

    // Raised (on any thread) with runs that were imported automatically, so open pages can refresh
    public static event Action<IReadOnlyList<RunSession>>? Imported;

    // From the Import button: asks for Health Connect access when needed
    public static Task<Result> ImportAsync() => RunAsync(askPermission: true, inBackground: false);

    // Automatic import: when the app comes on screen, when History opens, and from the background
    // job (inBackground). Never shows a dialog and does nothing until access was granted once.
    // New runs get a notification, like heart rate being added.
    public static async Task<int> AutoImportAsync(bool inBackground = false)
    {
        // On screen, wait until the app has signed in (it comes on screen before the session is
        // restored): a run saved without the account would stay on the phone only
        if (!inBackground && string.IsNullOrEmpty((MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService)?.UserId))
            return 0;
        if (DateTime.Now - _lastAuto < AutoThrottle) return 0;
        _lastAuto = DateTime.Now;
        var result = await RunAsync(askPermission: false, inBackground);
        if (result.Outcome != Outcome.Imported || result.Runs is not { Count: > 0 } runs) return 0;

        NotificationService.WatchRunsImported(runs, result.Source);
        Imported?.Invoke(runs);
        return runs.Count;
    }

    // When the app opens or comes back on screen
    public static void OnAppVisible() => _ = AutoImportAsync();

    private static async Task<Result> RunAsync(bool askPermission, bool inBackground)
    {
        await Gate.WaitAsync();
        try
        {
            var health = new HeartRateService();
            switch (health.GetStatus())
            {
                case HealthConnectStatus.NotSupported: return new(Outcome.NotSupported, 0, "");
                case HealthConnectStatus.NotInstalled:
                case HealthConnectStatus.UpdateRequired: return new(Outcome.HealthConnectMissing, 0, "");
            }

            if (!await health.CanImportRunsAsync())
            {
                if (!askPermission || !await health.RequestImportPermissionsAsync())
                    return new(Outcome.NeedsPermission, 0, "");
            }
            // With the app closed, Health Connect only answers apps allowed to read in the background
            if (inBackground && !await health.CanReadInBackgroundAsync())
                return new(Outcome.NeedsPermission, 0, "");

            // The background job may run before the app has signed back in: without the session,
            // imported runs would only be saved on the phone, not in the account
            if (inBackground && MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is SupabaseAuthService auth
                && string.IsNullOrEmpty(auth.UserId))
            {
                try { await auth.RestoreSessionAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
                catch { }
                if (string.IsNullOrEmpty(auth.UserId)) return new(Outcome.NeedsPermission, 0, "");   // signed out
            }

            var now = DateTime.UtcNow;
            var workouts = await health.ReadWatchWorkoutsAsync(now - LookBack, now);
            if (workouts.Count == 0) return new(Outcome.NothingNew, 0, "");

            var tracker = IPlatformApplication.Current?.Services.GetService<RunTrackerService>() ?? new RunTrackerService();
            var existing = await tracker.GetAllRunsAsync();
            var importedBefore = LoadImportedIds();
            var fresh = WatchRunImport.NewWorkouts(workouts, existing, importedBefore);

            // Routes waiting for the runner's OK (phones without the "exercise routes" permission):
            // new imports, and earlier imports that came in without a map
            var existingIds = existing.Where(r => r.RoutePoints.Count < 2).Select(r => r.Id).ToHashSet();
            var declined = LoadIdSet(DeclinedRoutesKey);
            var pending = LoadIdSet(PendingRoutesKey);
            foreach (var w in workouts.Where(w => w.RouteNeedsConsent && !declined.Contains(w.RecordId)))
                if (fresh.Contains(w) || existingIds.Contains(WatchRunImport.RunIdFor(w.RecordId)))
                    pending.Add(w.RecordId);
            SaveIdSet(PendingRoutesKey, pending);
            // Workouts that matched a run already in history never need checking again
            foreach (var w in workouts.Where(w => !fresh.Contains(w))) importedBefore.Add(w.RecordId);
            if (fresh.Count == 0)
            {
                SaveImportedIds(importedBefore);
                return new(Outcome.NothingNew, 0, "");
            }

            var canReadHeartRate = await health.CanReadAsync();
            var saved = new List<RunSession>();
            foreach (var workout in fresh)
            {
                var run = WatchRunImport.ToRun(workout);
                if (canReadHeartRate)
                {
                    try
                    {
                        var readings = await health.ReadHeartRateAsync(workout.Start.ToLocalTime(), workout.End.ToLocalTime());
                        HeartRateService.ApplyStats(run, readings);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Watch run heart rate: {ex.Message}"); }
                }
                await tracker.SaveRunAsync(run);
                importedBefore.Add(workout.RecordId);
                saved.Add(run);
            }
            SaveImportedIds(importedBefore);

            _ = RecalculateRiskAsync(tracker, saved);
            var sources = fresh.Select(w => WatchRunImport.SourceName(w.SourcePackage)).Distinct().ToList();
            return new(Outcome.Imported, saved.Count, sources.Count == 1 ? sources[0] : "your watch apps", saved);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Watch run import failed: {ex}");
            return new(Outcome.Failed, 0, "");
        }
        finally
        {
            Gate.Release();
        }
    }

    // Imported runs can change weekly load, so the injury risk is scored again
    private static async Task RecalculateRiskAsync(RunTrackerService tracker, List<RunSession> saved)
    {
        try
        {
            var runs = await tracker.GetAllRunsAsync();
            var ids = runs.Select(r => r.Id).ToHashSet();
            await InjuryRiskService.Instance.RecalculateAsync(runs.Concat(saved.Where(s => !ids.Contains(s.Id))));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Injury risk after import failed: {ex.Message}");
        }
    }

    // Health Connect record ids already handled. Kept so a run deleted after import stays deleted.
    private static HashSet<string> LoadImportedIds()
    {
        try
        {
            var raw = Preferences.Default.Get(ImportedIdsKey, "");
            return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        }
        catch { return new HashSet<string>(); }
    }

    private static void SaveImportedIds(HashSet<string> ids)
    {
        try
        {
            // Only the newest matter (older workouts fall outside the look-back anyway)
            var keep = ids.Count > MaxRememberedIds ? ids.Skip(ids.Count - MaxRememberedIds) : ids;
            Preferences.Default.Set(ImportedIdsKey, string.Join('\n', keep));
        }
        catch { }
    }

    // ---------- Maps that need the runner's OK, one route at a time ----------

    private const string PendingRoutesKey = "watch_route_pending";
    private const string DeclinedRoutesKey = "watch_route_declined";

    // Watch runs whose map Health Connect will share once allowed
    public static int PendingRouteCount => LoadIdSet(PendingRoutesKey).Count;

    // Shows Health Connect's "allow access to this route?" for each waiting run (newest first) and
    // saves the maps that were allowed. A declined route isn't asked about again. Returns how many
    // runs got a map.
    public static async Task<int> AddPendingMapsAsync()
    {
        var pending = LoadIdSet(PendingRoutesKey);
        if (pending.Count == 0) return 0;
        var declined = LoadIdSet(DeclinedRoutesKey);
        var tracker = IPlatformApplication.Current?.Services.GetService<RunTrackerService>() ?? new RunTrackerService();
        var health = new HeartRateService();
        var added = 0;

        foreach (var recordId in pending.ToList())
        {
            List<RunSession.RoutePoint>? route = null;
            try { route = await health.RequestWatchRouteAsync(recordId); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Route request failed: {ex.Message}"); }

            pending.Remove(recordId);
            if (route == null)
            {
                declined.Add(recordId);
                continue;
            }

            var run = await tracker.GetRunByIdAsync(WatchRunImport.RunIdFor(recordId));
            if (run == null) continue;   // deleted since
            run.RoutePoints = route;
            run.CalculateElevation();
            await tracker.UpdateRunAsync(run);
            added++;
        }

        SaveIdSet(PendingRoutesKey, pending);
        SaveIdSet(DeclinedRoutesKey, declined);
        return added;
    }

    private static HashSet<string> LoadIdSet(string key)
    {
        try { return Preferences.Default.Get(key, "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(); }
        catch { return new HashSet<string>(); }
    }

    private static void SaveIdSet(string key, HashSet<string> ids)
    {
        try
        {
            var keep = ids.Count > MaxRememberedIds ? ids.Skip(ids.Count - MaxRememberedIds) : ids;
            Preferences.Default.Set(key, string.Join('\n', keep));
        }
        catch { }
    }
}
