using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class InjuryRiskPage : ContentPage
{
    private readonly InjuryRiskViewModel _viewModel = new();

    public InjuryRiskPage()
    {
        InitializeComponent();
        BindingContext = _viewModel;
        TrendChartView.Drawable = _viewModel.TrendChart;
        _viewModel.ChartUpdated += () => TrendChartView.Invalidate();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
