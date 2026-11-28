using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Tests;

internal static class ContextFreeRecognitionTests
{
    private const string CorpusResource =
        "LanguageSwitcher.Tests.TestData.context-free-recognition.jsonl";

    public static void ConflictingEvidenceStaysUnchanged()
    {
        var engine = new DecisionEngine();
        var mapper = new LanguageSwitcher.Core.Layout.LayoutMapper();
        var checkedCases = 0;
        foreach (var word in new[] { "tot", "Tot", "TOT" })
        {
            foreach (var context in new[] { DetectedLanguage.Unknown, DetectedLanguage.English, DetectedLanguage.Russian })
            {
                foreach (var token in new[] { word, $"({word})", $"{word}!", $"{word}," })
                {
                    var decision = engine.Evaluate(token, null, context);
                    Require(!decision.ShouldCorrect,
                        $"Conflicting original was changed: {token}/{context} -> {decision.Replacement}.");
                    checkedCases++;
                }
            }
            var unpunctuated = engine.Evaluate(word);
            Require(unpunctuated.Action == RecognitionAction.Ambiguous &&
                unpunctuated.Reason == "ConflictingStructuralEvidence" &&
                unpunctuated.OriginalHeuristicScore > unpunctuated.ReplacementHeuristicScore &&
                unpunctuated.OriginalNGramScore > unpunctuated.ReplacementNGramScore,
                "Conflicting evidence was hidden instead of reporting an ambiguous decision.");
            Require(mapper.ConvertLayout(engine.ResolveManualConversionCore(word)) == mapper.ConvertLayout(word),
                "Ambiguity blocked explicit manual conversion.");
        }
        foreach (var context in new[] { DetectedLanguage.Unknown, DetectedLanguage.English, DetectedLanguage.Russian })
        {
            foreach (var input in new[] { "ghbdtn", "rfr", "ult", "ytn" })
                Require(engine.Evaluate(input, null, context).ShouldCorrect,
                    $"Unambiguous conversion was lost: {input}/{context}.");
        }
        var rule = new UserCorrectionPolicy([], [new UserCorrectionRule("tot", "мой вариант")]);
        var explicitDecision = engine.Evaluate("tot", rule);
        Require(explicitDecision.ShouldCorrect && explicitDecision.Replacement == "мой вариант",
            "The safety guard overrode an explicit user rule.");
        Console.WriteLine($"      Conflicting evidence safety: {checkedCases} case/context/punctuation variants.");
    }

    public static void Regressions()
    {
        var corpus = RecognitionCorpus.LoadEmbedded(CorpusResource);
        var engine = new DecisionEngine();
        var baseline = new DecisionEngine(dataProvider: new BaselineProvider());
        var result = RecognitionBenchmark.Run(engine, corpus);
        Require(result.ExpectedConversions == 6, "Observed regression pairs changed.");
        Require(result.FalseNegatives == 0 && result.FalsePositives == 0 &&
            result.IncorrectReplacements == 0,
            string.Join("; ", result.Mismatches.Select(mismatch =>
                $"{mismatch.Input}: {mismatch.ActualAction}/{mismatch.ActualReplacement}")));

        foreach (var entry in corpus.Where(entry =>
                     entry.ExpectedAction == ExpectedRecognitionAction.Convert))
        {
            Require(!baseline.Evaluate(entry.Input).ShouldCorrect,
                $"{entry.Input} no longer reproduces the original omission.");
            foreach (var variant in new[] { entry.Input, entry.Input.ToUpperInvariant() })
            {
                var decision = engine.Evaluate(variant);
                Require(decision.ShouldCorrect && decision.Reason == "KnownWordCandidate",
                    $"{variant}: {decision.Action}/{decision.Reason}");
                Require(string.Equals(decision.Replacement, entry.ExpectedReplacement,
                    StringComparison.OrdinalIgnoreCase), "Wrong replacement.");
            }
        }

        var evidence = new LanguageDetector().AnalyzeDetailed("напиши");
        Require(evidence.Frequency.Russian == 0,
            "Curated membership must not invent corpus frequencies.");
        Require(!new DecisionEngine(dataProvider: new BaselineProvider(
            enableCandidate: true, removeSupplement: true)).Evaluate("yfgbib").ShouldCorrect,
            "A word without lexical support was accepted by the fallback.");
        Console.WriteLine($"      Context-free regression corpus: {result.Total} cases, " +
            $"{result.CorrectConversions}/6 omissions corrected, false positives=0.");
    }

