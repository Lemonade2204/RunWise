using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using RunWise.Models;

namespace RunWise.Services
{
    // Food search for the recommendation and Log food pages. Searches FatSecret through the RunWise
    // "food-search" Supabase Edge Function (supabase/functions/food-search): the FatSecret credentials
    // live only on the server, so nothing secret ships in the app. Needs a signed-in user.
    // (The class keeps its old name so the pages that use it don't change.)
    public class CalorieApiService
    {
        // Shown wherever these results appear: FatSecret's free plan requires attribution
        public const string Attribution = "Powered by fatsecret";
        public const string AttributionUrl = "https://www.fatsecret.com";

        private readonly HttpClient _http;

        // A small set of Filipino search terms used to seed suggestions when no search term is provided.
        private static readonly string[] FilipinoDishes = new[]
        {
            "adobo", "sinigang", "Boiled egg", "kare-kare", "pancit", "lumpia", "sisig", "longganisa", "bangus",
            "pork blood", "menudo", "caldereta", "bulalo", "tinola", "banana", "Fried egg", "white Rice",
            "palabok", "ginataang gulay", "pork belly", "Tilapia",
            "giniling", "chicken inasal", "afritada",
            "eggplant", "Chicken Cooked in Coconut Milk", "tinapa"
        };

        // HttpClient comes from MauiProgram with BaseAddress = <Supabase>/functions/v1/
        public CalorieApiService(HttpClient http)
        {
            _http = http;
        }

        public async Task<List<FoodItem>> GetCandidatesAsync(int maxCalories, int number = 8, string searchTerm = "")
        {
            var results = new List<FoodItem>();

            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                results = await SearchApiAsync(searchTerm, Math.Clamp(number, 1, 30));
            }
            else
            {
                // A few Filipino terms, one after the other, to fill the suggestion list
                // (none the runner is allergic to or avoids)
                var termsToQuery = FilipinoDishes.Where(DietaryProfile.IsSafe).Take(6).ToList();
                var perTerm = Math.Max(3, number / Math.Max(1, termsToQuery.Count));

                foreach (var term in termsToQuery)
                {
                    try
                    {
                        results.AddRange(await SearchApiAsync(term, perTerm));
                    }
                    catch
                    {
                        // ignore individual term failures and continue
                    }
                }
            }

            // Deduplicate by title, leaving out foods that match the runner's allergies or foods to avoid
            var dedup = results
                .Where(f => !string.IsNullOrWhiteSpace(f.Title) && f.Calories > 0)
                .Where(f => DietaryProfile.IsSafe(f.Title))
                .GroupBy(f => f.Title.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (!dedup.Any()) return new List<FoodItem>();

            // Order by closeness to requested calories
            return dedup.OrderBy(f => Math.Abs(f.Calories - maxCalories)).Take(number).ToList();
        }

        private async Task<List<FoodItem>> SearchApiAsync(string query, int maxResults)
        {
            if (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth
                || string.IsNullOrEmpty(auth.AccessToken))
                return new List<FoodItem>();   // signed out: no food search

            try
            {
                var response = await SendAsync(query, maxResults, auth.AccessToken);
                // Access tokens last about an hour: refresh once and retry
                if (response.StatusCode == HttpStatusCode.Unauthorized && await auth.RefreshSessionAsync())
                {
                    response.Dispose();
                    response = await SendAsync(query, maxResults, auth.AccessToken!);
                }

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        System.Diagnostics.Debug.WriteLine($"Food search failed: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                        return new List<FoodItem>();
                    }

                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    if (!doc.RootElement.TryGetProperty("foods", out var foods) || foods.ValueKind != JsonValueKind.Array)
                        return new List<FoodItem>();

                    var list = new List<FoodItem>();
                    foreach (var f in foods.EnumerateArray())
                    {
                        var calories = Number(f, "calories");
                        var name = Text(f, "name");
                        if (calories is not double kcal || string.IsNullOrWhiteSpace(name)) continue;

                        var protein = Number(f, "protein");
                        var carbs = Number(f, "carbs");
                        var fat = Number(f, "fat");
                        var parts = new List<string>();
                        if (protein is double p) parts.Add($"Protein: {p:0.#}g");
                        if (carbs is double c) parts.Add($"Carbs: {c:0.#}g");
                        if (fat is double ft) parts.Add($"Fat: {ft:0.#}g");

                        list.Add(new FoodItem
                        {
                            Title = name!,
                            Calories = (int)Math.Round(kcal),
                            Description = Text(f, "brand") ?? string.Empty,
                            ImageUrl = string.Empty,
                            NutrientsSummary = string.Join(" • ", parts),
                            Measurement = Text(f, "serving") ?? string.Empty,
                            ServingAmount = Number(f, "amount"),
                            ServingUnit = Text(f, "unit") ?? string.Empty,
                            Protein = protein,
                            Carbs = carbs
                        });
                        if (list.Count >= maxResults) break;
                    }
                    return list;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Food search exception: {ex.Message}");
                return new List<FoodItem>();
            }
        }

        private Task<HttpResponseMessage> SendAsync(string query, int maxResults, string accessToken)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"food-search?q={Uri.EscapeDataString(query)}&max={maxResults}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Add("apikey", SupabaseConfig.PublishableKey);
            return _http.SendAsync(request);
        }

        private static string? Text(JsonElement el, string key) =>
            el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double? Number(JsonElement el, string key) =>
            el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    }
}
