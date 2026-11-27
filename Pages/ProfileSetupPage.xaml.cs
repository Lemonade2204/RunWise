using System.Globalization;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.Pages;

// Asked right after sign-up (and on sign-in while the basics are missing): weight, height, date of
// birth and gender, plus food allergies so food recommendations leave those foods out.
// Opened from Profile, it only edits the food allergies.
public partial class ProfileSetupPage : ContentPage
{
    private static readonly Color ChipOn = Color.FromArgb("#4A6CF7");
    private static readonly Color ChipOff = Color.FromArgb("#F4F6FB");
    private static readonly Color ChipStroke = Color.FromArgb("#E6EAF3");
    private static readonly Color TextDark = Color.FromArgb("#1B2237");

    private readonly SupabaseAuthService? _auth;
    private readonly bool _firstTime;
    private readonly HashSet<string> _selected = new();
    private readonly Dictionary<string, Border> _chips = new();
    private bool _loaded;

    // firstTime: the step after sign-up (the app opens when it's saved).
    // Otherwise: editing food allergies from Profile (goes back when saved).
    public ProfileSetupPage(bool firstTime = true)
    {
        InitializeComponent();
        _auth = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService;
        _firstTime = firstTime;

        DobPicker.MaximumDate = DateTime.Today.AddYears(-10);
        DobPicker.MinimumDate = DateTime.Today.AddYears(-100);
        DobPicker.Date = DateTime.Today.AddYears(-25);

        foreach (var a in DietaryProfile.Allergens)
        {
            var chip = MakeChip(a);
            _chips[a.Key] = chip;
            AllergyChips.Children.Add(chip);
        }

        if (!firstTime)
        {
            BasicsSection.IsVisible = false;
            BackButton.IsVisible = true;
            LogOutLink.IsVisible = false;
            HeaderTitle.Text = "Food allergies";
            HeaderSubtitle.Text = "Foods you're allergic to or don't eat are left out of your food recommendations.";
            SaveButton.Text = "Save";
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;

        // What this phone already knows, then the account's saved values
        foreach (var key in DietaryProfile.Allergies) Select(key, true);
        AvoidEntry.Text = DietaryProfile.FoodsToAvoid;

        if (_auth == null) return;
        try
        {
            var (ok, _, profile) = await _auth.GetProfileAsync();
            if (!ok || profile == null) return;
            if (profile.WeightKg is > 0) WeightEntry.Text = profile.WeightKg.Value.ToString("0.#", CultureInfo.CurrentCulture);
            if (profile.HeightCm is > 0) HeightEntry.Text = profile.HeightCm.Value.ToString("0.#", CultureInfo.CurrentCulture);
            if (profile.DateOfBirth is DateTime dob && dob <= DobPicker.MaximumDate && dob >= DobPicker.MinimumDate)
                DobPicker.Date = dob.Date;
            if (!string.IsNullOrWhiteSpace(profile.Gender)) GenderPicker.SelectedItem = GenderToDisplay(profile.Gender);
            if (profile.Allergies != null)
            {
                foreach (var key in _chips.Keys.ToList()) Select(key, profile.Allergies.Contains(key));
                AvoidEntry.Text = profile.FoodsToAvoid ?? "";
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Profile setup load failed: {ex.Message}"); }
    }

    private Border MakeChip(DietaryProfile.Allergen allergen)
    {
        var label = new Label { Text = allergen.Label, FontSize = 14, TextColor = TextDark, VerticalOptions = LayoutOptions.Center };
        var chip = new Border
        {
            BackgroundColor = ChipOff,
            Stroke = ChipStroke,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            Padding = new Thickness(14, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Content = label
        };
        AutomationProperties.SetIsInAccessibleTree(chip, true);
        SemanticProperties.SetDescription(chip, allergen.Label);
        chip.AutomationId = $"Allergy_{allergen.Key}";
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Select(allergen.Key, !_selected.Contains(allergen.Key));
        chip.GestureRecognizers.Add(tap);
        return chip;
    }

    private void Select(string key, bool on)
    {
        if (!_chips.TryGetValue(key, out var chip)) return;
        if (on) _selected.Add(key); else _selected.Remove(key);
        chip.BackgroundColor = on ? ChipOn : ChipOff;
        chip.Stroke = on ? ChipOn : ChipStroke;
        if (chip.Content is Label l)
        {
            l.TextColor = on ? Colors.White : TextDark;
            l.FontAttributes = on ? FontAttributes.Bold : FontAttributes.None;
        }
        SemanticProperties.SetDescription(chip, $"{DietaryProfile.LabelFor(key)}, {(on ? "selected" : "not selected")}");
    }

    private void ShowError(string message)
    {
        ErrorLabel.Text = message;
        ErrorLabel.IsVisible = true;
    }

    private static bool TryNumber(string? text, out double value) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        ErrorLabel.IsVisible = false;
        if (_auth == null || string.IsNullOrEmpty(_auth.UserId))
        {
            ShowError("You're signed out. Please sign in again.");
            return;
        }

        var profile = new Profile
        {
            Id = _auth.UserId,
            Allergies = _selected.ToList(),
            FoodsToAvoid = string.Join(", ", DietaryProfile.SplitFoods(AvoidEntry.Text))
        };

        if (_firstTime)
        {
            if (!TryNumber(WeightEntry.Text, out var kg) || kg < 20 || kg > 300) { ShowError("Enter your weight in kg (20 to 300)."); return; }
            if (!TryNumber(HeightEntry.Text, out var cm) || cm < 100 || cm > 250) { ShowError("Enter your height in cm (100 to 250)."); return; }
            if (DobPicker.Date is not DateTime dob) { ShowError("Pick your date of birth."); return; }
            if (GenderPicker.SelectedItem is not string gender) { ShowError("Select your gender."); return; }

            profile.WeightKg = Math.Round(kg, 1);
            profile.HeightCm = Math.Round(cm, 1);
            profile.DateOfBirth = dob.Date;
            profile.Gender = GenderToStored(gender);
        }

        SaveButton.IsEnabled = false;
        BusyIndicator.IsVisible = BusyIndicator.IsRunning = true;
        try
        {
            // The name is part of every save: keep the one the account already has
            var (loaded, _, current) = await _auth.GetProfileAsync();
            profile.Username = loaded ? current?.Username : _auth.MetadataUsername;

            var (ok, err) = await _auth.UpdateProfileAsync(profile);
            if (!ok)
            {
                ShowError(err ?? "Couldn't save. Check your connection and try again.");
                return;
            }

            if (_firstTime)
            {
                ProfileGate.MarkComplete(_auth.UserId);
                MainThread.BeginInvokeOnMainThread(() => App.SetRootPage(new AppShell()));
            }
            else
            {
                await Navigation.PopAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Profile setup save failed: {ex}");
            ShowError("Couldn't save. Check your connection and try again.");
        }
        finally
        {
            SaveButton.IsEnabled = true;
            BusyIndicator.IsVisible = BusyIndicator.IsRunning = false;
        }
    }

    private async void OnBackTapped(object? sender, EventArgs e)
    {
        try { await Navigation.PopAsync(); } catch { }
    }

    private async void OnLogOutTapped(object? sender, EventArgs e)
    {
        try { await AppShell.LogOutAsync(); } catch { }
    }

    // The first-time step can't be skipped with the back button
    protected override bool OnBackButtonPressed() => _firstTime || base.OnBackButtonPressed();

    private static string GenderToStored(string display) => display switch
    {
        "Male" => "male",
        "Female" => "female",
        "Other" => "other",
        "Prefer not to say" => "prefer_not_to_say",
        _ => display.Trim().ToLowerInvariant()
    };

    private static string? GenderToDisplay(string stored) => stored.Trim().ToLowerInvariant() switch
    {
        "male" => "Male",
        "female" => "Female",
        "other" => "Other",
        "prefer_not_to_say" => "Prefer not to say",
        _ => null
    };
}
