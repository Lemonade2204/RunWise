using CommunityToolkit.Mvvm.ComponentModel;
using RunWise.Services.InjuryRisk;

namespace RunWise.ViewModels;

// Bindable wrapper around RiskCardModel for the RiskCard control
public partial class RiskCardViewModel : ObservableObject
{
    [ObservableProperty] private string levelText = "—";
    [ObservableProperty] private string scoreText = "";
    [ObservableProperty] private string headline = "Not enough data yet";
    [ObservableProperty] private string tip = "";
    [ObservableProperty] private string confidenceText = "";
    [ObservableProperty] private Color accentColor = Color.FromArgb("#5B6275");
    [ObservableProperty] private Color softColor = Color.FromArgb("#F1F3F8");
    [ObservableProperty] private bool hasFactors;
    [ObservableProperty] private bool hasScore;
    [ObservableProperty] private string accessibilityDescription = "";
    [ObservableProperty] private bool isTappable = true;

    public System.Collections.ObjectModel.ObservableCollection<string> TopFactors { get; } = new();

    public string Disclaimer => RiskGuidance.Disclaimer;

    public RiskCardViewModel() => Apply(null);

    public RiskCardViewModel(RiskAssessment? assessment, bool tappable = true)
    {
        IsTappable = tappable;
        Apply(assessment);
    }

    public void Apply(RiskAssessment? assessment)
    {
        var card = RiskPresentation.Card(assessment);
        LevelText = card.LevelText;
        ScoreText = card.ScoreText;
        HasScore = !string.IsNullOrEmpty(card.ScoreText);
        Headline = card.Headline;
        Tip = card.Tip;
        ConfidenceText = card.ConfidenceText;
        AccentColor = Color.FromArgb(card.AccentHex);
        SoftColor = Color.FromArgb(card.SoftHex);
        AccessibilityDescription = card.AccessibilityDescription + (IsTappable ? " Double tap for details." : "");
        TopFactors.Clear();
        foreach (var f in card.TopFactors) TopFactors.Add(f);
        HasFactors = TopFactors.Count > 0;
    }
}
