using Microsoft.Maui.Controls.Shapes;
using RunWise.Services;

namespace RunWise.Pages;

// Mileage badges: lifetime distance, longest single run and best calendar month
public partial class AchievementsPage : ContentPage
{
    private static readonly Color TextDark = Color.FromArgb("#1B2237");
    private static readonly Color TextMuted = Color.FromArgb("#9AA3B5");
    private static readonly Color TrackColor = Color.FromArgb("#EEF1F6");

    private double _nextProgress;

    public AchievementsPage()
    {
        InitializeComponent();
        // The hero bar width depends on the card width, which is only known after layout
        NextTrack.SizeChanged += (_, _) => SizeNextBar();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            var runs = await new RunTrackerService().GetAllRunsAsync();
            Render(Achievements.Evaluate(runs), runs.Sum(r => r.DistanceKm));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Achievements load failed: {ex.Message}");
        }
        finally
        {
            Loading.IsVisible = Loading.IsRunning = false;
        }
    }

    private void Render(List<AchievementStatus> statuses, double totalKm)
    {
        CountLabel.Text = $"{statuses.Count(s => s.Unlocked)} / {statuses.Count} unlocked";
        TotalLabel.Text = $"{totalKm:0.#} km";

        var next = Achievements.NextTotalMilestone(statuses);
        if (next == null)
        {
            NextLabel.Text = "Every distance milestone unlocked. Legendary!";
            _nextProgress = 1;
        }
        else
        {
            var left = next.Achievement.Km - totalKm;
            NextLabel.Text = $"{left:0.#} km to {next.Achievement.Title} {next.Achievement.Icon}";
            _nextProgress = next.Progress;
        }
        SizeNextBar();

        GroupsHost.Children.Clear();
        foreach (var group in statuses.GroupBy(s => s.Achievement.Group))
            GroupsHost.Children.Add(GroupCard(group.Key, group.ToList()));
    }

    private void SizeNextBar()
    {
        if (NextTrack.Width > 0)
            NextBar.WidthRequest = NextTrack.Width * Math.Clamp(_nextProgress, 0, 1);
    }

    // ---------- Views ----------

    private View GroupCard(AchievementGroup group, List<AchievementStatus> items)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 14 };
        for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int i = 0; i < items.Count; i++)
        {
            if (i % 3 == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Add(Badge(items[i]), i % 3, i / 3);
        }

        var unlocked = items.Count(s => s.Unlocked);
        var header = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        header.Add(new Label { Text = Achievements.GroupTitle(group), FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = TextDark });
        header.Add(new Label { Text = $"{unlocked} / {items.Count}", FontSize = 13, TextColor = TextMuted, VerticalOptions = LayoutOptions.Center }, 1);

        return new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            Padding = 16,
            Shadow = new Shadow { Brush = Brush.Black, Opacity = 0.06f, Radius = 12, Offset = new Point(0, 4) },
            Content = new VerticalStackLayout { Spacing = 14, Children = { header, grid } },
        };
    }

    private View Badge(AchievementStatus s)
    {
        var (ring, soft) = TierColors(s.Achievement.Tier);
        // Badges with artwork show the image (it has its own ring); faded until earned
        View medal = s.Achievement.Image is string image
            ? new Image
            {
                Source = image,
                WidthRequest = 72,
                HeightRequest = 72,
                Aspect = Aspect.AspectFit,
                HorizontalOptions = LayoutOptions.Center,
                Opacity = s.Unlocked ? 1 : 0.3,
            }
            : new Border
        {
            WidthRequest = 64,
            HeightRequest = 64,
            HorizontalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 32 },
            StrokeThickness = 3,
            Stroke = s.Unlocked ? ring : TrackColor,
            BackgroundColor = s.Unlocked ? soft : Color.FromArgb("#F6F7FA"),
            Content = new Label
            {
                Text = s.Achievement.Icon,
                FontSize = 26,
                Opacity = s.Unlocked ? 1 : 0.35,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            },
        };

        var stack = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                medal,
                new Label
                {
                    Text = s.Achievement.Title, FontSize = 12, FontAttributes = FontAttributes.Bold,
                    TextColor = s.Unlocked ? TextDark : TextMuted,
                    HorizontalTextAlignment = TextAlignment.Center, MaxLines = 2, LineBreakMode = LineBreakMode.WordWrap,
                },
            },
        };

        if (s.Unlocked)
        {
            stack.Children.Add(new Label
            {
                Text = s.UnlockedOn!.Value.ToString("MMM d, yyyy"), FontSize = 10, TextColor = ring,
                HorizontalTextAlignment = TextAlignment.Center,
            });
        }
        else
        {
            // Small progress bar under locked badges
            stack.Children.Add(new ProgressBar
            {
                Progress = s.Progress, ProgressColor = ring, BackgroundColor = TrackColor,
                HeightRequest = 4, Margin = new Thickness(10, 2),
            });
            stack.Children.Add(new Label
            {
                Text = $"{s.Progress:P0}", FontSize = 10, TextColor = TextMuted,
                HorizontalTextAlignment = TextAlignment.Center,
            });
        }

        stack.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await ShowDetailAsync(s)) });
        return stack;
    }

    // ---------- Badge details pop-up ----------

    private async Task ShowDetailAsync(AchievementStatus s)
    {
        var a = s.Achievement;
        var (ring, soft) = TierColors(a.Tier);

        DetailMedal.Stroke = s.Unlocked ? ring : TrackColor;
        DetailMedal.BackgroundColor = s.Unlocked ? soft : Color.FromArgb("#F6F7FA");
        DetailIcon.Text = a.Icon;
        DetailIcon.Opacity = s.Unlocked ? 1 : 0.4;
        DetailMedal.IsVisible = a.Image == null;
        DetailImage.IsVisible = a.Image != null;
        if (a.Image != null)
        {
            DetailImage.Source = a.Image;
            DetailImage.Opacity = s.Unlocked ? 1 : 0.35;
        }

        DetailTierChip.BackgroundColor = soft;
        DetailTier.Text = TierName(a.Tier).ToUpperInvariant();
        DetailTier.TextColor = ring;

        DetailTitle.Text = a.Title;
        DetailGroup.Text = Achievements.GroupTitle(a.Group);
        DetailDescription.Text = a.Description;

        DetailEarned.IsVisible = s.Unlocked;
        DetailProgress.IsVisible = !s.Unlocked;
        if (s.Unlocked)
        {
            DetailEarnedText.Text = $"✓  Earned {s.UnlockedOn:MMMM d, yyyy}";
        }
        else
        {
            // Progress is value / target, so the current value and what's left follow from it
            var current = s.Progress * a.Km;
            var left = Math.Max(0, a.Km - current);
            DetailPercent.Text = $"{s.Progress:P0}";
            DetailPercent.TextColor = ring;
            DetailBar.ProgressColor = ring;
            DetailBar.Progress = 0;
            DetailAmount.Text = a.Group switch
            {
                AchievementGroup.LongestRun => $"Longest run {current:0.##} km",
                AchievementGroup.MonthlyDistance => $"Best month {current:0.#} km",
                _ => $"{current:0.#} of {a.Km:N0} km",
            };
            DetailLeft.Text = $"{left:0.##} km to go";
            // This month's distance matters most for the monthly badges
            DetailHint.Text = a.Group == AchievementGroup.MonthlyDistance ? s.ProgressText : string.Empty;
            DetailHint.IsVisible = DetailHint.Text.Length > 0;
        }

        // Fade the backdrop in and pop the card up
        DetailOverlay.Opacity = 0;
        DetailCard.Scale = 0.9;
        DetailOverlay.IsVisible = true;
        await Task.WhenAll(
            DetailOverlay.FadeToAsync(1, 160),
            DetailCard.ScaleToAsync(1, 200, Easing.CubicOut));
        if (!s.Unlocked) await DetailBar.ProgressTo(s.Progress, 450, Easing.CubicOut);
    }

    private async Task HideDetailAsync()
    {
        if (!DetailOverlay.IsVisible) return;
        await DetailOverlay.FadeToAsync(0, 140);
        DetailOverlay.IsVisible = false;
    }

    private async void OnDetailCloseTapped(object? sender, TappedEventArgs e) => await HideDetailAsync();

    private async void OnDetailCloseClicked(object? sender, EventArgs e) => await HideDetailAsync();

    // Android back button closes the pop-up first
    protected override bool OnBackButtonPressed()
    {
        if (DetailOverlay.IsVisible)
        {
            _ = HideDetailAsync();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private static (Color Ring, Color Soft) TierColors(AchievementTier tier) => tier switch
    {
        AchievementTier.Bronze => (Color.FromArgb("#C07A3A"), Color.FromArgb("#FBEFE3")),
        AchievementTier.Silver => (Color.FromArgb("#8A94A6"), Color.FromArgb("#EEF1F5")),
        AchievementTier.Gold => (Color.FromArgb("#D9A000"), Color.FromArgb("#FFF6DB")),
        _ => (Color.FromArgb("#6C5CE7"), Color.FromArgb("#EFEBFF")),
    };

    private static string TierName(AchievementTier tier) => tier switch
    {
        AchievementTier.Bronze => "Bronze",
        AchievementTier.Silver => "Silver",
        AchievementTier.Gold => "Gold",
        _ => "Platinum",
    };
}
