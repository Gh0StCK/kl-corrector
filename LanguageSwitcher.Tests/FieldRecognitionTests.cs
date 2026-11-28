using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Core.Correction;

namespace LanguageSwitcher.Tests;

internal static class FieldRecognitionTests
{
    private const string Resource =
        "LanguageSwitcher.Tests.TestData.field-recognition-20261025.jsonl";
    private static readonly DetectedLanguage[] Contexts =
        [DetectedLanguage.Unknown, DetectedLanguage.Russian, DetectedLanguage.English];

    public static void MissingImperativeIsContextIndependent()
    {
        var engine = new DecisionEngine();
        foreach (var (source, target) in new[] { ("ckeifq", "слушай"), ("Ckeifq", "Слушай"), ("CKEIFQ", "СЛУШАЙ") })
        {
            foreach (var punctuation in new[] { "", ".", "," })
            {
                foreach (var context in Contexts)
                {
                    var converted = engine.Evaluate(source + punctuation, null, context);
                    Require(converted.ShouldCorrect && converted.Replacement == target,
                        $"Missing imperative was not recognized: {source}/{context}/{converted.Reason}.");
                    Require(!engine.Evaluate(target + punctuation, null, context).ShouldCorrect,
                        $"Correct imperative changed: {target}/{context}.");
                    Require(!engine.Evaluate(source + punctuation,
                        new UserCorrectionPolicy([source], []), context).ShouldCorrect,
                        "Imperative recognition bypassed an exclusion.");
                    var rule = engine.Evaluate(source + punctuation,
                        new UserCorrectionPolicy([], [new UserCorrectionRule(source, "override")]), context);
                    Require(rule.ShouldCorrect && rule.Replacement == "override",
                        "Imperative recognition displaced an explicit replacement.");
                }
            }
        }
    }

    public static void NearThresholdKnownWordBoundaries()
    {
        const string input = "ckeifq";
        void Blocked(string reason, Func<RecognitionDataPack, RecognitionDataPack> change)
        {
            var engine = new DecisionEngine(dataProvider: new PolicyVariantProvider(change));
            Require(!engine.Evaluate(input).ShouldCorrect, "Near-threshold guard bypassed: " + reason);
        }
        RecognitionDataPack WithDeficit(RecognitionDataPack data, double deficit) => data with
        {
            Policy = data.Policy with
            {
                KnownWordCandidate = data.Policy.KnownWordCandidate! with { MaximumReplacementScoreDeficit = deficit }
            }
        };
        Blocked("disabled/legacy policy", data => WithDeficit(data, 0));
        Blocked("deficit is larger than the allowance", data => WithDeficit(data, 0.1));
        Blocked("ordinary score difference is still required", data => data with
        {
            Policy = data.Policy with
            {
                EnglishToRussian = data.Policy.EnglishToRussian.Select(band => band with
                {
                    Thresholds = band.Thresholds with { MinimumScoreDifference = 100 }
                }).ToArray()
            }
        });
        Blocked("replacement heuristic is too weak", data => data with
        {
            Policy = data.Policy with
            {
                KnownWordCandidate = data.Policy.KnownWordCandidate! with { MinimumHeuristicScore = 95 }
            }
        });
        Blocked("replacement must be known", data => data with
        {
            Russian = data.Russian with
            {
                SupplementalWordForms = data.Russian.SupplementalWordForms.Where(word => word != "слушай").ToHashSet()
            }
        });
        Blocked("original must be unknown", data => data with
        {
            English = data.English with
            {
                SupplementalWordForms = data.English.SupplementalWordForms.Append(input).ToHashSet()
            }
        });
        // A partial synthetic model yields EN n-gram 35.0205: above RU 34.8425,
        // while the combined gap remains above 25. This isolates the n-gram guard.
        var weakerNGram = new DecisionEngine(dataProvider: new PolicyVariantProvider(data => data,
            englishNGram: "ck 18\nke 18\nei 18\ncke 18\nkei 18"));
        var rejected = weakerNGram.Evaluate(input);
        Require(rejected.OriginalNGramScore > rejected.ReplacementNGramScore &&
                rejected.ScoreDifference >= 25 && rejected.ReplacementScore is > 54 and < 55,
            "Synthetic n-gram control does not isolate the intended boundary.");
        Require(!rejected.ShouldCorrect, "A worse replacement n-gram bypassed the boundary.");
        var equalHeuristic = new DecisionEngine(dataProvider: new PolicyVariantProvider(data => data with
        {
            English = data.English with
            {
                Vowels = "aeiou",
                CommonStarts = ["ck"],
                CommonEndings = [],
                InvalidCombinations = [],
                InvalidStartCharacters = "",
                InvalidEndCharacters = "",
                PenalizeQWithoutU = false
            },
            Policy = data.Policy with
            {
                EnglishToRussian = data.Policy.EnglishToRussian.Select(band => band with
                {
                    Thresholds = band.Thresholds with { MinimumScoreDifference = 0 }
                }).ToArray()
            }
        }, englishNGram: "ck 52\nke 52\ncke 52"));
        var equal = equalHeuristic.Evaluate(input);
        Require(equal.OriginalHeuristicScore == equal.ReplacementHeuristicScore &&
                equal.OriginalNGramScore is > 25 and < 30 &&
                equal.ReplacementNGramScore > equal.OriginalNGramScore && equal.ScoreDifference > 3,
            "Synthetic heuristic control does not isolate the intended boundary.");
        Require(!equal.ShouldCorrect, "Equal heuristic evidence bypassed the boundary.");
        foreach (var settings in new[] {
                     new RecognitionSettings(MinimumReplacementScore: 55),
                     new RecognitionSettings(MinimumScoreDifference: 25),
                     new RecognitionSettings(MinimumWordLength: 20) })
            Require(!new DecisionEngine(settings).Evaluate(input).ShouldCorrect,
                "Near-threshold correction bypassed explicit recognition settings.");
    }

