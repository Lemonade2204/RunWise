using RunWise.Services;

namespace RunWise.Pages;

// First screen while the saved session is checked: opens the app directly when the user is still
// signed in, otherwise the login page. Looks like the splash screen so there's no visible jump.
public class StartupPage : ContentPage
{
    private bool _started;

    public StartupPage()
    {
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Color.FromArgb("#4A6CF7");
        Content = new ActivityIndicator
        {
            IsRunning = true,
            Color = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started) return;
        _started = true;

        var result = SupabaseAuthService.RestoreResult.NoSession;
        try
        {
            if (MauiProgram.Services.GetService(typeof(SupabaseAuthService)) is SupabaseAuthService auth)
                result = await auth.RestoreSessionAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Session restore failed: {ex.Message}");
        }

        MainThread.BeginInvokeOnMainThread(() =>
            Application.Current!.MainPage = result == SupabaseAuthService.RestoreResult.NoSession
                ? new NavigationPage(new LoginPage())
                : new AppShell());
    }
}
