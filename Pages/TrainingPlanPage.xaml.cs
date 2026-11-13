using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class TrainingPlanPage : ContentPage
{
    private readonly TrainingPlanViewModel _viewModel = new();

    public TrainingPlanPage()
    {
        InitializeComponent();
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    private async void OnEndPlanClicked(object? sender, EventArgs e)
    {
        var confirm = await DisplayAlert("End plan?",
            "Your plan and its progress will be removed. Your recorded runs stay.", "End plan", "Keep it");
        if (confirm) await _viewModel.EndPlanAsync();
    }
}
