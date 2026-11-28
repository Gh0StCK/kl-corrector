using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Core.Recognition;

public sealed record CorrectionDecision(
    RecognitionAction Action,
    string Original,
    string Replacement,
    DetectedLanguage TargetLanguage,
    double OriginalScore,
    double ReplacementScore,
    double Confidence,
    string Reason,
    TokenClassification Classification,
    double OriginalHeuristicScore,
    double ReplacementHeuristicScore,
    double OriginalNGramScore,
    double ReplacementNGramScore,
    double OriginalFrequencyScore,
    double ReplacementFrequencyScore)
{
    // Evidence reuses already computed scores; it never changes the decision.
    public RecognitionDecisionEvidence? DiagnosticEvidence { get; init; }
    public CorrectionDecision? DiagnosticLayoutCandidate { get; init; }

    // Also needed for punctuation disambiguation when diagnostics are excluded.
    public bool OriginalIsKnownWord { get; init; }
    public bool ReplacementIsKnownWord { get; init; }

    public bool ShouldCorrect => Action == RecognitionAction.Convert;

    public double ScoreDifference => ReplacementScore - OriginalScore;
}

public sealed record RecognitionDecisionEvidence(
    bool OriginalKnownWord,
    bool ReplacementKnownWord,
    double MinimumReplacementScore,
    double MinimumScoreDifference,
    LanguageSwitcher.Core.LanguageData.ContextualRecognitionThresholdData ContextualThresholds,
    LanguageSwitcher.Core.LanguageData.KnownWordRecognitionThresholdData? KnownWordThresholds,
    LanguageSwitcher.Core.LanguageData.StandaloneLayoutKeyThresholdData LayoutKeyThresholds,
    bool UserThresholdOverride);
