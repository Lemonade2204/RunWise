using System.Text.Json;

namespace RunWise.Services.Training;

// Keeps the training plan in Supabase (training_plans, one row per user) so it follows the account
// to other phones, with a copy on the phone for offline use. Log out clears only the phone copy.
public static class TrainingPlanStore
{
    private const string Key = "training_plan_v1";
    // Set while the phone has a change (save or end) that hasn't reached Supabase yet
    private const string PendingKey = "training_plan_v1_pending";

    private static SupabaseDatabaseService? Db =>
        MauiProgram.Services.GetService(typeof(SupabaseDatabaseService)) as SupabaseDatabaseService;

    // Supabase first; if offline, the phone copy. A change made offline is uploaded first,
    // so it isn't overwritten by the older plan in the database.
    public static async Task<TrainingPlan?> LoadAsync()
    {
        try
        {
            if (Db is SupabaseDatabaseService db)
            {
                if (Preferences.Default.Get(PendingKey, false))
                {
                    var local = Load();
                    var synced = local != null
                        ? await db.SaveTrainingPlanAsync(JsonSerializer.Serialize(local)).WaitAsync(TimeSpan.FromSeconds(8))
                        : await db.DeleteTrainingPlanAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    if (synced) Preferences.Default.Remove(PendingKey);
                    return local;
                }

                var (ok, json) = await db.GetTrainingPlanAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (ok)
                {
                    if (json == null) { RemoveLocal(); return null; }   // no plan (or ended on another phone)
                    Preferences.Default.Set(Key, json);
                    return JsonSerializer.Deserialize<TrainingPlan>(json);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Training plan couldn't be loaded from Supabase: {ex.Message}");
        }
        return Load();
    }

    public static async Task SaveAsync(TrainingPlan plan)
    {
        var json = JsonSerializer.Serialize(plan);
        try { Preferences.Default.Set(Key, json); } catch { }
        await SyncAsync(db => db.SaveTrainingPlanAsync(json));
    }

    // "End plan": removes it from the phone and from Supabase
    public static async Task DeleteAsync()
    {
        RemoveLocal();
        await SyncAsync(db => db.DeleteTrainingPlanAsync());
    }

    // Log out: only the phone copy; the plan comes back from Supabase on the next log in
    public static void Clear()
    {
        RemoveLocal();
        try { Preferences.Default.Remove(PendingKey); } catch { }
    }

    // The phone copy only (no network), for the background notification job and reminders
    public static TrainingPlan? LoadLocal() => Load();

    private static TrainingPlan? Load()
    {
        try
        {
            var json = Preferences.Default.Get(Key, "");
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<TrainingPlan>(json);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Training plan couldn't be read: {ex.Message}");
            return null;
        }
    }

    private static void RemoveLocal()
    {
        try { Preferences.Default.Remove(Key); } catch { }
    }

    private static async Task SyncAsync(Func<SupabaseDatabaseService, Task<bool>> action)
    {
        var synced = false;
        try
        {
            if (Db is SupabaseDatabaseService db)
                synced = await action(db).WaitAsync(TimeSpan.FromSeconds(8));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Training plan sync failed: {ex.Message}");
        }
        try
        {
            if (synced) Preferences.Default.Remove(PendingKey);
            else Preferences.Default.Set(PendingKey, true);
        }
        catch { }
    }
}
