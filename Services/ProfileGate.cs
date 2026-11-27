namespace RunWise.Services;

// Decides what opens after sign-in: the app, or first the profile setup (weight, height, date of
// birth, gender, food allergies) while those basics are missing, as they are right after sign-up.
public static class ProfileGate
{
    private static string Key(string userId) => $"profile_complete_{userId}";

    public static void MarkComplete(string userId)
    {
        try { Preferences.Default.Set(Key(userId), true); } catch { }
    }

    // True when the setup page should come first. Once the basics are saved this phone remembers it,
    // so later app starts don't wait for the server. Offline or on a server error, the app just opens.
    public static async Task<bool> NeedsSetupAsync()
    {
        if (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth
            || string.IsNullOrEmpty(auth.UserId))
            return false;
        try { if (Preferences.Default.Get(Key(auth.UserId), false)) return false; } catch { }

        try
        {
            var (ok, err, profile) = await auth.GetProfileAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (ok && profile != null)
            {
                if (!profile.HasBasics) return true;
                MarkComplete(auth.UserId);
                return false;
            }
            return err == "Profile not found";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Profile check failed: {ex.Message}");
            return false;
        }
    }

    // Opens the app after sign-in, through the setup page when it's needed
    public static async Task OpenAppAsync()
    {
        var setup = await NeedsSetupAsync();
        MainThread.BeginInvokeOnMainThread(() =>
            App.SetRootPage(setup ? new NavigationPage(new Pages.ProfileSetupPage(firstTime: true)) : new AppShell()));
    }
}
