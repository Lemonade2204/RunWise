using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using RunWise.Models;

namespace RunWise.Services;

public class SupabaseAuthService
{
    private readonly HttpClient _http;
    private readonly string _apiKey;

    public string? AccessToken { get; private set; }
    public string? RefreshToken { get; private set; }
    public string? UserId { get; private set; }

    public SupabaseAuthService(string supabaseUrl, string anonKey)
    {
        _apiKey = anonKey ?? throw new ArgumentNullException(nameof(anonKey));
        _http = new HttpClient { BaseAddress = new Uri(supabaseUrl ?? throw new ArgumentNullException(nameof(supabaseUrl))) };

        _http.DefaultRequestHeaders.Add("apikey", _apiKey);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
    }


    public string? MetadataUsername { get; private set; }

    public async Task<(bool Success, string? Error, string? AccessToken)> SignUpAsync(string email, string password, string? username = null)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return (false, "Email and password are required", null);

        AccessToken = null;
        RefreshToken = null;
        var payload = new { email, password, data = new { username } };
        var resp = await _http.PostAsJsonAsync("/auth/v1/signup", payload);
        var content = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
        {
            try
            {
                var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("msg", out var msg))
                    return (false, msg.GetString(), null);
                if (doc.RootElement.TryGetProperty("error_description", out var ed))
                    return (false, ed.GetString(), null);
            }
            catch { }
            return (false, $"Sign up failed: {resp.StatusCode}", null);
        }

        try
        {
            var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("access_token", out var tok))
                AccessToken = tok.GetString();

            if (doc.RootElement.TryGetProperty("refresh_token", out var rtok))
                RefreshToken = rtok.GetString();

            if (doc.RootElement.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
            {
                if (user.TryGetProperty("id", out var id))
                    UserId = id.GetString();
            }

            Console.WriteLine($"SignUp: userId={UserId} accessSet={AccessToken != null} refreshSet={RefreshToken != null}");

            return (true, null, AccessToken);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to parse sign up response: {ex.Message}", null);
        }
    }

    public async Task<(bool Success, string? Error, string? AccessToken)> SignInAsync(string email, string password)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return (false, "Email and password are required", null);

        // Supabase token endpoint: /auth/v1/token?grant_type=password
        var resp = await _http.PostAsJsonAsync("/auth/v1/token?grant_type=password", new { email, password });
        var content = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
        {
            try
            {
                var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("error_description", out var ed))
                    return (false, ed.GetString(), null);
                if (doc.RootElement.TryGetProperty("msg", out var msg))
                    return (false, msg.GetString(), null);
            }
            catch { }
            return (false, $"Sign in failed: {resp.StatusCode}", null);
        }

        try
        {
            var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("access_token", out var tok))
                AccessToken = tok.GetString();

            if (doc.RootElement.TryGetProperty("refresh_token", out var rtok))
                RefreshToken = rtok.GetString();

            if (doc.RootElement.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
            {
                if (user.TryGetProperty("id", out var id))
                    UserId = id.GetString();
                MetadataUsername =
                    user.TryGetProperty("user_metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                    meta.TryGetProperty("username", out var un) && un.ValueKind == JsonValueKind.String
                        ? un.GetString() : null;
            }

            Console.WriteLine($"SignIn:userId={UserId} accessSet={AccessToken != null} refreshSet={RefreshToken != null}");
            SaveSession();

            return (true, null, AccessToken);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to parse sign in response: {ex.Message}", null);
        }
    }

    // Access tokens expire after about an hour. Swaps the refresh token for a new pair;
    // Sends the request as the signed-in user. The apikey header is already on every request
    // (DefaultRequestHeaders): adding it again sends it twice, and Supabase answers
    // "Project not specified".
    private void ApplyUserAuth(HttpRequestMessage req)
    {
        if (!string.IsNullOrEmpty(AccessToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
    }

    // false when there's no session or Supabase refused (then the user has to sign in again).
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    public async Task<bool> RefreshSessionAsync()
    {
        var refreshToken = RefreshToken;
        if (string.IsNullOrEmpty(refreshToken)) return false;

        await _refreshGate.WaitAsync();
        try
        {
            // Another call refreshed while this one waited
            if (RefreshToken != refreshToken) return AccessToken != null;

            var resp = await _http.PostAsJsonAsync("/auth/v1/token?grant_type=refresh_token", new { refresh_token = refreshToken });
            if (!resp.IsSuccessStatusCode) return false;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("access_token", out var tok) || tok.GetString() is not string access) return false;
            AccessToken = access;
            if (doc.RootElement.TryGetProperty("refresh_token", out var rtok)) RefreshToken = rtok.GetString();
            SaveSession();   // the old refresh token is used up now
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Session refresh failed: {ex.Message}");
            return false;
        }
        finally { _refreshGate.Release(); }
    }

    public Task SignOutAsync()
    {
        AccessToken = null;
        RefreshToken = null;
        UserId = null;
        ClearSavedSession();
        return Task.CompletedTask;
    }

    // ---------- Stay signed in ----------
    // The session is kept in the phone's secure storage (Android Keystore), so the app opens straight
    // into the account until the user logs out or Supabase rejects the refresh token.

    private const string SavedAccessKey = "rw_session_access";
    private const string SavedRefreshKey = "rw_session_refresh";
    private const string SavedUserKey = "rw_session_user";

    public enum RestoreResult { NoSession, Restored, Offline }

    private DateTime _tokenAtUtc = DateTime.MinValue;

    // Coming back to the app after a while: renew the access token before it's used (they last ~1 hour)
    public async Task RefreshIfStaleAsync()
    {
        if (string.IsNullOrEmpty(RefreshToken) || DateTime.UtcNow - _tokenAtUtc < TimeSpan.FromMinutes(45)) return;
        await RefreshSessionAsync();
    }

    private void SaveSession()
    {
        _tokenAtUtc = DateTime.UtcNow;
        if (string.IsNullOrEmpty(RefreshToken) || string.IsNullOrEmpty(UserId)) return;
        var (access, refresh, user) = (AccessToken ?? "", RefreshToken, UserId);
        _ = Task.Run(async () =>
        {
            try
            {
                await SecureStorage.Default.SetAsync(SavedAccessKey, access);
                await SecureStorage.Default.SetAsync(SavedRefreshKey, refresh);
                await SecureStorage.Default.SetAsync(SavedUserKey, user);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Session not saved: {ex.Message}"); }
        });
    }

    private static void ClearSavedSession()
    {
        try
        {
            SecureStorage.Default.Remove(SavedAccessKey);
            SecureStorage.Default.Remove(SavedRefreshKey);
            SecureStorage.Default.Remove(SavedUserKey);
        }
        catch { }
    }

    // At start-up: brings back the saved session and gets a fresh access token. Offline keeps the saved
    // session (the app works on its local data and refreshes later); a rejected token means log in again.
    public async Task<RestoreResult> RestoreSessionAsync()
    {
        string? refresh, user, access;
        try
        {
            refresh = await SecureStorage.Default.GetAsync(SavedRefreshKey);
            user = await SecureStorage.Default.GetAsync(SavedUserKey);
            access = await SecureStorage.Default.GetAsync(SavedAccessKey);
        }
        catch
        {
            // Secure storage can't be read (e.g. restored backup on a new phone): start clean
            ClearSavedSession();
            return RestoreResult.NoSession;
        }
        if (string.IsNullOrEmpty(refresh) || string.IsNullOrEmpty(user)) return RestoreResult.NoSession;

        RefreshToken = refresh;
        UserId = user;
        AccessToken = string.IsNullOrEmpty(access) ? null : access;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var resp = await _http.PostAsJsonAsync("/auth/v1/token?grant_type=refresh_token", new { refresh_token = refresh }, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                // A server error is not the user's fault: keep the session and try again next time
                if ((int)resp.StatusCode >= 500) return RestoreResult.Offline;
                await SignOutAsync();   // revoked / expired / already used
                return RestoreResult.NoSession;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("access_token", out var tok)) AccessToken = tok.GetString();
            if (root.TryGetProperty("refresh_token", out var rtok)) RefreshToken = rtok.GetString();
            if (root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("id", out var id)) UserId = id.GetString();
                MetadataUsername =
                    u.TryGetProperty("user_metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                    meta.TryGetProperty("username", out var un) && un.ValueKind == JsonValueKind.String
                        ? un.GetString() : null;
            }
            SaveSession();
            return RestoreResult.Restored;
        }
        catch (Exception ex)
        {
            // No internet or timeout: open the app anyway on the saved session
            System.Diagnostics.Debug.WriteLine($"Session refresh at start-up failed: {ex.Message}");
            return RestoreResult.Offline;
        }
    }

    public async Task<(bool Success, string? Error)> SendPasswordResetAsync(string email, string? redirectTo = null)
    {
        if (string.IsNullOrWhiteSpace(email))
            return (false, "Email is required");

        object payload = string.IsNullOrEmpty(redirectTo)
            ? new { email }
            : new { email, redirect_to = redirectTo };

        var resp = await _http.PostAsJsonAsync("/auth/v1/recover", payload);
        var content = await resp.Content.ReadAsStringAsync();

        if (resp.IsSuccessStatusCode)
            return (true, null);

        try
        {
            var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("msg", out var msg))
                return (false, msg.GetString());
            if (doc.RootElement.TryGetProperty("error_description", out var ed))
                return (false, ed.GetString());
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString());
        }
        catch { }

        return (false, $"Password reset request failed: {resp.StatusCode}: {content}");
    }

    public async Task<(bool Success, string? Error)> CreateProfileAsync(string email, string? username = null, string? gender = null)
    {
        if (string.IsNullOrEmpty(UserId))
            return (false, "UserId is not available");

        // include gender if provided to create the profile row with gender column
        if (!string.IsNullOrWhiteSpace(gender))
        {
            var payloadWithGender = new { id = UserId, email, username, gender };
            var req2 = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/profiles")
            {
                Content = JsonContent.Create(payloadWithGender)
            };

            ApplyUserAuth(req2);

            req2.Headers.Add("Accept", "application/json");

            var resp2 = await _http.SendAsync(req2);
            if (!resp2.IsSuccessStatusCode)
            {
                var content2 = await resp2.Content.ReadAsStringAsync();
                return (false, $"Create profile failed: {resp2.StatusCode}: {content2}");
            }

            return (true, null);
        }

        var payload = new { id = UserId, email, username };

        var req = new HttpRequestMessage(HttpMethod.Post, "/rest/v1/profiles")
        {
            Content = JsonContent.Create(payload)
        };

        // Use the user's access token for auth so RLS policies based on auth.uid() work
        ApplyUserAuth(req);

        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var content = await resp.Content.ReadAsStringAsync();
            return (false, $"Create profile failed: {resp.StatusCode}: {content}");
        }

        return (true, null);
    }

    // Checks the code from the sign-up email. On success the user is signed in
    // (AccessToken/RefreshToken/UserId are set), exactly like after SignInAsync.
    public Task<(bool Success, string? Error)> VerifyEmailCodeAsync(string email, string code) =>
        VerifyOtpAsync("email", email, code);

    // Checks the code from the "Reset password" email. On success the user is signed in, so
    // UpdatePasswordAsync can set the new password straight after.
    public Task<(bool Success, string? Error)> VerifyRecoveryCodeAsync(string email, string code) =>
        VerifyOtpAsync("recovery", email, code);

    // Sets a new password for the signed-in user (after VerifyRecoveryCodeAsync)
    public async Task<(bool Success, string? Error)> UpdatePasswordAsync(string newPassword)
    {
        if (string.IsNullOrEmpty(AccessToken)) return (false, "Your reset session has ended. Request a new code.");

        async Task<HttpResponseMessage> Send()
        {
            var req = new HttpRequestMessage(HttpMethod.Put, "/auth/v1/user") { Content = JsonContent.Create(new { password = newPassword }) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
            return await _http.SendAsync(req);
        }

        var resp = await Send();
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized && await RefreshSessionAsync())
            resp = await Send();
        if (resp.IsSuccessStatusCode) return (true, null);

        var content = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            var msg = root.TryGetProperty("msg", out var m) ? m.GetString()
                    : root.TryGetProperty("error_description", out var ed) ? ed.GetString()
                    : root.TryGetProperty("message", out var me) ? me.GetString() : null;
            if (msg != null && msg.Contains("different from the old", StringComparison.OrdinalIgnoreCase))
                return (false, "Choose a password that's different from your old one.");
            if (msg != null) return (false, msg);
        }
        catch { }
        return (false, $"Couldn't change the password ({(int)resp.StatusCode}).");
    }

    private async Task<(bool Success, string? Error)> VerifyOtpAsync(string type, string email, string code)
    {
        var resp = await _http.PostAsJsonAsync("/auth/v1/verify", new { type, email = email.Trim(), token = code.Trim() });
        var content = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            if (!resp.IsSuccessStatusCode)
            {
                var msg = root.TryGetProperty("msg", out var m) ? m.GetString()
                        : root.TryGetProperty("error_description", out var ed) ? ed.GetString() : null;
                // Supabase says "Token has expired or is invalid" for both wrong and old codes
                return (false, msg != null && msg.Contains("expired or is invalid", StringComparison.OrdinalIgnoreCase)
                    ? "That code is wrong or has expired. Check the latest email or send a new code."
                    : msg ?? $"Verification failed: {resp.StatusCode}");
            }

            if (root.TryGetProperty("access_token", out var tok)) AccessToken = tok.GetString();
            if (root.TryGetProperty("refresh_token", out var rtok)) RefreshToken = rtok.GetString();
            if (root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
            {
                if (user.TryGetProperty("id", out var id)) UserId = id.GetString();
                MetadataUsername =
                    user.TryGetProperty("user_metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                    meta.TryGetProperty("username", out var un) && un.ValueKind == JsonValueKind.String
                        ? un.GetString() : null;
            }
            if (AccessToken == null) return (false, "Verification failed: no session returned");
            SaveSession();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to read verification response: {ex.Message}");
        }
    }

    // Sends the sign-up confirmation email again
    public async Task<(bool Success, string? Error)> ResendConfirmationAsync(string email)
    {
        var resp = await _http.PostAsJsonAsync("/auth/v1/resend", new { type = "signup", email });
        if (resp.IsSuccessStatusCode) return (true, null);
        var content = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("msg", out var msg)) return (false, msg.GetString());
            if (doc.RootElement.TryGetProperty("error_description", out var ed)) return (false, ed.GetString());
        }
        catch { }
        return (false, $"Resend failed: {resp.StatusCode}");
    }

    // True when Supabase rejected a sign-in because the email hasn't been confirmed yet
    public static bool IsEmailNotConfirmedError(string? error) =>
        error != null && error.Contains("not confirmed", StringComparison.OrdinalIgnoreCase);

    // Creates the profile row if it doesn't exist yet (first login after confirming the email)
    public async Task EnsureProfileAsync(string email)
    {
        var (ok, err, _) = await GetProfileAsync();
        if (ok || err != "Profile not found") return;
        var username = string.IsNullOrWhiteSpace(MetadataUsername) ? null : MetadataUsername;
        await CreateProfileAsync(email, username);
    }

    public async Task<(bool Success, string? Error, Profile? Profile)> GetProfileAsync()
    {
        if (string.IsNullOrEmpty(UserId))
            return (false, "UserId is not available", null);

        var url = $"/rest/v1/profiles?select=*&id=eq.{UserId}";
        var req = new HttpRequestMessage(HttpMethod.Get, url);

        // Use the user's access token for auth if available
        ApplyUserAuth(req);

        req.Headers.Add("Accept", "application/json");

        var resp = await _http.SendAsync(req);
        var content = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
            return (false, $"Get profile failed: {resp.StatusCode}: {content}", null);

        try
        {
            using var doc = JsonDocument.Parse(content);
            // PATCH PLACEHOLDER: context retained for future automated inserts
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return (false, "Profile not found", null);

            var el = doc.RootElement[0];
            var profile = new Profile();
            if (el.TryGetProperty("id", out var idEl))
                profile.Id = idEl.GetString();
            if (el.TryGetProperty("email", out var emailEl))
                profile.Email = emailEl.GetString();
            if (el.TryGetProperty("username", out var userEl))
                profile.Username = userEl.GetString();
            if (el.TryGetProperty("weight_kg", out var wEl))
            {
                if (wEl.ValueKind == JsonValueKind.Number && wEl.TryGetDouble(out var dv))
                    profile.WeightKg = dv;
                else if (wEl.ValueKind == JsonValueKind.String && double.TryParse(wEl.GetString(), out var dv2))
                    profile.WeightKg = dv2;
            }
            if (el.TryGetProperty("height_cm", out var hEl))
            {
                if (hEl.ValueKind == JsonValueKind.Number && hEl.TryGetDouble(out var dv))
                    profile.HeightCm = dv;
                else if (hEl.ValueKind == JsonValueKind.String && double.TryParse(hEl.GetString(), out var dv2))
                    profile.HeightCm = dv2;
            }
           

            // optional extras: date of birth (DB may use dateofbirth or date_of_birth) and gender
            if (el.TryGetProperty("dateofbirth", out var dobEl) || el.TryGetProperty("dateofbirth", out dobEl))
            {
                if (dobEl.ValueKind == JsonValueKind.String && DateTime.TryParse(dobEl.GetString(), out var dt))
                    profile.DateOfBirth = dt;
                else if (dobEl.ValueKind == JsonValueKind.Number && dobEl.TryGetInt64(out var unix))
                    profile.DateOfBirth = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            }
            if (el.TryGetProperty("gender", out var gEl))
            {
                if (gEl.ValueKind == JsonValueKind.String)
                    profile.Gender = gEl.GetString();
            }

            // Food allergies (columns added by supabase/migrations/20261123_profile_dietary.sql)
            if (el.TryGetProperty("allergies", out var aEl) && aEl.ValueKind == JsonValueKind.Array)
                profile.Allergies = aEl.EnumerateArray()
                    .Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToList();
            if (el.TryGetProperty("foods_to_avoid", out var fEl) && fEl.ValueKind == JsonValueKind.String)
                profile.FoodsToAvoid = fEl.GetString();
            // the account's choices win over what this phone remembered
            if (profile.Allergies != null && !string.IsNullOrEmpty(UserId))
                DietaryProfile.Save(UserId, profile.Allergies, profile.FoodsToAvoid);

            return (true, null, profile);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to parse profile: {ex.Message}", null);
        }
    }

    public async Task<(bool Success, string? Error)> UpdateProfileAsync(Profile profile)
    {
        if (string.IsNullOrEmpty(UserId))
            return (false, "UserId is not available");

        // Build an update payload that matches your current profiles table schema.
        // Current columns: username, weight_kg, height_cm, dateofbirth, gender
        var payload = new Dictionary<string, object?>();
        payload["username"] = profile.Username;
        if (profile.WeightKg.HasValue) payload["weight_kg"] = profile.WeightKg.Value;
        if (profile.HeightCm.HasValue) payload["height_cm"] = profile.HeightCm.Value;
        if (profile.DateOfBirth.HasValue) payload["dateofbirth"] = profile.DateOfBirth.Value;
        if (!string.IsNullOrWhiteSpace(profile.Gender)) payload["gender"] = profile.Gender;
        if (profile.Allergies != null)
        {
            payload["allergies"] = profile.Allergies;
            payload["foods_to_avoid"] = string.IsNullOrWhiteSpace(profile.FoodsToAvoid) ? null : profile.FoodsToAvoid.Trim();
            // filtering works on this phone straight away, even before the server has them
            DietaryProfile.Save(UserId, profile.Allergies, profile.FoodsToAvoid);
        }

        // Saving needs the user's own session (row level security). Get a fresh one if it's missing.
        if (string.IsNullOrEmpty(AccessToken) && !await RefreshSessionAsync())
            return (false, "Your session has expired. Please sign in again to save your profile.");

        async Task<HttpResponseMessage> Send()
        {
            var req = new HttpRequestMessage(new HttpMethod("PATCH"), $"/rest/v1/profiles?id=eq.{UserId}")
            {
                Content = JsonContent.Create(payload)
            };
            ApplyUserAuth(req);
            req.Headers.Add("Accept", "application/json");
            return await _http.SendAsync(req);
        }

        var resp = await Send();
        // the access token ran out (they last about an hour): refresh it and try once more
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized && await RefreshSessionAsync())
            resp = await Send();

        // The allergy columns aren't in the database yet (migration not run): save the rest, the
        // allergies stay on this phone meanwhile
        if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest && payload.ContainsKey("allergies"))
        {
            var body = await resp.Content.ReadAsStringAsync();
            if (body.Contains("allergies") || body.Contains("foods_to_avoid"))
            {
                payload.Remove("allergies");
                payload.Remove("foods_to_avoid");
                resp = await Send();
            }
        }

        if (resp.IsSuccessStatusCode) return (true, null);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            return (false, "Your session has expired. Please sign in again to save your profile.");

        var content = await resp.Content.ReadAsStringAsync();
        return (false, $"Update profile failed: {resp.StatusCode}: {content}");
    }
}
