using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal sealed record FrequencyWeightTrial(
    double Weight,
    RecognitionBenchmarkResult Tuning,
    RecognitionBenchmarkResult Validation)
{
    public bool IsSafeOnTuning =>
        Tuning.FalsePositives == 0 &&
        Tuning.IncorrectReplacements == 0;

    public bool IsSafeOnValidation =>
        Validation.FalsePositives == 0 &&
        Validation.IncorrectReplacements == 0;
}

internal sealed record FrequencyWeightReport(
    IReadOnlyList<FrequencyWeightTrial> Trials,
    FrequencyWeightTrial Baseline,
    FrequencyWeightTrial? TuningCandidate)
{
    public bool CandidatePassesValidation =>
        TuningCandidate is not null &&
        TuningCandidate.IsSafeOnValidation &&
        TuningCandidate.Validation.CorrectConversions >=
        Baseline.Validation.CorrectConversions;
}

internal static class RecognitionFrequencyAnalyzer
{
    private static readonly double[] CandidateWeights =
        [0, 0.10, 0.20, 0.35, 0.50, 0.75, 1.00];

    public static FrequencyWeightReport Analyze(
        RecognitionCorpusSplit corpus,
        IRecognitionDataProvider? dataProvider = null)
    {
        ArgumentNullException.ThrowIfNull(corpus);

        var provider =
            dataProvider ?? EmbeddedRecognitionDataProvider.Instance;
        var trials = CandidateWeights
            .Select(weight => Evaluate(corpus, provider, weight))
            .ToArray();
        var baseline = trials.Single(trial => trial.Weight == 0);
        var tuningCandidate = trials
            .Where(trial =>
                trial.Weight > 0 &&
                trial.IsSafeOnTuning &&
                trial.Tuning.CorrectConversions >
                baseline.Tuning.CorrectConversions)
            .OrderByDescending(trial =>
                trial.Tuning.CorrectConversions)
            .ThenBy(trial => trial.Weight)
            .FirstOrDefault();

        return new FrequencyWeightReport(
            trials,
            baseline,
            tuningCandidate);
    }

    public static string FormatTrial(
        FrequencyWeightTrial trial,
        FrequencyWeightTrial baseline)
    {
        var tuningDelta =
            trial.Tuning.CorrectConversions -
            baseline.Tuning.CorrectConversions;
        var validationDelta =
            trial.Validation.CorrectConversions -
            baseline.Validation.CorrectConversions;

        return
            $"weight={trial.Weight:F2}: " +
            $"tuning-correct={trial.Tuning.CorrectConversions}" +
            $" ({tuningDelta:+#;-#;0}), " +
            $"tuning-false-positive={trial.Tuning.FalsePositives}, " +
            $"validation-correct={trial.Validation.CorrectConversions}" +
            $" ({validationDelta:+#;-#;0}), " +
            $"validation-false-positive={trial.Validation.FalsePositives}";
    }

    private static FrequencyWeightTrial Evaluate(
        RecognitionCorpusSplit corpus,
        IRecognitionDataProvider provider,
        double weight)
    {
        var weightedProvider =
            new FrequencyWeightDataProvider(provider, weight);
        var engine = new DecisionEngine(
            dataProvider: weightedProvider);

        return new FrequencyWeightTrial(
            weight,
            RecognitionBenchmark.Run(engine, corpus.Tuning),
            RecognitionBenchmark.Run(engine, corpus.Validation));
    }

    private sealed class FrequencyWeightDataProvider :
        IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source;
        private readonly RecognitionDataPack _data;

        public FrequencyWeightDataProvider(
            IRecognitionDataProvider source,
            double weight)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(weight, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 1);

            _source = source;
            var sourceData = source.GetData();
            _data = sourceData with
            {
                Policy = sourceData.Policy with
                {
                    FrequencyEvidenceWeight = weight
                }
            };
        }

        public RecognitionDataPack GetData() => _data;

        public TextReader OpenNGramModel(DetectedLanguage language) =>
            _source.OpenNGramModel(language);

        public TextReader OpenFrequencyLexicon(
            DetectedLanguage language) =>
            _source.OpenFrequencyLexicon(language);

        public TextReader OpenShortWordLexicon(
            DetectedLanguage language) =>
            _source.OpenShortWordLexicon(language);
    }
}
