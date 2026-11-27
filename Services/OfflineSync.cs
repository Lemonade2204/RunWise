using System.Text.Json;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using Microsoft.Maui.Networking;

namespace RunWise.Services;

// Keeps RunWise working without internet: run changes made offline (new runs, edits, deletes) wait
// here, per account, and are uploaded as soon as the phone is back online. The runner gets a short
// message when the connection drops and when it's back (with how many runs went up).
public static class OfflineSync
{
    public enum Op { Create, Update, Delete }

    private static readonly SemaphoreSlim Gate = new(1, 1);      // one sync at a time
    private static readonly object QueueLock = new();             // queue read-modify-write
    private static bool _started;
    private static bool _wasOnline = true;

    // Raised (on any thread) after waiting runs were uploaded, with how many
    public static event Action<int>? Synced;

    public static bool IsOnline
    {
        get
        {
            // Only "no network at all" counts as offline: emulators and some Wi-Fi report Local or
            // ConstrainedInternet while the server is reachable just fine
            try { return Connectivity.Current.NetworkAccess != NetworkAccess.None; }
            catch { return true; }   // can't tell: try the server and let it fail
        }
    }

    // Called once when the app starts
    public static void Start()
    {
        if (_started) return;
        _started = true;
        _wasOnline = IsOnline;
        try { Connectivity.Current.ConnectivityChanged += OnConnectivityChanged; } catch { }
    }

    private static void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        var online = e.NetworkAccess != NetworkAccess.None;
        if (online == _wasOnline) return;
        _wasOnline = online;

        if (!online)
        {
            ShowToast("You're offline. Runs you save stay on your phone and upload when you're back online.");
            return;
        }
        _ = Task.Run(async () =>
        {
            // give the new connection a moment to settle
            await Task.Delay(TimeSpan.FromSeconds(2));
            var count = await SyncAsync();
            ShowToast(count switch
            {
                0 => "You're back online.",
                1 => "You're back online. 1 run saved offline was uploaded.",
                _ => $"You're back online. {count} runs saved offline were uploaded."
            });
        });
    }

    // When the app opens or comes back on screen
    public static void OnAppVisible()
    {
        if (IsOnline && PendingCount > 0) _ = SyncAsync();
    }

    // ---------- the queue (per account, kept in Preferences) ----------

    private static string? UserId =>
        (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService)?.UserId is { Length: > 0 } id ? id : null;

    private static string Key(string userId) => $"sync_pending_{userId}";

    private static Dictionary<string, Op> Load(string? userId)
    {
        if (userId == null) return new();
        try
        {
            var json = Preferences.Default.Get(Key(userId), "");
            return json.Length == 0 ? new() : JsonSerializer.Deserialize<Dictionary<string, Op>>(json) ?? new();
        }
        catch { return new(); }
    }

    private static void Save(string userId, Dictionary<string, Op> ops)
    {
        try { Preferences.Default.Set(Key(userId), JsonSerializer.Serialize(ops)); } catch { }
    }

    public static IReadOnlyDictionary<string, Op> Pending() => Load(UserId);
    public static bool IsPending(string id) => Load(UserId).ContainsKey(id);
    public static int PendingCount => Load(UserId).Count;

    // Runs that only exist on this phone (lost if the runner logs out before they upload)
    public static int NotUploadedCount => Load(UserId).Values.Count(o => o != Op.Delete);

    public static void Queue(string runId, Op op)
    {
        if (UserId is not string uid) return;
        lock (QueueLock)
        {
            var ops = Load(uid);
            if (ops.TryGetValue(runId, out var existing))
            {
                // a run that never reached the server: an edit is still a create, a delete cancels it
                if (existing == Op.Create && op == Op.Update) op = Op.Create;
                else if (existing == Op.Create && op == Op.Delete) { ops.Remove(runId); Save(uid, ops); return; }
            }
            ops[runId] = op;
            Save(uid, ops);
        }
    }

    private static void Done(string uid, string runId, Op op)
    {
        lock (QueueLock)
        {
            var ops = Load(uid);
            // only if nothing newer was queued for the run meanwhile
            if (ops.TryGetValue(runId, out var current) && current == op) ops.Remove(runId);
            Save(uid, ops);
        }
    }

    // Uploads what's waiting. Returns how many runs went up (new or edited).
    public static async Task<int> SyncAsync()
    {
        if (!IsOnline || UserId is not string uid) return 0;
        if (MauiProgram.Services?.GetService(typeof(SupabaseDatabaseService)) is not SupabaseDatabaseService db) return 0;
        if (!await Gate.WaitAsync(0)) return 0;   // a sync is already running

        var uploaded = 0;
        try
        {
            var tracker = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            foreach (var (id, op) in Load(uid))
            {
                if (!IsOnline) break;
                try
                {
                    bool ok;
                    if (op == Op.Delete)
                    {
                        ok = !Guid.TryParse(id, out var gid) || (await db.DeleteRunAsync(gid)).Success;
                    }
                    else
                    {
                        var run = await tracker.GetLocalRunAsync(id);
                        if (run == null) { Done(uid, id, op); continue; }   // deleted on the phone meanwhile

                        if (op == Op.Create)
                        {
                            var (created, err) = await db.CreateRunFromSessionAsync(run);
                            // the earlier attempt reached the server after all: update it instead
                            ok = created || (IsDuplicate(err) && (await db.UpdateRunFromSessionAsync(run)).Success);
                        }
                        else
                        {
                            ok = (await db.UpdateRunFromSessionAsync(run)).Success;
                        }
                        if (ok) uploaded++;
                    }
                    if (ok) Done(uid, id, op);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Offline sync of {id} failed: {ex.Message}");
                }
            }
        }
        finally { Gate.Release(); }

        if (uploaded > 0) Synced?.Invoke(uploaded);
        return uploaded;
    }

    private static bool IsDuplicate(string? error) =>
        error != null && (error.Contains("Conflict") || error.Contains("23505") || error.Contains("duplicate key"));

    private static void ShowToast(string text)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try { await Toast.Make(text, ToastDuration.Long).Show(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Toast failed: {ex.Message}"); }
        });
    }
}
