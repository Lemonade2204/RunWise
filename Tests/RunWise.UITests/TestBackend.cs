using System.Net.Http.Json;
using System.Text.Json;
using RunWise.Models;
using RunWise.Services;
using RunWise.Services.Training;

namespace RunWise.UITests;

// Puts the run history an integration screen needs into the test account (Supabase), and takes it out again.
// Only runs this class added are deleted; the account's own runs are set aside first and put back afterwards.
public sealed class TestBackend : IDisposable
{
    readonly HttpClient _http;
    readonly string _token;
    public string UserId { get; }
    readonly List<Guid> _added = new();
    List<JsonElement> _setAside = new();
    bool _planAdded;

    TestBackend(HttpClient http, string token, string userId)
    {
        _http = http; _token = token; UserId = userId;
    }

    // The test account, or with email/password another one (the Run Together friend)
    public static TestBackend SignIn(string? email = null, string? password = null)
    {
        var http = new HttpClient { BaseAddress = new Uri(SupabaseConfig.Url), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("apikey", SupabaseConfig.PublishableKey);
        var resp = http.PostAsJsonAsync("/auth/v1/token?grant_type=password",
            new { email = email ?? AppSession.TestEmail, password = password ?? AppSession.TestPassword }).Result;
        var body = resp.Content.ReadAsStringAsync().Result;
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Sign-in failed: {(int)resp.StatusCode} {body}");
        using var doc = JsonDocument.Parse(body);
        return new TestBackend(http,
            doc.RootElement.GetProperty("access_token").GetString()!,
            doc.RootElement.GetProperty("user").GetProperty("id").GetString()!);
    }

    HttpResponseMessage Send(HttpMethod method, string path, object? body = null, string? prefer = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("Authorization", $"Bearer {_token}");
        if (prefer != null) req.Headers.Add("Prefer", prefer);
        if (body != null) req.Content = JsonContent.Create(body);
        var resp = _http.Send(req);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"{method} {path} failed: {(int)resp.StatusCode} {resp.Content.ReadAsStringAsync().Result}");
        return resp;
    }

    // Moves the account's own runs out of the way (kept in memory and in account-runs-backup.json) so the
    // screen shows only the seeded history. Dispose puts them back.
    public void SetAsideExistingRuns()
    {
        var json = Send(HttpMethod.Get, $"/rest/v1/runs?select=*&user_id=eq.{UserId}").Content.ReadAsStringAsync().Result;
        _setAside = JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
        if (_setAside.Count == 0) return;
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "account-runs-set-aside.json"), json);
        foreach (var r in _setAside)
            Send(HttpMethod.Delete, $"/rest/v1/runs?id=eq.{r.GetProperty("id").GetString()}");
    }

    // A run as the app saves it (SupabaseDatabaseService.CreateRunFromSessionAsync). watch: true gives it a
    // version 3 id like an imported watch run (WatchRunImport.RunIdFor), so History labels it Watch.
    public void AddRun(RunSession run, bool watch = false)
    {
        var id = Guid.NewGuid();
        if (watch)
        {
            var b = id.ToByteArray(bigEndian: true);
            b[6] = (byte)((b[6] & 0x0F) | 0x30);   // version 3
            id = new Guid(b, bigEndian: true);
        }
        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["user_id"] = Guid.Parse(UserId),
            ["distance_km"] = Math.Round(run.DistanceKm, 3),
            ["steps"] = run.Steps,
            ["calories"] = run.Calories,
            ["duration_seconds"] = (int)run.Duration.TotalSeconds,
            ["datecreated"] = run.StartTime,
            ["avg_heart_rate"] = run.AvgHeartRate,
            ["max_heart_rate"] = run.MaxHeartRate,
            ["min_heart_rate"] = run.MinHeartRate,
            ["avg_speed"] = Math.Round(run.AveragePaceKmh, 2),
        };
        if (run.HeartRateSeries.Count > 0)
            payload["heart_rate_series"] = run.HeartRateSeries.Select(p => new { s = p.S, bpm = p.Bpm }).ToList();
        Send(HttpMethod.Post, "/rest/v1/runs", payload, "return=minimal");
        _added.Add(id);
    }

    public void AddRuns(IEnumerable<RunSession> runs, bool watch = false)
    {
        foreach (var r in runs) AddRun(r, watch);
    }

    // The profile's food allergies, as Profile setup saves them (keys like "eggs"); the old ones come back on Dispose
    JsonElement? _allergiesBefore;
    public void SetAllergies(params string[] keys)
    {
        if (_allergiesBefore is null)
        {
            var json = Send(HttpMethod.Get, $"/rest/v1/profiles?select=allergies&id=eq.{UserId}").Content.ReadAsStringAsync().Result;
            _allergiesBefore = JsonDocument.Parse(json).RootElement[0].GetProperty("allergies").Clone();
        }
        Send(new HttpMethod("PATCH"), $"/rest/v1/profiles?id=eq.{UserId}", new { allergies = keys }, "return=minimal");
    }

    // Calls a Supabase function (the Run Together steps the app calls: create_challenge, join_challenge,
    // start_challenge, end_challenge_early) and returns the challenge it hands back
    public JsonElement Rpc(string function, object args)
    {
        var json = Send(HttpMethod.Post, $"/rest/v1/rpc/{function}", args).Content.ReadAsStringAsync().Result;
        var root = JsonDocument.Parse(json).RootElement;
        return (root.ValueKind == JsonValueKind.Array ? root[0] : root).Clone();
    }

    // The plan exactly as the app stores it (TrainingPlanStore: JsonSerializer.Serialize(plan))
    public void SetTrainingPlan(TrainingPlan plan)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(plan));
        Send(HttpMethod.Post, "/rest/v1/training_plans?on_conflict=user_id",
            new { user_id = Guid.Parse(UserId), plan = json.RootElement, updated_at = DateTime.UtcNow },
            "resolution=merge-duplicates,return=minimal");
        _planAdded = true;
    }

    public void Dispose()
    {
        foreach (var id in _added)
            try { Send(HttpMethod.Delete, $"/rest/v1/runs?id=eq.{id}"); } catch { }
        // a run the app's own sync wrote while the screen was open (none expected) would be left behind
        if (_planAdded)
            try { Send(HttpMethod.Delete, $"/rest/v1/training_plans?user_id=eq.{UserId}"); } catch { }
        foreach (var r in _setAside)
            try { Send(HttpMethod.Post, "/rest/v1/runs", r, "return=minimal"); } catch { }
        if (_allergiesBefore is JsonElement before)
            try { Send(new HttpMethod("PATCH"), $"/rest/v1/profiles?id=eq.{UserId}", new { allergies = before }, "return=minimal"); } catch { }
        _http.Dispose();
    }
}
