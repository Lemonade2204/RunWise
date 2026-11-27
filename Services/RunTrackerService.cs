using RunWise.Models;
using System.Text.Json;

namespace RunWise.Services;

// Run history: the server (Supabase) when online, with a copy on the phone (run_history.json) so
// History works offline. Changes made without internet are saved on the phone first and queued in
// OfflineSync, which uploads them as soon as the connection is back.
public class RunTrackerService
{
    private readonly string _dataPath;
    private const string HistoryFileName = "run_history.json";
    private readonly SupabaseDatabaseService? _db;
    private readonly SupabaseAuthService? _auth;

    // Many RunTrackerService instances exist; they all share the one file
    private static readonly SemaphoreSlim FileGate = new(1, 1);

    // Old files were written with camelCase names: read either
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public RunTrackerService()
    {
        _dataPath = Path.Combine(FileSystem.AppDataDirectory, HistoryFileName);
        try
        {
            _db = MauiProgram.Services.GetService(typeof(SupabaseDatabaseService)) as SupabaseDatabaseService;
            _auth = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService;
        }
        catch
        {
            _db = null;
            _auth = null;
        }
    }

    private string? UserId => string.IsNullOrEmpty(_auth?.UserId) ? null : _auth!.UserId;
    private bool CanSync => _db != null && UserId != null;

    // ---------- the phone copy ----------

    // Every run in the file (all accounts), times in local time for display
    private async Task<List<RunSession>> ReadFileAsync()
    {
        if (!File.Exists(_dataPath)) return new List<RunSession>();
        var json = await File.ReadAllTextAsync(_dataPath);
        var runs = JsonSerializer.Deserialize<List<RunSession>>(json, ReadOptions) ?? new List<RunSession>();
        foreach (var s in runs)
        {
            s.StartTime = ToLocal(s.StartTime);
            if (s.EndTime.HasValue) s.EndTime = ToLocal(s.EndTime.Value);
        }
        return runs;
    }

    // Stored in UTC; the runs passed in keep their own times
    private async Task WriteFileAsync(List<RunSession> runs)
    {
        var originals = runs.Select(r => (r, r.StartTime, r.EndTime)).ToList();
        try
        {
            foreach (var s in runs)
            {
                s.StartTime = EnsureUtc(s.StartTime);
                if (s.EndTime.HasValue) s.EndTime = EnsureUtc(s.EndTime.Value);
            }
            await File.WriteAllTextAsync(_dataPath, JsonSerializer.Serialize(runs, WriteOptions));
        }
        finally
        {
            foreach (var (r, start, end) in originals) { r.StartTime = start; r.EndTime = end; }
        }
    }

    // Changes the phone copy under the file lock
    private async Task EditFileAsync(Action<List<RunSession>> change)
    {
        await FileGate.WaitAsync();
        try
        {
            var runs = await ReadFileAsync();
            change(runs);
            await WriteFileAsync(runs);
        }
        finally { FileGate.Release(); }
    }

