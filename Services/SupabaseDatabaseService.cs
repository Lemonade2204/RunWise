using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace RunWise.Services;

public class SupabaseDatabaseService
{
    private readonly HttpClient _http;
    private readonly string _apiKey;

    // JsonContent.Create camelCases property names by default; this keeps them exactly as
    // written so mixed-case columns like "ElevationGain" match the table
    private static readonly JsonSerializerOptions ExactNames = new();
    private readonly SupabaseAuthService _auth;

    public SupabaseDatabaseService(string supabaseUrl, string anonKey, SupabaseAuthService authService)
    {
        _apiKey = anonKey ?? throw new ArgumentNullException(nameof(anonKey));
        _auth = authService ?? throw new ArgumentNullException(nameof(authService));
        _http = new HttpClient(new RefreshOn401Handler(_auth) { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri(supabaseUrl ?? throw new ArgumentNullException(nameof(supabaseUrl)))
        };
        _http.DefaultRequestHeaders.Add("apikey", _apiKey);
    }

    // Access tokens last about an hour. When Supabase answers 401 (expired token), get a new one
    // with the refresh token and send the request once more, so a long-open app stays signed in.
    private sealed class RefreshOn401Handler(SupabaseAuthService auth) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken ct)
        {
            // Keep the body so the request can be sent a second time
            byte[]? body = request.Content != null ? await request.Content.ReadAsByteArrayAsync(ct) : null;
            var contentHeaders = request.Content?.Headers.ToList();

            var resp = await base.SendAsync(request, ct);
            if (resp.StatusCode != System.Net.HttpStatusCode.Unauthorized || request.Headers.Authorization == null)
                return resp;
            if (!await auth.RefreshSessionAsync() || string.IsNullOrEmpty(auth.AccessToken))
                return resp;

