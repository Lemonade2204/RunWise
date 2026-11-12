using System.ComponentModel;
using RunWise.Controls;
using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class HeartRatePage : ContentPage
{
    private readonly HeartRateChartDrawable _chart = new HeartRateChartDrawable();

    public HeartRatePage()
    {
        InitializeComponent();
        Chart.Drawable = _chart;
        if (Vm != null) Vm.PropertyChanged += OnVmPropertyChanged;
    }

    private HeartRateViewModel? Vm => BindingContext as HeartRateViewModel;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Re-check on every visit: the user may have granted access in Health Connect meanwhile
        if (Vm == null) return;
        await Vm.LoadAsync();
        await Vm.LoadRunsAsync();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(HeartRateViewModel.Bars) || Vm == null) return;
        _chart.Bars = Vm.Bars;
        _chart.AxisLabels = Vm.AxisLabels;
        Chart.Invalidate();
    }
}
