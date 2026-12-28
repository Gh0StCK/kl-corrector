using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Tests;

internal static class ContextFreeRecognitionTests
{
    public static void LongEnglishWords()
    {
        var engine = new DecisionEngine();
        var previous = new DecisionEngine(dataProvider: new BaselineProvider(enableCandidate: true, disableEnglish: true));
        foreach (var (source, target) in new[] { ("ифьищщ", "bamboo"), ("фгещьфешс", "automatic") })
        {
            var decision = engine.Evaluate(source);
            Require(!previous.Evaluate(source).ShouldCorrect && decision.ShouldCorrect &&
                decision.Reason == "KnownEnglishWordCandidate" && decision.Replacement == target, $"Missed {target}");
            Require(!engine.Evaluate(target).ShouldCorrect, $"Changed {target}");
            Require(!engine.Evaluate(source, new UserCorrectionPolicy([source])).ShouldCorrect, "Lost exclusion");
            var rule = new UserCorrectionPolicy([], [new UserCorrectionRule(source, "custom")]);
            Require(engine.Evaluate(source, rule).Replacement == "custom", "Lost explicit replacement");
            foreach (var settings in new[] { new RecognitionSettings(MinimumReplacementScore: 100),
                         new RecognitionSettings(MinimumScoreDifference: 100) })
                Require(!new DecisionEngine(settings).Evaluate(source).ShouldCorrect, "Ignored override");
        }

        var mapper = new LanguageSwitcher.Core.Layout.LayoutMapper();
        using var reader = EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(DetectedLanguage.English);
        var count = 0;
        var hits = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var word = line.Split(' ', '\t')[0];
            var decision = engine.Evaluate(mapper.ConvertToRussian(word));
            count++;
            if (!decision.ShouldCorrect) continue;
            Require(decision.Replacement == word, $"Incorrect replacement for {word}");
            hits++;
        }
        Console.WriteLine($"      English dictionary: {hits}/{count}");
        Require(count > 17000 && hits * 10 >= count * 9, "English dictionary below 90%.");

        using var russian = EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(DetectedLanguage.Russian);
        while (russian.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var word = line.Split(' ', '\t')[0];
            Check(word);
            Check(word.ToUpperInvariant());
            Check(char.ToUpperInvariant(word[0]) + word[1..]);
            if (word.Length < 7) continue;
            Check(word[1..]);
            Check(word.Remove((int)Math.Round(word.Length / 2.0), 1));
            Check(word[..^1]);
        }

        void Check(string input)
        {
            var decision = engine.Evaluate(input);
            if (!decision.ShouldCorrect) return;
            var before = previous.Evaluate(input);
            Require(before.ShouldCorrect && before.Replacement == decision.Replacement,
                $"New English conversion: {input} → {decision.Replacement}");
        }
    }

    public static void SentenceMatrix()
    {
        const string sample = """
            буква быстро версия вечером вместе вот вперед время все встреча вчера готов давай далеко домой
            еще забрать завтра загрузка закрыть запятая игра иногда клавиша кнопка купить курсор лучше
            медленно месяц минуту нажатие назад напиши начало неделя нельзя ничего нормально ночью нужна
            нужно обновить обратно опять ответить открыть отлично отправить пока получил помоги понятно
            почему почти пробел проблема проверить пропало противник рядом сверху секунду сколько скоро
            слева снизу совсем спасибо справа стой так теперь точка утром хуже above almost already always
            are attack back behind below better build bye chat click coffee coming comma cursor defend
            delete dinner enemy error evening fine first fixed for game great happens heal help how issue
            join later left letter line maybe meeting minute never next nice nothing office open period
            phone play please push ready really received release reply report right round second send
            sometimes soon sorry space team thanks today together tomorrow tonight update version wait
            waiting welcome who why works wrong yesterday
            """;
        var engine = new DecisionEngine();
        var mapper = new LanguageSwitcher.Core.Layout.LayoutMapper();
        var words = sample.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var english in new[] { false, true })
            foreach (var physical in new[] { false, true })
            {
                var total = 0;
                var hits = 0;
                foreach (var word in words.Where(w => char.IsAsciiLetter(w[0]) == english))
                    foreach (var mark in ".,?!")
                    {
                        var target = word + mark;
                        var input = physical ? mapper.ConvertLayout(target) : mapper.ConvertLayout(word) + mark;
                        var decision = engine.Evaluate(input, null, DetectedLanguage.Unknown, false,
                            physical ? mapper.ConvertLayout(input)[^1] : null);
                        total++;
                        if (decision.ShouldCorrect)
                        {
                            var actual = LanguageSwitcher.Core.Correction.CorrectionTextComposer.ReplaceCore(
                                input, decision.Original, decision.Replacement);
                            Require(actual == target, $"{input} → {actual}, expected {target}");
                            hits++;
                        }
                        var clean = engine.Evaluate(target, null, DetectedLanguage.Unknown, false,
                            physical ? mapper.ConvertLayout(target)[^1] : null);
                        Require(!clean.ShouldCorrect, $"Changed correct input: {target}");
                    }
                Console.WriteLine($"      Punctuation EN={english} physical={physical}: {hits}/{total}");
                Require(total >= 300 && hits * 10 >= total * 9, "Punctuation recall below 90%.");
            }
    }

    public static void ShortConversationalWords()
    {
        var engine = new DecisionEngine();
        foreach (var (source, target) in new[] {
            ("nen", "тут"), ("relf", "куда"), ("dfit", "ваше"),
            ("dfif", "ваша"), ("dfie", "вашу"), ("yfit", "наше"),
            ("нуы", "yes"), ("црн", "why"), ("фыл", "ask"),
            ("вфв", "dad"), ("ауц", "few"), ("ьщь", "mom") })
        {
            var decision = engine.Evaluate(source);
            Require(decision.ShouldCorrect && decision.Replacement == target, $"Missed {source} → {target}.");
            Require(!engine.Evaluate(target).ShouldCorrect, $"Changed correct word {target}.");
            Require(!engine.Evaluate(source, new UserCorrectionPolicy([source], [])).ShouldCorrect,
                $"Ignored exclusion for {source}.");
            var rule = new UserCorrectionPolicy([], [new UserCorrectionRule(source, "custom")]);
            Require(engine.Evaluate(source, rule).Replacement == "custom", $"Ignored rule for {source}.");
            foreach (var settings in new[] { new RecognitionSettings(MinimumScoreDifference: 100),
                new RecognitionSettings(MinimumReplacementScore: 100), new RecognitionSettings(MinimumWordLength: 5) })
                Require(!new DecisionEngine(settings).Evaluate(source).ShouldCorrect, $"Ignored threshold for {source}.");
        }
        foreach (var token in new[] { "tot", "cel", "пгт", "NEN", "НУЫ", "Nen", "ит", "it", "no", "да",
                     "nen12", "foo_nen", "nen@example.org", "https://example.org/nen" })
            Require(!engine.Evaluate(token).ShouldCorrect, $"Unexpected replacement: {token}.");
    }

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
        bool usePreviousThresholds = false, bool disableEnglish = false) : IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source = EmbeddedRecognitionDataProvider.Instance;
        public RecognitionDataPack GetData()
        {
            var data = _source.GetData();
            if (disableEnglish)
                data = data with { Policy = data.Policy with { KnownEnglishWordCandidate = null } };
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
