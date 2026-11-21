using System.Collections.ObjectModel;
using System.Windows.Input;
using RunWise.Models;
using RunWise.Services;
using RunWise.ViewModels;

namespace RunWise.Pages;

public sealed record LiveCard(string Id, string Icon, string Title, string Body, string? Route, string ActionText, Color Accent, Color Soft)
{
    public bool HasAction => Route != null && ActionText.Length > 0;
}

public sealed record HistoryCard(string Icon, string Title, string Body, string? Route, string TimeText, bool IsNew);

// Opened from the bell in the top bar: live suggestions plus the history of sent notifications
public partial class NotificationsPage : ContentPage
{
    private bool _isLoading;

    public NotificationsPage()
    {
        OpenCommand = new Command<string?>(async route => await OpenAsync(route));
        DismissCommand = new Command<LiveCard>(Dismiss);
        InitializeComponent();
        BindingContext = this;
    }

    public ObservableCollection<LiveCard> Live { get; } = new();
    public ObservableCollection<HistoryCard> History { get; } = new();

    public ICommand OpenCommand { get; }
    public ICommand DismissCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowNoLive)); }
    }

    public bool ShowNoLive => !IsLoading && Live.Count == 0;
    public bool HasHistory => History.Count > 0;
    public bool ShowNoHistory => History.Count == 0;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync(refresh: true);
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await LoadAsync(refresh: true);
        Refresher.IsRefreshing = false;
    }

    private async Task LoadAsync(bool refresh)
    {
        // History first: it's instant, the live suggestions may wait on the server
        LoadHistory();
        NotificationInbox.MarkAllRead();

        IsLoading = Live.Count == 0;
        try
        {
            var items = await SmartReminders.GetAsync(refresh);
            Live.Clear();
            foreach (var i in items)
                Live.Add(new LiveCard(i.Id, i.Icon, i.Title, i.Body, i.Route, i.ActionText, i.Accent, i.Soft));
            SmartReminders.MarkSeen(items);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void LoadHistory()
    {
        History.Clear();
        foreach (var i in NotificationInbox.GetAll())
            History.Add(new HistoryCard(i.Icon, i.Title, i.Body, i.Route, TimeAgo(i.TimeUtc), !i.Read));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(ShowNoHistory));
    }

    private void Dismiss(LiveCard card)
    {
        SmartReminders.Dismiss(card.Id);
        Live.Remove(card);
        OnPropertyChanged(nameof(ShowNoLive));
    }

    private async Task OpenAsync(string? route)
    {
        if (string.IsNullOrEmpty(route)) return;
        try
        {
            // "Refuel after your run": the same food screen as Run details → Recommend food,
            // on the run's day and for the meal after it, opened on the Recommended tab
            if (route.StartsWith("runfood", StringComparison.OrdinalIgnoreCase))
            {
                await OpenRunFoodAsync(route);
                return;
            }

            // Tab pages replace the stack; detail pages (run details) go on top of this one
            await Shell.Current.GoToAsync(route);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Notification link failed: {ex.Message}");
        }
    }

    private async Task OpenRunFoodAsync(string route)
    {
        var query = route.Contains('?') ? route[(route.IndexOf('?') + 1)..] : "";
        var runId = query.Split('&')
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2 && p[0] == "runId")
            .Select(p => Uri.UnescapeDataString(p[1]))
            .FirstOrDefault();

        RunSession? run = null;
        if (!string.IsNullOrEmpty(runId))
        {
            var tracker = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            run = await tracker.GetRunByIdAsync(runId);
        }

        // Without the run (deleted meanwhile) fall back to today and the next meal
        var day = run?.LocalStartTime.Date ?? DateTime.Today;
        var meal = run != null ? LogFoodPage.MealFor(run.LocalStartTime + run.Duration) : LogFoodPage.MealForNow();
        await Navigation.PushModalAsync(new LogFoodPage(day, meal, tab: LogFoodTab.Recommended));
    }

    private async void OnClearTapped(object? sender, TappedEventArgs e)
    {
        if (!await RunWise.Controls.AppSheet.ConfirmAsync(this, "Clear notifications?",
                "All earlier notifications are removed from this list. Your runs, reminders and settings aren't affected.",
                "Clear all", "Keep them", danger: true,
                // bell with a cross
                icon: "M6 16 V11 A6 6 0 0 1 18 11 V16 L19.5 18 H4.5 Z M10 21 H14 M9.5 8.5 L14.5 13.5 M14.5 8.5 L9.5 13.5"))
            return;
        NotificationInbox.Clear();
        LoadHistory();
    }

    private async void OnBackTapped(object? sender, TappedEventArgs e)
    {
        try { await Shell.Current.GoToAsync(".."); } catch { }
    }

    private static string TimeAgo(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var ago = DateTime.Now - local;
        if (ago.TotalMinutes < 1) return "Just now";
        if (ago.TotalHours < 1) return $"{(int)ago.TotalMinutes} min ago";
        if (local.Date == DateTime.Today) return $"Today, {local:h:mm tt}";
        if (local.Date == DateTime.Today.AddDays(-1)) return $"Yesterday, {local:h:mm tt}";
        return local.ToString(ago.TotalDays < 7 ? "dddd, h:mm tt" : "MMM d, h:mm tt");
    }
}
