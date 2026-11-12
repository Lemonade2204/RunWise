using System;
using Microsoft.Maui.Controls;
using RunWise.Services;

namespace RunWise.Pages;

public partial class RegisterPage : ContentPage
{
    private readonly SupabaseAuthService _authService;

    public RegisterPage()
    {
        InitializeComponent();
        _authService = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService
            ?? throw new InvalidOperationException("SupabaseAuthService is not registered. Register it in MauiProgram.cs");
    }

    private async void OnBackTapped(object? sender, EventArgs e)
    {
        try { await Navigation.PopAsync(); } catch { }
    }

    // Shows or hides both password fields together
    private void OnTogglePasswordTapped(object? sender, EventArgs e)
    {
        var hide = !PasswordEntry.IsPassword;
        PasswordEntry.IsPassword = hide;
        ConfirmEntry.IsPassword = hide;
        EyeIcon.Stroke = hide ? Color.FromArgb("#6B7489") : Color.FromArgb("#4A6CF7");
    }

    // Catches typos like "name@gmail" or "name gmail.com". Whether the address really exists
    // is checked by the confirmation email, not here.
    private static bool LooksLikeEmail(string email) =>
        System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[A-Za-z]{2,}$");

    private void ShowError(string message)
    {
        ErrorLabel.Text = message;
        ErrorLabel.IsVisible = true;
    }

    private async void OnRegisterClicked(object? sender, EventArgs e)
    {
        ErrorLabel.IsVisible = false;

        var fullName = NameEntry.Text?.Trim() ?? string.Empty;
        var email = EmailEntry.Text?.Trim() ?? string.Empty;
        var password = PasswordEntry.Text ?? string.Empty;
        var confirm = ConfirmEntry.Text ?? string.Empty;

        if (fullName.Length == 0) { ShowError("Please enter your full name"); return; }
        if (email.Length == 0) { ShowError("Please enter your email address"); return; }
        if (!LooksLikeEmail(email)) { ShowError("Please enter a valid email address"); return; }
        if (password != confirm) { ShowError("Passwords do not match"); return; }
        if (!TermsCheckBox.IsChecked) { ShowError("Please agree to the Terms of Service and Privacy Policy"); return; }

        CreateButton.IsEnabled = false;
        BusyIndicator.IsVisible = true;
        BusyIndicator.IsRunning = true;

        try
        {

            var result = await _authService.SignUpAsync(email, password, fullName);

            if (result.Success && result.AccessToken == null)
            {
                // "Confirm email" is on: Supabase emailed a code. The account can't be used until it's entered.
                ShowCodeStep(email);
            }
            else if (result.Success)
            {
                // Try to create the profile row in Supabase (non-fatal)
                try
                {
                    var (ok, err) = await _authService.CreateProfileAsync(email, fullName);
                    if (!ok)
                    {
                        // non-fatal: show message but still return to login
                        await Application.Current.MainPage.DisplayAlert("Profile", "Profile creation warning: " + err, "OK");
                    }
                }
                catch (Exception ex)
                {
                    // Non-fatal: report error to the user but continue to login
                    await Application.Current.MainPage.DisplayAlert("Profile", "Profile creation error: " + ex.Message, "OK");
                }

                // After successful register, pop back to the LoginPage and show confirmation
                await Navigation.PopAsync();
                await DisplayAlert("Registered", "Registration successful. Please log in.", "OK");
            }
            else
            {
                ErrorLabel.Text = result.Error ?? "Registration failed";
                ErrorLabel.IsVisible = true;
            }
        }
        catch (Exception ex)
        {
            // TEMPORARY: verbose error detail so we can see the real cause.
            // Revert to a friendly generic message once the issue is diagnosed.
            var detail = ex.InnerException != null
                ? $"{ex.GetType().Name}: {ex.Message} | Inner: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}"
                : $"{ex.GetType().Name}: {ex.Message}";

            System.Diagnostics.Debug.WriteLine($"[RegisterPage] Registration failed: {ex}");

            ErrorLabel.Text = detail;
            ErrorLabel.IsVisible = true;
        }
        finally
        {
            CreateButton.IsEnabled = true;
            BusyIndicator.IsRunning = false;
            BusyIndicator.IsVisible = false;
        }
    }

    // ================= Step 2: email confirmation code =================

    private string _pendingEmail = "";

    private void ShowCodeStep(string email)
    {
        _pendingEmail = email;
        CodeSentLabel.Text = $"We sent a code to {email}. Enter it below to finish creating your account. Check your spam folder if it isn't in your inbox.";
        CodeEntry.Text = "";
        CodeErrorLabel.IsVisible = false;
        DetailsStep.IsVisible = false;
        LoginLinkRow.IsVisible = false;
        CodeStep.IsVisible = true;
        CodeEntry.Focus();
    }

    private void OnChangeEmailTapped(object? sender, EventArgs e)
    {
        CodeStep.IsVisible = false;
        DetailsStep.IsVisible = true;
        LoginLinkRow.IsVisible = true;
        EmailEntry.Focus();
    }

    private async void OnVerifyClicked(object? sender, EventArgs e)
    {
        CodeErrorLabel.IsVisible = false;
        var code = new string((CodeEntry.Text ?? "").Where(char.IsDigit).ToArray());
        if (code.Length < 6)
        {
            CodeErrorLabel.Text = "Enter the code from the email";
            CodeErrorLabel.IsVisible = true;
            return;
        }

        VerifyButton.IsEnabled = false;
        BusyIndicator.IsVisible = BusyIndicator.IsRunning = true;
        try
        {
            var (ok, err) = await _authService.VerifyEmailCodeAsync(_pendingEmail, code);
            if (!ok)
            {
                CodeErrorLabel.Text = err ?? "Verification failed";
                CodeErrorLabel.IsVisible = true;
                return;
            }

            // Email confirmed and signed in: create the profile row, then open the app
            try { await _authService.EnsureProfileAsync(_pendingEmail); } catch { }
            MainThread.BeginInvokeOnMainThread(() => Application.Current!.MainPage = new AppShell());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[RegisterPage] Verify failed: {ex}");
            CodeErrorLabel.Text = "Couldn't verify the code. Check your connection and try again.";
            CodeErrorLabel.IsVisible = true;
        }
        finally
        {
            VerifyButton.IsEnabled = true;
            BusyIndicator.IsVisible = BusyIndicator.IsRunning = false;
        }
    }

    private async void OnResendTapped(object? sender, EventArgs e)
    {
        ResendLabel.IsEnabled = false;
        var (ok, err) = await _authService.ResendConfirmationAsync(_pendingEmail);
        CodeErrorLabel.Text = ok ? "A new code is on its way." : err ?? "Couldn't resend. Please wait a minute and try again.";
        CodeErrorLabel.TextColor = ok ? Color.FromArgb("#16A34A") : Color.FromArgb("#E5484D");
        CodeErrorLabel.IsVisible = true;
        // Supabase only allows a resend about once a minute
        await Task.Delay(TimeSpan.FromSeconds(60));
        ResendLabel.IsEnabled = true;
        CodeErrorLabel.TextColor = Color.FromArgb("#E5484D");
    }
}
