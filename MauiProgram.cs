using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using PdfSharpCore.Fonts;
using RunWise.Services;

namespace RunWise
{
    public static class MauiProgram
    {
        public static IServiceProvider Services { get; private set; } = default!;

        public static MauiApp CreateMauiApp()
        {
            CrashLog.Install();
            GlobalFontSettings.FontResolver = new DummyFontResolver();
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if DEBUG
            builder.Logging.AddDebug();
#endif

            // Supabase configuration
            var supabaseUrl = SupabaseConfig.Url;
            var supabaseAnonKey = SupabaseConfig.PublishableKey;

            // Register Supabase services
            builder.Services.AddSingleton(sp => new SupabaseAuthService(supabaseUrl, supabaseAnonKey));
            builder.Services.AddSingleton(sp => new SupabaseDatabaseService(supabaseUrl, supabaseAnonKey, sp.GetRequiredService<SupabaseAuthService>()));
            // Meal planner store
            builder.Services.AddSingleton<RunWise.Services.MealStore>();

            // Food search (FatSecret) through the RunWise "food-search" Supabase Edge Function
            builder.Services.AddHttpClient<CalorieApiService>(client =>
            {
                client.BaseAddress = new Uri(SupabaseConfig.Url + "/functions/v1/");
                client.Timeout = TimeSpan.FromSeconds(20);
            });

            // MuscleWiki API removed - use local routines instead

            // OpenRouterService and RunTracker
            builder.Services.AddSingleton<OpenRouterService>();
            builder.Services.AddSingleton<RunTrackerService>();

            // Injury risk assessment (on-device only)
            builder.Services.AddSingleton<InjuryRiskService>();

            // Register ViewModels
            builder.Services.AddTransient<RunWise.ViewModels.ExercisesViewModel>();

            // Enable IHttpClientFactory for any other consumers
            builder.Services.AddHttpClient();

            var app = builder.Build();
            Services = app.Services;

            // Daily background re-check so the risk updates after rest days
            InjuryRiskPlatform.ScheduleDailyCheck();
            // Run / meal reminders and the weekly summary
            NotificationService.Schedule();
            return app;
        }
    }
}