    public static void Regressions()
    {
        var cases = RecognitionCorpus.LoadEmbedded(Resource);
        var engine = new DecisionEngine();
        var failures = new List<string>();
        var count = 0;
        foreach (var entry in cases.Where(entry =>
                     entry.Category == "observed" || entry.Input == "штуку"))
            CheckVariants(engine, entry, failures, ref count);
        Require(failures.Count == 0, Describe(failures));
        Console.WriteLine($"      Field regressions: {count} context/case/punctuation checks.");
    }

    public static void Controls()
    {
        var engine = new DecisionEngine();
        var failures = new List<string>();
        var count = 0;
        foreach (var entry in RecognitionCorpus.LoadEmbedded(Resource)
                     .Where(entry => entry.ExpectedAction == ExpectedRecognitionAction.Keep))
            CheckVariants(engine, entry, failures, ref count);
        Require(failures.Count == 0, Describe(failures));
        Console.WriteLine($"      Field controls: {count} checks, false corrections=0.");
    }

    public static void ExplicitPolicyWins()
    {
        var engine = new DecisionEngine();
        foreach (var context in Contexts)
        {
            foreach (var token in new[] { "vyt", "yfgbib", "ukzym" })
            {
                foreach (var punctuation in new[] { "", ".", "," })
                    Require(!engine.Evaluate(token + punctuation,
                        new UserCorrectionPolicy([token], []), context).ShouldCorrect,
                        $"Exclusion bypassed: {token + punctuation}/{context}.");
                var rule = new UserCorrectionPolicy([], [new UserCorrectionRule(token, "override")]);
                Require(engine.Evaluate(token, rule, context).Replacement == "override",
                    $"Explicit replacement bypassed: {token}/{context}.");
                foreach (var settings in new[] {
                    new RecognitionSettings(MinimumWordLength: 20),
                    new RecognitionSettings(MinimumReplacementScore: 100),
                    new RecognitionSettings(MinimumScoreDifference: 100) })
                    Require(!new DecisionEngine(settings).Evaluate(token, null, context).ShouldCorrect,
                        $"Explicit thresholds bypassed: {token}/{context}.");
            }
            foreach (var token in new[] { "j,]zcyb", "J<}ZCYB" })
                foreach (var punctuation in new[] { "", ".", "," })
                    Require(!engine.Evaluate(token + punctuation,
                        new UserCorrectionPolicy([token], []), context).ShouldCorrect,
                        $"Layout-key punctuation bypassed exclusion: {token + punctuation}/{context}.");
            Require(engine.Evaluate("J,]ZCYB", null, context).Replacement == "ОбъЯСНИ",
                "Unshifted punctuation was incorrectly uppercased.");
            var sourceRule = new UserCorrectionPolicy([],
                [new UserCorrectionRule("штуку", "replacement")]);
            Require(engine.Evaluate("штуку", sourceRule, context).Replacement == "replacement",
                "Known-word barrier bypassed explicit replacement.");
            var permissive = new DecisionEngine(new RecognitionSettings(
                MinimumReplacementScore: 20, MinimumScoreDifference: 0));
            foreach (var token in new[] { "table,", "hello.", "штуку," })
                Require(!permissive.Evaluate(token, null, context).ShouldCorrect,
                    $"Numeric thresholds bypassed a known original: {token}/{context}.");
        }
    }

