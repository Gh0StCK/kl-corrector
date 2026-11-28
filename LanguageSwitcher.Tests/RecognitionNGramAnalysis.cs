using System.Globalization;
using System.Text;
using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal enum NGramFrequencyTransform
{
    Raw,
    SquareRoot,
    Logarithmic
}

internal sealed record NGramCandidateConfiguration(
    NGramFrequencyTransform Transform,
    int BigramLimit,
    int TrigramLimit)
{
    public string Name =>
        $"Extend-{Transform}-{BigramLimit}-{TrigramLimit}";
}

internal sealed record NGramCandidateTrial(
    NGramCandidateConfiguration Configuration,
    RecognitionBenchmarkResult Tuning,
    RecognitionBenchmarkResult Validation,
    int TuningNewCorrectConversions,
    int TuningLostCorrectConversions,
    int ValidationNewCorrectConversions,
    int ValidationLostCorrectConversions)
{
    public bool IsSafeOnTuning =>
        Tuning.FalsePositives == 0 &&
        Tuning.IncorrectReplacements == 0 &&
        TuningLostCorrectConversions == 0;

    public bool IsSafeOnValidation =>
        Validation.FalsePositives == 0 &&
        Validation.IncorrectReplacements == 0 &&
        ValidationLostCorrectConversions == 0;
}

internal sealed record NGramCandidateReport(
    RecognitionBenchmarkResult BaselineTuning,
    RecognitionBenchmarkResult BaselineValidation,
    IReadOnlyList<NGramCandidateTrial> Trials,
    NGramCandidateTrial? TuningCandidate)
{
    public bool CandidateImprovesValidation =>
        TuningCandidate is not null &&
        TuningCandidate.IsSafeOnValidation &&
        TuningCandidate.Validation.CorrectConversions >
        BaselineValidation.CorrectConversions;
}

internal static class RecognitionNGramAnalyzer
{
    private static readonly NGramCandidateConfiguration[] Configurations =
    [
        new(NGramFrequencyTransform.Raw, 128, 128),
        new(NGramFrequencyTransform.Raw, 192, 256),
        new(NGramFrequencyTransform.Raw, 256, 512),
        new(NGramFrequencyTransform.Raw, 320, 768),
        new(NGramFrequencyTransform.Raw, 384, 1024),
        new(NGramFrequencyTransform.Raw, 448, 1280),
        new(NGramFrequencyTransform.Raw, 512, 1536),
        new(NGramFrequencyTransform.SquareRoot, 128, 128),
        new(NGramFrequencyTransform.SquareRoot, 192, 256),
        new(NGramFrequencyTransform.SquareRoot, 256, 512),
        new(NGramFrequencyTransform.SquareRoot, 320, 768),
        new(NGramFrequencyTransform.SquareRoot, 384, 1024),
        new(NGramFrequencyTransform.SquareRoot, 448, 1280),
        new(NGramFrequencyTransform.SquareRoot, 512, 1536),
        new(NGramFrequencyTransform.Logarithmic, 128, 128),
        new(NGramFrequencyTransform.Logarithmic, 192, 256),
        new(NGramFrequencyTransform.Logarithmic, 256, 512),
        new(NGramFrequencyTransform.Logarithmic, 320, 768),
        new(NGramFrequencyTransform.Logarithmic, 384, 1024),
        new(NGramFrequencyTransform.Logarithmic, 448, 1280),
        new(NGramFrequencyTransform.Logarithmic, 512, 1536)
    ];

