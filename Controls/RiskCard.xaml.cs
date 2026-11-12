using RunWise.ViewModels;

namespace RunWise.Controls;

public partial class RiskCard : ContentView
{
    public RiskCard()
    {
        InitializeComponent();
    }

    private async void OnTapped(object? sender, TappedEventArgs e)
    {
        if (BindingContext is RiskCardViewModel { IsTappable: true })
            await Shell.Current.GoToAsync("//injuryrisk");
    }
}