    public static void ExactPolicyCoversOuterLayoutKeys()
    {
        var engine = new DecisionEngine();
        foreach (var context in Contexts)
        {
            foreach (var (token, replacement) in new[]
                     {
                         ("dsnzyens[", "вытянутых"), ("[fyf", "хана"),
                         (";bpym", "жизнь"), ("'nj", "это")
                     })
            {
                var automatic = engine.Evaluate(token, null, context);
                if (token == "[fyf" && context != DetectedLanguage.Unknown)
                    Require(automatic.Action == RecognitionAction.Ambiguous && automatic.Replacement == "ана",
                        $"Context-sensitive automatic control changed: {token}/{context}.");
                else
                    Require(automatic.ShouldCorrect && automatic.Replacement == replacement,
                        $"Automatic control changed: {token}/{context}.");
                var exclusion = new UserCorrectionPolicy([token.ToUpperInvariant()], []);
                var excluded = engine.Evaluate(token, exclusion, context);
                Require(!excluded.ShouldCorrect && excluded.Classification.Kind == TokenKind.UserExcludedWord,
                    $"Exact exclusion bypassed: {token}/{context}.");

                var rule = new UserCorrectionRule(token, "override");
                var ruled = engine.Evaluate(token, new UserCorrectionPolicy([], [rule]), context);
                Require(ruled.Classification.Kind == TokenKind.UserRule && ruled.Replacement == "override" &&
                    CorrectionTextComposer.ReplaceCore(token, ruled.Original, ruled.Replacement) == "override",
                    $"Exact rule lost source characters: {token}/{context}.");
                Require(!engine.Evaluate(token, new UserCorrectionPolicy([token], [rule]), context).ShouldCorrect,
                    $"Rule bypassed exact exclusion: {token}/{context}.");
            }

            var specificRule = new UserCorrectionRule("dsnzyens[", "exact");
            var fallbackRule = new UserCorrectionRule("dsnzyens", "fallback");
            Require(engine.Evaluate("dsnzyens[", new UserCorrectionPolicy([], [specificRule, fallbackRule]), context)
                .Replacement == "exact", "Core rule displaced the exact rule.");
            Require(!engine.Evaluate("dsnzyens[", new UserCorrectionPolicy(["dsnzyens"], [specificRule]), context)
                .ShouldCorrect, "Exact rule bypassed a core exclusion.");

            var acceptedDecorated = engine.Evaluate("j,]zcyb;", new UserCorrectionPolicy([],
                [new UserCorrectionRule("j,]zcyb;", "override")]), context);
            Require(acceptedDecorated.Classification.Kind == TokenKind.UserRule &&
                CorrectionTextComposer.ReplaceCore("j,]zcyb;", acceptedDecorated.Original,
                    acceptedDecorated.Replacement) == "override",
                "Accepted layout interpretation bypassed the exact decorated rule.");
            Require(new TokenClassifier().Classify("hello;").Kind == TokenKind.CodeOrCommand &&
                !engine.Evaluate("hello;", new UserCorrectionPolicy([],
                    [new UserCorrectionRule("hello;", "override")]), context).ShouldCorrect,
                "Exact rule forced a rejected code-shaped layout candidate.");

            var decorated = engine.Evaluate("ghbdtn!", new UserCorrectionPolicy([],
                [new UserCorrectionRule("ghbdtn", "override")]), context);
            Require(CorrectionTextComposer.ReplaceCore("ghbdtn!", decorated.Original, decorated.Replacement) == "override!",
                "Core fallback stopped preserving punctuation.");
            foreach (var token in new[] { "https://example.com", "name@example.com", @"C:\Temp\file.txt" })
                Require(!engine.Evaluate(token, new UserCorrectionPolicy([],
                    [new UserCorrectionRule(token, "override")]), context).ShouldCorrect,
                    $"Exact rule bypassed structural protection: {token}/{context}.");
        }
    }

