namespace RunWise.Services;

// What a new password must meet (sign-up and password reset): at least 8 characters, letters and
// numbers, and nothing easy to guess such as 123456789, "password1" or the runner's own name/email.
public static class PasswordRules
{
    public const int MinLength = 8;

    public const string Hint = "At least 8 characters, with letters and numbers. Avoid easy ones like 123456789.";

    // The most used passwords (from public breach lists), compared in lowercase
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "password12", "password123", "password1234", "passw0rd", "p@ssword", "p@ssw0rd",
        "12345678", "123456789", "1234567890", "0123456789", "87654321", "987654321", "11111111", "00000000",
        "qwerty12", "qwerty123", "qwerty1234", "qwertyuiop", "1qaz2wsx", "1q2w3e4r", "1q2w3e4r5t", "zaq12wsx",
        "abc12345", "abcd1234", "abcdefgh", "a1b2c3d4", "aa123456", "asdf1234", "asdfghjkl", "iloveyou", "iloveyou1",
        "letmein1", "welcome1", "welcome123", "admin123", "admin1234", "administrator", "monkey123", "dragon123",
        "football", "football1", "baseball", "basketball", "superman", "batman123", "sunshine", "sunshine1",
        "princess", "princess1", "trustno1", "starwars", "whatever", "freedom1", "shadow123", "master123",
        "computer", "internet", "michael1", "jennifer", "changeme", "changeme1", "secret123", "test1234",
        "testing123", "runwise", "runwise1", "runwise123", "running1", "runner123", "iloveyou2", "mahalkita",
        "mahalkoikaw", "pilipinas", "philippines", "123qweasd", "qweasdzxc", "1234qwer", "q1w2e3r4"
    };

    // An error to show, or null when the password is fine
    public static string? Check(string password, string? email = null, string? name = null)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return $"Use at least {MinLength} characters for your password.";
        if (password.Trim().Length != password.Length)
            return "Your password can't start or end with a space.";

        var lower = password.ToLowerInvariant();
        if (Common.Contains(lower) || IsOneCharacter(lower) || IsSequence(lower) || IsRepeatedChunk(lower))
            return "That password is too easy to guess. Try a mix of words and numbers only you would know.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "Use both letters and numbers in your password.";

        // their own email or name (with or without a few digits) is guessable
        var core = new string(lower.Where(char.IsLetter).ToArray());
        var emailName = email?.Split('@')[0].ToLowerInvariant();
        if (!string.IsNullOrEmpty(emailName) && emailName.Length >= 4
            && (lower.Contains(emailName) || core == new string(emailName.Where(char.IsLetter).ToArray())))
            return "Don't use your email address in your password.";
        foreach (var part in (name ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (part.Length >= 4 && core == part)
                return "Don't use your name as your password.";

        return null;
    }

    // "aaaaaaaa"
    private static bool IsOneCharacter(string s) => s.Distinct().Count() == 1;

    // "12345678", "98765432", "abcdefgh" (each character one step from the last)
    private static bool IsSequence(string s)
    {
        int up = 0, down = 0;
        for (var i = 1; i < s.Length; i++)
        {
            var step = s[i] - s[i - 1];
            if (step == 1) up++;
            else if (step == -1) down++;
        }
        return up == s.Length - 1 || down == s.Length - 1;
    }

    // "abcabcabc", "12121212": a short piece typed over and over
    private static bool IsRepeatedChunk(string s)
    {
        for (var size = 1; size <= s.Length / 2; size++)
        {
            if (s.Length % size != 0) continue;
            var chunk = s[..size];
            if (Enumerable.Range(0, s.Length / size).All(i => s.Substring(i * size, size) == chunk)) return true;
        }
        return false;
    }
}