    private static DateTime EnsureUtc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime()
    };

    // UTC (or unmarked, which is how the file stores it) to local; already-local stays as it is
    private static DateTime ToLocal(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Local => dt,
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime()
    };

    // One run from the phone copy (used by OfflineSync to upload it)
    public async Task<RunSession?> GetLocalRunAsync(string id)
    {
        await FileGate.WaitAsync();
        try { return (await ReadFileAsync()).FirstOrDefault(r => r.Id == id); }
        catch { return null; }
        finally { FileGate.Release(); }
    }

    // ---------- runs ----------

    public async Task SaveRunAsync(RunSession run)
    {
        try
        {
            if (UserId != null) run.UserId = UserId;
            await EditFileAsync(runs =>
            {
                runs.RemoveAll(r => r.Id == run.Id);
                runs.Add(run);
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving run: {ex.Message}");
        }

        if (!CanSync) return;
        if (!OfflineSync.IsOnline)
        {
            OfflineSync.Queue(run.Id, OfflineSync.Op.Create);
            return;
        }
        try
        {
            var (ok, err) = await _db!.CreateRunFromSessionAsync(run);
            if (!ok)
            {
                Console.WriteLine($"Supabase create run failed: {err}");
                OfflineSync.Queue(run.Id, OfflineSync.Op.Create);
            }
        }
        catch (Exception ex)
        {
            // dropped connection mid-upload: it's on the phone and goes up later
            Console.WriteLine($"Error syncing run to Supabase: {ex.Message}");
            OfflineSync.Queue(run.Id, OfflineSync.Op.Create);
        }
    }

    public async Task<List<RunSession>> GetAllRunsAsync()
    {
        try
        {
            // Always ask the server when signed in (fails fast without a network); the phone copy is the fallback
            if (CanSync)
            {
                var remote = await GetRemoteRunsAsync();
                if (remote != null)
                {
                    // Add what's still waiting to upload, and keep the phone copy up to date for offline use
                    var merged = await MergeWithPendingAsync(remote);
                    return merged.OrderByDescending(r => r.StartTime).ToList();
                }
            }

            // Offline (or the server didn't answer): the phone copy
            await FileGate.WaitAsync();
            List<RunSession> local;
            try { local = await ReadFileAsync(); }
            finally { FileGate.Release(); }

            if (UserId != null) local = local.Where(r => r.UserId == UserId).ToList();
            return local.OrderByDescending(r => r.StartTime).ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error loading runs: {ex.Message}");
            return new List<RunSession>();
        }
    }

    private async Task<List<RunSession>?> GetRemoteRunsAsync()
    {
        try
        {
            var (ok, _, runs) = await _db!.GetRunsForCurrentUserAsync();
            if (!ok || runs == null) return null;

            return runs.Select(r =>
            {
                var session = new RunSession
                {
                    Id = r.Id.ToString(),
                    StartTime = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc).ToLocalTime(),
                    EndTime = DateTime.SpecifyKind(r.CreatedAt.AddSeconds(r.DurationSeconds), DateTimeKind.Utc).ToLocalTime(),
                    Duration = TimeSpan.FromSeconds(r.DurationSeconds),
                    DistanceMeters = r.DistanceKm * 1000,
                    AvgHeartRate = r.AvgHeartRate,
                    MaxHeartRate = r.MaxHeartRate,
                    MinHeartRate = r.MinHeartRate,
                    ElevationGainMeters = r.ElevationGain,
                    ElevationLossMeters = r.ElevationLoss,
                    MaxSpeedKmh = r.MaxSpeed
                };
                try { session.Steps = r.Steps; session.Calories = Convert.ToInt32(r.Calories); } catch { }
                if (r.HeartRateSeries != null) session.HeartRateSeries = r.HeartRateSeries;
                try { session.UserId = r.UserId.ToString(); } catch { }
                if (r.RoutePoints != null)
                {
                    session.RoutePoints = r.RoutePoints.Select(p => new RunSession.RoutePoint { Latitude = p.Latitude, Longitude = p.Longitude, Altitude = p.Altitude, Speed = p.Speed }).ToList();
                    // columns empty but the route has altitudes: work it out from the points
                    if (session.ElevationGainMeters == null) session.CalculateElevation();
                    if (session.MaxSpeedKmh == null) session.CalculateMaxSpeed();
                }
                return session;
            }).ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Loading runs from the server failed: {ex.Message}");
            return null;
        }
    }

    // Server runs + this phone's changes not uploaded yet (new or edited runs, minus deleted ones).
    // The result also becomes the phone copy, so History has everything when the internet goes.
    private async Task<List<RunSession>> MergeWithPendingAsync(List<RunSession> remote)
    {
        var pending = OfflineSync.Pending();
        await FileGate.WaitAsync();
        try
        {
            var local = await ReadFileAsync();
            var byId = remote.ToDictionary(r => r.Id);
            foreach (var (id, op) in pending)
            {
                if (op == OfflineSync.Op.Delete) { byId.Remove(id); continue; }
                if (local.FirstOrDefault(r => r.Id == id) is { } waiting) byId[id] = waiting;
            }
            var merged = byId.Values.ToList();

            // runs of other accounts, or made signed out, stay in the file untouched
            var keep = local.Where(r => r.UserId != UserId).ToList();
            await WriteFileAsync(merged.Concat(keep).ToList());
            return merged;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Merging offline runs failed: {ex.Message}");
            return remote;
        }
        finally { FileGate.Release(); }
    }

    public async Task<RunSession?> GetRunByIdAsync(string id)
    {
        try
        {
            var allRuns = await GetAllRunsAsync();
            return allRuns.FirstOrDefault(r => r.Id == id);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error getting run: {ex.Message}");
            return null;
        }
    }

    // Saves just the run's heart rate stats, without the error popups of a full update.
    // Returns false when the save failed (HeartRateAutoLink tries again later).
    public async Task<bool> SaveHeartRateAsync(RunSession run)
    {
        try
        {
            var inFile = false;
            await EditFileAsync(runs =>
            {
                if (runs.FirstOrDefault(r => r.Id == run.Id) is not { } stored) return;
                stored.AvgHeartRate = run.AvgHeartRate;
                stored.MaxHeartRate = run.MaxHeartRate;
                stored.MinHeartRate = run.MinHeartRate;
                stored.HeartRateSeries = run.HeartRateSeries;
                inFile = true;
            });

            if (!CanSync) return inFile;

            // Not on the server yet: the whole run (heart rate included) goes up with the queue
            if (OfflineSync.IsPending(run.Id))
            {
                OfflineSync.Queue(run.Id, OfflineSync.Op.Update);
                return inFile;
            }
            if (!OfflineSync.IsOnline) return false;

            var (ok, err) = await _db!.UpdateRunHeartRateAsync(run);
            if (!ok) Console.WriteLine($"Supabase heart rate update failed: {err}");
            return ok;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving run heart rate: {ex.Message}");
            return false;
        }
    }

    public async Task UpdateRunAsync(RunSession run)
    {
        try
        {
            await EditFileAsync(runs =>
            {
                var idx = runs.FindIndex(r => r.Id == run.Id);
                if (idx >= 0) runs[idx] = run; else runs.Add(run);
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error updating run: {ex.Message}");
        }

        if (!CanSync) return;
        if (!OfflineSync.IsOnline || OfflineSync.IsPending(run.Id))
        {
            OfflineSync.Queue(run.Id, OfflineSync.Op.Update);
            return;
        }
        try
        {
            var (ok, err) = await _db!.UpdateRunFromSessionAsync(run);
            if (!ok)
            {
                Console.WriteLine($"Supabase update run failed: {err}");
                OfflineSync.Queue(run.Id, OfflineSync.Op.Update);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error syncing run update to Supabase: {ex.Message}");
            OfflineSync.Queue(run.Id, OfflineSync.Op.Update);
        }
    }

    public async Task DeleteRunAsync(string id)
    {
        try
        {
            await EditFileAsync(runs => runs.RemoveAll(r => r.Id == id));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error deleting run: {ex.Message}");
        }

        if (!CanSync || !Guid.TryParse(id, out var gid)) return;
        if (!OfflineSync.IsOnline || OfflineSync.IsPending(id))
        {
            OfflineSync.Queue(id, OfflineSync.Op.Delete);
            return;
        }
        try
        {
            var (ok, err) = await _db!.DeleteRunAsync(gid);
            if (!ok)
            {
                Console.WriteLine($"Supabase delete run failed: {err}");
                OfflineSync.Queue(id, OfflineSync.Op.Delete);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error syncing run delete to Supabase: {ex.Message}");
            OfflineSync.Queue(id, OfflineSync.Op.Delete);
        }
    }

    public async Task ClearAllRunsAsync()
    {
        await FileGate.WaitAsync();
        try
        {
            if (File.Exists(_dataPath))
                File.Delete(_dataPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error clearing runs: {ex.Message}");
        }
        finally { FileGate.Release(); }
    }

    /// <summary>
    /// Remove local runs that are owned by a different user than the supplied userId.
    /// Keeps runs that have null/empty UserId (unsynced local runs).
    /// </summary>
    public async Task RemoveLocalRunsNotOwnedAsync(string userId)
    {
        try
        {
            if (!File.Exists(_dataPath)) return;
            await EditFileAsync(runs => runs.RemoveAll(r => !string.IsNullOrEmpty(r.UserId) && r.UserId != userId));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error removing local runs not owned: {ex.Message}");
        }
    }
}
