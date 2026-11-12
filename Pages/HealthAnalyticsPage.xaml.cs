using RunWise.Services;
using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class HealthAnalyticsPage : ContentPage
{
    public HealthAnalyticsPage()
    {
        InitializeComponent();

        if (BindingContext is HealthAnalyticsViewModel vm)
        {
            DistanceChartView.Drawable = vm.DistanceChart;
            CaloriesChartView.Drawable = vm.CaloriesChart;
            PaceChartView.Drawable = vm.PaceChart;
            vm.ChartsUpdated += () =>
            {
                DistanceChartView.Invalidate();
                CaloriesChartView.Invalidate();
                PaceChartView.Invalidate();
            };
            vm.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(HealthAnalyticsViewModel.IsDetailsOpen) && vm.IsDetailsOpen)
                    await AnimateDetailsIn();
            };
        }
    }

    // Fade the backdrop in and slide the details sheet up from the bottom
    private async Task AnimateDetailsIn()
    {
        DetailsOverlay.Opacity = 0;
        DetailsSheet.TranslationY = 400;
        await Task.WhenAll(
            DetailsOverlay.FadeTo(1, 180),
            DetailsSheet.TranslateTo(0, 0, 240, Easing.CubicOut));
    }

    // Android back button closes the pop-up before leaving the page
    protected override bool OnBackButtonPressed()
    {
        if (BindingContext is HealthAnalyticsViewModel { IsDetailsOpen: true } vm)
        {
            vm.CloseDetailsCommand.Execute(null);
            return true;
        }
        return base.OnBackButtonPressed();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext is HealthAnalyticsViewModel vm)
            await vm.LoadCommand.ExecuteAsync(null);
    }

    private bool _exporting;

    // Builds a PDF of what's on screen, then downloads, prints or shares it
    private async void OnExportTapped(object? sender, TappedEventArgs e)
    {
        if (_exporting || BindingContext is not HealthAnalyticsViewModel vm) return;

        if (vm.IsLoading)
        {
            await DisplayAlertAsync("Still loading", "Wait a moment for your analytics to finish loading, then try again.", "OK");
            return;
        }

        _exporting = true;
        ExportButton.Opacity = 0.5;
        try
        {
            var report = vm.BuildReport();
            await ReportFileService.ExportAsync(this, $"Export {vm.RangeTitle.ToLowerInvariant()}", vm.ReportFileName,
                "RunWise Health Analytics", path => AnalyticsPdfReport.Write(report, path));
        }
        finally
        {
            _exporting = false;
            ExportButton.Opacity = 1;
        }
    }

    // Card header buttons jump to the page behind that card's numbers
    private async void OnLinkTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string route)
            await Shell.Current.GoToAsync($"//{route}");
    }

    // Run rows in the details sections open that run
    private async void OnDetailRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: DetailRow row } && BindingContext is HealthAnalyticsViewModel vm)
            await vm.OpenRunCommand.ExecuteAsync(row.RunId);
    }
}
