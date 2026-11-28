using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Personalization;

/// <summary>
/// Накладывает только подтверждённые пользователем локальные замены поверх
/// обычного решения распознавания. Явные исключения и правила имеют приоритет.
/// </summary>
internal sealed class LearnedCorrectionResolver
{
    private readonly LearningSignalStore _store;
    private readonly LayoutMapper _layoutMapper = new();

    public LearnedCorrectionResolver(LearningSignalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public CorrectionDecision Resolve(
        CorrectionDecision baseDecision,
        string? application)
    {
        ArgumentNullException.ThrowIfNull(baseDecision);

        if (baseDecision.Classification.Kind is
            TokenKind.UserExcludedWord or TokenKind.UserRule)
        {
            return baseDecision;
        }

        if (_store.TryGetLearnedReplacement(
                baseDecision.Original,
                application,
                out var learned))
        {
            var replacement =
                _layoutMapper.ConvertLayout(baseDecision.Original);
            if (!string.Equals(
                    replacement,
                    baseDecision.Original,
                    StringComparison.Ordinal) &&
                string.Equals(
                    replacement,
                    learned.ReplacementToken,
                    StringComparison.OrdinalIgnoreCase))
            {
                return CreateLearnedReplacementDecision(
                    baseDecision,
                    replacement,
                    learned.TargetLanguage);
            }
        }

        if (baseDecision.Action == RecognitionAction.Convert &&
            _store.ShouldKeepLearnedReplacementOutput(
                baseDecision.Original,
                baseDecision.Replacement,
                application))
        {
            return CreateProtectedOutputDecision(baseDecision);
        }

        return baseDecision;
    }

    public bool HasCandidate(CorrectionDecision baseDecision)
    {
        ArgumentNullException.ThrowIfNull(baseDecision);
        return baseDecision.Classification.Kind is not
                   (TokenKind.UserExcludedWord or TokenKind.UserRule) &&
               _store.HasEnabledLearnedDecisionForToken(
                   baseDecision.Original);
    }

    private static CorrectionDecision CreateLearnedReplacementDecision(
        CorrectionDecision baseDecision,
        string replacement,
        DetectedLanguage targetLanguage) =>
        baseDecision with
        {
            Action = RecognitionAction.Convert,
            Replacement = replacement,
            TargetLanguage = targetLanguage,
            OriginalScore = 0,
            ReplacementScore = 100,
            Confidence = 100,
            Reason = "LearnedReplacement",
            OriginalHeuristicScore = 0,
            ReplacementHeuristicScore = 100,
            OriginalNGramScore = 0,
            ReplacementNGramScore = 100,
            OriginalFrequencyScore = 0,
            ReplacementFrequencyScore = 0
        };

    private static CorrectionDecision CreateProtectedOutputDecision(
        CorrectionDecision baseDecision) =>
        baseDecision with
        {
            Action = RecognitionAction.Keep,
            OriginalScore = 100,
            ReplacementScore = 0,
            Confidence = 100,
            Reason = "LearnedReplacementOutput",
            OriginalHeuristicScore = 100,
            ReplacementHeuristicScore = 0,
            OriginalNGramScore = 100,
            ReplacementNGramScore = 0,
            OriginalFrequencyScore = 0,
            ReplacementFrequencyScore = 0
        };
}