    public static void Boundaries()
    {
        var corpus = RecognitionCorpus.LoadEmbedded(CorpusResource);
        foreach (var entry in corpus.Where(entry =>
                     entry.ExpectedAction == ExpectedRecognitionAction.Convert))
        {
            var engine = new DecisionEngine();
            Require(engine.Evaluate(entry.Input, null, DetectedLanguage.English).ShouldCorrect,
                "Previous English context blocked independent Russian lexical evidence.");
            Require(engine.Evaluate(entry.Input, null, DetectedLanguage.Russian).ShouldCorrect,
                "Existing Russian contextual correction regressed.");
            foreach (var settings in new[] {
                new RecognitionSettings(MinimumReplacementScore: 100),
                new RecognitionSettings(MinimumScoreDifference: 100),
                new RecognitionSettings(MinimumWordLength: 20) })
            {
                Require(!new DecisionEngine(settings).Evaluate(entry.Input).ShouldCorrect,
                    "The fallback bypassed explicit recognition settings.");
            }
            var excluded = new UserCorrectionPolicy([entry.Input], []);
            Require(!engine.Evaluate(entry.Input, excluded).ShouldCorrect,
                "The fallback bypassed a user exclusion.");
        }
    }

    public static void DictionaryControls()
    {
        var provider = EmbeddedRecognitionDataProvider.Instance;
        var engine = new DecisionEngine();
        var baseline = new DecisionEngine(dataProvider: new BaselineProvider());
        var count = 0;
        foreach (var language in new[] { DetectedLanguage.English, DetectedLanguage.Russian })
        {
            using var reader = provider.OpenFrequencyLexicon(language);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var word = line.Split(' ', '\t')[0];
                Compare(word);
            }
        }
        foreach (var word in provider.GetData().Russian.SupplementalWordForms)
        {
            Compare(word);
            Compare(word.ToUpperInvariant());
        }
        Console.WriteLine($"      Lexical controls: {count} correct word forms; " +
            "no new conversions relative to the previous policy.");

