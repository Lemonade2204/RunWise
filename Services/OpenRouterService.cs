using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RunWise;
using RunWise.Services;

// Sends AI prompts through the RunWise "ai-chat" Supabase Edge Function (supabase/functions/ai-chat).
// The Groq key lives only on the server, so nothing secret ships in the app. Needs a signed-in user.
public class OpenRouterService
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri(SupabaseConfig.Url + "/functions/v1/"),
        Timeout = TimeSpan.FromSeconds(30)
    };

    public async Task<string?> GetCoachingCueAsync(string prompt)
    {
        if (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth || auth.AccessToken == null)
            return null;

        try
        {
            var response = await SendAsync(prompt, auth.AccessToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && await auth.RefreshSessionAsync())
                response = await SendAsync(prompt, auth.AccessToken!);

            if (!response.IsSuccessStatusCode)
            {
                System.Diagnostics.Debug.WriteLine($"AI proxy failed: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AI proxy exception: {ex.Message}");
            return null;
        }
    }

    private static Task<HttpResponseMessage> SendAsync(string prompt, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "ai-chat") { Content = JsonContent.Create(new { prompt }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("apikey", SupabaseConfig.PublishableKey);
        return Http.SendAsync(request);
    }
}
