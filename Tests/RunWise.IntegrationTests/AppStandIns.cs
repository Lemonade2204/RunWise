// Stand-ins for the few MAUI pieces DietaryProfile reads, so the real allergy filter runs here unchanged:
// the signed-in user's id (SupabaseAuthService via MauiProgram.Services) and the phone's settings (Preferences).
// They live in the app's namespaces, so the linked app file finds them by the same names.

namespace RunWise
{
    public static class MauiProgram
    {
        public static IServiceProvider? Services { get; } = new StandInServices();

        sealed class StandInServices : IServiceProvider
        {
            public object? GetService(Type serviceType) =>
                serviceType == typeof(global::RunWise.Services.SupabaseAuthService)
                    ? global::RunWise.Services.SupabaseAuthService.Current : null;
        }
    }
}

namespace RunWise.Services
{
    public sealed class SupabaseAuthService
    {
        public static readonly SupabaseAuthService Current = new();
        public string? UserId { get; set; } = "test-user";
    }

    public sealed class Preferences
    {
        public static readonly Preferences Default = new();
        readonly Dictionary<string, string> _values = new();
        public string Get(string key, string fallback) => _values.TryGetValue(key, out var v) ? v : fallback;
        public void Set(string key, string value) => _values[key] = value;
    }
}