            var retry = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var h in request.Headers.Where(h => h.Key != "Authorization"))
                retry.Headers.TryAddWithoutValidation(h.Key, h.Value);
            retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
            if (body != null)
            {
                retry.Content = new ByteArrayContent(body);
                foreach (var h in contentHeaders!) retry.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            resp.Dispose();
            return await base.SendAsync(retry, ct);
        }
    }

    private void SetAuthHeader(HttpRequestMessage req)
    {
        // Use user access token when available. The apikey header is already on every request
        // (DefaultRequestHeaders); adding it again sends it twice -> "Project not specified".
        if (!string.IsNullOrEmpty(_auth.AccessToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _auth.AccessToken);
    }

    public async Task<(bool Success, string? Error)> CreateRunAsync(RunData run)
    {
        var payload = new
        {
            id = run.Id,
            user_id = run.UserId,
            distance_km = run.DistanceKm,
            steps = run.Steps,
            calories = run.Calories,
            duration_seconds = run.DurationSeconds,
            // use datecreated column (some schemas use datecreated rather than created_at)
            datecreated = run.CreatedAt
        };

        var req = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/runs")
        {
            Content = JsonContent.Create(payload)
        };

        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Create run failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    // Meals CRUD
    public async Task<(bool Success, string? Error)> CreateMealAsync(RunWise.Models.MealItem meal)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");
        // Map local MealItem to Supabase 'meals' table columns
        var payload = new
        {
            id = meal.Id,
            user_id = Guid.Parse(_auth.UserId),
            food_name = meal.Name,
            calories = meal.Calories,
            servings = meal.Quantity,
            serving_size = meal.Notes,
            meal_type = meal.Type.ToString().ToLowerInvariant(),
            meal_date = meal.Date.ToString("yyyy-MM-dd"),
            created_at = DateTime.UtcNow
        };

        var req = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/meals")
        {
            Content = JsonContent.Create(payload)
        };

        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Create meal failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UpdateMealAsync(RunWise.Models.MealItem meal)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");
        var totalCalories = (int)(meal.Calories * (int)Math.Max(1, Math.Round(meal.Quantity)));
        var payload = new
        {
            food_name = meal.Name,
            calories = meal.Calories,
            servings = meal.Quantity,
            serving_size = meal.Notes,
            meal_type = meal.Type.ToString().ToLowerInvariant(),
            meal_date = meal.Date.ToString("yyyy-MM-dd")
        };

        var req = new HttpRequestMessage(new HttpMethod("PATCH"), $"/rest/v1/meals?id=eq.{meal.Id}")
        {
            Content = JsonContent.Create(payload)
        };

        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Update meal failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeleteMealAsync(RunWise.Models.MealItem meal)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");

        var req = new HttpRequestMessage(HttpMethod.Delete, $"/rest/v1/meals?id=eq.{meal.Id}");
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Delete meal failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    public async Task<(bool Success, string? Error, List<RunWise.Models.MealItem>? Meals)> GetMealsForUserDateAsync(DateTime date)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in", null);
        var url = $"/rest/v1/meals?select=*&user_id=eq.{_auth.UserId}&meal_date=eq.{date:yyyy-MM-dd}";
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");
        var resp = await _http.SendAsync(req);
        var content = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            return (false, $"Get meals failed: {resp.StatusCode}: {content}", null);

        try
        {
            var meals = new List<RunWise.Models.MealItem>();
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (false, "Unexpected response format", null);

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                try
                {
                    var m = new RunWise.Models.MealItem();
                    if (el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && Guid.TryParse(idEl.GetString(), out var gid))
                        m.Id = gid;
                    if (el.TryGetProperty("food_name", out var nameEl))
                        m.Name = nameEl.GetString() ?? string.Empty;
                    if (el.TryGetProperty("calories", out var calEl))
                    {
                        // calories may be returned as a number or as a string (possibly decimal)
                        if (calEl.ValueKind == JsonValueKind.Number)
                        {
                            if (calEl.TryGetInt32(out var ical)) m.Calories = ical;
                            else if (calEl.TryGetDouble(out var dcal)) m.Calories = (int)Math.Round(dcal);
                        }
                        else if (calEl.ValueKind == JsonValueKind.String)
                        {
                            var s = calEl.GetString();
                            if (!string.IsNullOrEmpty(s))
                            {
                                if (int.TryParse(s, out var ical2)) m.Calories = ical2;
                                else if (double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var dcal2))
                                    m.Calories = (int)Math.Round(dcal2);
                            }
                        }
                    }
                    if (el.TryGetProperty("meal_type", out var mtEl) && mtEl.ValueKind == JsonValueKind.String)
                    {
                        var mtStr = mtEl.GetString();
                        if (!string.IsNullOrEmpty(mtStr) && Enum.TryParse<RunWise.Models.MealType>(mtStr, true, out var mt))
                            m.Type = mt;
                    }
                    if (el.TryGetProperty("servings", out var qEl))
                    {
                        // servings may be numeric or string
                        if (qEl.ValueKind == JsonValueKind.Number && qEl.TryGetDouble(out var dq))
                            m.Quantity = dq;
                        else if (qEl.ValueKind == JsonValueKind.String && double.TryParse(qEl.GetString(), out var dq2))
                            m.Quantity = dq2;
                    }
                    if (el.TryGetProperty("meal_date", out var dEl) && dEl.ValueKind == JsonValueKind.String && DateTime.TryParse(dEl.GetString(), out var dd))
                        m.Date = dd.Date;
                    // serving_size and total_calories exist in DB but MealItem has no explicit fields; ignore or place in Notes
                    if (el.TryGetProperty("serving_size", out var ssEl))
                        m.Notes = ssEl.GetString();
                    // read snake_case total_calories if present, else try camelCase totalCalories
                    if (el.TryGetProperty("total_calories", out var totSnake) && totSnake.TryGetInt32(out var tval2))
                    {
                        if (string.IsNullOrEmpty(m.Notes)) m.Notes = $"Total: {tval2} kcal";
                        else m.Notes += $"; Total: {tval2} kcal";
                    }
                    else if (el.TryGetProperty("totalCalories", out var totEl) && totEl.TryGetInt32(out var tval))
                    {
                        if (string.IsNullOrEmpty(m.Notes)) m.Notes = $"Total: {tval} kcal";
                        else m.Notes += $"; Total: {tval} kcal";
                    }

                    meals.Add(m);
                }
                catch { }
            }

            return (true, null, meals);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    // Upsert daily calorie summary for current user
    public async Task<(bool Success, string? Error)> UpsertCalorieSummaryAsync(DateTime date, int totalCalories)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");

        // Try to find existing summary row for (user_id, date)
        var url = $"/rest/v1/calorie_summaries?select=*&user_id=eq.{_auth.UserId}&date=eq.{date:yyyy-MM-dd}";
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");
        var resp = await _http.SendAsync(req);
        var content = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            return (false, $"Get summary failed: {resp.StatusCode}: {content}");

        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                // update first matching row
                var first = doc.RootElement.EnumerateArray().First();
                if (first.TryGetProperty("id", out var idEl))
                {
                    var idVal = idEl.GetRawText().Trim('"');
                    var payload = new { total_calories = totalCalories };
                    var patchReq = new HttpRequestMessage(new HttpMethod("PATCH"), $"/rest/v1/calorie_summaries?id=eq.{idVal}")
                    {
                        Content = JsonContent.Create(payload)
                    };
                    SetAuthHeader(patchReq);
                    patchReq.Headers.Add("Accept", "application/json");
                    var patchResp = await _http.SendAsync(patchReq);
                    var patchContent = await patchResp.Content.ReadAsStringAsync();
                    if (!patchResp.IsSuccessStatusCode)
                        return (false, $"Update summary failed: {patchResp.StatusCode}: {patchContent}");
                    return (true, null);
                }
            }

            // Not found - create new
            var payload2 = new
            {
                user_id = Guid.Parse(_auth.UserId),
                date = date.ToString("yyyy-MM-dd"),
                total_calories = totalCalories
            };

            var postReq = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/calorie_summaries")
            {
                Content = JsonContent.Create(payload2)
            };
            SetAuthHeader(postReq);
            postReq.Headers.Add("Accept", "application/json");
            var postResp = await _http.SendAsync(postReq);
            var postContent = await postResp.Content.ReadAsStringAsync();
            if (!postResp.IsSuccessStatusCode)
                return (false, $"Create summary failed: {postResp.StatusCode}: {postContent}");

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Success, string? Error)> CreateRunFromSessionAsync(RunWise.Models.RunSession run)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");
        var routePoints = run.RoutePoints?.Select(r => new { latitude = r.Latitude, longitude = r.Longitude, altitude = r.Altitude, speed = r.Speed }).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["id"] = Guid.TryParse(run.Id, out var gid) ? gid : Guid.NewGuid(),
            ["user_id"] = Guid.Parse(_auth.UserId),
            ["distance_km"] = Math.Round(run.DistanceKm, 3),
            ["steps"] = run.Steps,
            ["calories"] = run.Calories,
            ["duration_seconds"] = (int)run.Duration.TotalSeconds,
            // prefer datecreated column; avoid created_at if not present in schema
            ["datecreated"] = run.StartTime,
            ["route_points"] = routePoints,
            ["avg_heart_rate"] = run.AvgHeartRate,
            ["max_heart_rate"] = run.MaxHeartRate,
            ["min_heart_rate"] = run.MinHeartRate,
            ["avg_speed"] = Math.Round(run.AveragePaceKmh, 2),
            ["max_speed"] = run.MaxSpeedKmh
        };
        AddHeartRateSeries(payload, run);

        var resp = await SendRunWriteAsync(HttpMethod.Post, "/rest/v1/runs", payload);
        var respContent = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            Console.WriteLine($"Supabase create run response: {resp.StatusCode} - {respContent}");
            return (false, $"Create run failed: {resp.StatusCode}: {respContent}");
        }

        // Optionally log created row
        Console.WriteLine($"Supabase create run succeeded: {respContent}");
        return (true, null);
    }

    // ---------- Run Together challenges (see supabase/migrations/*run_together*.sql, groups since part 6) ----------

    // The user's newest challenge they're still in. Success=true with null: none.
    public async Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> GetLatestChallengeAsync()
    {
        var (ok, err, list) = await RpcAsync<List<RunWise.Models.Challenge>>("my_current_challenge", new { });
        return (ok, err, list?.FirstOrDefault());
    }

    // Finished challenges they took part in until the end (newest first). Cancelled ones aren't included.
    public Task<(bool Success, string? Error, List<RunWise.Models.Challenge>? Challenges)> GetFinishedChallengesAsync(int limit = 50) =>
        RpcAsync<List<RunWise.Models.Challenge>>("my_finished_challenges", new { p_limit = limit });

    // Host only: starts the clock once at least 2 runners are in the lobby
    public Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> StartChallengeAsync(Guid id) =>
        RpcAsync<RunWise.Models.Challenge>("start_challenge", new { p_id = id });

    public async Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> GetChallengeAsync(Guid id)
    {
        if (string.IsNullOrEmpty(_auth.UserId)) return (false, "Sign in to use Run Together", null);
        var req = new HttpRequestMessage(HttpMethod.Get, $"/rest/v1/challenges?select=*&id=eq.{id}");
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");
        var resp = await _http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return (false, ErrorMessage(body), null);
        var list = JsonSerializer.Deserialize<List<RunWise.Models.Challenge>>(body);
        return list?.FirstOrDefault() is { } c ? (true, null, c) : (false, "Challenge not found", null);
    }

    public Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> CreateChallengeAsync(bool shareRoutes, int days) =>
        RpcAsync<RunWise.Models.Challenge>("create_challenge", new { p_share_routes = shareRoutes, p_days = days });

    public Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> JoinChallengeAsync(string code, bool shareRoutes) =>
        RpcAsync<RunWise.Models.Challenge>("join_challenge", new { p_code = code, p_share_routes = shareRoutes });

    // Host only: finishes the challenge now with the current scores
    public Task<(bool Success, string? Error, RunWise.Models.Challenge? Challenge)> EndChallengeEarlyAsync(Guid id) =>
        RpcAsync<RunWise.Models.Challenge>("end_challenge_early", new { p_id = id });

    public async Task<(bool Success, string? Error)> SetRouteSharingAsync(Guid id, bool share)
    {
        var (ok, err, _) = await RpcAsync<object>("set_route_sharing", new { p_id = id, p_share = share });
        return (ok, err);
    }

    // Every run of both runners once the challenge has ended (routes trimmed, only if shared)
    public Task<(bool Success, string? Error, List<RunWise.Models.ChallengeRun>? Runs)> GetChallengeSummaryAsync(Guid id) =>
        RpcAsync<List<RunWise.Models.ChallengeRun>>("challenge_summary", new { p_id = id });

    public async Task<(bool Success, string? Error)> LeaveChallengeAsync(Guid id)
    {
        var (ok, err, _) = await RpcAsync<object>("leave_challenge", new { p_id = id });
        return (ok, err);
    }

    public Task<(bool Success, string? Error, List<RunWise.Models.ChallengeStanding>? Standings)> GetChallengeStandingsAsync(Guid id) =>
        RpcAsync<List<RunWise.Models.ChallengeStanding>>("challenge_standings", new { p_id = id });

    // Calls a Postgres function. Its "raise exception" text comes back as the error, ready to show.
    private async Task<(bool Success, string? Error, T? Result)> RpcAsync<T>(string function, object args) where T : class
    {
        if (string.IsNullOrEmpty(_auth.UserId)) return (false, "Sign in to use Run Together", null);
        try
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"/rest/v1/rpc/{function}")
            {
                Content = JsonContent.Create(args, options: ExactNames)
            };
            SetAuthHeader(req);
            req.Headers.Add("Accept", "application/json");
            var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return (false, ErrorMessage(body), null);
            if (string.IsNullOrWhiteSpace(body) || typeof(T) == typeof(object)) return (true, null, null);
            return (true, null, JsonSerializer.Deserialize<T>(body));
        }
        catch (HttpRequestException)
        {
            return (false, "No connection. Check your internet and try again.", null);
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } msg)
            {
                // table/function missing: the SQL migration hasn't been run on this project
                if (msg.Contains("challenge") && (msg.Contains("does not exist") || msg.Contains("schema cache")))
                    return "Run Together isn't set up on the server yet.";
                return msg;
            }
        }
        catch { }
        return "Something went wrong. Try again.";
    }

    // ---------- Training plan (one row per user in training_plans, the plan as JSON) ----------

    // Success=false: offline / not signed in / error. Success=true with null: the user has no plan.
    public async Task<(bool Success, string? PlanJson)> GetTrainingPlanAsync()
    {
        if (string.IsNullOrEmpty(_auth.UserId)) return (false, null);
        var req = new HttpRequestMessage(HttpMethod.Get, $"/rest/v1/training_plans?select=plan&user_id=eq.{_auth.UserId}");
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");
        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return (false, null);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return (false, null);
        if (doc.RootElement.GetArrayLength() == 0) return (true, null);
        return (true, doc.RootElement[0].GetProperty("plan").GetRawText());
    }

    // Insert or replace the user's plan
    public async Task<bool> SaveTrainingPlanAsync(string planJson)
    {
        if (string.IsNullOrEmpty(_auth.UserId)) return false;
        using var plan = JsonDocument.Parse(planJson);
        var payload = new { user_id = Guid.Parse(_auth.UserId), plan = plan.RootElement, updated_at = DateTime.UtcNow };
        var req = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/training_plans?on_conflict=user_id")
        {
            Content = JsonContent.Create(payload, options: ExactNames)
        };
        SetAuthHeader(req);
        req.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
            System.Diagnostics.Debug.WriteLine($"Save training plan failed: {resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteTrainingPlanAsync()
    {
        if (string.IsNullOrEmpty(_auth.UserId)) return false;
        var req = new HttpRequestMessage(HttpMethod.Delete, $"/rest/v1/training_plans?user_id=eq.{_auth.UserId}");
        SetAuthHeader(req);
        var resp = await _http.SendAsync(req);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(bool Success, string? Error, List<RunData>? Runs)> GetRunsForCurrentUserAsync()
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in", null);
        // GET /rest/v1/runs?user_id=eq.<userId>
        // include select=* to be explicit
        var url = $"/rest/v1/runs?select=*&user_id=eq.{_auth.UserId}&order=datecreated.desc";
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");
        var resp = await _http.SendAsync(req);
        var content = await resp.Content.ReadAsStringAsync();

        Console.WriteLine($"Supabase GET runs URL: {url}");
        Console.WriteLine($"Supabase GET runs - status: {resp.StatusCode}");
        Console.WriteLine($"Supabase GET runs - body: {content}");

        if (!resp.IsSuccessStatusCode)
            return (false, $"Get runs failed: {resp.StatusCode}: {content}", null);

        try
        {
            // Parse manually to be resilient to PostgREST numeric string responses
            var list = new List<RunData>();
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (false, "Unexpected response format", null);

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                try
                {
                    var run = new RunData();

                    if (el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && Guid.TryParse(idEl.GetString(), out var gid))
                        run.Id = gid;

                    if (el.TryGetProperty("user_id", out var uidEl) && uidEl.ValueKind == JsonValueKind.String && Guid.TryParse(uidEl.GetString(), out var uid))
                        run.UserId = uid;

                    if (el.TryGetProperty("distance_km", out var dEl))
                    {
                        if (dEl.ValueKind == JsonValueKind.Number && dEl.TryGetDouble(out var dval))
                            run.DistanceKm = dval;
                        else if (dEl.ValueKind == JsonValueKind.String && double.TryParse(dEl.GetString(), out var dstr))
                            run.DistanceKm = dstr;
                    }

                    if (el.TryGetProperty("duration_seconds", out var durEl))
                    {
                        if (durEl.ValueKind == JsonValueKind.Number && durEl.TryGetInt32(out var ival))
                            run.DurationSeconds = ival;
                        else if (durEl.ValueKind == JsonValueKind.String && int.TryParse(durEl.GetString(), out var istr))
                            run.DurationSeconds = istr;
                    }

                    // try created_at first, fall back to datecreated if schema uses that
                    if (el.TryGetProperty("created_at", out var caEl))
                    {
                        if (caEl.ValueKind == JsonValueKind.String && DateTime.TryParse(caEl.GetString(), out var dt))
                            run.CreatedAt = dt;
                    }
                    else if (el.TryGetProperty("datecreated", out var dcEl))
                    {
                        if (dcEl.ValueKind == JsonValueKind.String && DateTime.TryParse(dcEl.GetString(), out var dt2))
                            run.CreatedAt = dt2;
                    }

                    // route_points may be an array of {latitude, longitude}
                    if (el.TryGetProperty("route_points", out var rpEl) && rpEl.ValueKind == JsonValueKind.Array)
                    {
                        var pts = new List<RoutePointDto>();
                        foreach (var p in rpEl.EnumerateArray())
                        {
                            double lat = 0, lon = 0;
                            if (p.TryGetProperty("latitude", out var latEl))
                            {
                                if (latEl.ValueKind == JsonValueKind.Number) lat = latEl.GetDouble();
                                else if (latEl.ValueKind == JsonValueKind.String) double.TryParse(latEl.GetString(), out lat);
                            }
                            if (p.TryGetProperty("longitude", out var lonEl))
                            {
                                if (lonEl.ValueKind == JsonValueKind.Number) lon = lonEl.GetDouble();
                                else if (lonEl.ValueKind == JsonValueKind.String) double.TryParse(lonEl.GetString(), out lon);
                            }
                            double? alt = null;
                            if (p.TryGetProperty("altitude", out var altEl))
                            {
                                if (altEl.ValueKind == JsonValueKind.Number) alt = altEl.GetDouble();
                                else if (altEl.ValueKind == JsonValueKind.String && double.TryParse(altEl.GetString(), out var a)) alt = a;
                            }
                            pts.Add(new RoutePointDto { Latitude = lat, Longitude = lon, Altitude = alt, Speed = ReadOptionalDouble(p, "speed") });
                        }
                        run.RoutePoints = pts;
                    }

                    // calories (int) and steps (int) may be returned as numbers or strings
                    if (el.TryGetProperty("calories", out var calEl))
                    {
                        if (calEl.ValueKind == JsonValueKind.Number && calEl.TryGetInt32(out var cval))
                            run.Calories = cval;
                        else if (calEl.ValueKind == JsonValueKind.String && int.TryParse(calEl.GetString(), out var cstr))
                            run.Calories = cstr;
                    }

                    if (el.TryGetProperty("steps", out var stEl))
                    {
                        if (stEl.ValueKind == JsonValueKind.Number && stEl.TryGetInt32(out var sval))
                            run.Steps = sval;
                        else if (stEl.ValueKind == JsonValueKind.String && int.TryParse(stEl.GetString(), out var sstr))
                            run.Steps = sstr;
                    }

                    run.AvgHeartRate = ReadOptionalInt(el, "avg_heart_rate");
                    run.MaxHeartRate = ReadOptionalInt(el, "max_heart_rate");
                    run.MinHeartRate = ReadOptionalInt(el, "min_heart_rate");
                    run.ElevationGain = ReadOptionalDouble(el, "ElevationGain");
                    run.ElevationLoss = ReadOptionalDouble(el, "ElevationLoss");
                    run.MaxSpeed = ReadOptionalDouble(el, "max_speed");

                    // heart rate graph samples: [{ "s": 12, "bpm": 141 }, ...]
                    if (el.TryGetProperty("heart_rate_series", out var hrEl) && hrEl.ValueKind == JsonValueKind.Array)
                    {
                        run.HeartRateSeries = hrEl.EnumerateArray()
                            .Where(p => p.ValueKind == JsonValueKind.Object)
                            .Select(p => (S: ReadOptionalInt(p, "s"), Bpm: ReadOptionalInt(p, "bpm")))
                            .Where(p => p.S.HasValue && p.Bpm is > 0)
                            .Select(p => new RunWise.Models.RunSession.HeartRatePoint { S = p.S!.Value, Bpm = p.Bpm!.Value })
                            .ToList();
                    }

                    list.Add(run);
                }
                catch (Exception exInner)
                {
                    Console.WriteLine($"Error parsing run element: {exInner.Message}");
                }
            }

            return (true, null, list);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    public async Task<(bool Success, string? Error)> UpdateRunFromSessionAsync(RunWise.Models.RunSession run)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");

        if (!Guid.TryParse(run.Id, out var gid))
            return (false, "Invalid run id");

        var routePoints = run.RoutePoints?.Select(r => new { latitude = r.Latitude, longitude = r.Longitude, altitude = r.Altitude, speed = r.Speed }).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["distance_km"] = run.DistanceKm,
            ["duration_seconds"] = (int)run.Duration.TotalSeconds,
            // prefer datecreated column; avoid created_at if not present in schema
            ["datecreated"] = run.StartTime,
            ["steps"] = run.Steps,
            ["calories"] = run.Calories,
            ["route_points"] = routePoints,
            ["avg_heart_rate"] = run.AvgHeartRate,
            ["max_heart_rate"] = run.MaxHeartRate,
            ["min_heart_rate"] = run.MinHeartRate,
            ["avg_speed"] = Math.Round(run.AveragePaceKmh, 2),
            ["max_speed"] = run.MaxSpeedKmh
        };
        AddHeartRateSeries(payload, run);

        var resp = await SendRunWriteAsync(new HttpMethod("PATCH"), $"/rest/v1/runs?id=eq.{gid}", payload);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Update run failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    // Only touches the heart rate columns, for when Health Connect readings arrive after the run was saved
    public async Task<(bool Success, string? Error)> UpdateRunHeartRateAsync(RunWise.Models.RunSession run)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");

        if (!Guid.TryParse(run.Id, out var gid))
            return (false, "Invalid run id");

        var payload = new Dictionary<string, object?>
        {
            ["avg_heart_rate"] = run.AvgHeartRate,
            ["max_heart_rate"] = run.MaxHeartRate,
            ["min_heart_rate"] = run.MinHeartRate
        };
        AddHeartRateSeries(payload, run);

        var resp = await SendRunWriteAsync(new HttpMethod("PATCH"), $"/rest/v1/runs?id=eq.{gid}", payload);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Update run heart rate failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    // The heart rate graph's samples, when the run has them (never sent empty, so an edit made
    // without them doesn't wipe the saved ones)
    private static void AddHeartRateSeries(Dictionary<string, object?> payload, RunWise.Models.RunSession run)
    {
        if (run.HeartRateSeries is { Count: > 0 } series)
            payload["heart_rate_series"] = series.Select(p => new { s = p.S, bpm = p.Bpm }).ToList();
    }

    // Sends a write to the runs table. If heart_rate_series isn't in the database yet
    // (supabase/migrations/20261124_run_heart_rate_series.sql not run), sends it again without it.
    private async Task<HttpResponseMessage> SendRunWriteAsync(HttpMethod method, string url, Dictionary<string, object?> payload)
    {
        async Task<HttpResponseMessage> Send()
        {
            var req = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, options: ExactNames) };
            SetAuthHeader(req);
            req.Headers.Add("Accept", "application/json");
            return await _http.SendAsync(req);
        }

        var resp = await Send();
        if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest && payload.ContainsKey("heart_rate_series"))
        {
            var body = await resp.Content.ReadAsStringAsync();
            if (body.Contains("heart_rate_series"))
            {
                payload.Remove("heart_rate_series");
                resp.Dispose();
                resp = await Send();
            }
        }
        return resp;
    }

    // int2 columns can come back as numbers, strings or null
    private static int? ReadOptionalInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        return null;
    }

    // numeric columns can come back as numbers, strings or null
    private static double? ReadOptionalDouble(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    public async Task<(bool Success, string? Error)> DeleteRunAsync(Guid id)
    {
        if (string.IsNullOrEmpty(_auth.UserId))
            return (false, "User not signed in");

        var url = $"/rest/v1/runs?id=eq.{id}";
        var req = new HttpRequestMessage(HttpMethod.Delete, url);
        SetAuthHeader(req);
        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Delete run failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }
}
