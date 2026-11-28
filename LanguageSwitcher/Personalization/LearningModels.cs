using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Personalization;

public sealed record LearningUndoSignal(
    string Token,
    DetectedLanguage SourceLanguage,
    DetectedLanguage TargetLanguage,
    string? Application,
    int UndoCount,
    int SessionCount,
    Guid LastSessionId,
    DateTimeOffset FirstObservedAt,
    DateTimeOffset LastObservedAt);

public sealed record LearningManualCorrectionSignal(
    string InputToken,
    string ReplacementToken,
    DetectedLanguage SourceLanguage,
    DetectedLanguage TargetLanguage,
    string? Application,
    int CorrectionCount,
    int SessionCount,
    Guid LastSessionId,
    DateTimeOffset FirstObservedAt,
    DateTimeOffset LastObservedAt);

public enum LearnedDecisionState
{
    Proposed,
    Enabled,
    Disabled,
    Dismissed
}

public sealed record LearnedSuppressionDecision(
    string Token,
    DetectedLanguage SourceLanguage,
    DetectedLanguage TargetLanguage,
    string? Application,
    int EvidenceCount,
    int SessionCount,
    LearnedDecisionState State,
    bool NotificationPending,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record LearnedReplacementDecision(
    string InputToken,
    string ReplacementToken,
    DetectedLanguage SourceLanguage,
    DetectedLanguage TargetLanguage,
    string Application,
    int EvidenceCount,
    int SessionCount,
    LearnedDecisionState State,
    bool NotificationPending,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record LearningDataSnapshot(
    IReadOnlyList<LearningUndoSignal> UndoSignals,
    IReadOnlyList<LearningManualCorrectionSignal> ManualCorrectionSignals,
    IReadOnlyList<LearnedSuppressionDecision> LearnedDecisions,
    IReadOnlyList<LearnedReplacementDecision> LearnedReplacementDecisions)
{
    public static LearningDataSnapshot Empty { get; } =
        new(
            Array.Empty<LearningUndoSignal>(),
            Array.Empty<LearningManualCorrectionSignal>(),
            Array.Empty<LearnedSuppressionDecision>(),
            Array.Empty<LearnedReplacementDecision>());

    public LearningDataSnapshot(
        IReadOnlyList<LearningUndoSignal> undoSignals)
        : this(
            undoSignals,
            Array.Empty<LearningManualCorrectionSignal>(),
            Array.Empty<LearnedSuppressionDecision>(),
            Array.Empty<LearnedReplacementDecision>())
    {
    }

    public LearningDataSnapshot(
        IReadOnlyList<LearningUndoSignal> undoSignals,
        IReadOnlyList<LearnedSuppressionDecision> learnedDecisions)
        : this(
            undoSignals,
            Array.Empty<LearningManualCorrectionSignal>(),
            learnedDecisions,
            Array.Empty<LearnedReplacementDecision>())
    {
    }

    public LearningDataSnapshot(
        IReadOnlyList<LearningUndoSignal> undoSignals,
        IReadOnlyList<LearningManualCorrectionSignal> manualCorrectionSignals,
        IReadOnlyList<LearnedSuppressionDecision> learnedDecisions)
        : this(
            undoSignals,
            manualCorrectionSignals,
            learnedDecisions,
            Array.Empty<LearnedReplacementDecision>())
    {
    }
}
