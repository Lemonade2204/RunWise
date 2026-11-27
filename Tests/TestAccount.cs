using System.Text.Json;

namespace RunWise.Testing;

// The RunWise account the login and backend tests sign in with.
// Read from the RUNWISE_TEST_EMAIL / RUNWISE_TEST_PASSWORD environment variables when they're set,
// otherwise from Tests/test-account.json:
//   { "email": "you@example.com", "password": "..." }
// test-account.json is git-ignored (Tests/.gitignore) so the password never gets committed or pushed.
// Shared by RunWise.UITests and RunWise.IntegrationTests (linked into both projects).
public static class TestAccount
{
    public const string FileName = "test-account.json";

    public static string? Email => Env("RUNWISE_TEST_EMAIL") ?? FromFile.Email;
    public static string? Password => Env("RUNWISE_TEST_PASSWORD") ?? FromFile.Password;

    // A second account, only for Run Together (INT-014): the friend who joins the challenge.
    // "friendEmail" / "friendPassword" in test-account.json, or RUNWISE_FRIEND_EMAIL / RUNWISE_FRIEND_PASSWORD.
    public static string? FriendEmail => Env("RUNWISE_FRIEND_EMAIL") ?? FromFile.FriendEmail;
    public static string? FriendPassword => Env("RUNWISE_FRIEND_PASSWORD") ?? FromFile.FriendPassword;

    static string? Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    sealed record Account(string? Email, string? Password, string? FriendEmail = null, string? FriendPassword = null);

    static Account FromFile => _file ??= Load();
    static Account? _file;

    // Looks in each folder above the test's bin folder for Tests/test-account.json
    static Account Load()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (var path in new[] { Path.Combine(dir.FullName, FileName), Path.Combine(dir.FullName, "Tests", FileName) })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    string? Get(string key) =>
                        doc.RootElement.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } s ? s : null;
                    return new Account(Get("email"), Get("password"), Get("friendEmail"), Get("friendPassword"));
                }
                catch (JsonException) { return new Account(null, null); }
            }
        }
        return new Account(null, null);
    }
}
