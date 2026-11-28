using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Personalization;

/// <summary>
/// Неизменяемые рабочие индексы подтверждённых решений персонализации.
/// Файл learning.json и пользовательские модели остаются источником данных.
/// </summary>
internal sealed class LearningDecisionIndex
{
    private readonly HashSet<SuppressionKey> _suppressions;
    private readonly Dictionary<
        ReplacementKey,
        LearnedReplacementDecision> _replacements;
    private readonly HashSet<ReplacementOutputKey> _replacementOutputs;
    private readonly HashSet<string> _replacementTokens;

    private LearningDecisionIndex(
        HashSet<SuppressionKey> suppressions,
        Dictionary<
            ReplacementKey,
            LearnedReplacementDecision> replacements,
        HashSet<ReplacementOutputKey> replacementOutputs,
        HashSet<string> replacementTokens)
    {
        _suppressions = suppressions;
        _replacements = replacements;
        _replacementOutputs = replacementOutputs;
        _replacementTokens = replacementTokens;
    }

    public static LearningDecisionIndex Empty { get; } =
        Create(LearningDataSnapshot.Empty);

    public static LearningDecisionIndex Create(
        LearningDataSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var suppressions = new HashSet<SuppressionKey>();
        var replacements =
            new Dictionary<
                ReplacementKey,
                LearnedReplacementDecision>();
        var replacementOutputs =
            new HashSet<ReplacementOutputKey>();
        var replacementTokens =
            new HashSet<string>(StringComparer.Ordinal);

        foreach (var decision in snapshot.LearnedDecisions)
        {
            if (decision.State == LearnedDecisionState.Enabled)
            {
                suppressions.Add(new SuppressionKey(
                    decision.Token,
                    decision.TargetLanguage,
                    decision.Application));
            }
        }

        foreach (var decision in snapshot.LearnedReplacementDecisions)
        {
            if (decision.State != LearnedDecisionState.Enabled)
            {
                continue;
            }

            replacementTokens.Add(decision.InputToken);
            replacementTokens.Add(decision.ReplacementToken);
            replacements.TryAdd(
                new ReplacementKey(
                    decision.InputToken,
                    decision.Application),
                decision);
            replacementOutputs.Add(new ReplacementOutputKey(
                decision.ReplacementToken,
                decision.InputToken,
                decision.Application));
        }

        return new LearningDecisionIndex(
            suppressions,
            replacements,
            replacementOutputs,
            replacementTokens);
    }

    public bool Suppresses(
        string token,
        DetectedLanguage targetLanguage,
        string? application) =>
        _suppressions.Contains(
            new SuppressionKey(
                token,
                targetLanguage,
                application));

    public bool TryGetReplacement(
        string inputToken,
        string? application,
        out LearnedReplacementDecision decision) =>
        _replacements.TryGetValue(
            new ReplacementKey(inputToken, application),
            out decision!);

    public bool ContainsReplacementToken(string token) =>
        _replacementTokens.Contains(token);

    public bool ProtectsReplacementOutput(
        string outputToken,
        string inputToken,
        string? application) =>
        _replacementOutputs.Contains(
            new ReplacementOutputKey(
                outputToken,
                inputToken,
                application));

    private readonly record struct SuppressionKey(
        string Token,
        DetectedLanguage TargetLanguage,
        string? Application);

    private readonly record struct ReplacementKey(
        string InputToken,
        string? Application);

    private readonly record struct ReplacementOutputKey(
        string OutputToken,
        string InputToken,
        string? Application);
}
