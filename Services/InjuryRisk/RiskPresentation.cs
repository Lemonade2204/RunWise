namespace RunWise.Services.InjuryRisk;

// Everything the risk card shows, already formatted. Kept free of MAUI types so the
// LOW / MODERATE / HIGH states can be unit tested; colours are hex strings.
public sealed record RiskCardModel
{
    public string Title { get; init; } = "Injury risk";
    public string LevelText { get; init; } = "";
    public string ScoreText { get; init; } = "";
    public string Headline { get; init; } = "";
    public string Tip { get; init; } = "";
    public IReadOnlyList<string> TopFactors { get; init; } = Array.Empty<string>();
    public string ConfidenceText { get; init; } = "";
    public string AccentHex { get; init; } = "";      // text/icon colour, 4.5:1+ on SoftHex and white
    public string SoftHex { get; init; } = "";        // badge background
    public bool HasEnoughData { get; init; }
    public string AccessibilityDescription { get; init; } = "";
    public string Disclaimer { get; init; } = RiskGuidance.Disclaimer;
}

public static class RiskPresentation
{
    public const int MaxCardFactors = 3;

    public static (string Accent, string Soft) Colors(RiskLevel level) => level switch
    {
        RiskLevel.High => ("#B42318", "#FDECEC"),
        RiskLevel.Moderate => ("#8A5300", "#FFF3D6"),
        _ => ("#1E7A48", "#E4F7EC")
    };

    public static string ConfidenceText(RiskAssessment a) => a.ConfidenceLevel switch
    {
        ConfidenceLevel.High => "High confidence",
        ConfidenceLevel.Medium => a.UsedHeartRate ? "Medium confidence" : "Medium confidence · no heart rate data",
        _ => a.HasEnoughData ? "Low confidence · limited history" : "Low confidence · not enough history"
    };

    public static RiskCardModel Card(RiskAssessment? a)
    {
        if (a == null)
            return new RiskCardModel
            {
                LevelText = "—",
                Headline = "Not enough data yet",
                Tip = "Complete a few runs and RunWise will start checking your training load.",
                AccentHex = "#5B6275",
                SoftHex = "#F1F3F8",
                ConfidenceText = "",
                AccessibilityDescription = "Injury risk: not enough data yet. " + RiskGuidance.Disclaimer
            };

        var (accent, soft) = Colors(a.Level);
        var factors = a.FlaggedFactors.Take(MaxCardFactors).Select(f => f.Name).ToList();
        var headline = RiskGuidance.Headline(a);
        var tip = RiskGuidance.Tip(a);
        var level = RiskGuidance.LevelLabel(a.Level);

        var spoken = $"Injury risk {level}, score {a.Score} out of 100. {headline}. " +
                     (factors.Count > 0 ? $"Main factors: {string.Join(", ", factors)}. " : "") +
                     $"Tip: {tip} {RiskGuidance.Disclaimer}";

        return new RiskCardModel
        {
            LevelText = level,
            ScoreText = a.HasEnoughData ? $"{a.Score}/100" : "",
            Headline = headline,
            Tip = tip,
            TopFactors = factors,
            ConfidenceText = ConfidenceText(a),
            AccentHex = accent,
            SoftHex = soft,
            HasEnoughData = a.HasEnoughData,
            AccessibilityDescription = spoken
        };
    }
}
