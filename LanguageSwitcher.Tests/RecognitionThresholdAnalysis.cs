using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Tests;

internal sealed record ThresholdTrialMetrics(
    RecognitionThresholdData Thresholds,
    int Total,
    int ExpectedConversions,
    int ExpectedKeeps,
    int PredictedConversions,
    int CorrectConversions,
    int FalsePositives,
    int FalseNegatives,
    int IncorrectReplacements)
{
    public double Precision =>
        PredictedConversions == 0
            ? 1
            : (double)CorrectConversions / PredictedConversions;

    public double Recall =>
        ExpectedConversions == 0
            ? 1
            : (double)CorrectConversions / ExpectedConversions;

    public bool IsSafeOnCurrentCorpus =>
        FalsePositives == 0 &&
        IncorrectReplacements == 0;
}

internal sealed record ThresholdCandidateGroup(
    LayoutConversionDirection Direction,
    int MinimumLength,
    int? MaximumLength,
    bool HasEnoughTuningEvidence,
    bool HasEnoughValidationEvidence,
    ThresholdTrialMetrics Current,
    ThresholdTrialMetrics Candidate,
    ThresholdTrialMetrics ValidationCurrent,
    ThresholdTrialMetrics ValidationCandidate)
{
    public bool HasRecallImprovement =>
        Candidate.CorrectConversions > Current.CorrectConversions;

    public bool CandidatePassesValidation =>
        HasRecallImprovement &&
        HasEnoughValidationEvidence &&
        ValidationCandidate.IsSafeOnCurrentCorpus &&
        ValidationCandidate.CorrectConversions >=
        ValidationCurrent.CorrectConversions;

    public string LengthLabel =>
        MaximumLength switch
        {
            null => $"{MinimumLength}+",
            var maximum when maximum == MinimumLength =>
                MinimumLength.ToString(),
            var maximum => $"{MinimumLength}-{maximum}"
        };
}

internal sealed record ThresholdCandidateReport(
    int CorpusSize,
    int TuningSize,
    int ValidationSize,
    IReadOnlyList<ThresholdCandidateGroup> Groups);

internal static class RecognitionThresholdAnalyzer
{
    private const int MinimumExpectedConversionsForCandidate = 5;
    private const int MinimumExpectedKeepsForCandidate = 5;
    private const int MinimumValidationConversions = 3;
    private const int MinimumValidationKeeps = 3;
    private const double MinimumCandidateReplacementScore = 50;
    private const double MaximumCandidateReplacementScore = 90;
    private const double ReplacementScoreStep = 5;
    private const double MinimumCandidateScoreDifference = 0;
    private const double MaximumCandidateScoreDifference = 40;
    private const double ScoreDifferenceStep = 5;

    public static ThresholdCandidateReport Analyze(
        DecisionEngine engine,
        RecognitionCorpusSplit corpus,
        RecognitionPolicyData policy)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentNullException.ThrowIfNull(policy);

        var tuningSamples = CreateSamples(engine, corpus.Tuning);
        var validationSamples = CreateSamples(engine, corpus.Validation);

        var groups = new List<ThresholdCandidateGroup>();
        AddDirectionGroups(
            groups,
            tuningSamples,
            validationSamples,
            LayoutConversionDirection.EnglishToRussian,
            policy.EnglishToRussian);
        AddDirectionGroups(
            groups,
            tuningSamples,
            validationSamples,
            LayoutConversionDirection.RussianToEnglish,
            policy.RussianToEnglish);

