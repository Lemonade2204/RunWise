using RunWise.Pages;
using RunWise.Services;
using Microsoft.Maui.Controls;

namespace RunWise
{
    public partial class AppShell : Shell
    {
        private static readonly Color DrawerActiveColor = Color.FromArgb("#4A6CF7");
        private static readonly Color DrawerActiveBackground = Color.FromArgb("#EEF1FE");
        private static readonly Color DrawerIconColor = Color.FromArgb("#5B6275");
        private static readonly Color DrawerTextColor = Color.FromArgb("#2B3040");

        public AppShell()
        {
            InitializeComponent();
            Routing.RegisterRoute("editrun", typeof(EditRunPage));
            Routing.RegisterRoute("rundetails", typeof(Pages.RunDetailsPage));
            Routing.RegisterRoute("login", typeof(Pages.LoginPage));
            Routing.RegisterRoute("register", typeof(Pages.RegisterPage));
            Routing.RegisterRoute("runfood", typeof(Pages.RunFoodRecommendationPage));
            Routing.RegisterRoute("notifications", typeof(Pages.NotificationsPage));
            Routing.RegisterRoute("mealplanner", typeof(Pages.MealPlannerPage));
            Routing.RegisterRoute("challengesummary", typeof(Pages.ChallengeSummaryPage));
            Routing.RegisterRoute("challengehistory", typeof(Pages.ChallengeHistoryPage));
        }

        protected override void OnNavigated(ShellNavigatedEventArgs args)
        {
            base.OnNavigated(args);
            UpdateDrawerSelection(CurrentItem?.CurrentItem?.CurrentItem?.Route);
        }

        private void UpdateDrawerSelection(string? route)
        {
            SetDrawerState(ExercisesItem, ExercisesIcon, ExercisesLabel, route == "exercises");
            SetDrawerState(MealPlannerItem, MealPlannerIcon, MealPlannerLabel, route == "mealplanner");
            SetDrawerState(HeartRateItem, HeartRateIcon, HeartRateLabel, route == "heartrate");
            SetDrawerState(AnalyticsItem, AnalyticsIcon, AnalyticsLabel, route == "analytics");
            SetDrawerState(StatisticsItem, StatisticsIcon, StatisticsLabel, route == "statistics");
            SetDrawerState(AchievementsItem, AchievementsIcon, AchievementsLabel, route == "achievements");
            SetDrawerState(InjuryRiskItem, InjuryRiskIcon, InjuryRiskLabel, route == "injuryrisk");
            SetDrawerState(TrainingPlanItem, TrainingPlanIcon, TrainingPlanLabel, route == "trainingplan");
            SetDrawerState(ChallengeItem, ChallengeIcon, ChallengeLabel, route == "challenge");
        }

        private static void SetDrawerState(Border item, Microsoft.Maui.Controls.Shapes.Path icon, Label label, bool active)
        {
            item.BackgroundColor = active ? DrawerActiveBackground : Colors.Transparent;
            icon.Stroke = new SolidColorBrush(active ? DrawerActiveColor : DrawerIconColor);
            label.TextColor = active ? DrawerActiveColor : DrawerTextColor;
            label.FontAttributes = active ? FontAttributes.Bold : FontAttributes.None;
        }

        private async void OnDrawerItemTapped(object? sender, TappedEventArgs e)
        {
            if (e.Parameter is not string route)
                return;

            FlyoutIsPresented = false;
            await GoToAsync($"//{route}");
        }

        private async void OnLogoutTapped(object? sender, TappedEventArgs e)
        {
            FlyoutIsPresented = false;

            var page = CurrentPage ?? (Page)this;

            // Runs saved offline: try to upload them first, and warn if some still only exist on this phone
            if (OfflineSync.PendingCount > 0) await OfflineSync.SyncAsync();
            var notUploaded = OfflineSync.NotUploadedCount;
            var message = notUploaded == 0
                ? "You'll need to sign in again to see your runs and challenges."
                : $"{(notUploaded == 1 ? "1 run hasn't" : $"{notUploaded} runs haven't")} uploaded yet because you're offline. " +
                  "Logging out now deletes them from this phone. Connect to the internet first to keep them.";

            if (!await RunWise.Controls.AppSheet.ConfirmAsync(page, "Log out?", message,
                    "Log out", "Stay signed in", danger: true, icon: RunWise.Controls.AppSheet.Icons.Logout))
                return;

            try
            {
                await LogOutAsync();
            }
            catch (Exception ex)
            {
                await RunWise.Controls.AppSheet.AlertAsync(page, "Couldn't log out", ex.Message, error: true);
            }
        }

        public static async Task LogOutAsync()
        {
            if (MauiProgram.Services.GetService(typeof(SupabaseAuthService)) is SupabaseAuthService auth)
                await auth.SignOutAsync();

            // Clear local runs for the signed out session
            try
            {
                var dataPath = System.IO.Path.Combine(FileSystem.AppDataDirectory, "run_history.json");
                if (File.Exists(dataPath))
                    File.Delete(dataPath);
            }
            catch { }

            // Injury risk history belongs to the signed-out user too
            try { await InjuryRiskService.Instance.ClearAsync(); } catch { }
            RunWise.Services.Training.TrainingPlanStore.Clear();

            // Return to login screen
            App.SetRootPage(new NavigationPage(new Pages.LoginPage()));
        }
    }
}
