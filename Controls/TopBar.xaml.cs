using RunWise.Services;

namespace RunWise.Controls;

public partial class TopBar : Grid
{
    private Page? _page;

    public TopBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnMenuTapped(object? sender, TappedEventArgs e)
    {
        if (Shell.Current != null)
            Shell.Current.FlyoutIsPresented = true;
    }

    private async void OnBellTapped(object? sender, TappedEventArgs e)
    {
        try { await Shell.Current.GoToAsync("notifications"); } catch { }
    }

    // New live suggestions not yet seen today + unread sent notifications
    private async Task RefreshBadgeAsync()
    {
        try
        {
            var live = await SmartReminders.GetAsync();
            var count = SmartReminders.UnseenCount(live) + NotificationInbox.UnreadCount;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                Badge.IsVisible = count > 0;
                BadgeLabel.Text = count > 9 ? "9+" : count.ToString();
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Badge refresh failed: {ex.Message}");
        }
    }

    private void OnInboxChanged() => _ = RefreshBadgeAsync();

    private void OnLoaded(object? sender, EventArgs e)
    {
        NotificationInbox.Changed += OnInboxChanged;
        // The bar lives inside the page's ControlTemplate, so walk up to the owning page
        Element? parent = Parent;
        while (parent != null && parent is not Page)
            parent = parent.Parent;

        _page = parent as Page;
        if (_page == null)
            return;

        _page.Appearing += OnPageAppearing;
        ApplyStatusBarColor();
        _ = RefreshBadgeAsync();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        NotificationInbox.Changed -= OnInboxChanged;
        if (_page != null)
            _page.Appearing -= OnPageAppearing;
        _page = null;
    }

    private void OnPageAppearing(object? sender, EventArgs e)
    {
        ApplyStatusBarColor();
        _ = RefreshBadgeAsync();
    }

    // Tints the system status bar with the page background so it reads as one surface with the top bar
    private void ApplyStatusBarColor()
    {
#if ANDROID
        var color = _page?.BackgroundColor ?? Colors.White;
        if (color.Alpha < 1)
            color = Colors.White;

        var window = Platform.CurrentActivity?.Window;
        if (window == null)
            return;

        var platformColor = Microsoft.Maui.Platform.ColorExtensions.ToPlatform(color);
#pragma warning disable CA1422 // Ignored on Android 15+, where the decor view background shows through instead
        window.SetStatusBarColor(platformColor);
#pragma warning restore CA1422
        window.DecorView.SetBackgroundColor(platformColor);

        // Dark icons on light backgrounds, light icons on dark ones
        var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView);
        if (controller != null)
            controller.AppearanceLightStatusBars = color.GetLuminosity() > 0.5f;
#endif
    }
}
