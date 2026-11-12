using System.Globalization;
using RunWise.Services;

namespace RunWise.Controls;

public partial class VoiceCoachSettingsView : ContentView
{
    private static readonly Color Brand = Color.FromArgb("#4A6CF7");
    private static readonly Color Muted = Color.FromArgb("#5B6275");
    private bool _loading;
    private bool _testing;

    public VoiceCoachSettingsView()
    {
        InitializeComponent();
        Refresh();
    }

    public void Refresh()
    {
        _loading = true;
        EnabledSwitch.IsToggled = VoiceCoach.Enabled;
        AiSwitch.IsToggled = VoiceCoach.AiTips;
        _loading = false;
        UpdateInterval();
        UpdateEnabledState();
    }

    private void OnEnabledToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading) return;
        VoiceCoach.Enabled = e.Value;
        UpdateEnabledState();
    }

    private void OnAiToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading) return;
        VoiceCoach.AiTips = e.Value;
    }

    private void OnIntervalTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var km))
        {
            VoiceCoach.IntervalKm = km;
            UpdateInterval();
        }
    }

    // The other options only matter while the coach is on
    private void UpdateEnabledState()
    {
        IntervalSection.Opacity = AiSwitch.Opacity = EnabledSwitch.IsToggled ? 1 : 0.4;
        IntervalSection.IsEnabled = AiSwitch.IsEnabled = EnabledSwitch.IsToggled;
    }

    private void UpdateInterval()
    {
        var km = VoiceCoach.IntervalKm;
        Select(HalfKmPill, HalfKmText, km == 0.5);
        Select(OneKmPill, OneKmText, km == 1.0);
        Select(TwoKmPill, TwoKmText, km == 2.0);
    }

    private static void Select(Border pill, Label text, bool selected)
    {
        pill.BackgroundColor = selected ? Brand : Colors.Transparent;
        text.TextColor = selected ? Colors.White : Muted;
    }

    // Plays a sample split so the user can hear the voice and volume
    private async void OnTestTapped(object? sender, TappedEventArgs e)
    {
        if (_testing) return;
        _testing = true;
        TestLabel.Text = "Speaking…";
        try { await VoiceCoach.TestAsync(); }
        finally
        {
            TestLabel.Text = "▶ Test voice";
            _testing = false;
        }
    }
}
