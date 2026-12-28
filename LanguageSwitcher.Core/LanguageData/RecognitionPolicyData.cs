using LanguageSwitcher.Core.Layout;

namespace LanguageSwitcher.Core.LanguageData;

public sealed record RecognitionThresholdData(
    double MinimumReplacementScore,
    double MinimumScoreDifference);

public sealed record ContextualRecognitionThresholdData(
    double MinimumReplacementScore,
    double MinimumScoreDifference,
    double MinimumHeuristicScore);

public sealed record StandaloneLayoutKeyThresholdData(
    int MinimumLength,
    double MinimumReplacementScore,
    double MinimumScoreDifference,
    double MinimumHeuristicScore);

public sealed record KnownWordRecognitionThresholdData(
    double MinimumReplacementScore,
    double MinimumScoreDifference,
    double MinimumHeuristicScore,
    double MaximumOriginalNGramScore)
{
    public double MaximumReplacementScoreDeficit { get; init; }
}

public sealed record RecognitionThresholdBand(
    int MinimumLength,
    int? MaximumLength,
    RecognitionThresholdData Thresholds)
{
    public bool Contains(int length) =>
        length >= MinimumLength &&
        (MaximumLength is null || length <= MaximumLength);
}

public sealed record RecognitionPolicyData(
    int MinimumWordLength,
    double FrequencyEvidenceWeight,
    ContextualRecognitionThresholdData ContextualCandidate,
    StandaloneLayoutKeyThresholdData StandaloneLayoutKeyCandidate,
    IReadOnlyList<RecognitionThresholdBand> EnglishToRussian,
    IReadOnlyList<RecognitionThresholdBand> RussianToEnglish)
{
    public KnownWordRecognitionThresholdData? KnownWordCandidate { get; init; }
    public RecognitionThresholdBand? KnownEnglishWordCandidate { get; init; }
    public IReadOnlySet<string>? ShortConversationalWords { get; init; }

    public RecognitionThresholdData GetThresholds(
        LayoutConversionDirection direction,
        int wordLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            wordLength,
            MinimumWordLength);

        var bands = direction switch
        {
            LayoutConversionDirection.EnglishToRussian => EnglishToRussian,
            LayoutConversionDirection.RussianToEnglish => RussianToEnglish,
            _ => throw new ArgumentOutOfRangeException(
                nameof(direction),
                direction,
                "Thresholds are available only for a conversion direction.")
        };

        return bands.First(band => band.Contains(wordLength)).Thresholds;
    }
}
