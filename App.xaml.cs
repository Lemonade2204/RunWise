using Microsoft.Extensions.DependencyInjection;

namespace RunWise
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            // Opens straight into the app when a saved session is still valid, otherwise the login page
            var window = new Window(new Pages.StartupPage());
            CurrentWindow = window;

            // Offline / back online messages, and uploading runs saved without internet
            Services.OfflineSync.Start();

            // Closing the app (back button / swipe away) destroys its views, but a run in progress keeps
            // going in the background: disconnect the Run page first so the run can't touch dead views
            window.Destroying += (_, _) =>
            {
                if (CurrentWindow == window) CurrentWindow = null;
                Pages.RunPage.DetachLive();
            };

            // On open and every return to the app: attach heart rate the watch synced meanwhile
            window.Activated += (_, _) =>
            {
                Services.HeartRateAutoLink.OnAppVisible();
                // ...and runs a watch recorded meanwhile (they appear in History on their own)
                Services.WatchRunImporter.OnAppVisible();
                // ...and uploads runs saved while offline
                Services.OfflineSync.OnAppVisible();
            };
            return window;
        }

        // The window on screen now. With a run going the app process outlives its window, so after a
        // reopen the old, destroyed window can still be first in the list: Application.MainPage would
        // put the new page there and crash. Always switch pages through this instead.
        public static Window? CurrentWindow { get; private set; }

        public static void SetRootPage(Page page)
        {
            var window = CurrentWindow ?? Current?.Windows.LastOrDefault();
            if (window != null) window.Page = page;
            else if (Current != null) Current.MainPage = page;
        }

        protected override async void OnResume()
        {
            base.OnResume();
            try
            {
                if (MauiProgram.Services.GetService(typeof(Services.SupabaseAuthService)) is Services.SupabaseAuthService auth)
                    await auth.RefreshIfStaleAsync();
            }
            catch { }
        }
    }
}