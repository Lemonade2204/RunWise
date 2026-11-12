namespace RunWise.Services;

// The publishable key is meant to be in the app: it only allows what your Row Level Security
// policies allow. Secret keys (Groq, service_role) must never go here; they live in Supabase secrets.
public static class SupabaseConfig
{
    public const string Url = "https://msfowrhtwzlltjszjcqg.supabase.co";
    public const string PublishableKey = "sb_publishable_YITu2bU0pknKgfBqG1Y4mw_LyPf8Jdp";
}
