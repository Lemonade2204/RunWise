using Microsoft.Maui.Controls;
using RunWise.ViewModels;

namespace RunWise.Pages
{
    public partial class ExercisesPage : ContentPage
    {
        public ExercisesPage()
        {
            InitializeComponent();
            // Try to resolve the viewmodel from DI so it can use the ExercisesApiService
            var vm = MauiProgram.Services.GetService(typeof(ExercisesViewModel)) as ExercisesViewModel;
            if (vm is null)
            {
                BindingContext = new ExercisesViewModel();
            }
            else
            {
                BindingContext = vm;
            }
        }

    private async void OnStartPreRunClicked(object? sender, TappedEventArgs e)
    {
        await Navigation.PushAsync(new StretchRoutinePage(RunWise.ViewModels.StretchKind.PreRun));
    }

    private async void OnStartPostRunClicked(object? sender, TappedEventArgs e)
    {
        await Navigation.PushAsync(new StretchRoutinePage(RunWise.ViewModels.StretchKind.PostRun));
    }


        protected override void OnAppearing()
        {
            base.OnAppearing();
            if (BindingContext is ExercisesViewModel vm)
            {
                // Fire-and-forget loading of remote exercises if available
                _ = vm.LoadRemoteExercisesAsync();
            }
        }
    }
}
