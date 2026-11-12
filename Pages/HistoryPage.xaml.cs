using System;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Controls;
using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class HistoryPage : ContentPage
{
    public HistoryPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext is HistoryViewModel vm)
            await vm.LoadHistoryCommand.ExecuteAsync(null);
    }

    private async void OnViewClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is HistoryRunItem item)
        {
            await Shell.Current.GoToAsync($"rundetails?runId={Uri.EscapeDataString(item.Run.Id)}");
        }
    }

    private async void OnShareClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is HistoryRunItem item)
            await RunWise.Services.RunSharer.ShareAsync(this, item.Run, item.AvgBpm);
    }
}
