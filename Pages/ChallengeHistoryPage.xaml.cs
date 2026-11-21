using RunWise.ViewModels;

namespace RunWise.Pages;

// Every finished Run Together challenge. Opened from the Run Together page only (not in the menus).
public partial class ChallengeHistoryPage : ContentPage
{
    public ChallengeHistoryPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (BindingContext is ChallengeHistoryViewModel vm)
            await vm.LoadCommand.ExecuteAsync(null);
    }
}
