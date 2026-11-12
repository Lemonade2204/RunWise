using Android.Content;
using Android.Media;

namespace RunWise.Services;

public sealed partial class VoiceCoach
{
    private static AudioFocusRequestClass? _focus;

    // Ask Android to lower (duck) music and podcasts while the coach speaks
    static partial void DuckMusic()
    {
        try
        {
            if (Platform.AppContext.GetSystemService(Context.AudioService) is not AudioManager audio) return;
            var attributes = new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.AssistanceNavigationGuidance)!
                .SetContentType(AudioContentType.Speech)!
                .Build()!;
            _focus = new AudioFocusRequestClass.Builder(AudioFocus.GainTransientMayDuck)
                .SetAudioAttributes(attributes)!
                .Build();
            if (_focus != null) audio.RequestAudioFocus(_focus);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Audio ducking unavailable: {ex.Message}");
        }
    }

    // Give the audio back so the music returns to full volume
    static partial void RestoreMusic()
    {
        try
        {
            if (_focus != null && Platform.AppContext.GetSystemService(Context.AudioService) is AudioManager audio)
                audio.AbandonAudioFocusRequest(_focus);
        }
        catch { }
        _focus = null;
    }
}
