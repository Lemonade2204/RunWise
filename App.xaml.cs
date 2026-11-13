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
            return new Window(new Pages.StartupPage());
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