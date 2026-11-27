using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class HomePage : ContentPage
{
    private readonly HomeViewModel _viewModel;

    public HomePage()
    {
        InitializeComponent();
        _viewModel = new HomeViewModel();
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // check for new watch runs too (throttled); the dashboard reloads when any arrive
        _ = RunWise.Services.WatchRunImporter.AutoImportAsync();
        await _viewModel.LoadDashboard();
    }

    private void OnPeriodTapped(object? sender, TappedEventArgs e)
    {
        if (Enum.TryParse<HomeViewModel.StatsPeriod>(e.Parameter as string, out var period))
            _viewModel.SelectedPeriod = period;
    }

    private async void OnStartRunTapped(object? sender, TappedEventArgs e) => await Shell.Current.GoToAsync("//run");

    private async void OnTrendTapped(object? sender, TappedEventArgs e) => await Shell.Current.GoToAsync("//statistics");

    private async void OnChallengeTapped(object? sender, TappedEventArgs e) => await Shell.Current.GoToAsync("//challenge");

    private async void OnEatenTapped(object? sender, TappedEventArgs e) => await Shell.Current.GoToAsync("//mealplanner");

    private async void OnRecentRunTapped(object? sender, TappedEventArgs e)
    {
        if (string.IsNullOrEmpty(_viewModel.RecentRunId)) return;
        await Shell.Current.GoToAsync($"rundetails?runId={Uri.EscapeDataString(_viewModel.RecentRunId)}");
    }
}