        void Compare(string word)
        {
            foreach (var context in new[] { DetectedLanguage.Unknown,
                         DetectedLanguage.Russian, DetectedLanguage.English })
            {
                var previous = baseline.Evaluate(word, null, context);
                var current = engine.Evaluate(word, null, context);
                Require(previous.Action == current.Action && previous.Replacement == current.Replacement,
                    $"New change of a dictionary word: {word}/{context} -> {current.Replacement}/{current.Reason}.");
                count++;
            }
        }
    }

    public static void SeparateControls()
    {
        var corpus = RecognitionCorpus.LoadEmbedded(
            "LanguageSwitcher.Tests.TestData.context-free-recognition-control.jsonl");
        var mapper = new LanguageSwitcher.Core.Layout.LayoutMapper();
        var engine = new DecisionEngine();
        var previousEngine = new DecisionEngine(dataProvider:
            new BaselineProvider(enableCandidate: true, usePreviousThresholds: true));
        var count = 0;
        var previousFalse = 0;
        var missed = 0;
        foreach (var entry in corpus)
        {
            foreach (var variant in new[] { entry.Input, entry.Input.ToUpperInvariant() })
            {
                var previous = previousEngine.Evaluate(variant);
                var current = engine.Evaluate(variant);
                Require(!current.ShouldCorrect || previous.ShouldCorrect &&
                    current.Replacement == previous.Replacement,
                    $"New false correction: {variant} -> {current.Replacement}/{current.Reason}.");
                if (previous.ShouldCorrect) previousFalse++;
                count++;
            }
            if (entry.Category != "russian-paired") continue;
            foreach (var word in new[] { entry.Input, entry.Input.ToUpperInvariant() })
            {
                var input = mapper.ConvertLayout(word);
                var previous = previousEngine.Evaluate(input);
                var current = engine.Evaluate(input);
                Require(!previous.ShouldCorrect || current.ShouldCorrect &&
                    current.Replacement == previous.Replacement,
                    $"Lost control conversion: {input}.");
                Require(!current.ShouldCorrect || current.Replacement == word,
                    $"Wrong control conversion: {input} -> {current.Replacement}.");
                if (!current.ShouldCorrect) missed++;
                count++;
            }
        }
        Console.WriteLine($"      Separate controls: {count} variants, no new false corrections; " +
            $"pre-existing false corrections={previousFalse}, remaining misses={missed}.");
    }

    public static void BaselineControls()
    {
        var corpus = RecognitionCorpus.LoadEmbeddedSplit();
        var engine = new DecisionEngine();
        var baseline = new DecisionEngine(dataProvider: new BaselineProvider());
        foreach (var entry in corpus.All)
        {
            var previous = baseline.Evaluate(entry.Input);
            var current = engine.Evaluate(entry.Input);
            if (previous.Action != current.Action)
                Console.WriteLine($"      Policy delta: {entry.Input} -> {current.Replacement}, " +
                    $"{previous.Action} -> {current.Action}/{current.Reason}.");
            if (previous.ShouldCorrect)
                Require(current.ShouldCorrect && current.Replacement == previous.Replacement,
                    $"Lost previous conversion: {entry.Input}.");
            if (entry.ExpectedAction == ExpectedRecognitionAction.Keep)
                Require(!current.ShouldCorrect, $"New false conversion: {entry.Input}.");
        }
        var oldValidation = RecognitionBenchmark.Run(baseline, corpus.Validation);
        var newValidation = RecognitionBenchmark.Run(engine, corpus.Validation);
        Require(newValidation.CorrectConversions >= oldValidation.CorrectConversions &&
            newValidation.FalsePositives == 0 && newValidation.IncorrectReplacements == 0,
            "Independent validation regressed.");
        Console.WriteLine($"      Frozen validation: {newValidation.CorrectConversions}/" +
            $"{newValidation.ExpectedConversions} conversions, false positives=0.");
        foreach (var mismatch in RecognitionBenchmark.Run(engine, corpus.All).Mismatches)
            Console.WriteLine($"      Still missed: {mismatch.Input}/{mismatch.Reason}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Keep the old corpus frozen and compare the new rule with the old policy.
    private sealed class BaselineProvider(
        bool enableCandidate = false, bool removeSupplement = false,
        bool usePreviousThresholds = false) : IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source = EmbeddedRecognitionDataProvider.Instance;
        public RecognitionDataPack GetData()
        {
            var data = _source.GetData();
            return data with
            {
                Policy = usePreviousThresholds
                    ? data.Policy with
                    {
                        KnownWordCandidate =
                        new KnownWordRecognitionThresholdData(50, 15, 80, 25)
                    }
                    : enableCandidate ? data.Policy : data.Policy with { KnownWordCandidate = null },
                Russian = removeSupplement
                    ? data.Russian with { SupplementalWordForms = new HashSet<string>() }
                    : data.Russian
            };
        }
        public TextReader OpenNGramModel(DetectedLanguage language) => _source.OpenNGramModel(language);
        public TextReader OpenFrequencyLexicon(DetectedLanguage language) => _source.OpenFrequencyLexicon(language);
        public TextReader OpenShortWordLexicon(DetectedLanguage language) => _source.OpenShortWordLexicon(language);
    }
}
