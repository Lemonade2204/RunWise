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

        // The app crashed last time: show what happened, so it can be copied and fixed
        if (CrashLog.TakeLast() is string crash)
        {
            try
            {
                var copy = await DisplayAlertAsync("RunWise closed unexpectedly",
                    "Something went wrong the last time the app was open. Copy the error details to send them to the developer?",
                    "Copy details", "Not now");
                if (copy) await Clipboard.Default.SetTextAsync(crash);
            }
            catch { }
        }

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

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (result == SupabaseAuthService.RestoreResult.NoSession)
            {
                App.SetRootPage(new NavigationPage(new LoginPage()));
                return;
            }

            // Signed up but closed the app before the profile setup: ask again (not mid-run)
            if (!ViewModels.RunViewModel.HasActiveRun && await ProfileGate.NeedsSetupAsync())
            {
                App.SetRootPage(new NavigationPage(new ProfileSetupPage(firstTime: true)));
                return;
            }

            var shell = new AppShell();
            App.SetRootPage(shell);

            // Reopened during a run (it kept recording in the background): go straight back to it
            if (ViewModels.RunViewModel.HasActiveRun)
            {
                try { await shell.GoToAsync("//run"); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Back to run failed: {ex.Message}"); }
            }
        });
    }
}
