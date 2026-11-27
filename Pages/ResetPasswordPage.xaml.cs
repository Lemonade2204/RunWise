using RunWise.Services;

namespace RunWise.Pages;

// "Forgot password?" flow: the email contains a code (no link to open), the user types it here,
// then picks a new password. Verifying the code signs them in, so they land in the app afterwards.
public partial class ResetPasswordPage : ContentPage
{
    private readonly SupabaseAuthService _auth;
    private readonly string _email;

    public ResetPasswordPage(string email)
    {
        InitializeComponent();
        _auth = MauiProgram.Services.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService
            ?? throw new InvalidOperationException("SupabaseAuthService is not registered.");
        _email = email.Trim();
        CodeSentLabel.Text = $"We sent a reset code to {_email}. Enter it below. Check your spam folder if it isn't in your inbox.";
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (CodeStep.IsVisible) CodeEntry.Focus();
    }

    private async void OnBackTapped(object? sender, EventArgs e) => await Navigation.PopAsync();

    // ---------- Step 1: code ----------

    private async void OnVerifyClicked(object? sender, EventArgs e)
    {
        if (!VerifyButton.IsEnabled) return;
        CodeErrorLabel.IsVisible = false;

        var code = FormRules.CodeDigits(CodeEntry.Text);
        if (FormRules.ResetCodeError(code) is string codeError)
        {
            ShowError(CodeErrorLabel, codeError);
            return;
        }

        SetBusy(true, VerifyButton);
        try
        {
            var (ok, err) = await _auth.VerifyRecoveryCodeAsync(_email, code);
            if (!ok)
            {
                ShowError(CodeErrorLabel, err ?? "That code didn't work.");
                return;
            }
            CodeStep.IsVisible = false;
            PasswordStep.IsVisible = true;
            NewPasswordEntry.Focus();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ResetPassword] verify failed: {ex}");
            ShowError(CodeErrorLabel, "Couldn't check the code. Check your connection and try again.");
        }
        finally
        {
            SetBusy(false, VerifyButton);
        }
    }

    private async void OnResendTapped(object? sender, EventArgs e)
    {
        ResendLabel.IsEnabled = false;
        try
        {
            var (ok, err) = await _auth.SendPasswordResetAsync(_email);
            await DisplayAlertAsync(ok ? "Code sent" : "Couldn't send",
                ok ? $"A new code is on its way to {_email}. Use the newest email."
                   : err ?? "Please wait a minute and try again.", "OK");
        }
        finally
        {
            ResendLabel.IsEnabled = true;
        }
    }

    // ---------- Step 2: new password ----------

    // Shows or hides both password fields together
    private void OnTogglePasswordTapped(object? sender, EventArgs e)
    {
        var hide = !NewPasswordEntry.IsPassword;
        NewPasswordEntry.IsPassword = hide;
        ConfirmPasswordEntry.IsPassword = hide;
        EyeIcon.Stroke = hide ? Color.FromArgb("#6B7489") : Color.FromArgb("#4A6CF7");
    }

    private async void OnSavePasswordClicked(object? sender, EventArgs e)
    {
        if (!SaveButton.IsEnabled) return;
        PasswordErrorLabel.IsVisible = false;

        var password = NewPasswordEntry.Text ?? "";
        if (FormRules.NewPasswordError(password, ConfirmPasswordEntry.Text, _email) is string invalid)
        {
            ShowError(PasswordErrorLabel, invalid);
            return;
        }

        SetBusy(true, SaveButton);
        try
        {
            var (ok, err) = await _auth.UpdatePasswordAsync(password);
            if (!ok)
            {
                ShowError(PasswordErrorLabel, err ?? "Couldn't change the password.");
                return;
            }

            await DisplayAlertAsync("Password changed", "Your new password is saved. You're now signed in.", "OK");

            // Same clean-up as a normal log in, then open the app
            try
            {
                var tracker = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
                if (!string.IsNullOrEmpty(_auth.UserId)) await tracker.RemoveLocalRunsNotOwnedAsync(_auth.UserId);
                await _auth.EnsureProfileAsync(_email);
            }
            catch { }
            MainThread.BeginInvokeOnMainThread(() => App.SetRootPage(new AppShell()));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ResetPassword] update failed: {ex}");
            ShowError(PasswordErrorLabel, "Couldn't save the password. Check your connection and try again.");
        }
        finally
        {
            SetBusy(false, SaveButton);
        }
    }

    // ---------- Helpers ----------

    private static void ShowError(Label label, string text)
    {
        label.Text = text;
        label.IsVisible = true;
    }

    private void SetBusy(bool busy, Button button)
    {
        button.IsEnabled = !busy;
        BusyIndicator.IsVisible = BusyIndicator.IsRunning = busy;
    }
}
