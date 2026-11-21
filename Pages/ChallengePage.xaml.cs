using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class ChallengePage : ContentPage
{
    private TaskCompletionSource<bool>? _confirm;

    public ChallengePage()
    {
        InitializeComponent();
        if (BindingContext is ChallengeViewModel vm)
            vm.Confirm = ShowConfirmAsync;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // a friend may have joined, or new runs synced, since last time
        if (BindingContext is ChallengeViewModel vm)
            await vm.LoadCommand.ExecuteAsync(null);
    }

    // ---------- Confirmation sheet ----------
    // Slides up from the bottom instead of the plain system alert; true = confirmed

    private static readonly Color Danger = Color.FromArgb("#C62F3A");
    private static readonly Color DangerSoft = Color.FromArgb("#FDECEC");
    private static readonly Color Primary = Color.FromArgb("#4A6CF7");
    private static readonly Color PrimarySoft = Color.FromArgb("#E8EDFF");

    private async Task<bool> ShowConfirmAsync(ConfirmRequest request)
    {
        _confirm?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>();
        _confirm = tcs;

        ConfirmTitle.Text = request.Title;
        ConfirmMessage.Text = request.Message;
        ConfirmYes.Text = request.ConfirmText;
        ConfirmNo.Text = request.CancelText;
        ConfirmYes.BackgroundColor = request.Danger ? Danger : Primary;
        ConfirmIconBox.BackgroundColor = request.Danger ? DangerSoft : PrimarySoft;
        ConfirmIcon.Stroke = new SolidColorBrush(request.Danger ? Danger : Primary);
        ConfirmIcon.Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter()
            .ConvertFromInvariantString(request.IconData)!;

        ConfirmOverlay.IsVisible = true;
        ConfirmCard.TranslationY = 60;
        await Task.WhenAll(
            ConfirmOverlay.FadeToAsync(1, 160),
            ConfirmCard.TranslateToAsync(0, 0, 220, Easing.CubicOut));

        var result = await tcs.Task;

        await Task.WhenAll(
            ConfirmOverlay.FadeToAsync(0, 140),
            ConfirmCard.TranslateToAsync(0, 60, 160, Easing.CubicIn));
        ConfirmOverlay.IsVisible = false;
        return result;
    }

    private void OnConfirmAccepted(object? sender, EventArgs e) => _confirm?.TrySetResult(true);

    private void OnConfirmCancelled(object? sender, EventArgs e) => _confirm?.TrySetResult(false);

    // Android back button closes the sheet (= cancel) instead of leaving the page
    protected override bool OnBackButtonPressed()
    {
        if (ConfirmOverlay.IsVisible)
        {
            _confirm?.TrySetResult(false);
            return true;
        }
        return base.OnBackButtonPressed();
    }
}
