using System.Text.RegularExpressions;

namespace RunWise.Services;

// The checks the Login, Register, Reset password and Run Together forms run before calling the server.
// No MAUI here, so the unit tests check the exact messages the pages show. Each method returns the
// error to show, or null when the input is fine.
public static class FormRules
{
    // ---------- Email ----------

    // Login / forgot password: something@something.xx
    public static bool LooksLikeEmail(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Regex.IsMatch(text, @"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$");

    // Register: the ending must be letters (".com", ".ph")
    public static bool LooksLikeSignUpEmail(string email) =>
        Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[A-Za-z]{2,}$");

    // ---------- Login ----------

    public static string? LoginError(string? email, string? password) =>
        string.IsNullOrEmpty(email?.Trim()) || string.IsNullOrEmpty(password)
            ? "Please enter your email and password"
            : null;

    // The "Reset your password" pop-up
    public static string? ResetEmailError(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "Enter your email address.";
        if (!LooksLikeEmail(email)) return "That doesn't look like an email address. Check for typos.";
        return null;
    }

    // ---------- Register ----------

    public static string? RegisterError(string? fullName, string? email, string? password, string? confirm, bool agreedToTerms)
    {
        var name = fullName?.Trim() ?? "";
        var mail = email?.Trim() ?? "";
        var pass = password ?? "";
        if (name.Length == 0) return "Please enter your full name";
        if (mail.Length == 0) return "Please enter your email address";
        if (!LooksLikeSignUpEmail(mail)) return "Please enter a valid email address";
        if (PasswordRules.Check(pass, mail, name) is string weak) return weak;
        if (pass != (confirm ?? "")) return "Passwords do not match";
        if (!agreedToTerms) return "Please agree to the Terms of Service and Privacy Policy";
        return null;
    }

    // ---------- Reset password ----------

    public const int CodeLength = 6;

    // Only the digits of what was typed or pasted ("123 456" -> "123456")
    public static string CodeDigits(string? typed) => new((typed ?? "").Where(char.IsDigit).ToArray());

    public static string? ResetCodeError(string? typed) =>
        CodeDigits(typed).Length < CodeLength ? "Enter the code from the email." : null;

    public static string? NewPasswordError(string? password, string? confirm, string? email)
    {
        var pass = password ?? "";
        if (PasswordRules.Check(pass, email) is string weak) return weak;
        if (pass != confirm) return "The passwords don't match.";
        return null;
    }

    // ---------- Run Together ----------

    // "k7q-x2m " -> "K7QX2M"
    public static string InviteCode(string? typed) =>
        (typed ?? "").Trim().ToUpperInvariant().Replace("-", "").Replace(" ", "");

    public static string? InviteCodeError(string? typed) =>
        InviteCode(typed).Length != 6 ? "Codes are 6 letters and numbers, like K7QX2M." : null;
}