    public static void CompareLexicalPolicies()
    {
        var cases = RecognitionCorpus.LoadEmbedded(Resource);
        var oldCorpus = RecognitionCorpus.LoadEmbedded();
        var accepted = new List<(double Score, double Difference)>();
        foreach (var (score, difference) in new (double, double)[] {
            (45, 10), (40, 10), (40, 5), (35, 10), (35, 5), (35, 3), (35, 0) })
        {
            var engine = new DecisionEngine(dataProvider: new TrialProvider(score, difference));
            var failures = new List<string>();
            var count = 0;
            foreach (var entry in cases) CheckVariants(engine, entry, failures, ref count);
            var oldResult = RecognitionBenchmark.Run(engine, oldCorpus);
            var safe = failures.Count == 0 && oldResult.FalsePositives == 0 &&
                oldResult.IncorrectReplacements == 0 && oldResult.CorrectConversions >= 158;
            Console.WriteLine($"      Lexical policy {score}/{difference}: " +
                $"field mismatches={failures.Count}, old correct={oldResult.CorrectConversions}, " +
                $"old false={oldResult.FalsePositives}, accepted={safe}.");
            if (score == 35 && difference == 3 && failures.Count != 0)
                Console.WriteLine("      Remaining: " + Describe(failures));
            if (safe) accepted.Add((score, difference));
        }
        Require(accepted.Count > 0, "No lexical policy passed the fixed controls.");
        var selected = EmbeddedRecognitionDataProvider.Instance.GetData().Policy.KnownWordCandidate!;
        Require(selected.MinimumReplacementScore == accepted[0].Score &&
            selected.MinimumScoreDifference == accepted[0].Difference,
            $"Selected policy is not the strictest passing trial: {accepted[0]}.");
    }

    private static void CheckVariants(DecisionEngine engine, RecognitionCorpusEntry entry,
        List<string> failures, ref int count)
    {
        // Shifted punctuation is a letter key too: ОБЪЯСНИ is J<}ZCYB,
        // not J,]ZCYB. UpperInvariant on Latin alone loses that distinction.
        var upperExpected = entry.ExpectedReplacement?.ToUpperInvariant();
        var upperInput = upperExpected is null ? entry.Input.ToUpperInvariant() :
            new LayoutMapper().ConvertLayout(upperExpected);
        foreach (var (input, expected) in new[] {
            (entry.Input, entry.ExpectedReplacement),
            (char.ToUpperInvariant(entry.Input[0]) + entry.Input[1..],
                entry.ExpectedReplacement is { } word
                    ? char.ToUpperInvariant(word[0]) + word[1..] : null),
            (upperInput, upperExpected) })
        {
            foreach (var punctuation in new[] { "", ".", "," })
            {
                foreach (var context in Contexts)
                {
                    var decision = engine.Evaluate(input + punctuation, null, context);
                    var correct = entry.ExpectedAction == ExpectedRecognitionAction.Convert
                        ? decision.ShouldCorrect && decision.Replacement == expected
                        : !decision.ShouldCorrect;
                    if (correct && decision.ShouldCorrect)
                        correct = CorrectionTextComposer.ReplaceCore(input + punctuation,
                            decision.Original, decision.Replacement) == expected + punctuation;
                    if (!correct)
                        failures.Add($"{input + punctuation}/{context}: " +
                            $"{decision.Action}/{decision.Replacement}/{decision.Reason}");
                    count++;
                }
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Describe(IEnumerable<string> failures) =>
        string.Join("; ", failures.GroupBy(failure =>
                failure.Split('/')[0].TrimEnd('.', ',').ToLowerInvariant())
            .Select(group => $"{group.First()} ({group.Count()} variants)").Take(20));

    private sealed class PolicyVariantProvider(
        Func<RecognitionDataPack, RecognitionDataPack> change, string? englishNGram = null) : IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source = EmbeddedRecognitionDataProvider.Instance;
        public RecognitionDataPack GetData() => change(_source.GetData());
        public TextReader OpenNGramModel(DetectedLanguage language) =>
            language == DetectedLanguage.English && englishNGram is not null
                ? new StringReader(englishNGram) : _source.OpenNGramModel(language);
        public TextReader OpenFrequencyLexicon(DetectedLanguage language) => _source.OpenFrequencyLexicon(language);
        public TextReader OpenShortWordLexicon(DetectedLanguage language) => _source.OpenShortWordLexicon(language);
    }

    private sealed class TrialProvider(double score, double difference) : IRecognitionDataProvider
    {
        private readonly IRecognitionDataProvider _source = EmbeddedRecognitionDataProvider.Instance;
        public RecognitionDataPack GetData()
        {
            var data = _source.GetData();
            return data with
            {
                Policy = data.Policy with
                {
                    KnownWordCandidate = data.Policy.KnownWordCandidate! with
                    {
                        MinimumReplacementScore = score,
                        MinimumScoreDifference = difference
                    }
                }
            };
        }
        public TextReader OpenNGramModel(DetectedLanguage language) => _source.OpenNGramModel(language);
        public TextReader OpenFrequencyLexicon(DetectedLanguage language) => _source.OpenFrequencyLexicon(language);
        public TextReader OpenShortWordLexicon(DetectedLanguage language) => _source.OpenShortWordLexicon(language);
    }
}