        return new ThresholdCandidateReport(
            corpus.All.Count,
            corpus.Tuning.Count,
            corpus.Validation.Count,
            groups);
    }

    public static string FormatGroup(ThresholdCandidateGroup group)
    {
        var direction = group.Direction switch
        {
            LayoutConversionDirection.EnglishToRussian => "EN-RU",
            LayoutConversionDirection.RussianToEnglish => "RU-EN",
            _ => group.Direction.ToString()
        };
        var current = group.Current;
        var candidate = group.Candidate;
        var candidateLabel = group.HasRecallImprovement
            ? "candidate"
            : "unchanged";
        var tuningEvidenceLabel = group.HasEnoughTuningEvidence
            ? "tuning-evidence=preliminary"
            : "tuning-evidence=insufficient";
        var validationLabel = group.HasEnoughValidationEvidence
            ? $"validation-recall=" +
              $"{FormatRecall(group.ValidationCurrent)}→" +
              $"{FormatRecall(group.ValidationCandidate)}, " +
              $"validation-false-positive=" +
              $"{group.ValidationCandidate.FalsePositives}"
            : $"validation-evidence=insufficient " +
              $"(convert={group.ValidationCurrent.ExpectedConversions}, " +
              $"keep={group.ValidationCurrent.ExpectedKeeps})";

        return
            $"{direction} {group.LengthLabel}: " +
            $"tuning-cases={current.Total} " +
            $"(convert={current.ExpectedConversions}, " +
            $"keep={current.ExpectedKeeps}), " +
            $"{tuningEvidenceLabel}, " +
            $"current={FormatThresholds(current.Thresholds)} " +
            $"recall={FormatRecall(current)}, " +
            $"{candidateLabel}={FormatThresholds(candidate.Thresholds)} " +
            $"recall={FormatRecall(candidate)}, " +
            $"tuning-false-positive={candidate.FalsePositives}, " +
            validationLabel;
    }

    private static void AddDirectionGroups(
        ICollection<ThresholdCandidateGroup> target,
        IReadOnlyList<ThresholdSample> tuningSamples,
        IReadOnlyList<ThresholdSample> validationSamples,
        LayoutConversionDirection direction,
        IReadOnlyList<RecognitionThresholdBand> bands)
    {
        foreach (var band in bands)
        {
            var tuningGroupSamples = tuningSamples
                .Where(sample =>
                    sample.Direction == direction &&
                    band.Contains(sample.Decision.Original.Length))
                .ToArray();
            var validationGroupSamples = validationSamples
                .Where(sample =>
                    sample.Direction == direction &&
                    band.Contains(sample.Decision.Original.Length))
                .ToArray();
            var current = Evaluate(tuningGroupSamples, band.Thresholds);
            var hasEnoughTuningEvidence =
                current.ExpectedConversions >=
                MinimumExpectedConversionsForCandidate &&
                current.ExpectedKeeps >=
                MinimumExpectedKeepsForCandidate;
            var candidate = hasEnoughTuningEvidence
                ? FindCandidate(tuningGroupSamples, current)
                : current;
            var validationCurrent = Evaluate(
                validationGroupSamples,
                current.Thresholds);
            var validationCandidate = Evaluate(
                validationGroupSamples,
                candidate.Thresholds);
            var hasEnoughValidationEvidence =
                validationCurrent.ExpectedConversions >=
                MinimumValidationConversions &&
                validationCurrent.ExpectedKeeps >=
                MinimumValidationKeeps;
            target.Add(new ThresholdCandidateGroup(
                direction,
                band.MinimumLength,
                band.MaximumLength,
                hasEnoughTuningEvidence,
                hasEnoughValidationEvidence,
                current,
                candidate,
                validationCurrent,
                validationCandidate));
        }
    }

    private static ThresholdSample[] CreateSamples(
        DecisionEngine engine,
        IReadOnlyList<RecognitionCorpusEntry> corpus)
    {
        var mapper = new LayoutMapper();
        return corpus
            .Select(entry =>
            {
                var decision = engine.Evaluate(entry.Input);
                return new ThresholdSample(
                    entry,
                    decision,
                    mapper.DetectDirection(decision.Original));
            })
            .Where(sample =>
                sample.Decision.Classification.Kind == TokenKind.NormalWord &&
                sample.Direction != LayoutConversionDirection.None)
            .ToArray();
    }

    private static ThresholdTrialMetrics FindCandidate(
        IReadOnlyList<ThresholdSample> samples,
        ThresholdTrialMetrics current)
    {
        var candidates = CreateCandidateThresholds(current.Thresholds)
            .Select(thresholds => Evaluate(samples, thresholds))
            .Where(result => result.IsSafeOnCurrentCorpus)
            .OrderByDescending(result => result.CorrectConversions)
            .ThenBy(result => Distance(
                current.Thresholds,
                result.Thresholds))
            .ThenByDescending(result =>
                result.Thresholds.MinimumReplacementScore)
            .ThenByDescending(result =>
                result.Thresholds.MinimumScoreDifference)
            .ToArray();

        var best = candidates.FirstOrDefault() ?? current;
        return best.CorrectConversions > current.CorrectConversions
            ? best
            : current;
    }

    private static IEnumerable<RecognitionThresholdData>
        CreateCandidateThresholds(RecognitionThresholdData current)
    {
        yield return current;

        for (var replacementScore = MinimumCandidateReplacementScore;
             replacementScore <= MaximumCandidateReplacementScore;
             replacementScore += ReplacementScoreStep)
        {
            for (var scoreDifference = MinimumCandidateScoreDifference;
                 scoreDifference <= MaximumCandidateScoreDifference;
                 scoreDifference += ScoreDifferenceStep)
            {
                var candidate = new RecognitionThresholdData(
                    replacementScore,
                    scoreDifference);
                if (candidate != current)
                {
                    yield return candidate;
                }
            }
        }
    }

    private static ThresholdTrialMetrics Evaluate(
        IReadOnlyList<ThresholdSample> samples,
        RecognitionThresholdData thresholds)
    {
        var expectedConversions = 0;
        var expectedKeeps = 0;
        var predictedConversions = 0;
        var correctConversions = 0;
        var falsePositives = 0;
        var falseNegatives = 0;
        var incorrectReplacements = 0;

        foreach (var sample in samples)
        {
            var decision = sample.Decision;
            var shouldConvert =
                !string.Equals(
                    decision.Reason,
                    "KnownWordCollision",
                    StringComparison.Ordinal) &&
                decision.ReplacementScore >=
                thresholds.MinimumReplacementScore &&
                decision.ScoreDifference >=
                thresholds.MinimumScoreDifference;

            if (shouldConvert)
            {
                predictedConversions++;
            }

            if (sample.Entry.ExpectedAction ==
                ExpectedRecognitionAction.Keep)
            {
                expectedKeeps++;
                if (shouldConvert)
                {
                    falsePositives++;
                }

                continue;
            }

            expectedConversions++;
            if (!shouldConvert)
            {
                falseNegatives++;
                continue;
            }

            if (!string.Equals(
                    decision.Replacement,
                    sample.Entry.ExpectedReplacement,
                    StringComparison.Ordinal))
            {
                incorrectReplacements++;
                continue;
            }

            correctConversions++;
        }

        return new ThresholdTrialMetrics(
            thresholds,
            samples.Count,
            expectedConversions,
            expectedKeeps,
            predictedConversions,
            correctConversions,
            falsePositives,
            falseNegatives,
            incorrectReplacements);
    }

    private static double Distance(
        RecognitionThresholdData left,
        RecognitionThresholdData right) =>
        Math.Abs(
            left.MinimumReplacementScore -
            right.MinimumReplacementScore) +
        Math.Abs(
            left.MinimumScoreDifference -
            right.MinimumScoreDifference);

    private static string FormatThresholds(
        RecognitionThresholdData thresholds) =>
        $"{thresholds.MinimumReplacementScore:F0}/" +
        $"{thresholds.MinimumScoreDifference:F0}";

    private static string FormatRecall(ThresholdTrialMetrics metrics) =>
        metrics.ExpectedConversions == 0
            ? "n/a"
            : metrics.Recall.ToString("P1");

    private sealed record ThresholdSample(
        RecognitionCorpusEntry Entry,
        CorrectionDecision Decision,
        LayoutConversionDirection Direction);
}
