using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Maui.Controls;
using RunWise.Services;
using RunWise.Models;

namespace RunWise.Pages;

public partial class ProfilePage : ContentPage
{
	private readonly SupabaseAuthService? _auth;
	private Profile? _loadedProfile;

	private List<RunSession> _allRuns = new List<RunSession>();

	public ProfilePage()
	{
		InitializeComponent();
		_auth = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService;
	}

	private string MapDisplayGenderToStored(string display)
	{
		if (string.IsNullOrWhiteSpace(display)) return string.Empty;
		switch (display.Trim())
		{
			case "Male": return "male";
			case "Female": return "female";
			case "Other": return "other";
			case "Prefer not to say": return "prefer_not_to_say";
			default: return display.Trim().ToLowerInvariant();
		}
	}

	private string MapStoredGenderToDisplay(string stored)
	{
		if (string.IsNullOrWhiteSpace(stored)) return string.Empty;
		switch (stored.Trim().ToLowerInvariant())
		{
			case "male": return "Male";
			case "female": return "Female";
			case "other": return "Other";
			case "prefer_not_to_say": return "Prefer not to say";
			default: return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(stored.Trim());
		}
	}

	private DateTime ToLocal(DateTime dt)
	{
		if (dt.Kind == DateTimeKind.Local)
			return dt;
		if (dt.Kind == DateTimeKind.Utc)
			return dt.ToLocalTime();
		return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
	}

	private static DateTime StartOfWeek(DateTime now)
	{
		var start = now.Date;
		while (start.DayOfWeek != DayOfWeek.Monday) start = start.AddDays(-1);
		return start;
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();

		// The user may have changed notification permission in system settings meanwhile
		NotificationSettings.Refresh();

		if (_auth == null || string.IsNullOrEmpty(_auth.UserId))
			return;

		try
		{
			var (ok, err, profile) = await _auth.GetProfileAsync();
			if (ok && profile != null)
			{
				_loadedProfile = profile;
				ShowProfile(profile);
				SetEditing(false);
			}
			else if (!ok)
			{
				await DisplayAlert("Error", "Failed to load profile: " + err, "OK");
			}
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Profile load failed: {ex}");
		}

		try
		{
			var runService = new RunTrackerService();
			_allRuns = await runService.GetAllRunsAsync();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Failed to load runs: {ex}");
			_allRuns = new List<RunSession>();
		}

		UpdateSummary();
		UpdateStatistics("all");
	}

	private async void OnViewStatisticsTapped(object? sender, TappedEventArgs e)
	{
		await Shell.Current.GoToAsync("//statistics");
	}

	private void ShowProfile(Profile profile)
	{
		EmailLabel.Text = profile.Email ?? "";
		HeaderEmailLabel.Text = profile.Email ?? "";
		NameEntry.Text = profile.Username ?? "";
		WeightEntry.Text = profile.WeightKg?.ToString() ?? "";
		HeightEntry.Text = profile.HeightCm?.ToString() ?? "";
		DobPicker.Date = profile.DateOfBirth?.Date ?? DateTime.Now.AddYears(-25);
		GenderPicker.SelectedItem = string.IsNullOrEmpty(profile.Gender) ? null : MapStoredGenderToDisplay(profile.Gender);
		UpdateHeader(profile);
		ShowAllergies();
	}

	// "Peanuts, Shellfish, mango" or "None"
	private void ShowAllergies()
	{
		var items = DietaryProfile.Allergies.Select(DietaryProfile.LabelFor)
			.Concat(DietaryProfile.SplitFoods(DietaryProfile.FoodsToAvoid)).ToList();
		AllergiesLabel.Text = items.Count == 0 ? "None" : string.Join(", ", items);
	}

	private async void OnAllergiesTapped(object? sender, TappedEventArgs e)
	{
		try { await Navigation.PushAsync(new ProfileSetupPage(firstTime: false)); }
		catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Open allergies failed: {ex.Message}"); }
	}

	// Header: initials avatar, name, email, and weight/height pills when known (age is kept off the header)
	private void UpdateHeader(Profile profile)
	{
		var name = string.IsNullOrWhiteSpace(profile.Username) ? null : profile.Username.Trim();
		HeaderNameLabel.Text = name ?? "Your name";
		HeaderInitialsLabel.Text = Initials(name ?? profile.Email);

		HeaderChips.Children.Clear();
		if (profile.WeightKg.HasValue) HeaderChips.Children.Add(HeaderChip("Weight", $"{profile.WeightKg:0.#} kg"));
		if (profile.HeightCm.HasValue) HeaderChips.Children.Add(HeaderChip("Height", $"{profile.HeightCm:0.#} cm"));
		HeaderChips.IsVisible = HeaderChips.Children.Count > 0;
	}