    public static NGramCandidateReport Analyze(
        RecognitionCorpusSplit corpus,
        IRecognitionDataProvider? dataProvider = null)
    {
        ArgumentNullException.ThrowIfNull(corpus);

        var provider =
            dataProvider ?? EmbeddedRecognitionDataProvider.Instance;
        var baselineEngine = new DecisionEngine(dataProvider: provider);
        var baselineTuning =
            RecognitionBenchmark.Run(baselineEngine, corpus.Tuning);
        var baselineValidation =
            RecognitionBenchmark.Run(baselineEngine, corpus.Validation);

        var russianWords = LoadFrequencyEntries(
            provider,
            DetectedLanguage.Russian);
        var englishWords = LoadFrequencyEntries(
            provider,
            DetectedLanguage.English);
        var baselineRussianModel = ReadModel(
            provider,
            DetectedLanguage.Russian);
        var baselineEnglishModel = ReadModel(
            provider,
            DetectedLanguage.English);
        var trials = new List<NGramCandidateTrial>(
            Configurations.Length);

        foreach (var transformGroup in
                 Configurations.GroupBy(configuration =>
                     configuration.Transform))
        {
            var russianCounts = CountNGrams(
                russianWords,
                transformGroup.Key);
            var englishCounts = CountNGrams(
                englishWords,
                transformGroup.Key);

            foreach (var configuration in transformGroup)
            {
                var candidateProvider = new NGramDataProvider(
                    provider,
                    MergeModels(
                        baselineRussianModel,
                        RenderModel(
                            russianCounts,
                            configuration)),
                    MergeModels(
                        baselineEnglishModel,
                        RenderModel(
                            englishCounts,
                            configuration)));
                var engine = new DecisionEngine(
                    dataProvider: candidateProvider);
                var tuning = RecognitionBenchmark.Run(
                    engine,
                    corpus.Tuning);
                var validation = RecognitionBenchmark.Run(
                    engine,
                    corpus.Validation);
                var tuningTransitions = CountTransitions(
                    baselineTuning,
                    tuning);
                var validationTransitions = CountTransitions(
                    baselineValidation,
                    validation);

                trials.Add(new NGramCandidateTrial(
                    configuration,
                    tuning,
                    validation,
                    tuningTransitions.NewCorrect,
                    tuningTransitions.LostCorrect,
                    validationTransitions.NewCorrect,
                    validationTransitions.LostCorrect));
            }
        }

        var tuningCandidate = trials
            .Where(trial =>
                trial.IsSafeOnTuning &&
                trial.Tuning.CorrectConversions >
                baselineTuning.CorrectConversions)
            .OrderByDescending(trial =>
                trial.Tuning.CorrectConversions)
            .ThenBy(trial =>
                trial.Tuning.AmbiguousPredictions)
            .ThenBy(trial =>
                trial.Configuration.BigramLimit +
                trial.Configuration.TrigramLimit)
            .FirstOrDefault();

        return new NGramCandidateReport(
            baselineTuning,
            baselineValidation,
            trials,
            tuningCandidate);
    }

    public static string FormatTrial(
        NGramCandidateTrial trial,
        RecognitionBenchmarkResult baselineTuning,
        RecognitionBenchmarkResult baselineValidation)
    {
        var tuningDelta =
            trial.Tuning.CorrectConversions -
            baselineTuning.CorrectConversions;
        var validationDelta =
            trial.Validation.CorrectConversions -
            baselineValidation.CorrectConversions;

        return
            $"{trial.Configuration.Name}: " +
            $"tuning={trial.Tuning.CorrectConversions}" +
            $" ({tuningDelta:+#;-#;0}), " +
            $"new/lost={trial.TuningNewCorrectConversions}/" +
            $"{trial.TuningLostCorrectConversions}, " +
            $"tuning-fp={trial.Tuning.FalsePositives}, " +
            $"validation={trial.Validation.CorrectConversions}" +
            $" ({validationDelta:+#;-#;0}), " +
            $"new/lost={trial.ValidationNewCorrectConversions}/" +
            $"{trial.ValidationLostCorrectConversions}, " +
            $"validation-fp={trial.Validation.FalsePositives}";
    }

    private static (int NewCorrect, int LostCorrect) CountTransitions(
        RecognitionBenchmarkResult baseline,
        RecognitionBenchmarkResult candidate)
    {
        var baselineFailures = baseline.Mismatches
            .Where(mismatch =>
                mismatch.ExpectedAction ==
                ExpectedRecognitionAction.Convert)
            .Select(mismatch => mismatch.Input)
            .ToHashSet(StringComparer.Ordinal);
        var candidateFailures = candidate.Mismatches
            .Where(mismatch =>
                mismatch.ExpectedAction ==
                ExpectedRecognitionAction.Convert)
            .Select(mismatch => mismatch.Input)
            .ToHashSet(StringComparer.Ordinal);

        return (
            baselineFailures.Except(
                candidateFailures,
                StringComparer.Ordinal).Count(),
            candidateFailures.Except(
                baselineFailures,
                StringComparer.Ordinal).Count());
    }

    private static IReadOnlyList<FrequencyEntry> LoadFrequencyEntries(
        IRecognitionDataProvider provider,
        DetectedLanguage language)
    {
        using var reader = provider.OpenFrequencyLexicon(language);
        var entries = new List<FrequencyEntry>();
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var separator = trimmed.IndexOf(' ');
            if (separator <= 0 ||
                !double.TryParse(
                    trimmed.AsSpan(separator + 1),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var frequency))
            {
                throw new InvalidDataException(
                    $"Invalid frequency entry: {line}");
            }

            entries.Add(new FrequencyEntry(
                trimmed[..separator],
                frequency));
        }

