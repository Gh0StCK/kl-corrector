using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Tests;

internal enum RecognitionFailureCause
{
    TokenExtractionChanged,
    ExcludedAsCodeOrCommand,
    ExcludedAsTooShort,
    ExcludedAsMixedIdentifier,
    ExcludedAsMixedAlphabet,
    ExcludedAsNonWord,
    ExcludedAsStructuredToken,
    ExcludedAsContainingDigits,
    ExcludedByOtherSafetyRule,
    ReplacementScoreBelowThreshold,
    ScoreDifferenceBelowThreshold,
    ConflictingStructuralEvidence,
    OriginalCandidatePreferred,
    IncorrectReplacement,
    Other
}

internal sealed record RecognitionFailureGroupMetrics(
    int ExpectedConversions,
    int CorrectConversions,
    int Failures)
{
    public double Recall =>
        ExpectedConversions == 0
            ? 1
            : (double)CorrectConversions / ExpectedConversions;
}

internal sealed record RecognitionFailureSlice(
    int CorpusSize,
    int ExpectedConversions,
    int CorrectConversions,
    int Failures,
    IReadOnlyDictionary<RecognitionFailureCause, int> Causes,
    IReadOnlyDictionary<string, RecognitionFailureGroupMetrics> Directions,
    IReadOnlyDictionary<string, RecognitionFailureGroupMetrics> LengthBands)
{
    public double Recall =>
        ExpectedConversions == 0
            ? 1
            : (double)CorrectConversions / ExpectedConversions;
}

internal sealed record RecognitionFailureReport(
    RecognitionFailureSlice All,
    RecognitionFailureSlice Tuning,
    RecognitionFailureSlice Validation);

internal static class RecognitionFailureAnalyzer
{
    public static RecognitionFailureReport Analyze(
        DecisionEngine engine,
        RecognitionCorpusSplit corpus)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(corpus);

        return new RecognitionFailureReport(
            AnalyzeSlice(engine, corpus.All),
            AnalyzeSlice(engine, corpus.Tuning),
            AnalyzeSlice(engine, corpus.Validation));
    }

    public static string FormatSummary(
        string name,
        RecognitionFailureSlice slice) =>
        $"{name}: corpus={slice.CorpusSize}, " +
        $"expected-convert={slice.ExpectedConversions}, " +
        $"correct={slice.CorrectConversions}, " +
        $"failures={slice.Failures}, " +
        $"recall={slice.Recall:P1}";

    private static RecognitionFailureSlice AnalyzeSlice(
        DecisionEngine engine,
        IReadOnlyList<RecognitionCorpusEntry> corpus)
    {
        var mapper = new LayoutMapper();
        var expectedConversions = 0;
        var correctConversions = 0;
        var causes = new Dictionary<RecognitionFailureCause, int>();
        var directions = new Dictionary<string, FailureGroupCounter>(
            StringComparer.OrdinalIgnoreCase);
        var lengthBands = new Dictionary<string, FailureGroupCounter>(
            StringComparer.Ordinal);

        foreach (var entry in corpus.Where(entry =>
                     entry.ExpectedAction ==
                     ExpectedRecognitionAction.Convert))
        {
            expectedConversions++;
            var direction = GetCounter(directions, entry.Direction);
            var lengthBand = GetCounter(
                lengthBands,
                GetLengthBand(entry.ExpectedReplacement!.Length));
            direction.ExpectedConversions++;
            lengthBand.ExpectedConversions++;

            var decision = engine.Evaluate(entry.Input);
            if (decision.Action == RecognitionAction.Convert &&
                string.Equals(
                    decision.Replacement,
                    entry.ExpectedReplacement,
                    StringComparison.Ordinal))
            {
                correctConversions++;
                direction.CorrectConversions++;
                lengthBand.CorrectConversions++;
                continue;
            }

            direction.Failures++;
            lengthBand.Failures++;
            var cause = ClassifyFailure(
                mapper,
                entry,
                decision);
            causes[cause] = causes.GetValueOrDefault(cause) + 1;
        }

        return new RecognitionFailureSlice(
            corpus.Count,
            expectedConversions,
            correctConversions,
            expectedConversions - correctConversions,
            causes,
            directions.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToMetrics(),
                StringComparer.OrdinalIgnoreCase),
            lengthBands.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToMetrics(),
                StringComparer.Ordinal));
    }

    private static RecognitionFailureCause ClassifyFailure(
        LayoutMapper mapper,
        RecognitionCorpusEntry entry,
        CorrectionDecision decision)
    {
        if (!string.Equals(
                mapper.ConvertLayout(decision.Original),
                entry.ExpectedReplacement,
                StringComparison.Ordinal))
        {
            return RecognitionFailureCause.TokenExtractionChanged;
        }

        if (decision.Classification.IsExcluded)
        {
            return decision.Classification.Kind switch
            {
                TokenKind.CodeOrCommand =>
                    RecognitionFailureCause.ExcludedAsCodeOrCommand,
                TokenKind.TooShort =>
                    RecognitionFailureCause.ExcludedAsTooShort,
                TokenKind.MixedIdentifier =>
                    RecognitionFailureCause.ExcludedAsMixedIdentifier,
                TokenKind.MixedAlphabet =>
                    RecognitionFailureCause.ExcludedAsMixedAlphabet,
                TokenKind.NonWord =>
                    RecognitionFailureCause.ExcludedAsNonWord,
                TokenKind.Url or TokenKind.Email or TokenKind.FilePath =>
                    RecognitionFailureCause.ExcludedAsStructuredToken,
                TokenKind.ContainsDigits =>
                    RecognitionFailureCause.ExcludedAsContainingDigits,
                _ => RecognitionFailureCause.ExcludedByOtherSafetyRule
            };
        }

        if (decision.Action == RecognitionAction.Convert)
        {
            return RecognitionFailureCause.IncorrectReplacement;
        }

        return decision.Reason switch
        {
            "ReplacementScoreBelowThreshold" =>
                RecognitionFailureCause.ReplacementScoreBelowThreshold,
            "ScoreDifferenceBelowThreshold" =>
                RecognitionFailureCause.ScoreDifferenceBelowThreshold,
            "ConflictingStructuralEvidence" =>
                RecognitionFailureCause.ConflictingStructuralEvidence,
            "OriginalCandidate" =>
                RecognitionFailureCause.OriginalCandidatePreferred,
            _ => RecognitionFailureCause.Other
        };
    }

    private static FailureGroupCounter GetCounter(
        IDictionary<string, FailureGroupCounter> counters,
        string group)
    {
        if (!counters.TryGetValue(group, out var counter))
        {
            counter = new FailureGroupCounter();
            counters.Add(group, counter);
        }

        return counter;
    }

    private static string GetLengthBand(int length) =>
        length switch
        {
            <= 2 => "1-2",
            3 => "3",
            <= 5 => "4-5",
            <= 8 => "6-8",
            _ => "9+"
        };

    private sealed class FailureGroupCounter
    {
        public int ExpectedConversions { get; set; }

        public int CorrectConversions { get; set; }

        public int Failures { get; set; }

        public RecognitionFailureGroupMetrics ToMetrics() =>
            new(ExpectedConversions, CorrectConversions, Failures);
    }
}
