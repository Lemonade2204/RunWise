using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.ViewModels;

// One finished challenge in Challenge history
public sealed class ChallengeHistoryItem
{
    public Guid Id { get; init; }
    public string DatesText { get; init; } = "";       // "20–27 Nov 2026"
    public string DetailText { get; init; } = "";      // "7-day challenge · 3 runners · ended early"
    public string MyKmText { get; init; } = "";        // "5.2 km"
    public string MarginText { get; init; } = "";      // "+1.4 km ahead" / "0.8 km behind" / "level"
    public string ResultText { get; init; } = "";      // "Won" / "Tie" / "Lost" / "2nd/4"
    public int Result { get; init; }                   // 1 won, -1 lost, 0 tie
    public double MyKm { get; init; }
    public bool Won => Result > 0;
    public bool Lost => Result < 0;
    public bool Tie => Result == 0;
}

// Loads finished challenges with their final scores (used by the Run Together entry card and
// the Challenge history page). Null when it couldn't load (offline / not signed in).
public static class ChallengeHistory
{
    public static async Task<List<ChallengeHistoryItem>?> LoadAsync(SupabaseDatabaseService db)
    {
        try
        {
            var (ok, _, challenges) = await db.GetFinishedChallengesAsync(50);
            if (!ok || challenges == null) return LoadCached();
            var items = await Task.WhenAll(challenges.Select(c => ToItemAsync(db, c)));
            var list = items.Where(i => i != null).Select(i => i!).ToList();
            SaveCached(list);
            return list;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Challenge history failed: {ex.Message}");
            return LoadCached();
        }
    }

    // The last history that loaded, kept on this phone per user so it still shows offline
    private static string? CacheKey()
    {
        var user = IPlatformApplication.Current?.Services.GetService<SupabaseAuthService>()?.UserId;
        return string.IsNullOrEmpty(user) ? null : $"challenge_history_{user}";
    }

    private static void SaveCached(List<ChallengeHistoryItem> list)
    {
        try
        {
            if (CacheKey() is { } key)
                Preferences.Default.Set(key, System.Text.Json.JsonSerializer.Serialize(list));
        }
        catch { }
    }

    private static List<ChallengeHistoryItem>? LoadCached()
    {
        try
        {
            if (CacheKey() is not { } key) return null;
            var json = Preferences.Default.Get(key, "");
            return json.Length == 0 ? null : System.Text.Json.JsonSerializer.Deserialize<List<ChallengeHistoryItem>>(json);
        }
        catch { return null; }
    }

    private static async Task<ChallengeHistoryItem?> ToItemAsync(SupabaseDatabaseService db, Challenge c)
    {
        var (ok, _, standings) = await db.GetChallengeStandingsAsync(c.Id);
        if (!ok || standings == null || standings.Count == 0) return null;
        var me = standings.FirstOrDefault(s => s.IsMe) ?? new ChallengeStanding { IsMe = true };
        var result = ChallengeScore.Result(standings);
        var ranked = ChallengeScore.Rank(standings);
        var place = ranked.FirstOrDefault(p => p.Runner.IsMe)?.Place ?? standings.Count;
        var group = standings.Count > 2;

        // how the result was decided: lead over the runner-up, or the gap to the winner
        var best = ranked.First().Runner.DistanceKm;
        var nextBest = ranked.Where(p => !p.Runner.IsMe).Select(p => p.Runner.DistanceKm).DefaultIfEmpty(0).Max();
        var margin = result > 0 ? $"+{ChallengeScore.Km(me.DistanceKm - nextBest)} km ahead"
            : result == 0 ? "Level at the top"
            : $"{ChallengeScore.Km(best - me.DistanceKm)} km behind";

        var details = new List<string> { $"{c.DurationDays}-day challenge" };
        if (group) details.Add($"{standings.Count} runners");
        if (c.EndedEarly) details.Add("ended early");

        return new ChallengeHistoryItem
        {
            Id = c.Id,
            DatesText = c.StartsAt is { } s && c.EndsAt is { } e ? ChallengeScore.DateRange(s.LocalDateTime, e.LocalDateTime) : "",
            DetailText = string.Join(" · ", details),
            MyKmText = $"{ChallengeScore.Km(me.DistanceKm)} km",
            MarginText = margin,
            // groups show your place when you didn't win: "2nd/4"
            ResultText = result > 0 ? "Won" : result == 0 ? "Tie" : group ? $"{ChallengeScore.Ordinal(place)}/{standings.Count}" : "Lost",
            Result = result,
            MyKm = me.DistanceKm
        };
    }
}

// The Challenge history page: your record and every finished challenge (tap one for its summary)
public partial class ChallengeHistoryViewModel : ObservableObject
{
    private readonly SupabaseDatabaseService? _db = IPlatformApplication.Current?.Services.GetService<SupabaseDatabaseService>();

    public ObservableCollection<ChallengeHistoryItem> Items { get; } = new();

    [ObservableProperty] bool isLoading;
    [ObservableProperty] bool isRefreshing;
    [ObservableProperty] bool hasItems;
    [ObservableProperty] bool isEmpty;
    [ObservableProperty] bool hasError;

    [ObservableProperty] string wins = "0";
    [ObservableProperty] string losses = "0";
    [ObservableProperty] string ties = "0";
    [ObservableProperty] string totalKm = "0";

    [RelayCommand]
    async Task Load()
    {
        if (_db == null) { HasError = true; return; }
        IsLoading = Items.Count == 0;
        HasError = false;
        try
        {
            var list = await ChallengeHistory.LoadAsync(_db);
            if (list == null) { HasError = Items.Count == 0; return; }

            Items.Clear();
            foreach (var item in list) Items.Add(item);
            HasItems = Items.Count > 0;
            IsEmpty = Items.Count == 0;
            Wins = list.Count(i => i.Won).ToString();
            Losses = list.Count(i => i.Lost).ToString();
            Ties = list.Count(i => i.Tie).ToString();
            TotalKm = ChallengeScore.Km(list.Sum(i => i.MyKm));
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    async Task Refresh()
    {
        try { await Load(); }
        finally { IsRefreshing = false; }
    }

    [RelayCommand]
    async Task Open(ChallengeHistoryItem item)
    {
        if (item == null) return;
        await Shell.Current.GoToAsync($"challengesummary?id={item.Id}");
    }

    [RelayCommand]
    async Task Back() => await Shell.Current.GoToAsync("..");
}
