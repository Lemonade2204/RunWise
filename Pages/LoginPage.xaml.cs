using System;
using Microsoft.Maui.Controls;
using Microsoft.Maui.ApplicationModel;
using RunWise.Services;

namespace RunWise.Pages;

public partial class LoginPage : ContentPage
{
	private readonly SupabaseAuthService _authService;

	public LoginPage()
	{
		InitializeComponent();
		_authService = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService
			?? throw new InvalidOperationException("SupabaseAuthService is not registered. Register it in MauiProgram.cs");
	}

	private void OnTogglePasswordTapped(object? sender, EventArgs e)
	{
		PasswordEntry.IsPassword = !PasswordEntry.IsPassword;
		EyeIcon.Stroke = PasswordEntry.IsPassword ? Color.FromArgb("#6B7489") : Color.FromArgb("#4A6CF7");
	}

	private async void OnLoginClicked(object? sender, EventArgs e)
	{
		if (!LoginButton.IsEnabled) return;

		ErrorLabel.IsVisible = false;

		var email = EmailEntry.Text?.Trim() ?? string.Empty;
		var password = PasswordEntry.Text ?? string.Empty;
		if (email.Length == 0 || password.Length == 0)
		{
			ErrorLabel.Text = "Please enter your email and password";
			ErrorLabel.IsVisible = true;
			return;
		}

		LoginButton.IsEnabled = false;
		BusyIndicator.IsVisible = true;
		BusyIndicator.IsRunning = true;

		var result = await _authService.SignInAsync(email, password);
		BusyIndicator.IsRunning = false;
		BusyIndicator.IsVisible = false;
		LoginButton.IsEnabled = true;

		if (result.Success)
		{
			// Clean local runs that belong to other users, then show main UI
			try
			{
				var tracker = MauiProgram.Services.GetService(typeof(RunWise.Services.RunTrackerService)) as RunWise.Services.RunTrackerService
					?? new RunWise.Services.RunTrackerService();
				if (!string.IsNullOrEmpty(_authService.UserId))
				{
					await tracker.RemoveLocalRunsNotOwnedAsync(_authService.UserId);
				}
			}
			catch { }

			// First login after confirming the email: create the profile row now
			try { await _authService.EnsureProfileAsync(email); } catch { }

			// Replace the app's MainPage with the AppShell to show the main app UI
			// Ensure this runs on the UI thread to avoid fragment/view attach timing issues on Android
			MainThread.BeginInvokeOnMainThread(() => App.SetRootPage(new AppShell()));
		}
		else if (SupabaseAuthService.IsEmailNotConfirmedError(result.Error))
		{
			ErrorLabel.Text = "Please confirm your email first. Check your inbox (and spam folder).";
			ErrorLabel.IsVisible = true;
			var resend = await DisplayAlert("Email not confirmed",
				$"Open the link we sent to {email} to activate your account. Send the email again?", "Resend", "Cancel");
			if (resend)
			{
				var (ok, err) = await _authService.ResendConfirmationAsync(email);
				await DisplayAlert(ok ? "Sent" : "Couldn't send",
					ok ? "Check your inbox for a new confirmation link." : err ?? "Please try again in a minute.", "OK");
			}
		}
		else
		{
			ErrorLabel.Text = result.Error ?? "Login failed";
			ErrorLabel.IsVisible = true;
		}
	}

	private async void OnRegisterTapped(object? sender, EventArgs e)
	{
		// Push the register page on the navigation stack
		await Navigation.PushAsync(new RegisterPage());
	}

	// Always asks for the email in a pop-up (pre-filled from the login box when that looks like an
	// email), checks it, and sends the code from inside the pop-up so mistakes can be fixed in place.
	private async void OnForgotPasswordTapped(object? sender, EventArgs e)
	{
		var typed = EmailEntry.Text?.Trim();
		var email = await RunWise.Controls.AppSheet.AskAsync(this,
			"Reset your password",
			"Enter the email you signed up with. We'll send you a code to set a new password.",
			"you@example.com",
			"Send code",
			submit: async text =>
			{
				if (string.IsNullOrWhiteSpace(text)) return "Enter your email address.";
				if (!LooksLikeEmail(text)) return "That doesn't look like an email address. Check for typos.";
				var (success, error) = await _authService.SendPasswordResetAsync(text);
				return success ? null : FriendlyResetError(error);
			},
			initialText: LooksLikeEmail(typed) ? typed : "",
			keyboard: Keyboard.Email);

		// null = cancelled. The email has a code (not a link): enter it on the next screen.
		if (email != null)
			await Navigation.PushAsync(new ResetPasswordPage(email));
	}

	private static bool LooksLikeEmail(string? text) =>
		!string.IsNullOrWhiteSpace(text) &&
		System.Text.RegularExpressions.Regex.IsMatch(text, @"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$");

	// Supabase's messages are technical; say what to do instead
	private static string FriendlyResetError(string? error)
	{
		var e = error ?? "";
		if (e.Contains("invalid format", StringComparison.OrdinalIgnoreCase) || e.Contains("validate email", StringComparison.OrdinalIgnoreCase))
			return "That doesn't look like an email address. Check for typos.";
		if (e.Contains("rate", StringComparison.OrdinalIgnoreCase) || e.Contains("seconds", StringComparison.OrdinalIgnoreCase))
			return "A code was sent a moment ago. Wait a minute, then try again.";
		return string.IsNullOrWhiteSpace(error) ? "Couldn't send the code. Check your connection and try again." : error!;
	}
}