	// "Lem Mangao" -> "LM", "lemming" -> "L", nothing -> "?"
	private static string Initials(string? text)
	{
		if (string.IsNullOrWhiteSpace(text)) return "?";
		var words = text.Split('@')[0].Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
		if (words.Length == 0) return "?";
		var initials = words.Length >= 2 ? $"{words[0][0]}{words[^1][0]}" : $"{words[0][0]}";
		return initials.ToUpperInvariant();
	}

	private static Border HeaderChip(string label, string value)
	{
		var chip = NewHeaderChip(label, value);
		SemanticProperties.SetDescription(chip, $"{label} {value}");
		return chip;
	}

	private static Border NewHeaderChip(string label, string value) => new()
	{
		BackgroundColor = Color.FromArgb("#26FFFFFF"),
		Stroke = Color.FromArgb("#40FFFFFF"),
		StrokeThickness = 1,
		StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
		Padding = new Thickness(12, 6),
		Content = new HorizontalStackLayout
		{
			Spacing = 6,
			Children =
			{
				new Label { Text = label, TextColor = Color.FromArgb("#B3FFFFFF"), FontSize = 12, VerticalOptions = LayoutOptions.Center },
				new Label { Text = value, TextColor = Colors.White, FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }
			}
		}
	};

	private void UpdateSummary()
	{
		var allRuns = _allRuns ?? new List<RunSession>();

		var weekStart = StartOfWeek(DateTime.Now);
		var runsThisWeek = allRuns.Where(r => ToLocal(r.StartTime).Date >= weekStart).ToList();
		SetSummaryCard(runsThisWeek, WeeklyDistanceLabel, WeeklyTimeLabel);
		SetSummaryCard(allRuns, AllTimeDistanceLabel, AllTimeTimeLabel);
		UpdateAchievements(allRuns);
	}

	// Achievements card: how many badges, and how far to the next distance milestone
	private void UpdateAchievements(List<RunSession> runs)
	{
		var statuses = Achievements.Evaluate(runs);
		AchievementsCountLabel.Text = $"{statuses.Count(s => s.Unlocked)} / {statuses.Count}";

		var next = Achievements.NextTotalMilestone(statuses);
		if (next == null)
		{
			AchievementsNextLabel.Text = "Every distance milestone unlocked!";
			AchievementsNextBar.Progress = 1;
			return;
		}
		var left = next.Achievement.Km - runs.Sum(r => r.DistanceKm);
		AchievementsNextLabel.Text = $"Next: {next.Achievement.Icon} {next.Achievement.Title} · {left:0.#} km to go";
		AchievementsNextBar.Progress = next.Progress;
	}

	private async void OnAchievementsTapped(object? sender, TappedEventArgs e)
	{
		try { await Shell.Current.GoToAsync("//achievements"); } catch { }
	}

	private void SetSummaryCard(List<RunSession> runs, Label distanceLabel, Label detailLabel)
	{
		if (runs.Count == 0)
		{
			distanceLabel.Text = "0 km";
			detailLabel.Text = "No runs yet";
			return;
		}

		var km = runs.Sum(r => r.DistanceKm);
		var seconds = (int)Math.Round(runs.Sum(r => r.Duration.TotalSeconds));
		distanceLabel.Text = $"{km:0.00} km";
		detailLabel.Text = $"{SecondsToHMS(seconds)} · {runs.Count} {(runs.Count == 1 ? "run" : "runs")}";
	}

	private void UpdateStatistics(string range)
	{
		try
		{
			IEnumerable<RunSession> runs = _allRuns ?? new List<RunSession>();
			var now = DateTime.Now;
			switch (range)
			{
				case "month":
					runs = runs.Where(r => ToLocal(r.StartTime).Year == now.Year && ToLocal(r.StartTime).Month == now.Month);
					break;
				case "week":
					var startOfWeek = StartOfWeek(now);
					runs = runs.Where(r => ToLocal(r.StartTime).Date >= startOfWeek);
					break;
			}

			var runList = runs.ToList();
			var count = runList.Count;
			StatTotalRuns.Text = $"{count}";

			if (count == 0)
			{
				foreach (var label in new[] { StatTotalHours, StatTotalKm, StatAvgPace, StatAvgKmPerRun, StatAvgHoursPerRun,
					StatLongestRun, StatLongestDuration, StatBestPace, StatTotalCalories, StatTotalSteps, StatAvgStepsPerRun })
				{
					label.Text = "-";
				}
				return;
			}

			var totalKm = runList.Sum(r => r.DistanceKm);
			var totalSeconds = runList.Sum(r => r.Duration.TotalSeconds);
			var totalHours = totalSeconds / 3600.0;
			StatTotalHours.Text = SecondsToHMS((int)Math.Round(totalSeconds));
			StatTotalKm.Text = $"{totalKm:0.##} km";

			// Average speed = total distance / total hours (km/h)
			var avgSpeed = totalHours > 0 ? (totalKm / totalHours) : 0;
			StatAvgPace.Text = $"{avgSpeed:0.##} km/h";

			StatAvgKmPerRun.Text = $"{totalKm / count:0.##} km";
			StatAvgHoursPerRun.Text = SecondsToHMS((int)Math.Round(totalSeconds / count));

			StatLongestRun.Text = $"{runList.Max(r => r.DistanceKm):0.##} km";
			StatLongestDuration.Text = runList.OrderByDescending(r => r.Duration.TotalSeconds).First().DurationFormatted;

			var timedRuns = runList.Where(r => r.Duration.TotalHours > 0).ToList();
			StatBestPace.Text = timedRuns.Count > 0 ? $"{timedRuns.Max(r => r.AveragePaceKmh):0.##} km/h" : "-";

			var totalSteps = runList.Sum(r => r.Steps);
			StatTotalCalories.Text = $"{runList.Sum(r => r.Calories):N0} kcal";
			StatTotalSteps.Text = $"{totalSteps:N0}";
			StatAvgStepsPerRun.Text = $"{(double)totalSteps / count:N0}";
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Stats compute failed: {ex}");
		}
	}

