using RunWise.Services;

namespace RunWise.Controls;

public partial class NotificationSettingsView : ContentView
{
    private bool _loading;

    public NotificationSettingsView()
    {
        InitializeComponent();
        Refresh();
    }

    // Re-reads the switches and the system permission; the page calls this when it appears
    public void Refresh()
    {
        _loading = true;
        RunReminderSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.RunReminder);
        TrainingPlanSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.TrainingPlan);
        TrainingPlanTimePicker.Time = NotificationService.TrainingPlanTime;
        MealReminderSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.MealReminder);
        WeeklySummarySwitch.IsToggled = NotificationService.IsEnabled(AppNotification.WeeklySummary);
        PersonalBestSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.PersonalBest);
        AchievementSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.Achievement);
        ChallengeSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.Challenge);
        WatchImportSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.WatchImport);
        HeartRateLinkedSwitch.IsToggled = NotificationService.IsEnabled(AppNotification.HeartRateLinked);
        InjuryRiskSwitch.IsToggled = InjuryRiskService.Instance.NotificationsEnabled;
        _loading = false;
        UpdateBanner();
    }

    private void UpdateBanner()
    {
        bool anyOn = RunReminderSwitch.IsToggled || TrainingPlanSwitch.IsToggled || MealReminderSwitch.IsToggled || WeeklySummarySwitch.IsToggled
                     || PersonalBestSwitch.IsToggled || AchievementSwitch.IsToggled || ChallengeSwitch.IsToggled || WatchImportSwitch.IsToggled || HeartRateLinkedSwitch.IsToggled
                     || InjuryRiskSwitch.IsToggled;
        BlockedBanner.IsVisible = anyOn && DeviceInfo.Platform == DevicePlatform.Android && !NotificationService.CanPost();
    }

    private void OnTrainingPlanTimeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_loading || e.PropertyName != nameof(TimePicker.Time)) return;
        if (TrainingPlanTimePicker.Time is TimeSpan time) NotificationService.TrainingPlanTime = time;
    }

    private async void OnSwitchToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading) return;

        if (sender == RunReminderSwitch) NotificationService.SetEnabled(AppNotification.RunReminder, e.Value);
        else if (sender == TrainingPlanSwitch) NotificationService.SetEnabled(AppNotification.TrainingPlan, e.Value);
        else if (sender == MealReminderSwitch) NotificationService.SetEnabled(AppNotification.MealReminder, e.Value);
        else if (sender == WeeklySummarySwitch) NotificationService.SetEnabled(AppNotification.WeeklySummary, e.Value);
        else if (sender == PersonalBestSwitch) NotificationService.SetEnabled(AppNotification.PersonalBest, e.Value);
        else if (sender == AchievementSwitch) NotificationService.SetEnabled(AppNotification.Achievement, e.Value);
        else if (sender == ChallengeSwitch) NotificationService.SetEnabled(AppNotification.Challenge, e.Value);
        else if (sender == WatchImportSwitch) NotificationService.SetEnabled(AppNotification.WatchImport, e.Value);
        else if (sender == HeartRateLinkedSwitch) NotificationService.SetEnabled(AppNotification.HeartRateLinked, e.Value);
        else if (sender == InjuryRiskSwitch) InjuryRiskService.Instance.NotificationsEnabled = e.Value;

        // Turning one on is the moment to ask Android 13+ for permission
        if (e.Value) await NotificationService.EnsurePermissionAsync();
        UpdateBanner();
    }

    private async void OnTestTapped(object? sender, TappedEventArgs e)
    {
        if (!await NotificationService.EnsurePermissionAsync() || !NotificationService.CanPost())
        {
            UpdateBanner();
            BlockedBanner.IsVisible = DeviceInfo.Platform == DevicePlatform.Android;
            return;
        }
        NotificationService.SendTest();
    }

    private void OnOpenSettingsTapped(object? sender, TappedEventArgs e)
    {
        try { AppInfo.Current.ShowSettingsUI(); } catch { }
    }
}
