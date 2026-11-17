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

	private async void OnForgotPasswordTapped(object? sender, EventArgs e)
	{
		// Prefer the email already entered, otherwise prompt the user
		var current = EmailEntry.Text?.Trim();
		string? email = current;
		if (string.IsNullOrWhiteSpace(email))
		{
			email = await DisplayPromptAsync("Reset password", "Enter your email to receive reset instructions", "Send", "Cancel", "Email", -1, Keyboard.Email);
			if (string.IsNullOrWhiteSpace(email))
				return; // cancelled or empty
		}

		BusyIndicator.IsVisible = true;
		BusyIndicator.IsRunning = true;
		var (success, error) = await _authService.SendPasswordResetAsync(email!);
		BusyIndicator.IsRunning = false;
		BusyIndicator.IsVisible = false;

		if (success)
		{
			// The email has a code (not a link): enter it on the next screen, then choose a new password
			await Navigation.PushAsync(new ResetPasswordPage(email!));
		}
		else
		{
			await DisplayAlertAsync("Password reset failed", error ?? "Please wait a minute and try again.", "OK");
		}
	}
}