	private static string SecondsToHMS(int? seconds)
	{
		if (seconds == null || seconds == 0)
			return "-";
		var ts = TimeSpan.FromSeconds(seconds.Value);
		return string.Format("{0:D2}:{1:D2}:{2:D2}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
	}

	private void SetEditing(bool editing)
	{
		NameEntry.IsEnabled = editing;
		WeightEntry.IsEnabled = editing;
		HeightEntry.IsEnabled = editing;
		DobPicker.IsEnabled = editing;
		GenderPicker.IsEnabled = editing;
		SaveButton.IsVisible = editing;
		CancelButton.IsVisible = editing;
		EditButton.IsVisible = !editing;

		// outline the card while editing so it's clear the fields are live
		PersonalInfoCard.Stroke = editing ? (Color)Resources["Primary"] : Colors.Transparent;

		// editable values get a soft grey fill while editing, and look like plain text otherwise
		var fieldFill = editing ? (Color)Resources["TileBackground"] : Colors.Transparent;
		foreach (var field in new[] { NameField, WeightField, HeightField, DobField, GenderField })
			field.BackgroundColor = fieldFill;

		// live-update header as user types name
		NameEntry.TextChanged -= NameEntry_TextChanged;
		if (editing) NameEntry.TextChanged += NameEntry_TextChanged;
	}

	private async void OnSaveClicked(object? sender, EventArgs e)
	{
		if (_auth == null || string.IsNullOrEmpty(_auth.UserId))
		{
			await DisplayAlert("Error", "Not signed in", "OK");
			return;
		}

		try
		{
			var profile = new Profile
			{
				Id = _auth.UserId,
				Email = EmailLabel.Text,
				Username = NameEntry.Text,
			};

			if (double.TryParse(WeightEntry.Text, out var w))
				profile.WeightKg = w;

			if (double.TryParse(HeightEntry.Text, out var h))
				profile.HeightCm = h;

			// date of birth and gender
			profile.DateOfBirth = DobPicker.Date;
			if (GenderPicker.SelectedItem is string gsel)
			{
				// normalize display value to stored representation expected by DB (lowercase, underscored)
				profile.Gender = MapDisplayGenderToStored(gsel);
			}

			var (ok, err) = await _auth.UpdateProfileAsync(profile);
			if (!ok)
			{
				await DisplayAlert("Error", "Failed to save profile: " + err, "OK");
			}
			else
			{
				await DisplayAlert("Saved", "Profile saved successfully.", "OK");
				_loadedProfile = profile;
				HomeViewModel.ForgetUserName(); // Home greeting re-reads the new name
				UpdateHeader(profile);
				SetEditing(false);
			}
		}
		catch (Exception ex)
		{
			await DisplayAlert("Error", "Save failed: " + ex.Message, "OK");
		}
	}

	private void OnEditClicked(object? sender, EventArgs e)
	{
		SetEditing(true);
	}

	private void NameEntry_TextChanged(object? sender, TextChangedEventArgs e)
	{
		HeaderNameLabel.Text = string.IsNullOrWhiteSpace(e.NewTextValue) ? "Your name" : e.NewTextValue;
	}

	private void OnCancelClicked(object? sender, EventArgs e)
	{
		SetEditing(false);

		// revert to loaded profile values
		if (_loadedProfile != null)
			ShowProfile(_loadedProfile);
	}

	private async void OnLogoutClicked(object? sender, EventArgs e)
	{
		try
		{
			HomeViewModel.ForgetUserName(); // don't greet the next account with this name
			await AppShell.LogOutAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlert("Error", "Logout failed: " + ex.Message, "OK");
		}
	}
}
