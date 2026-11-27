using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RunWise.Services;
using Xunit;
using Xunit.Abstractions;

namespace RunWise.IntegrationTests;

// Authentication module <-> Run storage in Supabase, using the same REST calls as
// SupabaseAuthService / SupabaseDatabaseService. Needs internet and a test account:
//   $env:RUNWISE_TEST_EMAIL = "tester@example.com"; $env:RUNWISE_TEST_PASSWORD = "..."
// Without them these tests are skipped, not failed. The run they create is deleted again.
public class BackendIntegrationTests(ITestOutputHelper output)
{
    // env vars, else Tests/test-account.json (git-ignored), see Tests/TestAccount.cs
    static readonly string? Email = RunWise.Testing.TestAccount.Email;
    static readonly string? Password = RunWise.Testing.TestAccount.Password;

    void Log(string id, string expected, object? actual) =>
        output.WriteLine($"[{id}] Expected: {expected} | Actual: {actual}");

    static HttpClient Client()
    {
        var http = new HttpClient { BaseAddress = new Uri(SupabaseConfig.Url), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("apikey", SupabaseConfig.PublishableKey);
        return http;
    }

    static void SkipWithoutAccount() =>
        Skip.If(string.IsNullOrEmpty(Email) || string.IsNullOrEmpty(Password),
            "Set RUNWISE_TEST_EMAIL and RUNWISE_TEST_PASSWORD to run the backend integration tests.");

    // Password sign-in, as on the Login page: returns the access token and user id
    static async Task<(string Token, string UserId)> SignInAsync(HttpClient http)
    {
        var resp = await http.PostAsJsonAsync("/auth/v1/token?grant_type=password", new { email = Email, password = Password });
        var body = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.IsSuccessStatusCode, $"Sign-in failed: {(int)resp.StatusCode} {body}");
        using var doc = JsonDocument.Parse(body);
        return (doc.RootElement.GetProperty("access_token").GetString()!,
                doc.RootElement.GetProperty("user").GetProperty("id").GetString()!);
    }

    static HttpRequestMessage Request(HttpMethod method, string url, string? token, object? json = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (token != null) req.Headers.Authorization = new("Bearer", token);
        if (json != null) req.Content = JsonContent.Create(json);
        return req;
    }

    static async Task<List<JsonElement>> RunsAsync(HttpClient http, string token, string userId, Guid id)
    {
        var resp = await http.SendAsync(Request(HttpMethod.Get, $"/rest/v1/runs?select=*&user_id=eq.{userId}&id=eq.{id}", token));
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<JsonElement>>())!;
    }

    static double Number(JsonElement e) => e.ValueKind == JsonValueKind.String ? double.Parse(e.GetString()!) : e.GetDouble();

    [SkippableFact(DisplayName = "[INT-015] Authentication -> Run History (Supabase): a signed-in user's run is saved, read back and deleted")]
    public async Task SignedInUser_RunRoundTrip()
    {
        SkipWithoutAccount();
        using var http = Client();
        var (token, userId) = await SignInAsync(http);
        var id = Guid.NewGuid();

        // the same columns SupabaseDatabaseService.CreateRunFromSessionAsync sends
        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["user_id"] = Guid.Parse(userId),
            ["distance_km"] = 5.123,
            ["steps"] = 6660,
            ["calories"] = 318,
            ["duration_seconds"] = 1800,
            ["datecreated"] = DateTime.UtcNow,
            ["avg_speed"] = 10.25,
        };

        try
        {
            var created = await http.SendAsync(Request(HttpMethod.Post, "/rest/v1/runs", token, payload));
            Assert.True(created.IsSuccessStatusCode, $"Insert failed: {(int)created.StatusCode} {await created.Content.ReadAsStringAsync()}");

            var saved = Assert.Single(await RunsAsync(http, token, userId, id));
            var km = Number(saved.GetProperty("distance_km"));
            var seconds = Number(saved.GetProperty("duration_seconds"));

            var deleted = await http.SendAsync(Request(HttpMethod.Delete, $"/rest/v1/runs?id=eq.{id}", token));
            var afterDelete = await RunsAsync(http, token, userId, id);

            Log("INT-015", "saved 5.123 km / 1800 s, read back the same, gone after delete",
                $"read back {km} km / {seconds} s, delete {(int)deleted.StatusCode}, {afterDelete.Count} left");
            Assert.Equal(5.123, km, 3);
            Assert.Equal(1800, seconds);
            Assert.True(deleted.IsSuccessStatusCode);
            Assert.Empty(afterDelete);
        }
        finally
        {
            // never leave the test run behind, even when an assertion failed
            await http.SendAsync(Request(HttpMethod.Delete, $"/rest/v1/runs?id=eq.{id}", token));
        }
    }

    [SkippableFact(DisplayName = "[INT-016] Authentication -> Run History (Supabase): without signing in, runs can't be read or written")]
    public async Task SignedOut_CannotReadOrWriteRuns()
    {
        SkipWithoutAccount();
        using var http = Client();
        var (_, userId) = await SignInAsync(http);   // only to know whose runs to ask for

        // no user token: only the publishable key, like a signed-out app
        var read = await http.SendAsync(Request(HttpMethod.Get, $"/rest/v1/runs?select=id&user_id=eq.{userId}", token: null));
        var readBody = await read.Content.ReadAsStringAsync();
        var readNothing = !read.IsSuccessStatusCode || JsonDocument.Parse(readBody).RootElement.GetArrayLength() == 0;

        var write = await http.SendAsync(Request(HttpMethod.Post, "/rest/v1/runs", token: null, new Dictionary<string, object?>
        {
            ["id"] = Guid.NewGuid(), ["user_id"] = Guid.Parse(userId), ["distance_km"] = 1.0, ["duration_seconds"] = 600,
            ["datecreated"] = DateTime.UtcNow
        }));

        Log("INT-016", "no runs returned, insert refused (401/403)",
            $"read {(int)read.StatusCode} {(readNothing ? "no runs" : "RUNS RETURNED")}, insert {(int)write.StatusCode}");
        Assert.True(readNothing, "A signed-out request could read this user's runs: check the Row Level Security policy on runs.");
        Assert.Contains(write.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }
}