        return entries;
    }

    private static string ReadModel(
        IRecognitionDataProvider provider,
        DetectedLanguage language)
    {
        using var reader = provider.OpenNGramModel(language);
        return reader.ReadToEnd();
    }

    private static NGramCounts CountNGrams(
        IReadOnlyList<FrequencyEntry> entries,
        NGramFrequencyTransform transform)
    {
        var bigrams = new Dictionary<string, double>(
            StringComparer.Ordinal);
        var trigrams = new Dictionary<string, double>(
            StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var contribution = transform switch
            {
                NGramFrequencyTransform.Raw => entry.Frequency,
                NGramFrequencyTransform.SquareRoot =>
                    Math.Sqrt(entry.Frequency),
                NGramFrequencyTransform.Logarithmic =>
                    Math.Log(1 + entry.Frequency),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(transform),
                    transform,
                    "Unknown frequency transform.")
            };

            Add(entry.Word, 2, contribution, bigrams);
            Add(entry.Word, 3, contribution, trigrams);
        }

        return new NGramCounts(bigrams, trigrams);
    }

    private static void Add(
        string word,
        int size,
        double contribution,
        IDictionary<string, double> counts)
    {
        for (var index = 0; index <= word.Length - size; index++)
        {
            var ngram = word.Substring(index, size);
            counts.TryGetValue(ngram, out var current);
            counts[ngram] = current + contribution;
        }
    }

    private static string RenderModel(
        NGramCounts counts,
        NGramCandidateConfiguration configuration)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Generated n-gram candidate");
        builder.AppendLine(
            $"# {configuration.Name}");
        Append(
            builder,
            counts.Bigrams,
            configuration.BigramLimit);
        Append(
            builder,
            counts.Trigrams,
            configuration.TrigramLimit);
        return builder.ToString();
    }

    private static string MergeModels(
        string baselineModel,
        string generatedModel)
    {
        var entries = new Dictionary<string, string>(
            StringComparer.Ordinal);
        AddModelEntries(entries, baselineModel, overwrite: true);
        AddModelEntries(entries, generatedModel, overwrite: false);

        var builder = new StringBuilder();
        builder.AppendLine(
            "# Extended n-gram candidate; baseline weights preserved");
        foreach (var entry in entries
                     .OrderBy(pair => pair.Key.Length)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append(entry.Key);
            builder.Append(' ');
            builder.AppendLine(entry.Value);
        }

        return builder.ToString();
    }

    private static void AddModelEntries(
        IDictionary<string, string> target,
        string model,
        bool overwrite)
    {
        using var reader = new StringReader(model);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var separator = trimmed.IndexOf(' ');
            if (separator <= 0)
            {
                throw new InvalidDataException(
                    $"Invalid n-gram entry: {line}");
            }

            var ngram = trimmed[..separator];
            if (overwrite || !target.ContainsKey(ngram))
            {
                target[ngram] = trimmed[(separator + 1)..].Trim();
            }
        }
    }

    private static void Append(
        StringBuilder builder,
        IReadOnlyDictionary<string, double> counts,
        int limit)
    {
        var maximum = counts.Values.Max();
        foreach (var entry in counts
                     .OrderByDescending(pair => pair.Value)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                     .Take(limit))
        {
            var weight = 100 * entry.Value / maximum;
            builder.Append(entry.Key);
            builder.Append(' ');
            builder.AppendLine(weight.ToString(
                "0.######",
                CultureInfo.InvariantCulture));
        }
    }

    private sealed record FrequencyEntry(
        string Word,
        double Frequency);

    private sealed record NGramCounts(
        IReadOnlyDictionary<string, double> Bigrams,
        IReadOnlyDictionary<string, double> Trigrams);

    private sealed class NGramDataProvider : IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source;
        private readonly string _russianModel;
        private readonly string _englishModel;

        public NGramDataProvider(
            IRecognitionDataProvider source,
            string russianModel,
            string englishModel)
        {
            _source = source;
            _russianModel = russianModel;
            _englishModel = englishModel;
        }

        public RecognitionDataPack GetData() => _source.GetData();

        public TextReader OpenNGramModel(
            DetectedLanguage language) =>
            language switch
            {
                DetectedLanguage.Russian =>
                    new StringReader(_russianModel),
                DetectedLanguage.English =>
                    new StringReader(_englishModel),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(language),
                    language,
                    "Only Russian and English have n-gram models.")
            };

        public TextReader OpenFrequencyLexicon(
            DetectedLanguage language) =>
            _source.OpenFrequencyLexicon(language);

        public TextReader OpenShortWordLexicon(
            DetectedLanguage language) =>
            _source.OpenShortWordLexicon(language);
    }
}
