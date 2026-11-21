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
        var confirm = await RunWise.Controls.AppSheet.ConfirmAsync(this, "End your plan?",
            "Your plan and its progress will be removed. Your recorded runs stay, and you can start a new plan any time.",
            "End plan", "Keep my plan", danger: true,
            icon: "M12 3 A9 9 0 1 0 12.01 3 Z M9 9 L15 15 M15 9 L9 15");
        if (confirm) await _viewModel.EndPlanAsync();
    }
}
