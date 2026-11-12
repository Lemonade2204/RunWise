using RunWise.Services;

namespace RunWise.Controls;

// "Powered by fatsecret" link, required by FatSecret's free plan wherever its food data is shown.
// Tapping it opens fatsecret.com.
public class FatSecretAttribution : Label
{
    public FatSecretAttribution()
    {
        Text = CalorieApiService.Attribution;
        FontSize = 11;
        TextColor = Color.FromArgb("#4A6CF7");
        TextDecorations = TextDecorations.Underline;
        HorizontalOptions = LayoutOptions.Center;
        Margin = new Thickness(0, 4);
        SemanticProperties.SetDescription(this, "Food data powered by fatsecret. Opens fatsecret.com");

        GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                try { await Launcher.Default.OpenAsync(CalorieApiService.AttributionUrl); }
                catch { }
            })
        });
    }
}
