using System.IO;
using System.Reflection;
using System.Text.Json;
using LanguageSwitcher;
using LanguageSwitcher.Core.Correction;
using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;
using LanguageSwitcher.Notifications;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;
using LanguageSwitcher.Statistics;
using LanguageSwitcher.Tests;
using LanguageSwitcher.UI;

if (args is ["--live-input"]) return LiveInputCheck.Run(target: false);
if (args is ["--list-release-input"]) return LiveInputCheck.ListReleaseCases();
if (args is ["--live-release-input"]) return LiveInputCheck.RunRelease();
if (args is ["--live-input-target", var livePipe]) return LiveInputCheck.Run(target: true, livePipe);
if (args is ["--live-dpi"]) return AppearanceTests.RunLiveDpi();

TestRunOptions options;
try
{
    options = TestRunOptions.Parse(args);
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine("Use --help to see available options.");
    return 2;
}

if (options.ShowHelp)
{
    TestRunOptions.WriteHelp();
    return 0;
}

if (options.ProbeToken is not null)
{
    return RecognitionProbe.Run(
        options.ProbeToken,
        options.ProbeContext);
}

var mapper = new LayoutMapper();
var tokenClassifier = new TokenClassifier();
var decisionEngine = new DecisionEngine();
var tests = new (string Name, Action Run)[]
{
    ("English to Russian", () => Equal("привет", mapper.ConvertLayout("ghbdtn"))),
    ("Russian to English", () => Equal("hello", mapper.ConvertLayout("руддщ"))),
    ("First letter case", () => Equal("Привет", mapper.ConvertLayout("Ghbdtn"))),
    ("Upper case", () => Equal("ПРИВЕТ", mapper.ConvertLayout("GHBDTN"))),
    ("Reverse first letter case", () => Equal("Hello", mapper.ConvertLayout("Руддщ"))),
    ("Spaces and punctuation", () => Equal("руддщб цщкдв!", mapper.ConvertLayout("hello, world!"))),
    ("Digits are preserved", () => Equal("еуые123", mapper.ConvertLayout("test123"))),
    ("Punctuation-only text is unchanged", () => Equal("123 !?.,", mapper.ConvertLayout("123 !?.,"))),
    ("Selection toggles an unambiguous decimal without directing a layout switch", () =>
    {
        foreach (var (original, expected) in new[]
        {
            ("3,0", "3.0"), ("3.0", "3,0"), ("-12.05", "-12,05"),
            ("+1234,567", "+1234.567")
        })
        {
            Equal(expected, mapper.ConvertSelection(original, out var direction));
            EqualValue(LayoutConversionDirection.None, direction);
        }

        Equal("3,0", mapper.ConvertLayout("3,0"));
    }),
    ("Selection leaves ambiguous numeric formats unchanged", () =>
    {
        foreach (var original in new[]
        {
            "1,000", "-123.456", "12.12.2026", "12/12/2026", "1.2.3", "10,20-30,40",
            "3,", ".5", "42", "1 234,56", "1,234.56", "+."
        })
        {
            Equal(original, mapper.ConvertSelection(original, out var direction));
            EqualValue(LayoutConversionDirection.None, direction);
        }
    }),
    ("Selection keeps text layout conversion", () =>
    {
        Equal("привет", mapper.ConvertSelection("ghbdtn", out var englishDirection));
        EqualValue(LayoutConversionDirection.EnglishToRussian, englishDirection);
        Equal("hello", mapper.ConvertSelection("руддщ", out var russianDirection));
        EqualValue(LayoutConversionDirection.RussianToEnglish, russianDirection);
    }),
    ("Empty text is unchanged", () => Equal(string.Empty, mapper.ConvertLayout(string.Empty))),
    ("Explicit conversion round trip", () =>
    {
        const string source = "Qwerty [] {};':\",./?";
        Equal(source, mapper.ConvertToEnglish(mapper.ConvertToRussian(source)));
    }),
    ("Layout map identifies punctuation-shaped Russian letter keys", () =>
    {
        foreach (var character in "`[];',.~{}:\"<>")
        {
            True(
                LayoutMap.IsEnglishKeyForRussianLetter(character),
                $"{character} was not recognized as a layout letter key.");
        }

        foreach (var character in "!?/-")
        {
            False(
                LayoutMap.IsEnglishKeyForRussianLetter(character),
                $"{character} was incorrectly recognized as a layout letter key.");
        }
    }),
    ("Layout conversion avoids temporary character buffers", () =>
    {
        for (var warmup = 0; warmup < 100; warmup++) _ = mapper.ConvertToRussian("ghbdtn");
        var before = GC.GetAllocatedBytesForCurrentThread();
        string result = string.Empty;
        for (var index = 0; index < 10000; index++) result = mapper.ConvertToRussian("ghbdtn");
        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 10000D;
        Equal("привет", result);
        Console.WriteLine($"      Layout conversion allocation: {bytes:F0} B/word");
        True(bytes <= 64, "Layout conversion still allocates temporary character storage.");
    }),
    ("Word buffer tracks the current word", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "руддщ")
        {
            buffer.Append(character);
        }

        var candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException("Correction candidate was not created.");

        Equal("руддщ", candidate.Text);
        EqualInt(5, candidate.CharactersToDelete);
    }),
    ("Word buffer keeps one separator", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "ghbdtn")
        {
            buffer.Append(character);
        }

        buffer.Complete(' ');

        var candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException("Correction candidate was not created.");

        Equal("ghbdtn", candidate.Text);
        EqualChar(' ', candidate.TrailingCharacter);
        EqualInt(7, candidate.CharactersToDelete);
    }),
    ("Word buffer preserves a physical-key alternative", () =>
    {
        var buffer = new WordBuffer();
        buffer.Append('1', '1', LayoutConversionDirection.None);
        buffer.Append('2', '2', LayoutConversionDirection.None);
        buffer.Append(',', '.', LayoutConversionDirection.None);
        buffer.Append('5', '5', LayoutConversionDirection.None);

        var candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Physical-key candidate was not created.");
        Equal("12,5", candidate.Text);
        Equal("12.5", candidate.PhysicalAlternative ?? string.Empty);
        EqualValue(
            LayoutConversionDirection.None,
            candidate.PhysicalAlternativeDirection);

        buffer.Backspace();
        candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Physical-key candidate was lost after Backspace.");
        Equal("12,", candidate.Text);
        Equal("12.", candidate.PhysicalAlternative ?? string.Empty);

        buffer.Append('5', '5', LayoutConversionDirection.None);
        buffer.Complete(' ');
        candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Completed physical-key candidate was not preserved.");
        Equal("12.5", candidate.PhysicalAlternative ?? string.Empty);

        buffer.ApplyCorrection(candidate, "12.5");
        var corrected = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Corrected physical-key candidate was not preserved.");
        Equal("12.5", corrected.Text);
        Equal("12,5", corrected.PhysicalAlternative ?? string.Empty);
    }),
    ("Word buffer keeps punctuation-shaped layout letters", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "dsnzyens[")
        {
            if (char.IsLetterOrDigit(character) ||
                LayoutMap.IsEnglishKeyForRussianLetter(character))
            {
                buffer.Append(character);
            }
            else
            {
                buffer.Complete(character);
            }
        }

        buffer.Complete(' ');
        var candidate = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Correction candidate was not created.");

        Equal("dsnzyens[", candidate.Text);
        EqualChar(' ', candidate.TrailingCharacter);
        EqualInt(10, candidate.CharactersToDelete);
    }),
    ("Backspace reopens a completed word", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "test")
        {
            buffer.Append(character);
        }

        buffer.Complete(' ');
        buffer.Backspace();
        Equal("test", buffer.CurrentWord);
    }),
    ("Word buffer keeps a corrected current word", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "ghbdtn")
        {
            buffer.Append(character);
        }

        var previous = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Correction candidate was not created.");
        buffer.ApplyCorrection(previous, "привет");

        var corrected = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Corrected candidate was not preserved.");
        Equal("привет", corrected.Text);
        True(
            corrected.TrailingCharacter is null,
            "current word unexpectedly received a separator.");
    }),
    ("Word buffer keeps a corrected word before a separator", () =>
    {
        var buffer = new WordBuffer();
        foreach (var character in "руддщ")
        {
            buffer.Append(character);
        }

        buffer.Complete(' ');
        var previous = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Correction candidate was not created.");
        buffer.ApplyCorrection(previous, "hello");

        var corrected = buffer.GetCorrectionCandidate()
            ?? throw new InvalidOperationException(
                "Corrected candidate was not preserved.");
        Equal("hello", corrected.Text);
        EqualChar(' ', corrected.TrailingCharacter);
        EqualInt(6, corrected.CharactersToDelete);
    }),
    ("Analysis token buffer keeps URL punctuation", () =>
    {
        var buffer = new AnalysisTokenBuffer();
        foreach (var character in "https://example.com")
        {
            buffer.Append(character);
        }

        Equal("https://example.com", buffer.Complete()
            ?? throw new InvalidOperationException("Analysis token was not completed."));
    }),
    ("Short phrase buffer keeps at most three adjacent words", () =>
    {
        var buffer = new ShortPhraseBuffer();
        True(
            buffer.CompleteToken("z", ' ') is null,
            "first short word unexpectedly completed a phrase");
        True(
            buffer.CompleteToken("yt", ' ') is null,
            "second short word unexpectedly completed a phrase");
        True(
            buffer.CompleteToken("z", ' ') is null,
            "third short word unexpectedly completed a phrase");

        var prefix = buffer.CompleteToken("pyf.", ' ')
            ?? throw new InvalidOperationException(
                "Short phrase prefix was not created.");
        EqualInt(3, prefix.ShortWords.Count);
        Equal("z", prefix.ShortWords[0]);
        Equal("yt", prefix.ShortWords[1]);
        Equal("z", prefix.ShortWords[2]);
        Equal("z yt z", prefix.Text);
        False(buffer.HasPendingWords, "prefix was not consumed");
    }),
    ("Short phrase buffer rejects overflow and broken spacing", () =>
    {
        var buffer = new ShortPhraseBuffer();
        buffer.CompleteToken("z", ' ');
        buffer.CompleteToken("b", ' ');
        buffer.CompleteToken("yt", ' ');
        buffer.CompleteToken("z", ' ');
        True(
            buffer.CompleteToken("pyf.", ' ') is null,
            "overflowed prefix was partially reused");

        buffer.CompleteToken("z", ' ');
        buffer.CompleteToken("", ' ');
        True(
            buffer.CompleteToken("pyf.", ' ') is null,
            "double spacing preserved a prefix");

        buffer.CompleteToken("z", '\n');
        True(
            buffer.CompleteToken("pyf.", ' ') is null,
            "line boundary preserved a prefix");
    }),
    ("Short phrase buffer rejects the suffix of a suppressed prefix", () =>
    {
        for (var suppressedIndex = 0; suppressedIndex < 3; suppressedIndex++)
        {
            var buffer = new ShortPhraseBuffer();
            var words = new[] { "z", "b", "yt" };
            for (var index = 0; index < words.Length; index++)
            {
                buffer.CompleteToken(words[index], ' ',
                    suppressPhrase: index == suppressedIndex);
            }

            False(buffer.HasPendingWords, "suppressed suffix remained buffered");
            True(buffer.CompleteToken("pyf.", ' ') is null,
                "suppressed prefix was partially reused");

            buffer.CompleteToken("z", ' ');
            var prefix = buffer.CompleteToken("pyf.", ' ')
                ?? throw new InvalidOperationException("next phrase remained blocked");
            Equal("z", prefix.Text);
        }

        foreach (var boundary in new char?[] { ' ', '\n', null })
        {
            var buffer = new ShortPhraseBuffer();
            buffer.CompleteToken("z", ' ', suppressPhrase: true);
            buffer.CompleteToken("", boundary);
            buffer.CompleteToken("yt", ' ');
            True(buffer.CompleteToken("pyf.", ' ') is not null,
                "explicit boundary did not clear phrase suppression");
        }
    }),
    ("Short phrase recognizer restores a Russian prefix", () =>
    {
        var buffer = new ShortPhraseBuffer();
        var recognizer = new ShortPhraseRecognizer();
        buffer.CompleteToken("z", ' ');
        buffer.CompleteToken("yt", ' ');
        var prefix = buffer.CompleteToken("pyf.", ' ');
        var correction = recognizer.Evaluate(
                prefix,
                "pyf.",
                decisionEngine.Evaluate("pyf."))
            ?? throw new InvalidOperationException(
                "Short Russian phrase was not recognized.");

        Equal("z yt pyf.", correction.OriginalText);
        Equal("я не знаю", correction.ReplacementText);
        EqualInt(10, correction.CharactersToReplace);
        EqualInt(49, recognizer.ShortWordCount);
    }),
    ("Short phrase recognizer restores three Russian prefix words", () =>
    {
        var buffer = new ShortPhraseBuffer();
        var recognizer = new ShortPhraseRecognizer();
        buffer.CompleteToken("z", ' ');
        buffer.CompleteToken(",", ' ');
        buffer.CompleteToken("yt", ' ');
        var prefix = buffer.CompleteToken("crfpfk", ' ');
        var correction = recognizer.Evaluate(
                prefix,
                "crfpfk",
                decisionEngine.Evaluate("crfpfk"))
            ?? throw new InvalidOperationException(
                "Three-word Russian prefix was not recognized.");

        Equal("z , yt crfpfk", correction.OriginalText);
        Equal("я б не сказал", correction.ReplacementText);
        EqualInt(14, correction.CharactersToReplace);
    }),
    ("Short phrase conversational anchor respects excluded prefix", () =>
    {
        var recognizer = new ShortPhraseRecognizer();
        foreach (var exclude in new[] { false, true })
        {
            var policy = exclude ? new UserCorrectionPolicy(["z"], []) : UserCorrectionPolicy.Empty;
            var buffer = new ShortPhraseBuffer();
            var first = decisionEngine.Evaluate("z", policy);
            buffer.CompleteToken("z", ' ', suppressPhrase: first.Classification.Kind == TokenKind.UserExcludedWord);
            var phrase = recognizer.Evaluate(buffer.CompleteToken("nen", ' '), "nen", decisionEngine.Evaluate("nen", policy));
            if (exclude) True(phrase is null, "Excluded prefix was overwritten.");
            else Equal("я тут", phrase?.ReplacementText ?? "");
        }
    }),
    ("Short phrase recognizer preserves case", () =>
    {
        var recognizer = new ShortPhraseRecognizer();
        var prefix = new ShortPhrasePrefix(["Z", "yt"]);
        var correction = recognizer.Evaluate(
                prefix,
                "pyf.",
                decisionEngine.Evaluate("pyf."))
            ?? throw new InvalidOperationException(
                "Capitalized short phrase was not recognized.");

        Equal("Я не знаю", correction.ReplacementText);
    }),
    ("Short phrase recognizer needs a normal Russian anchor", () =>
    {
        var recognizer = new ShortPhraseRecognizer();
        var prefix = new ShortPhrasePrefix(["z", "yt"]);
        True(
            recognizer.Evaluate(
                prefix,
                "home",
                decisionEngine.Evaluate("home")) is null,
            "correct English anchor triggered a phrase");
        True(
            recognizer.Evaluate(
                prefix,
                "знаю",
                decisionEngine.Evaluate("знаю")) is null,
            "reverse direction triggered a phrase");
        True(
            recognizer.Evaluate(
                new ShortPhrasePrefix(["q"]),
                "pyf.",
                decisionEngine.Evaluate("pyf.")) is null,
            "unknown short Russian word triggered a phrase");
    }),
    ("Short phrase never expands the existing cyst ambiguity", () =>
    {
        var recognizer = new ShortPhraseRecognizer();
        var correction = recognizer.Evaluate(
            new ShortPhrasePrefix(["a"]),
            "cyst",
            decisionEngine.Evaluate("cyst"));
        True(
            correction is null,
            "existing cyst ambiguity expanded into a phrase");
    }),
    ("Short phrase corpus preserves safe conversions without false corrections", () =>
    {
        var corpus = ShortPhraseCorpus.LoadEmbedded();
        EqualInt(416, corpus.Count);
        EqualInt(207, corpus.Count(entry => entry.ShouldCorrect));
        EqualInt(209, corpus.Count(entry => !entry.ShouldCorrect));

        var recognizer = new ShortPhraseRecognizer();
        var corrected = 0;
        var falseCorrections = 0;
        foreach (var entry in corpus)
        {
            var words = entry.Input.Split(' ');
            var anchor = words[^1];
            var buffer = new ShortPhraseBuffer();
            for (var index = 0; index < words.Length - 1; index++)
            {
                buffer.CompleteToken(words[index], ' ');
            }

            var prefix = buffer.CompleteToken(anchor, ' ');
            var correction = recognizer.Evaluate(
                prefix,
                anchor,
                decisionEngine.Evaluate(anchor));
            if (entry.ShouldCorrect)
            {
                True(
                    correction is not null,
                    $"missed phrase: {entry.Input}");
                Equal(
                    entry.Expected,
                    correction?.ReplacementText ?? string.Empty);
                EqualInt(
                    entry.Input.Length + 1,
                    correction?.CharactersToReplace ?? 0);
                corrected++;
            }
            else if (correction is not null)
            {
                falseCorrections++;
            }
        }

        EqualInt(207, corrected);
        EqualInt(0, falseCorrections);
    }),
    ("Short phrase recognition stays inside performance budget", () =>
    {
        const int iterations = 100_000;
        var recognizer = new ShortPhraseRecognizer();
        var prefix = new ShortPhrasePrefix(["z", "yt"]);
        var decision = decisionEngine.Evaluate("pyf.");
        _ = recognizer.Evaluate(prefix, "pyf.", decision);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var index = 0; index < iterations; index++)
        {
            _ = recognizer.Evaluate(prefix, "pyf.", decision);
        }

        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        var microsecondsPerCandidate =
            elapsed.TotalMicroseconds / iterations;
        True(
            microsecondsPerCandidate <= 10,
            $"short-phrase candidate took {microsecondsPerCandidate:F2} us");
    }),
    ("Classifier excludes internet addresses", () =>
    {
        EqualValue(TokenKind.Url, tokenClassifier.Classify("https://example.com").Kind);
        EqualValue(TokenKind.Url, tokenClassifier.Classify("www.example.com").Kind);
        EqualValue(TokenKind.Url, tokenClassifier.Classify("example.com").Kind);
        EqualValue(TokenKind.Email, tokenClassifier.Classify("name@example.com").Kind);
    }),
    ("Classifier excludes file paths", () =>
    {
        EqualValue(TokenKind.FilePath, tokenClassifier.Classify(@"C:\Users\Name").Kind);
        EqualValue(TokenKind.FilePath, tokenClassifier.Classify("./folder/file").Kind);
    }),
    ("Classifier excludes code and identifiers", () =>
    {
        EqualValue(TokenKind.CodeOrCommand, tokenClassifier.Classify("dotnet").Kind);
        EqualValue(TokenKind.CodeOrCommand, tokenClassifier.Classify("Console.WriteLine").Kind);
        EqualValue(TokenKind.MixedIdentifier, tokenClassifier.Classify("myVariable").Kind);
        EqualValue(TokenKind.MixedIdentifier, tokenClassifier.Classify("GetUserName").Kind);
        EqualValue(TokenKind.MixedIdentifier, tokenClassifier.Classify("snake_case").Kind);
    }),
    ("Classifier excludes digits and short words", () =>
    {
        EqualValue(TokenKind.ContainsDigits, tokenClassifier.Classify("Windows11").Kind);
        EqualValue(TokenKind.ContainsDigits, tokenClassifier.Classify("RTX5070").Kind);
        EqualValue(TokenKind.TooShort, tokenClassifier.Classify("hi").Kind);
        EqualValue(TokenKind.NormalWord, tokenClassifier.Classify("hello").Kind);
        EqualValue(TokenKind.NormalWord, tokenClassifier.Classify("привет").Kind);
    }),
    ("Embedded recognition data loads as a separate versioned pack", () =>
    {
        var data = EmbeddedRecognitionDataProvider.Instance.GetData();

        EqualInt(7, data.SchemaVersion);
        Equal("2026.12-v23", data.DataVersion);
        EqualInt(3, data.Policy.MinimumWordLength);
        True(
            data.Policy.FrequencyEvidenceWeight == 1,
            "The validated frequency evidence weight is invalid.");
        EqualInt(
            9,
            data.Policy.StandaloneLayoutKeyCandidate.MinimumLength);
        True(
            data.Policy.StandaloneLayoutKeyCandidate
                .MinimumReplacementScore == 45,
            "Standalone layout-key threshold is invalid.");
        EqualInt(4, data.Policy.EnglishToRussian.Count);
        EqualInt(4, data.Policy.RussianToEnglish.Count);
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.EnglishToRussian,
                    3)
                .MinimumReplacementScore == 80,
            "EN-RU short-word replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.EnglishToRussian,
                    5)
                .MinimumReplacementScore == 65,
            "EN-RU 4-5 letter replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.EnglishToRussian,
                    7)
                .MinimumReplacementScore == 55,
            "EN-RU medium-word replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.EnglishToRussian,
                    12)
                .MinimumReplacementScore == 55,
            "EN-RU long-word replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.EnglishToRussian,
                    12)
                .MinimumScoreDifference == 25,
            "EN-RU long-word difference threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.RussianToEnglish,
                    5)
                .MinimumReplacementScore == 65,
            "RU-EN 4-5 letter replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.RussianToEnglish,
                    5)
                .MinimumScoreDifference == 20,
            "RU-EN 4-5 letter difference threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.RussianToEnglish,
                    7)
                .MinimumReplacementScore == 60,
            "RU-EN medium-word replacement threshold is invalid.");
        True(
            data.Policy
                .GetThresholds(
                    LayoutConversionDirection.RussianToEnglish,
                    7)
                .MinimumScoreDifference == 25,
            "RU-EN medium-word difference threshold is invalid.");
        Throws<ArgumentOutOfRangeException>(() =>
            data.Policy.GetThresholds(
                LayoutConversionDirection.None,
                3));
        GreaterOrEqualInt(data.Russian.CommonStarts.Count, 10);
        True(
            data.Russian.ShortWordLexicon is not null,
            "Russian short-word lexicon metadata is missing.");
        True(
            data.English.ShortWordLexicon is null,
            "Unvalidated English short-word lexicon was enabled.");
        GreaterOrEqualInt(data.English.CommonStarts.Count, 10);
        GreaterOrEqualInt(data.ProtectedCodeTerms.Count, 30);
        True(
            data.ProtectedCodeTerms.Contains("BREAK"),
            "protected terms must be case-insensitive.");
        Equal(
            "leipzig-rus-news-2024-100k-min3-v1",
            data.Russian.FrequencyLexicon.DataVersion);
        Equal(
            "leipzig-eng-news-2024-100k-min3-v1",
            data.English.FrequencyLexicon.DataVersion);
        True(
            !string.IsNullOrWhiteSpace(
                data.Russian.FrequencyLexicon.Source),
            "Russian frequency source metadata is empty.");
        True(
            !string.IsNullOrWhiteSpace(
                data.English.FrequencyLexicon.License),
            "English frequency license metadata is empty.");

        using var russianReader =
            EmbeddedRecognitionDataProvider.Instance.OpenNGramModel(
                DetectedLanguage.Russian);
        using var englishReader =
            EmbeddedRecognitionDataProvider.Instance.OpenNGramModel(
                DetectedLanguage.English);
        EqualInt(503, NGramModel.Load(russianReader).EntryCount);
        EqualInt(511, NGramModel.Load(englishReader).EntryCount);

        using var russianFrequencyReader =
            EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(
                DetectedLanguage.Russian);
        using var englishFrequencyReader =
            EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(
                DetectedLanguage.English);
        EqualInt(
            36699,
            FrequencyLexicon.Load(russianFrequencyReader).EntryCount);
        EqualInt(
            17751,
            FrequencyLexicon.Load(englishFrequencyReader).EntryCount);
    }),
    ("Recognition context-free regressions preserve correct words", ContextFreeRecognitionTests.Regressions),
    ("Recognition short conversational words work in both directions without overriding controls", ContextFreeRecognitionTests.ShortConversationalWords),
    ("Recognition field regressions respect words and language context", FieldRecognitionTests.Regressions),
    ("Recognition missing imperative is independent of previous language", FieldRecognitionTests.MissingImperativeIsContextIndependent),
    ("Recognition long English dictionary words require safe evidence", ContextFreeRecognitionTests.LongEnglishWords),
    ("Recognition near-threshold words require independent evidence and ordinary gap", FieldRecognitionTests.NearThresholdKnownWordBoundaries),
    ("Recognition field controls preserve correct Russian and English", FieldRecognitionTests.Controls),
    ("Recognition field policy preserves explicit exclusions and thresholds", FieldRecognitionTests.ExplicitPolicyWins),
    ("Recognition exact policy covers outer layout-key letters", FieldRecognitionTests.ExactPolicyCoversOuterLayoutKeys),
    ("Recognition field lexical policy trials preserve fixed controls", FieldRecognitionTests.CompareLexicalPolicies),
    ("Recognition known-word fallback respects rules and thresholds", ContextFreeRecognitionTests.Boundaries),
    ("Recognition known-word fallback adds no dictionary false corrections", ContextFreeRecognitionTests.DictionaryControls),
    ("Recognition context-free policy preserves independent baseline controls", ContextFreeRecognitionTests.BaselineControls),
    ("Recognition context-free separate conversational and Latin controls", ContextFreeRecognitionTests.SeparateControls),
    ("Recognition conflicting structural evidence stays unchanged", ContextFreeRecognitionTests.ConflictingEvidenceStaysUnchanged),
    ("Frequency lexicon parses exact versioned language evidence", () =>
    {
        using var reader = new StringReader(
            """
            # Test-only sample, never embedded into runtime language data.
            alpha 1000
            beta 10
            """);
        var lexicon = FrequencyLexicon.Load(reader);

        EqualInt(2, lexicon.EntryCount);
        Greater(lexicon.Score("ALPHA"), lexicon.Score("beta"));
        True(
            lexicon.Score("missing") == 0,
            "An absent word must not receive frequency evidence.");

        Throws<InvalidDataException>(() =>
        {
            using var duplicateReader = new StringReader(
                """
                alpha 10
                ALPHA 20
                """);
            FrequencyLexicon.Load(duplicateReader);
        });
        Throws<InvalidDataException>(() =>
        {
            using var invalidReader =
                new StringReader("word not-a-number");
            FrequencyLexicon.Load(invalidReader);
        });
        Throws<InvalidDataException>(() =>
        {
            using var extraFieldReader = new StringReader("word\t 10 extra");
            FrequencyLexicon.Load(extraFieldReader);
        });
    }),
    ("Frequency lexicon preserves exact scores and zero evidence boundaries", () =>
    {
        using var reader = new StringReader("alpha 99\nbeta 9\ntiny 1e-300");
        var lexicon = FrequencyLexicon.Load(reader);
        True(lexicon.Score("alpha") == 100 && lexicon.Score("BETA") == 50,
            "Normalized scores lost their exact logarithmic ratios.");
        True(lexicon.Contains("TINY") && lexicon.Score("tiny") == 0,
            "Known words with rounded zero evidence were lost.");
        using var tinyReader = new StringReader("tiny 1e-300");
        var tiny = FrequencyLexicon.Load(tinyReader);
        True(tiny.Contains("tiny") && tiny.Score("tiny") == 0, "Zero logarithmic maximum must remain safe.");
        using var emptyReader = new StringReader("# no words");
        var empty = FrequencyLexicon.Load(emptyReader);
        True(empty.EntryCount == 0 && !empty.Contains("missing") && empty.Score("missing") == 0,
            "An empty dictionary produced frequency evidence.");
    }),
    ("Frequency lexicon scores match the original formula for every embedded entry", () =>
    {
        foreach (var language in new[] { DetectedLanguage.Russian, DetectedLanguage.English })
        {
            using var reader = EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(language);
            var text = reader.ReadToEnd();
            var entries = text.Split('\n').Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith('#'))
                .Select(line => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                .Select(parts => (Word: parts[0], Frequency: double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            var maximumLog = Math.Log(1 + entries.Max(entry => entry.Frequency));
            using var dictionaryReader = new StringReader(text);
            var lexicon = FrequencyLexicon.Load(dictionaryReader);
            foreach (var entry in entries)
            {
                var expected = Math.Clamp(100D * Math.Log(1 + entry.Frequency) / maximumLog, 0, 100);
                True(BitConverter.DoubleToInt64Bits(lexicon.Score(entry.Word)) == BitConverter.DoubleToInt64Bits(expected),
                    $"Frequency evidence changed: {language}/{entry.Word}.");
            }
            Console.WriteLine($"      Frequency evidence {language}: {entries.Length} bit-exact scores.");
        }
    }),
    ("Frequency lexicon lookup performance and allocation budget", () =>
    {
        var provider = EmbeddedRecognitionDataProvider.Instance;
        foreach (var language in new[] { DetectedLanguage.Russian, DetectedLanguage.English })
        {
            using var reader = provider.OpenFrequencyLexicon(language);
            var lines = reader.ReadToEnd().Split('\n').Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray();
            var words = lines.Take(512).Select(line => line.Split(' ', '\t')[0]).ToArray();
            using var dictionaryReader = provider.OpenFrequencyLexicon(language);
            var lexicon = FrequencyLexicon.Load(dictionaryReader);
            for (var trial = 0; trial < 5; trial++)
            {
                var result = RecognitionPerformanceProbe.MeasureFrequencyLookups(lexicon, words, 2000);
                True(result.AllocatedBytesPerEvaluation < 0.01, "Frequency lookup allocates per known word.");
                Console.WriteLine($"      Frequency lookup {language} trial {trial + 1}: " +
                    $"{result.MeanMicroseconds * 1000:F2} ns, {result.AllocatedBytesPerEvaluation:F4} B/lookup");
            }
        }
    }),
    ("Recognition identifies wrong-layout examples", () =>
    {
        var examples = new Dictionary<string, string>
        {
            ["ghbdtn"] = "привет",
            ["dhjlt"] = "вроде",
            ["e;t"] = "уже",
            ["cjj,otybt"] = "сообщение",
            ["[jxe"] = "хочу",
            ["[jhjij"] = "хорошо",
            [",tpjgfcyjcnm"] = "безопасность",
            ["руддщ"] = "hello",
            ["ефлу"] = "take",
            ["еру"] = "the",
            ["фззду"] = "apple",
            ["срусл"] = "check",
            ["ыефке"] = "start",
            ["фаеук"] = "after",
            ["фпфшт"] = "again",
            ["зкуыы"] = "press",
            ["сдщыу"] = "close",
            ["ыфму"] = "save",
            ["куыгде"] = "result",
            ["сщккусе"] = "correct",
            ["срфтпу"] = "change",
            ["дфнщге"] = "layout",
            ["игеещт"] = "button",
            ["aeyrwbz"] = "функция",
            ["rjvfylf"] = "команда",
            ["cnhjrf"] = "строка",
            ["lfyyst"] = "данные",
            ["yfcnhjqrf"] = "настройка",
            ["bcghfdbnm"] = "исправить",
            ["jghtltktybt"] = "определение",
            ["hfcgjpyfdfybt"] = "распознавание"
        };

        foreach (var example in examples)
        {
            var decision = decisionEngine.Evaluate(example.Key);
            True(
                decision.ShouldCorrect,
                $"{example.Key}: {decision.Reason}, " +
                $"{decision.OriginalScore:F1} → {decision.ReplacementScore:F1}");
            Equal(example.Value, decision.Replacement);
            GreaterOrEqual(decision.ScoreDifference, 20);
        }
    }),
    ("Recognition context ignores uncertain and unrecognized short tokens", () =>
    {
        var context = new RecentLanguageContext();
        context.Observe(decisionEngine.Evaluate("привет"));
        foreach (var token in new[] { "leiybks", "ye", "ds", "b", "z", "nfs" })
        {
            context.Observe(decisionEngine.Evaluate(token));
            EqualValue(DetectedLanguage.Russian, context.PreferredLanguage);
        }
        context.Reset();
        context.Observe(decisionEngine.Evaluate("ye"));
        EqualValue(DetectedLanguage.Unknown, context.PreferredLanguage);
        context.Observe(decisionEngine.Evaluate("на"));
        EqualValue(DetectedLanguage.Russian, context.PreferredLanguage);
    }),
    ("Recognition real-use phrase keeps reliable context between short words", () =>
    {
        var context = new RecentLanguageContext();
        var first = decisionEngine.Evaluate("[fyf", null, context.PreferredLanguage);
        True(first.ShouldCorrect, "leading layout letter was missed: " + first.Reason);
        Equal("хана", first.Replacement);
        context.Observe(first);
        var shortBuffer = new ShortPhraseBuffer();
        foreach (var token in new[] { "ye", "ds", "b" })
        {
            shortBuffer.CompleteToken(token, ' ');
            context.Observe(decisionEngine.Evaluate(token, null, context.PreferredLanguage));
        }
        var prefix = shortBuffer.CompleteToken("leiybks", ' ');
        var anchor = decisionEngine.Evaluate("leiybks", null, context.PreferredLanguage);
        var result = new ShortPhraseRecognizer().Evaluate(prefix, "leiybks", anchor);
        True(result is not null, "confident Russian context failed to restore the phrase");
        Equal("ну вы и душнилы", result!.ReplacementText);
    }),
    ("Recognition corroboration preserves common English punctuation", () =>
    {
        using var reader = EmbeddedRecognitionDataProvider.Instance.OpenFrequencyLexicon(
            DetectedLanguage.English);
        var checkedWords = 0;
        while (checkedWords < 2000 && reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || string.IsNullOrWhiteSpace(line)) continue;
            var word = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0];
            checkedWords++;
            foreach (var token in new[] { "[" + word, word + "]", "," + word, word + ",", "'" + word })
            {
                var result = decisionEngine.Evaluate(token);
                False(result.Reason == "CorroboratedLayoutKeyCandidate",
                    $"corroboration changed an English word: {token} -> {result.Replacement}");
            }
        }
        EqualInt(2000, checkedWords);
    }),
    ("Recognition keeps sentence punctuation beside a converted word", () =>
    {
        foreach (var (token, expected) in new[] { ("buhf.", "игра."), (",scnhj,", "быстро,"),
                     ("[e;t!", "хуже!"), ("yjxm.?", "ночью?"), ("цщкл,", "work,") })
        {
            var decision = decisionEngine.Evaluate(token);
            True(decision.ShouldCorrect, token);
            Equal(expected, CorrectionTextComposer.ReplaceCore(token, decision.Original, decision.Replacement));
        }
    }),
    ("Recognition sentence punctuation matrix maintains 90 percent per direction", ContextFreeRecognitionTests.SentenceMatrix),
    ("Input punctuation restores physical sign after backspace", () =>
    {
        var buffer = new AnalysisTokenBuffer();
        foreach (var ch in "ghbdtn") buffer.Append(ch);
        buffer.Append('/', false, '.');
        buffer.Append('x', false, 'ч');
        buffer.Backspace();
        var sign = buffer.LastKeyAlternative;
        var token = buffer.Complete()!;
        Equal("привет.", decisionEngine.Evaluate(token, null, DetectedLanguage.Unknown, false, sign).Replacement);
        True(buffer.LastKeyAlternative is null, "Completed token leaked punctuation");
    }),
    ("Recognition punctuation does not turn a prefix into a user rule", () =>
    {
        var rules = new UserCorrectionPolicy([], [new UserCorrectionRule("гугл", "Google")]);
        False(decisionEngine.Evaluate("гуглю", rules, DetectedLanguage.Unknown, false, '.').ShouldCorrect, "гуглю");
    }),
    ("Recognition preserves typed final letters and punctuation rules", () =>
    {
        foreach (var target in new[] { "болью", "возможностью", "делаю", "ночью", "люблю" })
        {
            var token = mapper.ConvertLayout(target);
            var typed = decisionEngine.Evaluate(token, null, DetectedLanguage.Unknown, false, target[^1]);
            True(typed.ShouldCorrect && typed.Replacement == target, target);
        }
        var excluded = new UserCorrectionPolicy(["ghbdtn"]);
        False(decisionEngine.Evaluate("ghbdtn/", excluded, DetectedLanguage.Unknown, false, '.').ShouldCorrect, "excluded");
        var rule = new UserCorrectionPolicy([], [new UserCorrectionRule("ghbdtn", "override")]);
        Equal("override.", decisionEngine.Evaluate("ghbdtn/", rule, DetectedLanguage.Unknown, false, '.').Replacement);
        Equal("override,", decisionEngine.Evaluate("ghbdtn?", rule, DetectedLanguage.Unknown, false, ',').Replacement);
        var exact = new UserCorrectionPolicy([], [new UserCorrectionRule("ghbdtn/", "exact")]);
        Equal("exact", decisionEngine.Evaluate("ghbdtn/", exact, DetectedLanguage.Unknown, false, '.').Replacement);
        False(decisionEngine.Evaluate("ghbdtn/", null, DetectedLanguage.Unknown, true, '.').ShouldCorrect, "NumPad divide");
    }),
    ("Input punctuation follows physical keys in both directions", InputScenarioMatrix.ValidateSentenceKeys),
    ("Recognition preserves known English words before a sentence period", () =>
    {
        foreach (var context in new[] { DetectedLanguage.Unknown, DetectedLanguage.English, DetectedLanguage.Russian })
        {
            foreach (var token in new[] { "bye.", "Bye.", "BYE." })
                False(decisionEngine.Evaluate(token, null, context).ShouldCorrect, token);
        }
    }),
    ("Recognition preserves plausible words", () =>
    {
        var words = new[]
        {
            "hello", "take", "apple", "steam", "language", "world", "nfs",
            "check", "start", "after", "again", "press", "close", "save",
            "result", "correct", "change", "layout", "button",
            "feature", "command", "string", "interface", "correction",
            "recognition",
            "привет", "сегодня", "хочу", "сказать", "как", "дела",
            "руку", "here"
        };

        foreach (var word in words)
        {
            False(decisionEngine.Evaluate(word).ShouldCorrect, word);
        }

        foreach (var token in new[]
                 {
                     "(hello)",
                     "word,",
                     "example.com"
                 })
        {
            False(decisionEngine.Evaluate(token).ShouldCorrect, token);
        }
    }),
    ("Recognition treats a trailing layout key as a Russian letter", () =>
    {
        var context = new RecentLanguageContext();
        var previousDecision = decisionEngine.Evaluate("на");
        context.Observe(previousDecision);
        EqualValue(DetectedLanguage.Russian, context.PreferredLanguage);

        var withoutContext = decisionEngine.Evaluate("dsnzyens[");
        True(
            withoutContext.ShouldCorrect,
            $"{withoutContext.Reason}, " +
            $"{withoutContext.OriginalScore:F1} -> " +
            $"{withoutContext.ReplacementScore:F1}");
        Equal("вытянутых", withoutContext.Replacement);
        Equal("KnownWordCandidate", withoutContext.Reason);
        var decision = decisionEngine.Evaluate(
            "dsnzyens[",
            userPolicy: null,
            preferredLanguage: context.PreferredLanguage);

        True(
            decision.ShouldCorrect,
            $"{decision.Reason}, " +
            $"{decision.OriginalScore:F1} -> {decision.ReplacementScore:F1}");
        Equal("вытянутых", decision.Replacement);
        Equal("KnownWordCandidate", decision.Reason);

        False(
            decisionEngine.Evaluate(
                "apple",
                userPolicy: null,
                preferredLanguage: DetectedLanguage.Russian).ShouldCorrect,
            "A correct English word was overridden by Russian context.");
        False(
            decisionEngine.Evaluate(
                "hello,",
                userPolicy: null,
                preferredLanguage: DetectedLanguage.Russian).ShouldCorrect,
            "English punctuation was reinterpreted as a Russian letter.");
        False(
            decisionEngine.Evaluate(
                "array[0]",
                userPolicy: null,
                preferredLanguage: DetectedLanguage.Russian).ShouldCorrect,
            "A code-shaped token was overridden by Russian context.");

        var protectedEnglishWords = new[]
        {
            "array", "items", "something", "values", "buffer",
            "result", "method", "language", "settings", "window"
        };
        foreach (var word in protectedEnglishWords)
        {
            False(
                decisionEngine.Evaluate($"{word}[").ShouldCorrect,
                $"A plausible English token was reinterpreted: {word}[");
        }

        var alternatingContext = new RecentLanguageContext();
        alternatingContext.Observe(decisionEngine.Evaluate("на"));
        alternatingContext.Observe(decisionEngine.Evaluate("apple"));
        EqualValue(
            DetectedLanguage.Unknown,
            alternatingContext.PreferredLanguage);
        alternatingContext.Observe(decisionEngine.Evaluate("world"));
        EqualValue(
            DetectedLanguage.English,
            alternatingContext.PreferredLanguage);
        alternatingContext.Reset();
        EqualValue(
            DetectedLanguage.Unknown,
            alternatingContext.PreferredLanguage);
    }),
    ("Manual correction resolves layout letters without eating punctuation", () =>
    {
        Equal(
            "dsnzyens[",
            decisionEngine.ResolveManualConversionCore("dsnzyens["));
        Equal(
            "hello",
            decisionEngine.ResolveManualConversionCore("hello,"));
    }),
    ("Recognition preserves code-shaped punctuation", () =>
    {
        foreach (var token in new[]
                 {
                     "x;y",
                     "foo;bar",
                     "value,item",
                     "name`"
                 })
        {
            var decision = decisionEngine.Evaluate(token);
            False(decision.ShouldCorrect, token);
            EqualValue(
                TokenKind.CodeOrCommand,
                decision.Classification.Kind);
        }
    }),
    ("Recognition exposes keep convert and ambiguous actions", () =>
    {
        EqualValue(
            RecognitionAction.Keep,
            decisionEngine.Evaluate("hello").Action);
        EqualValue(
            RecognitionAction.Convert,
            decisionEngine.Evaluate("ghbdtn").Action);
        EqualValue(
            RecognitionAction.Ambiguous,
            decisionEngine.Evaluate("zzzz").Action);
    }),
    ("Recognition decision exposes the two candidate scores", () =>
    {
        const string original = "hello";
        var replacement = mapper.ConvertLayout(original);
        var detector = new LanguageDetector();
        var originalAnalysis = detector.AnalyzeDetailed(original);
        var replacementAnalysis = detector.AnalyzeDetailed(replacement);
        var decision = decisionEngine.Evaluate(original);

        True(
            Math.Abs(
                decision.OriginalScore -
                originalAnalysis.Combined.English) < 0.0001,
            "Original candidate score is not exposed correctly.");
        True(
            Math.Abs(
                decision.ReplacementScore -
                replacementAnalysis.Combined.Russian) < 0.0001,
            "Replacement candidate score is not exposed correctly.");
        True(
            Math.Abs(
                decision.OriginalFrequencyScore -
                originalAnalysis.Frequency.English) < 0.0001 &&
            Math.Abs(
                decision.ReplacementFrequencyScore -
                replacementAnalysis.Frequency.Russian) < 0.0001,
            "Frequency evidence is not exposed correctly.");
        Greater(decision.OriginalFrequencyScore, 0);
    }),
    ("Recognition benchmark measures the current baseline", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbedded();
        var result = RecognitionBenchmark.Run(decisionEngine, corpus);

        GreaterOrEqualInt(result.Total, 100);
        GreaterOrEqualInt(result.ExpectedConversions, 40);
        GreaterOrEqualInt(result.ExpectedKeeps, 50);
        GreaterOrEqualInt(result.AmbiguousPredictions, 1);
        EqualInt(373, result.Total);
        EqualInt(161, result.ExpectedConversions);
        EqualInt(212, result.ExpectedKeeps);
        EqualInt(161, result.PredictedConversions);
        EqualInt(7, result.AmbiguousPredictions);
        EqualInt(161, result.CorrectConversions);
        EqualInt(212, result.TrueNegatives);
        EqualInt(0, result.FalsePositives);
        EqualInt(0, result.FalseNegatives);
        EqualInt(0, result.IncorrectReplacements);
        True(
            result.Directions.ContainsKey("EN-RU"),
            "EN-RU direction is absent.");
        True(
            result.Directions.ContainsKey("RU-EN"),
            "RU-EN direction is absent.");
        True(
            result.Categories.ContainsKey("wrong-layout"),
            "Wrong-layout category is absent.");
        True(
            result.Categories.ContainsKey("protected"),
            "Protected category is absent.");
        EqualInt(32, result.Categories["correct-real-use"].Total);
        EqualInt(33, result.Categories["wrong-layout-real-use"].Total);
        EqualInt(24, result.Categories["protected"].Total);
        EqualInt(16, result.Categories["correct-en-ru-focus"].Total);
        EqualInt(16, result.Categories["wrong-layout-en-ru-focus"].Total);
        EqualInt(
            16,
            result.Categories["correct-english-long-control"].Total);
        EqualInt(
            result.Total,
            result.Categories.Values.Sum(metrics => metrics.Total));
        EqualInt(
            result.Total,
            result.LengthBands.Values.Sum(metrics => metrics.Total));
        foreach (var expectedBand in new[] { "1-2", "3", "4-5", "6-8", "9+" })
        {
            True(
                result.LengthBands.ContainsKey(expectedBand),
                $"Length band {expectedBand} is absent.");
        }

        Console.WriteLine(
            $"      Baseline: {RecognitionBenchmark.FormatSummary(result)}");
        foreach (var direction in result.Directions.OrderBy(pair => pair.Key))
        {
            Console.WriteLine(
                $"      {direction.Key}: " +
                $"recall={direction.Value.Recall:P1}, " +
                $"correct={direction.Value.Correct}/" +
                $"{direction.Value.Total}");
        }

        Console.WriteLine("      By analyzed length:");
        foreach (var band in new[] { "1-2", "3", "4-5", "6-8", "9+" })
        {
            Console.WriteLine(
                $"        {band}: " +
                RecognitionBenchmark.FormatGroup(
                    result.LengthBands[band]));
        }

        Console.WriteLine("      By corpus category:");
        foreach (var category in result.Categories.OrderBy(pair => pair.Key))
        {
            Console.WriteLine(
                $"        {category.Key}: " +
                RecognitionBenchmark.FormatGroup(category.Value));
        }
    }),
    ("Recognition decision stays inside the performance budget", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbedded();
        var initialization =
            RecognitionPerformanceProbe.MeasureInitialization();
        var performance = RecognitionPerformanceProbe.Measure(
            decisionEngine,
            corpus,
            passes: 500);

        EqualInt(
            corpus.Count * 500,
            performance.EvaluationCount);
        True(
            performance.MeanMicroseconds < 2_000,
            "mean recognition time exceeded 2 ms");
        True(
            initialization.Milliseconds < 1_000,
            "recognition initialization exceeded 1 second");
        Console.WriteLine(
            $"      Initialization: " +
            $"{initialization.Milliseconds:F1} ms, " +
            $"{initialization.AllocatedBytes / 1_048_576D:F1} MiB allocated");
        Console.WriteLine(
            $"      Decisions: " +
            $"{performance.MeanMicroseconds:F2} µs/decision, " +
            $"{performance.AllocatedBytesPerEvaluation:F0} B/decision, " +
            $"{performance.EvaluationCount:N0} decisions in " +
            $"{performance.Elapsed.TotalMilliseconds:F0} ms");
        True(
            initialization.AllocatedBytes < 20 * 1_048_576,
            "recognition initialization allocated 20 MiB or more");
    }),
    ("Frequency evidence analyzer keeps validation separate", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbeddedSplit();
        var report = RecognitionFrequencyAnalyzer.Analyze(corpus);

        EqualInt(7, report.Trials.Count);
        EqualInt(290, report.Baseline.Tuning.Total);
        EqualInt(83, report.Baseline.Validation.Total);
        // Zero frequency weight still retains exact-word membership evidence.
        EqualInt(105, report.Baseline.Tuning.CorrectConversions);
        EqualInt(30, report.Baseline.Validation.CorrectConversions);

        Console.WriteLine(
            "      Frequency weight trials " +
            "(selected weight 1.00 is applied):");
        foreach (var trial in report.Trials)
        {
            Console.WriteLine(
                "        " +
                RecognitionFrequencyAnalyzer.FormatTrial(
                    trial,
                    report.Baseline));
        }

        var candidate = report.TuningCandidate;
        True(
            report.Trials.Single(trial => trial.Weight == 1).IsSafeOnTuning &&
            report.Trials.Single(trial => trial.Weight == 1).IsSafeOnValidation,
            "The configured frequency weight is unsafe.");
        True(
            report.CandidatePassesValidation,
            "The selected frequency weight failed validation.");
        Console.WriteLine(
            candidate is null
                ? "        No safe tuning candidate found."
                : $"        Tuning candidate: {candidate.Weight:F2}; " +
                  $"validation-pass={report.CandidatePassesValidation}.");
        if (candidate is not null)
        {
            var candidateMismatches = candidate.Tuning.Mismatches
                .Concat(candidate.Validation.Mismatches)
                .Select(mismatch => mismatch.Input)
                .ToHashSet(StringComparer.Ordinal);
            var newlyCorrect = report.Baseline.Tuning.Mismatches
                .Concat(report.Baseline.Validation.Mismatches)
                .Where(mismatch =>
                    mismatch.ExpectedAction ==
                    ExpectedRecognitionAction.Convert &&
                    !candidateMismatches.Contains(mismatch.Input))
                .Select(mismatch => mismatch.Input)
                .Take(12);
            Console.WriteLine(
                "        Newly correct samples: " +
                string.Join(", ", newlyCorrect));
        }
    }),
    ("Extended n-gram candidates keep validation separate", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbeddedSplit();
        var report = RecognitionNGramAnalyzer.Analyze(corpus);

        EqualInt(21, report.Trials.Count);
        EqualInt(
            124,
            report.BaselineTuning.CorrectConversions);
        EqualInt(
            37,
            report.BaselineValidation.CorrectConversions);

        Console.WriteLine(
            "      Extended n-gram candidates:");
        foreach (var trial in report.Trials)
        {
            Console.WriteLine(
                "        " +
                RecognitionNGramAnalyzer.FormatTrial(
                    trial,
                    report.BaselineTuning,
                    report.BaselineValidation));
        }

        Console.WriteLine(
            report.TuningCandidate is null
                ? "        No tuning candidate improves the baseline."
                : $"        Tuning candidate: " +
                  $"{report.TuningCandidate.Configuration.Name}; " +
                  $"validation-improves=" +
                  $"{report.CandidateImprovesValidation}.");
    }),
    ("Threshold analyzer proposes safe preliminary candidates", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbeddedSplit();
        var data = EmbeddedRecognitionDataProvider.Instance.GetData();
        var report = RecognitionThresholdAnalyzer.Analyze(
            decisionEngine,
            corpus,
            data.Policy);

        EqualInt(373, report.CorpusSize);
        EqualInt(290, report.TuningSize);
        EqualInt(83, report.ValidationSize);
        EqualInt(8, report.Groups.Count);
        foreach (var group in report.Groups)
        {
            True(
                group.Candidate.IsSafeOnCurrentCorpus,
                $"{group.Direction} {group.LengthLabel} candidate is unsafe.");
            GreaterOrEqualInt(
                group.Candidate.CorrectConversions,
                group.Current.CorrectConversions);
            if (!group.HasEnoughTuningEvidence)
            {
                False(
                    group.HasRecallImprovement,
                    $"{group.Direction} {group.LengthLabel} must not " +
                    "propose a candidate with insufficient evidence.");
            }
        }
        True(
            report.Groups.All(group =>
                group.HasEnoughValidationEvidence),
            "Every direction and length band must have validation evidence.");
        True(
            report.Groups.Any(group =>
                group.HasRecallImprovement),
            "The analyzer did not find any threshold candidate.");
        foreach (var group in report.Groups)
        {
            EqualInt(
                group.ValidationCurrent.Total,
                group.ValidationCandidate.Total);
        }

        Console.WriteLine(
            "      Threshold analysis after the current policy:");
        foreach (var group in report.Groups)
        {
            Console.WriteLine(
                "        " +
                RecognitionThresholdAnalyzer.FormatGroup(group));
        }
    }),
    ("Recognition corpus has stable tuning and validation partitions", () =>
    {
        var first = RecognitionCorpus.LoadEmbeddedSplit();
        var second = RecognitionCorpus.LoadEmbeddedSplit();
        var tuningInputs = first.Tuning
            .Select(entry => entry.Input)
            .ToHashSet(StringComparer.Ordinal);
        var validationInputs = first.Validation
            .Select(entry => entry.Input)
            .ToHashSet(StringComparer.Ordinal);

        EqualInt(373, first.All.Count);
        EqualInt(290, first.Tuning.Count);
        EqualInt(83, first.Validation.Count);
        EqualInt(0, tuningInputs.Intersect(validationInputs).Count());
        EqualInt(
            first.All.Count,
            tuningInputs.Union(validationInputs).Count());
        True(
            first.Validation
                .Select(entry => entry.Input)
                .SequenceEqual(
                    second.Validation.Select(entry => entry.Input)),
            "Recognition corpus partition is not stable.");
        True(
            first.Tuning.Any(entry =>
                entry.ExpectedAction == ExpectedRecognitionAction.Convert) &&
            first.Tuning.Any(entry =>
                entry.ExpectedAction == ExpectedRecognitionAction.Keep) &&
            first.Validation.Any(entry =>
                entry.ExpectedAction == ExpectedRecognitionAction.Convert) &&
            first.Validation.Any(entry =>
                entry.ExpectedAction == ExpectedRecognitionAction.Keep),
            "Both corpus partitions must contain Keep and Convert cases.");

        foreach (var conversion in first.All.Where(entry =>
                     entry.ExpectedAction ==
                     ExpectedRecognitionAction.Convert))
        {
            var pairedKeep = first.All.FirstOrDefault(entry =>
                entry.ExpectedAction ==
                ExpectedRecognitionAction.Keep &&
                string.Equals(
                    entry.Input,
                    conversion.ExpectedReplacement,
                    StringComparison.OrdinalIgnoreCase));
            if (pairedKeep is null)
            {
                continue;
            }

            True(
                tuningInputs.Contains(conversion.Input) ==
                tuningInputs.Contains(pairedKeep.Input),
                $"Paired corpus cases were split: " +
                $"{conversion.Input} / {pairedKeep.Input}.");
        }
    }),
    ("Recognition failure analysis explains every missed conversion", () =>
    {
        var corpus = RecognitionCorpus.LoadEmbeddedSplit();
        var report = RecognitionFailureAnalyzer.Analyze(
            decisionEngine,
            corpus);

        EqualInt(161, report.All.ExpectedConversions);
        EqualInt(161, report.All.CorrectConversions);
        EqualInt(0, report.All.Failures);
        EqualInt(124, report.Tuning.ExpectedConversions);
        EqualInt(124, report.Tuning.CorrectConversions);
        EqualInt(0, report.Tuning.Failures);
        EqualInt(37, report.Validation.ExpectedConversions);
        EqualInt(37, report.Validation.CorrectConversions);
        EqualInt(0, report.Validation.Failures);
        EqualInt(
            0,
            report.All.Causes.GetValueOrDefault(
                RecognitionFailureCause
                    .ReplacementScoreBelowThreshold));
        EqualInt(
            0,
            report.All.Causes.GetValueOrDefault(
                RecognitionFailureCause.ConflictingStructuralEvidence));
        EqualInt(
            0,
            report.All.Causes.GetValueOrDefault(
                RecognitionFailureCause.ExcludedAsCodeOrCommand));
        EqualInt(
            0,
            report.All.Causes.GetValueOrDefault(
                RecognitionFailureCause.TokenExtractionChanged));
        EqualInt(
            0,
            report.All.Causes.GetValueOrDefault(
                RecognitionFailureCause.ExcludedAsStructuredToken));
        EqualInt(
            report.All.Failures,
            report.All.Causes.Values.Sum());
        EqualInt(
            report.All.ExpectedConversions,
            report.All.Directions.Values.Sum(metrics =>
                metrics.ExpectedConversions));
        EqualInt(
            report.All.ExpectedConversions,
            report.All.LengthBands.Values.Sum(metrics =>
                metrics.ExpectedConversions));
        EqualInt(
            report.All.ExpectedConversions,
            report.Tuning.ExpectedConversions +
            report.Validation.ExpectedConversions);
        False(
            report.All.Causes.ContainsKey(
                RecognitionFailureCause.Other),
            "Every recognition failure must have a specific cause.");

        Console.WriteLine("      Recognition failure analysis:");
        Console.WriteLine(
            "        " +
            RecognitionFailureAnalyzer.FormatSummary(
                "all",
                report.All));
        Console.WriteLine(
            "        " +
            RecognitionFailureAnalyzer.FormatSummary(
                "tuning",
                report.Tuning));
        Console.WriteLine(
            "        " +
            RecognitionFailureAnalyzer.FormatSummary(
                "validation",
                report.Validation));
        Console.WriteLine("        Causes (all):");
        foreach (var cause in report.All.Causes
                     .OrderByDescending(pair => pair.Value)
                     .ThenBy(pair => pair.Key))
        {
            Console.WriteLine(
                $"          {cause.Key}: {cause.Value}");
        }
        Console.WriteLine("        By direction:");
        foreach (var direction in report.All.Directions
                     .OrderBy(pair => pair.Key))
        {
            Console.WriteLine(
                $"          {direction.Key}: " +
                $"failures={direction.Value.Failures}/" +
                $"{direction.Value.ExpectedConversions}, " +
                $"recall={direction.Value.Recall:P1}");
        }
        Console.WriteLine("        By expected word length:");
        foreach (var band in new[] { "1-2", "3", "4-5", "6-8", "9+" })
        {
            if (!report.All.LengthBands.TryGetValue(
                    band,
                    out var metrics))
            {
                continue;
            }

            Console.WriteLine(
                $"          {band}: " +
                $"failures={metrics.Failures}/" +
                $"{metrics.ExpectedConversions}, " +
                $"recall={metrics.Recall:P1}");
        }
    }),
    ("Embedded n-gram models prefer natural sequences", () =>
    {
        using var englishReader = EmbeddedRecognitionDataProvider.Instance
            .OpenNGramModel(DetectedLanguage.English);
        using var russianReader = EmbeddedRecognitionDataProvider.Instance
            .OpenNGramModel(DetectedLanguage.Russian);
        var englishModel = NGramModel.Load(englishReader);
        var russianModel = NGramModel.Load(russianReader);

        GreaterOrEqualInt(englishModel.EntryCount, 150);
        GreaterOrEqualInt(russianModel.EntryCount, 150);
        Greater(
            englishModel.Score("hello"),
            englishModel.Score("ghbdtn"));
        Greater(
            russianModel.Score("привет"),
            russianModel.Score("руддщ"));

        using var sampleReader = new StringReader("\U00010400\t60\n\U00010428  80");
        var sample = NGramModel.Load(sampleReader);
        EqualInt(1, sample.EntryCount);
        True(Math.Abs(sample.Score("\U00010400") - 91D) < 1e-12,
            "Case normalization or the last weight of the duplicate n-gram changed.");
        Throws<InvalidDataException>(() =>
        {
            using var extraFieldReader = new StringReader("ab 10 extra");
            NGramModel.Load(extraFieldReader);
        });
    }),
    ("Recognition token classifier preserves boundaries and precedence", () =>
    {
        TokenClassifierTests.BoundariesAndPrecedence();
    }),
    ("Recognition token classifier allocation baseline", () =>
    {
        TokenClassifierTests.MeasureAllocations();
    }),
    ("Excluded tokens never become candidates", () =>
    {
        False(decisionEngine.Evaluate("example.com").ShouldCorrect, "URL");
        False(decisionEngine.Evaluate("name@example.com").ShouldCorrect, "email");
        False(decisionEngine.Evaluate(@"C:\Users\Name").ShouldCorrect, "path");
        False(decisionEngine.Evaluate("Windows11").ShouldCorrect, "digits");
    }),
    ("User excluded words suppress automatic correction", () =>
    {
        var policy = new UserCorrectionPolicy(["GHBDTN"]);
        var decision = decisionEngine.Evaluate("ghbdtn", policy);

        False(decision.ShouldCorrect, "user excluded word");
        EqualValue(RecognitionAction.Keep, decision.Action);
        EqualValue(TokenKind.UserExcludedWord, decision.Classification.Kind);
    }),
    ("User rules override automatic recognition", () =>
    {
        var policy = new UserCorrectionPolicy(
            rules: [new UserCorrectionRule("djpmvb", "возьми")]);
        var decision = decisionEngine.Evaluate("djpmvb", policy);

        True(decision.ShouldCorrect, decision.Reason);
        EqualValue(RecognitionAction.Convert, decision.Action);
        Equal("возьми", decision.Replacement);
        EqualValue(TokenKind.UserRule, decision.Classification.Kind);
        EqualValue(DetectedLanguage.Russian, decision.TargetLanguage);
        True(
            decision.OriginalFrequencyScore == 0 &&
            decision.ReplacementFrequencyScore == 0,
            "A user rule must not be reported as frequency evidence.");
    }),
    ("User rules can correct short words", () =>
    {
        var policy = new UserCorrectionPolicy(
            rules: [new UserCorrectionRule("руд", "hel")]);
        var decision = decisionEngine.Evaluate("руд", policy);

        True(decision.ShouldCorrect, decision.Reason);
        EqualValue(RecognitionAction.Convert, decision.Action);
        Equal("hel", decision.Replacement);
        EqualValue(TokenKind.UserRule, decision.Classification.Kind);
    }),
    ("User exclusions take precedence over rules", () =>
    {
        var policy = new UserCorrectionPolicy(
            ["djpmvb"],
            [new UserCorrectionRule("djpmvb", "возьми")]);
        var decision = decisionEngine.Evaluate("djpmvb", policy);

        False(decision.ShouldCorrect, "excluded word must win");
        EqualValue(TokenKind.UserExcludedWord, decision.Classification.Kind);
    }),
    ("Settings normalize application names", () =>
    {
        var settings = new LanguageSwitcherSettingsSnapshot(
            ["NOTEPAD.EXE"],
            ["GHBDTN"],
            [new UserCorrectionRule("djpmvb", "возьми")]);

        EqualValue(
            ApplicationCorrectionMode.Disabled,
            settings.GetApplicationMode("notepad"));
        True(
            settings.UserPolicy.IsExcludedWord("ghbdtn"),
            "excluded word normalization");
        True(
            settings.UserPolicy.TryGetReplacement(
                "DJPMVB",
                out var replacement),
            "rule normalization");
        Equal("возьми", replacement);
    }),
    ("Settings reject duplicate user rules", () =>
    {
        Throws<ArgumentException>(() => new LanguageSwitcherSettingsSnapshot(
            userRules:
            [
                new UserCorrectionRule("djpmvb", "возьми"),
                new UserCorrectionRule("DJPMVB", "бери")
            ]));
    }),
    ("Application profiles resolve modes", () =>
    {
        var settings = new LanguageSwitcherSettingsSnapshot(
            defaultMode: ApplicationCorrectionMode.Automatic,
            applicationProfiles:
            [
                new ApplicationProfile(
                    "NOTEPAD.EXE",
                    ApplicationCorrectionMode.Disabled),
                new ApplicationProfile(
                    "Code",
                    ApplicationCorrectionMode.ManualOnly)
            ]);

        EqualValue(
            ApplicationCorrectionMode.Disabled,
            settings.GetApplicationMode("notepad"));
        EqualValue(
            ApplicationCorrectionMode.ManualOnly,
            settings.GetApplicationMode("CODE.EXE"));
        EqualValue(
            ApplicationCorrectionMode.Automatic,
            settings.GetApplicationMode("unknown"));
    }),
    ("Application mode alone never overrides unknown field safety", () =>
    {
        var settings = new LanguageSwitcherSettingsSnapshot(
            defaultMode: ApplicationCorrectionMode.Automatic,
            applicationProfiles:
            [
                new ApplicationProfile(
                    "GameClient.exe",
                    ApplicationCorrectionMode.Automatic),
                new ApplicationProfile(
                    "Terminal.exe",
                    ApplicationCorrectionMode.ManualOnly),
                new ApplicationProfile(
                    "Blocked.exe",
                    ApplicationCorrectionMode.Disabled)
            ]);

        var unknown = InputPrivacyResult.Unknown(
            "UiAutomationPasswordPropertyUnavailable");
        foreach (var processName in new[]
                 {
                     "gameclient",
                     "terminal",
                     "blocked",
                     "unknown"
                 })
        {
            _ = settings.GetApplicationMode(processName);
            False(
                GlobalInputController.CanProcessPrivacyResult(unknown),
                $"unknown field in {processName}");
        }

        EqualInt(7, settings.ToEditable().SchemaVersion);

        var legacyProfile = JsonSerializer.Deserialize<ApplicationProfile>(
            """
            {
              "ProcessName": "legacy",
              "Mode": 2,
              "AllowUnknownInputFields": true
            }
            """)
            ?? throw new InvalidOperationException(
                "Legacy application profile was not deserialized.");
        _ = new LanguageSwitcherSettingsSnapshot(
            applicationProfiles:
            [
                legacyProfile
            ]);
        False(
            GlobalInputController.CanProcessPrivacyResult(unknown),
            "legacy flag must not enable unknown fields");
    }),
    ("Explicit exact-application decision controls unknown fields", () =>
    {
        var settings = new LanguageSwitcherSettingsSnapshot(
            unverifiedInputApplications:
            [
                new UnverifiedInputApplication(
                    "Overwatch.exe",
                    @"D:\Games\Overwatch\Overwatch.exe",
                    UnverifiedInputDecision.Allowed),
                new UnverifiedInputApplication(
                    "BlockedGame.exe",
                    null,
                    UnverifiedInputDecision.Blocked)
            ]);
        var unknown = InputPrivacyResult.Unknown(
            "UiAutomationPasswordPropertyUnavailable");
        var notEditable = InputPrivacyResult.NotEditable(
            "UiAutomationNotEditable:50032");
        var safe = new InputPrivacyResult(
            InputPrivacyState.Safe,
            new InputFocusIdentity(
                (nint)10,
                (nint)20,
                100,
                "safe"),
            "UiAutomationSafe");
        var password = new InputPrivacyResult(
            InputPrivacyState.Password,
            new InputFocusIdentity(
                (nint)10,
                (nint)20,
                100,
                "password"),
            "UiAutomationIsPassword");

        EqualValue(
            UnverifiedInputDecision.Allowed,
            settings.GetUnverifiedInputDecision(
                "overwatch",
                @"D:\Games\Overwatch\Overwatch.exe")!.Value);
        True(
            settings.GetUnverifiedInputDecision(
                "overwatch",
                @"D:\Other\Overwatch.exe") is null,
            "allow decision must match the executable path");
        EqualValue(
            UnverifiedInputDecision.Blocked,
            settings.GetUnverifiedInputDecision(
                "blockedgame",
                null)!.Value);
        True(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                unknown,
                UnverifiedInputDecision.Allowed),
            "explicit allow accepts an otherwise unknown field");
        True(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                notEditable,
                UnverifiedInputDecision.Allowed),
            "explicit allow accepts an unsupported application surface");
        True(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                safe,
                UnverifiedInputDecision.Allowed),
            "explicit allow uses one stable native application context");
        False(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                password,
                UnverifiedInputDecision.Allowed),
            "password result always wins over application permission");
        False(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                unknown,
                UnverifiedInputDecision.Blocked),
            "explicit block rejects an unknown field");
    }),
    ("Non-editable UI elements never request application access", () =>
    {
        True(
            UiAutomationFocusProbe.IsDefinitelyNotEditableControlType(
                50007),
            "list item");
        True(
            UiAutomationFocusProbe.IsDefinitelyNotEditableControlType(
                50024),
            "tree item");
        False(
            UiAutomationFocusProbe.IsDefinitelyNotEditableControlType(
                50004),
            "edit field");
        False(
            UiAutomationFocusProbe.IsDefinitelyNotEditableControlType(
                50025),
            "custom field remains unknown");

        var notEditable = InputPrivacyResult.NotEditable(
            "UiAutomationNotEditable:50007");
        False(
            GlobalInputController.CanProcessPrivacyResult(notEditable),
            "non-editable controls are not processed");
        True(
            GlobalInputController.CanUseExplicitlyAllowedInput(
                notEditable,
                UnverifiedInputDecision.Allowed),
            "explicit application permission enables an unsupported surface");
    }),
    ("Transient UI automation failures never request application access", () =>
    {
        foreach (var evidence in new[]
                 {
                     "UiAutomationBusy",
                     "UiAutomationTimeout",
                     "ForegroundChangedBeforeUiAutomation",
                     "ForegroundChangedAfterUiAutomation",
                     "UiAutomationElementUnavailable",
                     "UiAutomationInvalidOperation",
                     "UiAutomationComFailure",
                     "UiAutomationUnexpectedFailure"
                 })
        {
            False(
                GlobalInputController.ShouldRequestApplicationAccess(
                    InputPrivacyResult.Unknown(evidence),
                    isExplicitCommand: false),
                evidence);
        }

        True(
            GlobalInputController.ShouldRequestApplicationAccess(
                InputPrivacyResult.Unknown("NoUiAutomationFocus"),
                isExplicitCommand: false),
            "persistent unsupported context requests a decision");
        False(
            GlobalInputController.ShouldRequestApplicationAccess(
                InputPrivacyResult.NotEditable("ListItem"),
                isExplicitCommand: false),
            "ordinary non-editable controls stay silent");
        True(
            GlobalInputController.ShouldRequestApplicationAccess(
                InputPrivacyResult.NotEditable("GameSurface"),
                isExplicitCommand: true),
            "explicit correction can request access to an unsupported surface");

        var checks = 0;
        var recovered = WindowsInputPrivacyGuard
            .CheckUiAutomationWithRetryAsync(() =>
            {
                checks++;
                return ValueTask.FromResult(checks == 1
                    ? InputPrivacyResult.Unknown("UiAutomationTimeout")
                    : new InputPrivacyResult(
                        InputPrivacyState.Safe,
                        new InputFocusIdentity(
                            (nint)1,
                            (nint)1,
                            1,
                            "safe-field"),
                        "UiAutomationSafe"));
            }).AsTask().GetAwaiter().GetResult();
        EqualInt(2, checks);
        EqualValue(InputPrivacyState.Safe, recovered.State);

        checks = 0;
        var password = WindowsInputPrivacyGuard
            .CheckUiAutomationWithRetryAsync(() =>
            {
                checks++;
                return ValueTask.FromResult(new InputPrivacyResult(
                    InputPrivacyState.Password,
                    new InputFocusIdentity(
                        (nint)1,
                        (nint)1,
                        1,
                        "password-field"),
                    "UiAutomationIsPassword"));
            }).AsTask().GetAwaiter().GetResult();
        EqualInt(1, checks);
        EqualValue(InputPrivacyState.Password, password.State);

        checks = 0;
        var timedOut = WindowsInputPrivacyGuard
            .CheckUiAutomationWithRetryAsync(() =>
            {
                checks++;
                return ValueTask.FromResult(
                    InputPrivacyResult.Unknown("UiAutomationTimeout"));
            }).AsTask().GetAwaiter().GetResult();
        EqualInt(2, checks);
        EqualValue(InputPrivacyState.Unknown, timedOut.State);
        Equal("UiAutomationTimeout", timedOut.Evidence);

        checks = 0;
        var busy = WindowsInputPrivacyGuard
            .CheckUiAutomationWithRetryAsync(() =>
            {
                checks++;
                return ValueTask.FromResult(
                    InputPrivacyResult.Unknown("UiAutomationBusy"));
            }).AsTask().GetAwaiter().GetResult();
        EqualInt(1, checks);
        EqualValue(InputPrivacyState.Unknown, busy.State);
        Equal("UiAutomationBusy", busy.Evidence);
    }),
    ("Foreground application cache refreshes reused process ids", () =>
    {
        var currentName = "first";
        var resolverCalls = 0;
        long timestamp = 100;
        var service = new ForegroundApplicationService(
            _ =>
            {
                resolverCalls++;
                return currentName;
            },
            () => timestamp);

        Equal("first", service.GetProcessName(42) ?? string.Empty);
        currentName = "second";
        Equal("first", service.GetProcessName(42) ?? string.Empty);
        EqualInt(1, resolverCalls);

        Equal(
            "second",
            service.RefreshProcessName(42) ?? string.Empty);
        EqualInt(2, resolverCalls);
        Equal("second", service.GetProcessName(42) ?? string.Empty);

        currentName = "third";
        timestamp += 30_000;
        Equal("third", service.GetProcessName(42) ?? string.Empty);
        EqualInt(3, resolverCalls);
    }),
    ("Foreground application cache throttles unavailable processes", () =>
    {
        var resolverCalls = 0;
        long timestamp = 100;
        var service = new ForegroundApplicationService(
            _ =>
            {
                resolverCalls++;
                return null;
            },
            () => timestamp);

        True(
            service.GetProcessName(42) is null,
            "first unavailable process lookup");
        True(
            service.GetProcessName(42) is null,
            "cached unavailable process lookup");
        EqualInt(1, resolverCalls);

        timestamp += 30_000;
        True(
            service.GetProcessName(42) is null,
            "expired unavailable process lookup");
        EqualInt(2, resolverCalls);
    }),
    ("Hotkeys require exact modifiers", () =>
    {
        True(
            HotkeyGesture.DefaultManual.Matches(
                0x13,
                KeyboardModifiers.None),
            "default Break");
        True(
            HotkeyGesture.DefaultSelection.Matches(
                0x13,
                KeyboardModifiers.Shift),
            "default Shift+Break selection correction");
        False(
            HotkeyGesture.DefaultManual.Matches(
                0x13,
                KeyboardModifiers.Shift),
            "Shift+Break must not match");
        False(
            HotkeyGesture.DefaultManual.Matches(
                0x13,
                KeyboardModifiers.Control),
            "Ctrl+Break must not match the default manual action");
        False(
            HotkeyGesture.DefaultSelection.Matches(
                0x13,
                KeyboardModifiers.Control),
            "Ctrl+Break must not match the default selection action");
        False(
            HotkeyGesture.DefaultSelection.Matches(
                0x13,
                KeyboardModifiers.Shift |
                KeyboardModifiers.Alt),
            "Alt+Shift+Break must not be treated as Shift+Break");

        var custom = new HotkeyGesture(
            0x77,
            KeyboardModifiers.Control);
        True(
            custom.Matches(0x77, KeyboardModifiers.Control),
            "Ctrl+F8");
        False(
            custom.Matches(0x13, KeyboardModifiers.None),
            "old Break after rebinding");
    }),
    ("Token boundaries are observed only after their key-down was delivered", () =>
    {
        True(
            KeyboardHook.ShouldDeferUntilKeyUp(
                0x20,
                HotkeyCommand.None),
            "Space must wait for key-up.");
        True(
            KeyboardHook.ShouldDeferUntilKeyUp(
                0x0D,
                HotkeyCommand.None),
            "Enter must wait for key-up.");
        True(
            KeyboardHook.ShouldDeferUntilKeyUp(
                0x09,
                HotkeyCommand.None),
            "Tab must wait for key-up.");
        False(
            KeyboardHook.ShouldDeferUntilKeyUp(
                0x41,
                HotkeyCommand.None),
            "ordinary text keys must remain immediate.");
        False(
            KeyboardHook.ShouldDeferUntilKeyUp(
                0x20,
                HotkeyCommand.ManualCorrection),
            "hotkeys must remain immediate.");
    }),
    ("Hotkey Break owns automatic undo and Ctrl+Break stays unassigned", () =>
    {
        var settings = new LanguageSwitcherSettingsSnapshot();

        EqualValue(
            HotkeyCommand.ManualCorrection,
            GlobalInputController.ResolveConfiguredHotkey(
                settings,
                0x13,
                KeyboardModifiers.None));
        EqualValue(
            HotkeyCommand.SelectionCorrection,
            GlobalInputController.ResolveConfiguredHotkey(
                settings,
                0x13,
                KeyboardModifiers.Shift));
        EqualValue(
            HotkeyCommand.None,
            GlobalInputController.ResolveConfiguredHotkey(
                settings,
                0x13,
                KeyboardModifiers.Control));
        True(
            GlobalInputController
                .ShouldTryAutomaticUndoBeforeManualCorrection(
                    HotkeyCommand.ManualCorrection,
                    hasAutomaticCorrection: true),
            "Break must prefer the pending automatic undo");
        False(
            GlobalInputController
                .ShouldTryAutomaticUndoBeforeManualCorrection(
                    HotkeyCommand.ManualCorrection,
                    hasAutomaticCorrection: false),
            "Break without a pending correction must stay manual");
        False(
            GlobalInputController
                .ShouldTryAutomaticUndoBeforeManualCorrection(
                    HotkeyCommand.SelectionCorrection,
                    hasAutomaticCorrection: true),
            "selection correction must not consume automatic undo");
    }),
    ("Input caret word extractor targets one preceding token", () =>
    {
        var suffix = new CorrectionCandidate("рщь", null);
        Equal("црщь", CaretWordCandidateExtractor.MatchSelection(suffix,
            new SelectedTextResult(SelectedTextState.Success, "црщь", "copy"))?.Text ?? "");
        foreach (var bad in new[] { "текст црщь", " рщь", "рщь ", "слово", "" })
            True(CaretWordCandidateExtractor.MatchSelection(suffix,
                new SelectedTextResult(SelectedTextState.Success, bad, "copy")) is null, "Reject unexpected selection.");
        foreach (var state in new[] { SelectedTextState.Protected, SelectedTextState.NoSelection, SelectedTextState.TooLong })
            True(CaretWordCandidateExtractor.Resolve(suffix, SelectedTextResult.Failure(state, "test")) is null,
                "Do not replace a protected, selected or truncated range.");
        True(ReferenceEquals(suffix, CaretWordCandidateExtractor.Resolve(suffix,
            SelectedTextResult.Failure(SelectedTextState.Unsupported, "test"))), "Keep buffer without a text provider.");
        var whole = CaretWordCandidateExtractor.Resolve(suffix, "слово црщь");
        Equal("црщь", whole?.Text ?? "");
        True(whole!.CharactersToDelete == 4, "Delete the entire word.");
        Equal("whom", new LayoutMapper().ConvertLayout(whole.Text));
        var spaced = CaretWordCandidateExtractor.Resolve(new CorrectionCandidate("hbdtn", ' '), "ghbdtn ");
        Equal("ghbdtn", spaced?.Text ?? "");
        True(spaced!.CharactersToDelete == 7, "Include the space.");
        True(ReferenceEquals(suffix, CaretWordCandidateExtractor.Resolve(suffix, "ц рщь")), "Keep exact buffer.");
        True(ReferenceEquals(suffix, CaretWordCandidateExtractor.Resolve(suffix, "слово:рщь")), "Keep punctuation outside.");
        True(CaretWordCandidateExtractor.Resolve(suffix, "чужое") is null, "Reject stale input.");
        True(CaretWordCandidateExtractor.Resolve(suffix, "црщь ") is null, "Reject a changed boundary.");
        True(CaretWordCandidateExtractor.Resolve(suffix, "црщь  ") is null, "Reject two spaces.");
        True(CaretWordCandidateExtractor.Resolve(suffix, "xрщь") is null, "Do not extend mixed text.");
        var plain = CaretWordCandidateExtractor.Extract(
            "Я написал ghbdtn") ??
            throw new InvalidOperationException(
                "plain caret word was not extracted");
        Equal("ghbdtn", plain.Text);
        True(
            plain.TrailingCharacter is null,
            "plain caret word has an unexpected delimiter");
        EqualInt(6, plain.CharactersToDelete);

        var withSpace = CaretWordCandidateExtractor.Extract(
            "Я написал ghbdtn ") ??
            throw new InvalidOperationException(
                "caret word before one space was not extracted");
        Equal("ghbdtn", withSpace.Text);
        True(
            withSpace.TrailingCharacter == ' ',
            "single trailing space was not preserved");
        EqualInt(7, withSpace.CharactersToDelete);

        var punctuated = CaretWordCandidateExtractor.Extract(
            "Я написал ghbdtn!") ??
            throw new InvalidOperationException(
                "punctuated caret word was not extracted");
        Equal("ghbdtn!", punctuated.Text);
        var core = decisionEngine.ResolveManualConversionCore(
            punctuated.Text);
        Equal("ghbdtn", core);
        Equal(
            "привет!",
            CorrectionTextComposer.ReplaceCore(
                punctuated.Text,
                core,
                mapper.ConvertLayout(core)));

        var afterLineBreak = CaretWordCandidateExtractor.Extract(
            "первая строка\nвторая ghbdtn") ??
            throw new InvalidOperationException(
                "last-line caret word was not extracted");
        Equal("ghbdtn", afterLineBreak.Text);

        True(
            CaretWordCandidateExtractor.Extract(string.Empty) is null,
            "empty caret text produced a word");
        True(
            CaretWordCandidateExtractor.Extract("ghbdtn  ") is null,
            "two trailing spaces must fail closed");
        True(
            CaretWordCandidateExtractor.Extract("ghbdtn\n") is null,
            "line break at the caret must fail closed");
        True(
            CaretWordCandidateExtractor.Extract(
                new string(
                    'a',
                    CaretWordCandidateExtractor.MaximumTokenLength + 1))
            is null,
            "oversized caret token must fail closed");
    }),
    ("Hotkey modifiers stay latched until physical release", () =>
    {
        var latch = new HotkeyModifierLatch();
        latch.Preserve(KeyboardModifiers.Control);
        latch.Preserve(KeyboardModifiers.Control);

        EqualValue(
            KeyboardModifiers.Control,
            latch.Merge(KeyboardModifiers.None));
        EqualValue(
            KeyboardModifiers.Control |
            KeyboardModifiers.Shift,
            latch.Merge(KeyboardModifiers.Shift));

        latch.Release(0x13);
        EqualValue(
            KeyboardModifiers.Control,
            latch.Merge(KeyboardModifiers.None));

        latch.Release(0xA2);
        EqualValue(
            KeyboardModifiers.None,
            latch.Merge(KeyboardModifiers.None));

        latch.Preserve(
            KeyboardModifiers.Shift |
            KeyboardModifiers.Alt);
        latch.Release(0xA1);
        EqualValue(
            KeyboardModifiers.Alt,
            latch.Merge(KeyboardModifiers.None));

        latch.Release(0xA5);
        EqualValue(
            KeyboardModifiers.None,
            latch.Merge(KeyboardModifiers.None));

        latch.Preserve(
            KeyboardModifiers.Control |
            KeyboardModifiers.Shift |
            KeyboardModifiers.Alt);
        latch.Release(0x10);
        latch.Release(0x11);
        latch.Release(0x12);
        EqualValue(
            KeyboardModifiers.None,
            latch.Merge(KeyboardModifiers.None));

        latch.Clear();
        EqualValue(
            KeyboardModifiers.None,
            latch.Merge(KeyboardModifiers.None));
    }),
    ("Settings reject identical hotkeys", () =>
    {
        var hotkey = new HotkeyGesture(
            0x77,
            KeyboardModifiers.Control);
        Throws<ArgumentException>(() =>
            new LanguageSwitcherSettingsSnapshot(
                manualCorrectionHotkey: hotkey,
                selectionCorrectionHotkey: hotkey));
    }),
    ("Settings reject unknown application modes", () =>
    {
        Throws<ArgumentOutOfRangeException>(() =>
            new LanguageSwitcherSettingsSnapshot(
                defaultMode: (ApplicationCorrectionMode)99));
        Throws<ArgumentOutOfRangeException>(() =>
            new LanguageSwitcherSettingsSnapshot(
                applicationProfiles:
                [
                    new ApplicationProfile(
                        "notepad",
                        (ApplicationCorrectionMode)99)
                ]));
    }),
    ("Malformed import leaves current settings unchanged", () =>
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var numericEnumPath = Path.Combine(root, "numeric-enum.json");
        var nullRulePath = Path.Combine(root, "null-rule.json");

        try
        {
            Directory.CreateDirectory(root);
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(root, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                Path.Combine(root, "settings"));
            store.Save(new LanguageSwitcherSettings
            {
                DefaultMode = ApplicationCorrectionMode.ManualOnly
            });

            File.WriteAllText(
                numericEnumPath,
                """
                {
                  "SchemaVersion": 2,
                  "DefaultMode": 99
                }
                """);
            Throws<JsonException>(() => store.Import(numericEnumPath));
            EqualValue(
                ApplicationCorrectionMode.ManualOnly,
                store.Current.DefaultMode);

            File.WriteAllText(
                nullRulePath,
                """
                {
                  "SchemaVersion": 2,
                  "DefaultMode": "Automatic",
                  "UserRules": [null]
                }
                """);
            Throws<ArgumentException>(() => store.Import(nullRulePath));
            EqualValue(
                ApplicationCorrectionMode.ManualOnly,
                store.Current.DefaultMode);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }),
    ("Malformed stored settings are preserved before defaults", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(directory, "settings.json");
        const string malformed = "{ this is not valid json";

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(settingsPath, malformed);
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(diagnosticLog, directory);

            EqualValue(
                ApplicationCorrectionMode.Automatic,
                store.Current.DefaultMode);
            var backup = Directory.GetFiles(
                directory,
                "settings.invalid-*.json").Single();
            Equal(malformed, File.ReadAllText(backup));

            store.Save(new LanguageSwitcherSettings
            {
                DefaultMode = ApplicationCorrectionMode.ManualOnly
            });
            EqualValue(
                ApplicationCorrectionMode.ManualOnly,
                new UserSettingsStore(diagnosticLog, directory)
                    .Current.DefaultMode);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Access decisions create one automatic application profile", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(diagnosticLog, directory);
            store.SetUnverifiedInputDecision(
                "Overwatch.exe",
                @"D:\Games\Overwatch\Overwatch.exe",
                UnverifiedInputDecision.Allowed);
            store.SetUnverifiedInputDecision(
                "Overwatch.exe",
                @"D:\Games\Overwatch\Overwatch.exe",
                UnverifiedInputDecision.Blocked);

            EqualInt(1, store.Current.ApplicationProfiles.Count);
            EqualValue(
                ApplicationCorrectionMode.Automatic,
                store.Current.GetApplicationMode("overwatch"));
            EqualValue(
                UnverifiedInputDecision.Blocked,
                store.Current.GetUnverifiedInputDecision(
                    "overwatch",
                    @"D:\Games\Overwatch\Overwatch.exe")!.Value);

            var reloaded = new UserSettingsStore(
                diagnosticLog,
                directory).Current;
            EqualInt(1, reloaded.ApplicationProfiles.Count);
            EqualValue(
                ApplicationCorrectionMode.Automatic,
                reloaded.GetApplicationMode("overwatch"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Legacy access decisions receive an automatic profile", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "SchemaVersion": 5,
                  "DefaultMode": "ManualOnly",
                  "UnverifiedInputApplications": [
                    {
                      "ProcessName": "Overwatch.exe",
                      "ExecutablePath": "D:\\Games\\Overwatch\\Overwatch.exe",
                      "Decision": "Allowed"
                    }
                  ]
                }
                """);
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                directory);
            var migrated = store.Current;

            EqualInt(1, migrated.ApplicationProfiles.Count);
            True(
                migrated.EnableShortPhraseCorrection,
                "schema 5 settings enable the guarded feature by default");
            EqualValue(
                ApplicationCorrectionMode.Automatic,
                migrated.GetApplicationMode("overwatch"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Settings persist and reload", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(diagnosticLog, directory);
            store.Save(new LanguageSwitcherSettings
            {
                DefaultMode = ApplicationCorrectionMode.ManualOnly,
                StartMinimizedToTray = true,
                ShowAccessRequestNotifications = false,
                PlayBlockedHotkeySound = false,
                EnableShortPhraseCorrection = false,
                ApplicationProfiles =
                [
                    new ApplicationProfile(
                        "notepad.exe",
                        ApplicationCorrectionMode.Disabled),
                    new ApplicationProfile(
                        "gameclient.exe",
                        ApplicationCorrectionMode.Automatic)
                ],
                UnverifiedInputApplications =
                [
                    new UnverifiedInputApplication(
                        "gameclient.exe",
                        @"D:\Games\GameClient.exe",
                        UnverifiedInputDecision.Allowed)
                ],
                ManualCorrectionHotkey = new HotkeyGesture(
                    0x77,
                    KeyboardModifiers.None),
                SelectionCorrectionHotkey = new HotkeyGesture(
                    0x78,
                    KeyboardModifiers.Shift),
                ExcludedWords = ["ghbdtn"],
                UserRules =
                [
                    new UserCorrectionRule("djpmvb", "возьми")
                ]
            });

            var reloaded = new UserSettingsStore(
                diagnosticLog,
                directory).Current;
            EqualValue(
                ApplicationCorrectionMode.Disabled,
                reloaded.GetApplicationMode("NOTEPAD"));
            EqualValue(
                ApplicationCorrectionMode.Automatic,
                reloaded.GetApplicationMode("GAMECLIENT"));
            False(
                GlobalInputController.CanProcessPrivacyResult(
                    InputPrivacyResult.Unknown("Unavailable")),
                "persisted mode cannot override field safety");
            EqualValue(
                UnverifiedInputDecision.Allowed,
                reloaded.GetUnverifiedInputDecision(
                    "gameclient",
                    @"D:\Games\GameClient.exe")!.Value);
            EqualValue(
                ApplicationCorrectionMode.ManualOnly,
                reloaded.GetApplicationMode("unknown"));
            True(
                reloaded.StartMinimizedToTray,
                "persisted start-minimized preference");
            False(
                reloaded.ShowAccessRequestNotifications,
                "persisted access-notification preference");
            False(
                reloaded.PlayBlockedHotkeySound,
                "persisted blocked-hotkey sound preference");
            False(
                reloaded.EnableShortPhraseCorrection,
                "persisted short-phrase correction preference");
            True(
                reloaded.ManualCorrectionHotkey.Matches(
                    0x77,
                    KeyboardModifiers.None),
                "persisted manual hotkey");
            True(
                reloaded.SelectionCorrectionHotkey.Matches(
                    0x78,
                    KeyboardModifiers.Shift),
                "persisted selection hotkey");
            True(
                reloaded.UserPolicy.IsExcludedWord("GHBDTN"),
                "persisted word");
            True(
                reloaded.UserPolicy.TryGetReplacement(
                    "djpmvb",
                    out var replacement),
                "persisted rule");
            Equal("возьми", replacement);
            var savedJson = File.ReadAllText(store.SettingsPath);
            True(
                savedJson.Contains(
                    "\"SchemaVersion\": 7",
                    StringComparison.Ordinal),
                "settings use schema 7");
            False(
                savedJson.Contains(
                    "UndoHotkey",
                    StringComparison.Ordinal),
                "removed undo hotkey is not persisted");
            diagnosticLog.Dispose();
            True(
                diagnosticLog.LastWriteError is null,
                diagnosticLog.LastWriteError ?? "diagnostic writer");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Local usage statistics aggregate without storing content", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var now = new DateTimeOffset(
            2026,
            7,
            1,
            12,
            0,
            0,
            TimeSpan.Zero);

        try
        {
            using var store = new UsageStatisticsStore(
                directory,
                () => now,
                startFlushTimer: false);
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            diagnosticLog.EventWritten +=
                store.RecordDiagnosticEvent;

            diagnosticLog.Info("ApplicationStarted");
            var convertDecision = decisionEngine.Evaluate("ghbdtn");
            store.RecordAnalysis(convertDecision);
            store.RecordAnalysis(convertDecision with
            {
                Action = RecognitionAction.Keep,
                Classification = convertDecision.Classification with
                {
                    IsExcluded = true
                }
            });
            store.RecordAnalysis(convertDecision with
            {
                Action = RecognitionAction.Ambiguous
            });
            diagnosticLog.Info("AutomaticCorrectionCompleted");
            diagnosticLog.Info("AutomaticCorrectionCompleted");
            diagnosticLog.Info("AutomaticCorrectionUndoCompleted");
            diagnosticLog.Info("ManualCorrectionCompleted");
            diagnosticLog.Info("ManualCorrectionSkipped");
            diagnosticLog.Info("SelectionCorrectionCompleted");
            diagnosticLog.Info("SelectionCorrectionSkipped");
            diagnosticLog.Info("InputContextBlocked");
            diagnosticLog.Info("AutomaticCorrectionFailed");

            now = now.AddDays(19);
            diagnosticLog.Info("ApplicationStarted");
            diagnosticLog.Info("AutomaticCorrectionCompleted");
            store.Flush();

            using var reloaded = new UsageStatisticsStore(
                directory,
                () => now,
                startFlushTimer: false);
            var all = reloaded.Current.Summarize(firstDay: null);
            EqualInt(
                2,
                checked((int)all[UsageMetric.SessionsStarted]));
            EqualInt(
                3,
                checked((int)all[UsageMetric.AnalyzedTokens]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.ConvertDecisions]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.KeepDecisions]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.AmbiguousDecisions]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.ExcludedTokens]));
            EqualInt(
                3,
                checked((int)all[UsageMetric.AutomaticCorrections]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.AutomaticUndos]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.ManualCorrections]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.ManualCorrectionMisses]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.SelectionCorrections]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.SelectionCorrectionMisses]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.BlockedContexts]));
            EqualInt(
                1,
                checked((int)all[UsageMetric.OperationErrors]));

            var recent = reloaded.Current.Summarize(
                new DateOnly(2026, 7, 20));
            EqualInt(
                1,
                checked((int)recent[UsageMetric.SessionsStarted]));
            EqualInt(
                1,
                checked((int)recent[UsageMetric.AutomaticCorrections]));
            EqualInt(
                0,
                checked((int)recent[UsageMetric.AnalyzedTokens]));

            var json = File.ReadAllText(
                Path.Combine(directory, "usage-statistics.json"));
            False(
                json.Contains("ghbdtn", StringComparison.Ordinal),
                "statistics file excludes analyzed text");
            False(
                json.Contains("notepad", StringComparison.OrdinalIgnoreCase),
                "statistics file excludes application names");

            reloaded.SetCollectionEnabled(false);
            reloaded.RecordDiagnosticEvent(
                "AutomaticCorrectionCompleted");
            EqualInt(
                3,
                checked((int)reloaded.Current
                    .Summarize(firstDay: null)[
                        UsageMetric.AutomaticCorrections]));
            reloaded.SetCollectionEnabled(true);
            reloaded.Clear();
            EqualInt(0, reloaded.Current.Days.Count);
            True(
                reloaded.CollectionEnabled,
                "clearing statistics keeps collection enabled");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Local usage statistics checkpoint runtime and resource peaks", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var statisticsPath = Path.Combine(
            directory,
            "usage-statistics.json");
        var now = new DateTimeOffset(
            2026,
            7,
            1,
            23,
            58,
            0,
            TimeZoneInfo.Local.GetUtcOffset(
                new DateTime(2026, 7, 1)));
        var sample = new UsageRuntimeSample(
            100L * 1_048_576,
            70L * 1_048_576,
            10,
            500,
            DiagnosticDroppedEntries: 3,
            DiagnosticWriteError: false);

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                statisticsPath,
                """
                {
                  "SchemaVersion": 1,
                  "CollectionEnabled": true,
                  "Days": [
                    {
                      "Date": "2026-07-01",
                      "Counters": {
                        "SessionsStarted": 2
                      }
                    }
                  ]
                }
                """);

            using (var store = new UsageStatisticsStore(
                       directory,
                       () => now,
                       startFlushTimer: false,
                       runtimeSampler: () => sample))
            {
                now = now.AddMinutes(4);
                store.RecordRuntimeCheckpoint();

                sample = new UsageRuntimeSample(
                    120L * 1_048_576,
                    60L * 1_048_576,
                    12,
                    450,
                    DiagnosticDroppedEntries: 5,
                    DiagnosticWriteError: true);
                now = now.AddMinutes(5);
                store.RecordRuntimeCheckpoint();
                store.Flush();

                var snapshot = store.Current;
                var summary = snapshot.Summarize(firstDay: null);
                EqualInt(
                    2,
                    checked((int)summary[UsageMetric.SessionsStarted]));
                EqualInt(
                    540,
                    checked((int)summary[UsageMetric.RuntimeSeconds]));
                EqualInt(
                    120,
                    checked((int)summary[
                        UsageMetric.PeakWorkingSetMiB]));
                EqualInt(
                    70,
                    checked((int)summary[
                        UsageMetric.PeakPrivateMemoryMiB]));
                EqualInt(
                    12,
                    checked((int)summary[UsageMetric.PeakThreadCount]));
                EqualInt(
                    500,
                    checked((int)summary[UsageMetric.PeakHandleCount]));
                EqualInt(
                    5,
                    checked((int)summary[
                        UsageMetric.DiagnosticDroppedEntries]));
                EqualInt(
                    1,
                    checked((int)summary[
                        UsageMetric.DiagnosticWriteErrors]));

                var firstDay = snapshot.Days.Single(day =>
                    day.Date == new DateOnly(2026, 7, 1));
                var secondDay = snapshot.Days.Single(day =>
                    day.Date == new DateOnly(2026, 7, 2));
                EqualInt(
                    120,
                    checked((int)firstDay.Counters.GetValueOrDefault(
                        "RuntimeSeconds")));
                EqualInt(
                    420,
                    checked((int)secondDay.Counters.GetValueOrDefault(
                        "RuntimeSeconds")));
            }

            using var document = JsonDocument.Parse(
                File.ReadAllText(statisticsPath));
            EqualInt(
                2,
                document.RootElement
                    .GetProperty("SchemaVersion")
                    .GetInt32());
            False(
                document.RootElement.ToString().Contains(
                    "ghbdtn",
                    StringComparison.Ordinal),
                "runtime statistics exclude user text");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Local statistics recover counters and collection choice after corruption", () =>
    {
        var directory = Directory.CreateTempSubdirectory("KL-stats-");
        try
        {
            using var store = new UsageStatisticsStore(directory.FullName, startFlushTimer: false);
            store.RecordDiagnosticEvent("ApplicationStarted");
            store.Flush();
            store.SetCollectionEnabled(false);
            File.WriteAllBytes(store.StatisticsPath, new byte[512]);
            using var recovered = new UsageStatisticsStore(directory.FullName, startFlushTimer: false);
            False(recovered.CollectionEnabled, "Recovery re-enabled collection");
            EqualInt(1, (int)recovered.Current.Summarize(null)[UsageMetric.SessionsStarted]);
            recovered.Clear();
            File.WriteAllText(store.StatisticsPath, "{");
            using var cleared = new UsageStatisticsStore(directory.FullName, startFlushTimer: false);
            False(cleared.CollectionEnabled, "Clear lost collection choice");
            EqualInt(0, cleared.Current.Days.Count);
        }
        finally { directory.Delete(recursive: true); }
    }),
    ("Local statistics reject a stale locked backup after clear", () =>
    {
        var directory = Directory.CreateTempSubdirectory("KL-stats-");
        try
        {
            using var store = new UsageStatisticsStore(directory.FullName, startFlushTimer: false);
            store.RecordDiagnosticEvent("ApplicationStarted");
            store.Flush();
            using (File.OpenRead(store.StatisticsPath + ".bak"))
            {
                store.SetCollectionEnabled(false);
                store.Clear();
                store.Dispose();
            }
            File.WriteAllBytes(store.StatisticsPath, new byte[512]);
            using var recovered = new UsageStatisticsStore(directory.FullName, startFlushTimer: false);
            False(recovered.CollectionEnabled, "Stale backup re-enabled collection");
            EqualInt(0, recovered.Current.Days.Count);
        }
        finally { directory.Delete(recursive: true); }
    }),
    ("Malformed local statistics are preserved before reset", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var statisticsPath = Path.Combine(
            directory,
            "usage-statistics.json");
        const string malformed = "{ invalid statistics";

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(statisticsPath, malformed);
            using var store = new UsageStatisticsStore(
                directory,
                startFlushTimer: false);

            EqualInt(0, store.Current.Days.Count);
            True(store.LastError is not null, "load error is exposed");
            False(store.CollectionEnabled, "An unreadable preference must not enable collection");
            var backup = Directory.GetFiles(
                directory,
                "usage-statistics.invalid-*.json").Single();
            Equal(malformed, File.ReadAllText(backup));

            store.RecordDiagnosticEvent("ApplicationStarted");
            store.Flush();
            using var document = JsonDocument.Parse(
                File.ReadAllText(statisticsPath));
            EqualInt(
                2,
                document.RootElement
                    .GetProperty("SchemaVersion")
                    .GetInt32());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Diagnostic word journal stores only reviewable individual words", RecognitionJournalTests.SavesOnlyReviewableSingleWords),
    ("Diagnostic word journal records a reported automatic visual mismatch", RecognitionJournalTests.ReportsLastAutomaticVisualMismatch),
    ("Diagnostic word journal keeps a bounded selectable correction history", RecognitionJournalTests.RecentHistoryIsBoundedAndSelectable),
    ("Diagnostic word journal links only matching successful manual corrections", RecognitionJournalTests.ManualCorrectionLinksOnlyMatchingSuccessfulDecision),
    ("Diagnostic word journal preserves layout candidates and policy evidence", RecognitionJournalTests.LayoutCandidatesKeepExistingPrivacyAndEvidence),
    ("Diagnostic word journal measures bounded recording overhead", RecognitionJournalTests.RecordingOverheadKeepsSuccessesInMemory),
#if !BETA_DIAGNOSTICS
    ("Diagnostic production build disables beta collection and journal UI", RecognitionJournalTests.ProductionDiagnosticsStayOff),
#endif
    ("Diagnostic journal analyzer separates sessions and keeps failure details", RecognitionJournalTests.AnalyzerSeparatesSessionsAndKeepsFailureDetails),
    ("Diagnostic word journal stores rejected words and linked outcomes", RecognitionJournalTests.StoresRejectedWordsAndLifecycle),
    ("Diagnostic word journal redacts structured data and persists consent", RecognitionJournalTests.RedactsStructuredContentAndPersistsConsent),
    ("Diagnostic word journal samples candidates and keeps confirmed outcomes", RecognitionJournalTests.SamplesUnconfirmedCandidatesAndKeepsOutcomes),
    ("Diagnostic word journal bounds storage and clears only its files", RecognitionJournalTests.BoundsStorageAndClearsOnlyOwnFiles),
    ("Diagnostic word journal reports storage failures without interrupting input", RecognitionJournalTests.ReportsStorageFailuresWithoutThrowing),
    ("Diagnostic word journal keeps consent after clearing log folders", RecognitionJournalTests.PreservesConsentOutsideClearedLogs),
    ("Diagnostic word journal exposes bounded queue overflow", RecognitionJournalTests.ExposesQueueOverflow),
    ("Diagnostic word journal window makes consent visible", RecognitionJournalTests.WindowMakesConsentVisible),
    ("Diagnostic word journal input traces skips and respects field privacy", InputScenarioMatrix.ValidateRecognitionJournalInput),
#if SPACE_TRACE
    ("Diagnostic space trace follows recognition without recording text", InputScenarioMatrix.ValidateSpaceBoundaryTrace),
#endif
#if BETA_DIAGNOSTICS
    ("Diagnostic log close failure leaves durable evidence", DiagnosticLogTests.CloseFailureLeavesDurableEvidence),
    ("Diagnostic log initialization failure is visible", DiagnosticLogTests.InitializationFailureIsVisible),
    ("Diagnostic log resumes after temporary file lock", DiagnosticLogTests.ResumesAfterTemporaryFileLock),
    ("Diagnostic log bad details do not stop following records", DiagnosticLogTests.BadDetailsDoNotStopFollowingRecords),
    ("Diagnostic log critical records flush before shutdown", DiagnosticLogTests.CriticalRecordsFlushBeforeShutdown),
#endif
    ("Diagnostic log drains its bounded queue on dispose", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            var diagnosticLog = new DiagnosticLog(directory);
            for (var index = 0; index < 128; index++)
            {
                diagnosticLog.Info(
                    "BatchDrainTest",
                    new { Index = index });
            }

            diagnosticLog.Verbose("DebugOnlyTest");
            diagnosticLog.Error(
                "SensitiveErrorTest",
                new InvalidOperationException(
                    "sensitive-diagnostic-token-ghbdtn"));
            diagnosticLog.Dispose();
            EqualInt(
                0,
                checked((int)diagnosticLog.DroppedEntryCount));
            True(
                diagnosticLog.LastWriteError is null,
                diagnosticLog.LastWriteError ??
                "diagnostic batch writer");
            var writtenLines = Directory
                .GetFiles(directory, "*.jsonl")
                .Sum(path => File.ReadLines(path).Count());
#if DEBUG
            EqualInt(130, writtenLines);
#else
            EqualInt(129, writtenLines);
#endif
            var writtenJson = string.Join(
                Environment.NewLine,
                Directory.GetFiles(directory, "*.jsonl")
                    .SelectMany(File.ReadLines));
#if DEBUG
            True(
                writtenJson.Contains(
                    "sensitive-diagnostic-token-ghbdtn",
                    StringComparison.Ordinal),
                "debug diagnostics retain exception messages");
#else
            False(
                writtenJson.Contains(
                    "sensitive-diagnostic-token-ghbdtn",
                    StringComparison.Ordinal),
                "release diagnostics exclude exception messages");
#endif
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Diagnostic session states are logged once without changing behavior", () =>
    {
        var deduplicator = new SessionDiagnosticDeduplicator(capacity: 2);

        True(
            deduplicator.TryRegister("Deferred", "app|enabled"),
            "first diagnostic state was unexpectedly suppressed");
        False(
            deduplicator.TryRegister("Deferred", "app|enabled"),
            "duplicate diagnostic state was not suppressed");
        True(
            deduplicator.TryRegister("Deferred", "app|disabled"),
            "changed diagnostic state was unexpectedly suppressed");
        True(
            deduplicator.TryRegister("Deferred", "other|enabled"),
            "different diagnostic state was unexpectedly suppressed");
        True(
            deduplicator.TryRegister("Deferred", "app|enabled"),
            "capacity reset did not allow a later session state");
    }),
    ("Test builds expose a visible build identifier", () =>
    {
        Equal(
            "Debug 20260727-094500",
            AppVersionInfo.GetBuildLabel(
                "0.9.0-beta.1+Debug.20260727-094500"));
        Equal(
            "0.9.0-beta.1",
            AppVersionInfo.GetBuildLabel(
                "0.9.0-beta.1"));
        const string signedBuild = "0.9.0-beta.8+Release.20261201-233754.direct-input.b65d296a679315149dff72a884c7f42a754f6d08";
        Equal("Release 20261201-233754", AppVersionInfo.GetBuildLabel(signedBuild, compact: true));
        Equal("Release 20261201-233754.direct-input.b65d296a679315149dff72a884c7f42a754f6d08",
            AppVersionInfo.GetBuildLabel(signedBuild));
        Equal("0.9.0-beta.1", AppVersionInfo.GetBuildLabel("0.9.0-beta.1", compact: true));
        Equal(
            "0.9.0-beta.1",
            AppVersionInfo.GetProductVersion(
                "0.9.0-beta.1+Debug.20260727-094500"));
    }),
    ("Auto-start recognizes only the current executable", () =>
    {
        const string current =
            @"C:\Program Files\Language Switcher\LanguageSwitcher.exe";

        True(
            AutoStartService.IsCommandForExecutable(
                "\"C:\\Program Files\\Language Switcher\\" +
                "LanguageSwitcher.exe\"",
                current, out var needsMigration),
            "quoted current executable");
        True(needsMigration, "saving the existing legacy registration should mark it for replacement");
        True(
            AutoStartService.IsCommandForExecutable(
                "\"C:\\Program Files\\Language Switcher\\LanguageSwitcher.exe\" --autostart",
                current, out needsMigration),
            "the background startup command still identifies the installed executable");
        False(needsMigration, "the already migrated registration must not be rewritten");
        False(
            AutoStartService.IsCommandForExecutable(
                "\"C:\\Program Files\\Language Switcher\\LanguageSwitcher.exe\" --show-settings",
                current),
            "a shortcut that opens settings is not the background startup command");
        True(
            AutoStartService.IsCommandForExecutable(
                @"C:\LanguageSwitcher\LanguageSwitcher.exe",
                @"C:\LanguageSwitcher\LanguageSwitcher.exe"),
            "unquoted path without spaces");
        False(
            AutoStartService.IsCommandForExecutable(
                "\"C:\\Old Language Switcher\\LanguageSwitcher.exe\"",
                current),
            "stale executable");
        False(
            AutoStartService.IsCommandForExecutable(
                current,
                current),
            "unsafe unquoted path with spaces");
        False(
            AutoStartService.IsCommandForExecutable(
                $"\"{current}\" --minimized",
                current),
            "unexpected command-line arguments");
        False(
            AutoStartService.IsCommandForExecutable(
                null,
                current),
            "missing registry value");
    }),
    ("Crash reports stay local and detect interrupted sessions", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var now = new DateTimeOffset(
            2026,
            7,
            26,
            15,
            0,
            0,
            TimeSpan.Zero);

        try
        {
            var interrupted = new CrashReportCollector(
                directory,
                () => now);
            interrupted.Start(
                configureApplicationExceptionMode: false);
            interrupted.ObserveDiagnosticEvent("ApplicationStarted");
            interrupted.Dispose();

            now = now.AddMinutes(1);
            using var collector = new CrashReportCollector(
                directory,
                () => now);
            collector.Start(
                configureApplicationExceptionMode: false);
            collector.ObserveDiagnosticEvent(
                "ManualCorrectionSkipped");

            try
            {
                throw new InvalidOperationException(
                    "sensitive-test-token-ghbdtn");
            }
            catch (Exception exception)
            {
                True(
                    collector.CaptureException(
                        CrashReportKind.UnobservedTaskException,
                        exception,
                        fatal: false),
                    "non-fatal report is written");
            }

            collector.CompleteSession();
            False(
                File.Exists(collector.SessionMarkerPath),
                "clean completion removes the active-session marker");
            True(
                collector.LastError is null,
                collector.LastError ?? "crash report collector");

            var reports = Directory
                .GetFiles(
                    collector.ReportDirectory,
                    "stability-*.json")
                .Select(File.ReadAllText)
                .ToArray();
            EqualInt(2, reports.Length);
            True(
                reports.Any(json =>
                    json.Contains(
                        "PreviousSessionEndedUnexpectedly",
                        StringComparison.Ordinal)),
                "interrupted session report");
            True(
                reports.Any(json =>
                    json.Contains(
                        "ManualCorrectionSkipped",
                        StringComparison.Ordinal)),
                "recent technical event names are retained");
            True(
                reports.Any(json =>
                    json.Contains(
                        typeof(InvalidOperationException).FullName!,
                        StringComparison.Ordinal)),
                "exception type is retained");
            False(
                reports.Any(json =>
                    json.Contains(
                        "sensitive-test-token-ghbdtn",
                        StringComparison.Ordinal)),
                "exception messages are excluded from reports");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Crash collection supports early clean-shutdown marking", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using (var collector = new CrashReportCollector(directory))
            {
                collector.Start(configureApplicationExceptionMode: false);
                collector.ObserveDiagnosticEvent("ApplicationClosing");
                collector.CompleteSession();
                collector.CompleteSession();
                False(
                    File.Exists(collector.SessionMarkerPath),
                    "planned shutdown left an active-session marker");

                True(
                    collector.CaptureException(
                        CrashReportKind.UnhandledException,
                        new InvalidOperationException("cleanup failure"),
                        fatal: true),
                    "a real cleanup exception was lost after early marking");
            }

            using var nextSession = new CrashReportCollector(directory);
            nextSession.Start(configureApplicationExceptionMode: false);
            nextSession.CompleteSession();

            var reports = Directory.GetFiles(
                nextSession.ReportDirectory,
                "stability-*.json").Select(File.ReadAllText).ToArray();
            EqualInt(1, reports.Length);
            True(
                reports[0].Contains(
                    CrashReportKind.UnhandledException.ToString(),
                    StringComparison.Ordinal),
                "real cleanup exception report is missing");
            False(
                reports.Any(report => report.Contains(
                    CrashReportKind.PreviousSessionEndedUnexpectedly.ToString(),
                    StringComparison.Ordinal)),
                "planned shutdown was reported as an interrupted session");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Malformed crash session marker is preserved without a false crash", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var markerPath = Path.Combine(
                directory,
                "active-session.json");
            const string invalidMarker =
                "{ invalid active session marker";
            File.WriteAllText(
                markerPath,
                invalidMarker,
                System.Text.Encoding.UTF8);

            using var collector = new CrashReportCollector(
                directory,
                isDebuggerAttached: () => false);
            collector.Start(
                configureApplicationExceptionMode: false);

            EqualInt(
                0,
                Directory.GetFiles(
                    collector.ReportDirectory,
                    "stability-*.json").Length);
            var backups = Directory.GetFiles(
                directory,
                "active-session.invalid-*.json");
            EqualInt(1, backups.Length);
            Equal(
                invalidMarker,
                File.ReadAllText(backups[0]));
            True(
                collector.LastError is not null,
                "invalid marker is reported to local diagnostics");

            collector.CompleteSession();
            False(
                File.Exists(markerPath),
                "clean replacement session removes its own marker");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Stopping an attached debug session is not reported as a crash", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var now = new DateTimeOffset(
            2026,
            7,
            27,
            10,
            0,
            0,
            TimeSpan.Zero);

        try
        {
            var debugSession = new CrashReportCollector(
                directory,
                () => now,
                () => true);
            debugSession.Start(
                configureApplicationExceptionMode: false);
            debugSession.Dispose();

            now = now.AddMinutes(1);
            using var nextSession = new CrashReportCollector(
                directory,
                () => now,
                () => false);
            nextSession.Start(
                configureApplicationExceptionMode: false);
            nextSession.CompleteSession();

            EqualInt(
                0,
                Directory.GetFiles(
                    nextSession.ReportDirectory,
                    "stability-*.json").Length);
            False(
                File.Exists(nextSession.SessionMarkerPath),
                "clean session removes the replacement marker");
            True(
                nextSession.LastError is null,
                nextSession.LastError ?? "debug session suppression");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Learning signals persist separately and merge repeated undo", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using (var diagnosticLog = new DiagnosticLog(
                       Path.Combine(directory, "logs")))
            {
                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                var firstObservedAt = new DateTimeOffset(
                    2026,
                    7,
                    26,
                    10,
                    0,
                    0,
                    TimeSpan.Zero);
                var firstCorrection = new CorrectionRecord(
                    "NFS",
                    "таы",
                    ' ',
                    DetectedLanguage.English,
                    DetectedLanguage.Russian,
                    (nint)10,
                    (nint)20,
                    firstObservedAt);

                var first = store.RecordUndo(
                    firstCorrection,
                    "Notepad.exe",
                    firstObservedAt);
                Equal("nfs", first.Token);
                EqualInt(1, first.UndoCount);
                Equal(
                    "notepad",
                    first.Application ??
                    throw new InvalidOperationException(
                        "Application scope was not saved."));
                True(
                    store.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "NOTEPAD"),
                    "first undo should suppress the same correction " +
                    "for the current session");

                var secondObservedAt = firstObservedAt.AddMinutes(2);
                var second = store.RecordUndo(
                    firstCorrection with { OriginalToken = "nfs" },
                    "notepad",
                    secondObservedAt);
                EqualInt(2, second.UndoCount);
                EqualInt(1, store.Current.UndoSignals.Count);
                True(
                    second.FirstObservedAt == firstObservedAt &&
                    second.LastObservedAt == secondObservedAt,
                    "learning timestamps");

                var reloaded = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                EqualInt(1, reloaded.Current.UndoSignals.Count);
                EqualInt(
                    2,
                    reloaded.Current.UndoSignals.Single().UndoCount);
                False(
                    reloaded.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "notepad"),
                    "temporary suppression must not survive restart");

                LearnedSuppressionDecision? createdSuggestion = null;
                reloaded.SuggestionCreated += suggestion =>
                    createdSuggestion = suggestion;
                var third = reloaded.RecordUndo(
                    firstCorrection with { OriginalToken = "nfs" },
                    "notepad",
                    secondObservedAt.AddMinutes(2));
                EqualInt(3, third.UndoCount);
                EqualInt(2, third.SessionCount);
                True(
                    reloaded.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "notepad"),
                    "a new session should receive its own temporary " +
                    "suppression");
                True(
                    createdSuggestion is not null,
                    "threshold should create a visible suggestion");
                var proposal = reloaded.Current.LearnedDecisions.Single();
                EqualValue(
                    LearnedDecisionState.Proposed,
                    proposal.State);
                True(
                    proposal.NotificationPending,
                    "new suggestion should request one notification");

                var proposalReloaded = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                False(
                    proposalReloaded.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "notepad"),
                    "proposal must not apply before user confirmation");
                var reloadedProposal =
                    proposalReloaded.Current.LearnedDecisions.Single();
                proposalReloaded.MarkSuggestionNotified(
                    reloadedProposal);
                False(
                    proposalReloaded.Current.LearnedDecisions
                        .Single()
                        .NotificationPending,
                    "notification should be shown only once");

                proposalReloaded.ApplySuggestion(
                    proposalReloaded.Current.LearnedDecisions.Single());
                True(
                    proposalReloaded.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "notepad"),
                    "confirmed suggestion should suppress correction");
                proposalReloaded.SetDecisionEnabled(
                    proposalReloaded.Current.LearnedDecisions.Single(),
                    enabled: false);
                False(
                    proposalReloaded.ShouldSuppressAutomaticCorrection(
                        "nfs",
                        DetectedLanguage.Russian,
                        "notepad"),
                    "disabled decision should stop suppressing correction");
            }

            True(
                File.Exists(Path.Combine(directory, "learning.json")),
                "learning.json should be created");
            False(
                File.Exists(Path.Combine(directory, "settings.json")),
                "learning must not create or change settings.json");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Short phrase undo suppression stays in the current session", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new LearningSignalStore(
                diagnosticLog,
                directory);
            store.SuppressForSession(
                "z yt pyf.",
                DetectedLanguage.Russian,
                "notepad.exe");

            True(
                store.ShouldSuppressAutomaticCorrection(
                    "Z YT PYF.",
                    DetectedLanguage.Russian,
                    "NOTEPAD"),
                "phrase is suppressed in the current application session");
            EqualInt(0, store.Current.UndoSignals.Count);
            EqualInt(0, store.Current.LearnedDecisions.Count);

            var reloaded = new LearningSignalStore(
                diagnosticLog,
                directory);
            False(
                reloaded.ShouldSuppressAutomaticCorrection(
                    "z yt pyf.",
                    DetectedLanguage.Russian,
                    "notepad"),
                "phrase suppression must not survive restart");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Manual correction signals persist and merge by session", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var firstStore = new LearningSignalStore(
                diagnosticLog,
                directory);
            var firstObservedAt = new DateTimeOffset(
                2026,
                7,
                26,
                11,
                0,
                0,
                TimeSpan.Zero);

            var first = firstStore.RecordManualCorrection(
                "РУДДЩ",
                "Hello",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "Notepad.exe",
                firstObservedAt);
            Equal("руддщ", first.InputToken);
            Equal("hello", first.ReplacementToken);
            Equal("notepad", first.Application ?? string.Empty);
            EqualInt(1, first.CorrectionCount);
            EqualInt(1, first.SessionCount);

            var repeated = firstStore.RecordManualCorrection(
                "руддщ",
                "hello",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "notepad",
                firstObservedAt.AddMinutes(1));
            EqualInt(2, repeated.CorrectionCount);
            EqualInt(1, repeated.SessionCount);
            EqualInt(
                1,
                firstStore.Current.ManualCorrectionSignals.Count);
            EqualInt(0, firstStore.Current.UndoSignals.Count);
            EqualInt(0, firstStore.Current.LearnedDecisions.Count);
            EqualInt(
                0,
                firstStore.Current.LearnedReplacementDecisions.Count);

            var reloaded = new LearningSignalStore(
                diagnosticLog,
                directory);
            var loaded =
                reloaded.Current.ManualCorrectionSignals.Single();
            EqualInt(2, loaded.CorrectionCount);
            EqualInt(1, loaded.SessionCount);

            LearnedReplacementDecision? createdSuggestion = null;
            reloaded.ReplacementSuggestionCreated += suggestion =>
                createdSuggestion = suggestion;
            var nextSession = reloaded.RecordManualCorrection(
                "руддщ",
                "hello",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "notepad.exe",
                firstObservedAt.AddDays(1));
            EqualInt(3, nextSession.CorrectionCount);
            EqualInt(2, nextSession.SessionCount);
            True(
                createdSuggestion is not null,
                "manual threshold should create a visible suggestion");
            var proposal =
                reloaded.Current.LearnedReplacementDecisions.Single();
            EqualValue(
                LearnedDecisionState.Proposed,
                proposal.State);
            True(
                proposal.NotificationPending,
                "manual suggestion should request one notification");
            False(
                reloaded.TryGetLearnedReplacement(
                    "руддщ",
                    "notepad",
                    out _),
                "manual proposal must not apply before confirmation");

            var persisted = new LearningSignalStore(
                diagnosticLog,
                directory);
            var persistedSignal =
                persisted.Current.ManualCorrectionSignals.Single();
            EqualInt(3, persistedSignal.CorrectionCount);
            EqualInt(2, persistedSignal.SessionCount);
            var persistedProposal =
                persisted.Current.LearnedReplacementDecisions.Single();
            persisted.MarkSuggestionNotified(persistedProposal);
            False(
                persisted.Current.LearnedReplacementDecisions
                    .Single()
                    .NotificationPending,
                "manual notification should be shown only once");
            persisted.ApplySuggestion(
                persisted.Current.LearnedReplacementDecisions.Single());
            True(
                persisted.TryGetLearnedReplacement(
                    "руддщ",
                    "NOTEPAD.EXE",
                    out var enabledReplacement),
                "confirmed manual suggestion should become available");
            Equal(
                "hello",
                enabledReplacement.ReplacementToken);
            False(
                persisted.TryGetLearnedReplacement(
                    "руддщ",
                    "code",
                    out _),
                "learned replacement must keep its application scope");
            persisted.SetDecisionEnabled(
                persisted.Current.LearnedReplacementDecisions.Single(),
                enabled: false);
            False(
                persisted.TryGetLearnedReplacement(
                    "руддщ",
                    "notepad",
                    out _),
                "disabled learned replacement must stop applying");
            persisted.RemoveManualCorrectionSignal(persistedSignal);
            EqualInt(
                0,
                persisted.Current.ManualCorrectionSignals.Count);
            EqualInt(
                0,
                persisted.Current.LearnedReplacementDecisions.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Single-character manual signals never create learned proposals", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var now = new DateTimeOffset(
                2026, 9, 19, 12, 0, 0, TimeSpan.Zero);
            var firstSession = new LearningSignalStore(
                diagnosticLog,
                directory);
            firstSession.RecordManualCorrection(
                "б", ",",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "msedge",
                now);
            firstSession.RecordManualCorrection(
                "б", ",",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "msedge",
                now.AddMinutes(1));

            var secondSession = new LearningSignalStore(
                diagnosticLog,
                directory);
            LearnedReplacementDecision? created = null;
            secondSession.ReplacementSuggestionCreated += decision =>
                created = decision;
            var signal = secondSession.RecordManualCorrection(
                "б", ",",
                DetectedLanguage.Russian,
                DetectedLanguage.English,
                "msedge",
                now.AddDays(1));

            EqualInt(3, signal.CorrectionCount);
            EqualInt(2, signal.SessionCount);
            True(created is null, "single-character suggestion was created");
            EqualInt(
                0,
                secondSession.Current.LearnedReplacementDecisions.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Personalization preserves dotted application names across reload", () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
            var store = new LearningSignalStore(log, directory);
            store.SuppressForSession("ghbdtn", DetectedLanguage.Russian, "Editor.Beta");
            True(store.ShouldSuppressAutomaticCorrection("ghbdtn", DetectedLanguage.Russian, @"C:\Apps\EDITOR.BETA.EXE"),
                "the executable filename should match its running process name");
            False(store.ShouldSuppressAutomaticCorrection("ghbdtn", DetectedLanguage.Russian, "Editor.Stable"),
                "a different dotted process must not inherit the suppression");

            store.RecordManualCorrection("apple", "фззду", DetectedLanguage.English,
                DetectedLanguage.Russian, @"C:\Apps\Editor.Beta.exe", DateTimeOffset.UtcNow);
            var reloaded = new LearningSignalStore(log, directory);
            Equal("editor.beta", reloaded.Current.ManualCorrectionSignals.Single().Application ?? string.Empty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }),
    ("Confirmed learned replacement respects scope and explicit policy", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var firstStore = new LearningSignalStore(
                diagnosticLog,
                directory);
            var now = DateTimeOffset.UtcNow;
            firstStore.RecordManualCorrection(
                "apple",
                "фззду",
                DetectedLanguage.English,
                DetectedLanguage.Russian,
                "notepad",
                now);
            firstStore.RecordManualCorrection(
                "apple",
                "фззду",
                DetectedLanguage.English,
                DetectedLanguage.Russian,
                "notepad",
                now.AddMinutes(1));

            var store = new LearningSignalStore(
                diagnosticLog,
                directory);
            store.RecordManualCorrection(
                "apple",
                "фззду",
                DetectedLanguage.English,
                DetectedLanguage.Russian,
                "notepad",
                now.AddDays(1));
            store.ApplySuggestion(
                store.Current.LearnedReplacementDecisions.Single());

            var engine = new DecisionEngine();
            var resolver = new LearnedCorrectionResolver(store);
            var baseDecision = engine.Evaluate("apple");
            EqualValue(RecognitionAction.Keep, baseDecision.Action);

            var learned = resolver.Resolve(
                baseDecision,
                "NOTEPAD.EXE");
            EqualValue(RecognitionAction.Convert, learned.Action);
            Equal("фззду", learned.Replacement);
            Equal("LearnedReplacement", learned.Reason);

            var upper = resolver.Resolve(
                engine.Evaluate("APPLE"),
                "notepad");
            Equal("ФЗЗДУ", upper.Replacement);

            var reverseBase = engine.Evaluate("фззду");
            EqualValue(
                RecognitionAction.Convert,
                reverseBase.Action);
            True(
                resolver.HasCandidate(reverseBase),
                "learned replacement output should use the fast lookup");
            var protectedOutput = resolver.Resolve(
                reverseBase,
                "notepad");
            EqualValue(
                RecognitionAction.Keep,
                protectedOutput.Action);
            Equal(
                "LearnedReplacementOutput",
                protectedOutput.Reason);

            var otherApplication = resolver.Resolve(
                baseDecision,
                "code");
            EqualValue(
                RecognitionAction.Keep,
                otherApplication.Action);
            var reverseInOtherApplication = resolver.Resolve(
                reverseBase,
                "code");
            EqualValue(
                RecognitionAction.Convert,
                reverseInOtherApplication.Action);

            var excluded = resolver.Resolve(
                engine.Evaluate(
                    "apple",
                    new UserCorrectionPolicy(["apple"])),
                "notepad");
            EqualValue(RecognitionAction.Keep, excluded.Action);
            EqualValue(
                TokenKind.UserExcludedWord,
                excluded.Classification.Kind);

            var userRule = resolver.Resolve(
                engine.Evaluate(
                    "apple",
                    new UserCorrectionPolicy(
                        rules:
                        [
                            new UserCorrectionRule(
                                "apple",
                                "orange")
                        ])),
                "notepad");
            Equal("orange", userRule.Replacement);
            EqualValue(
                TokenKind.UserRule,
                userRule.Classification.Kind);

            var reverseUserRule = resolver.Resolve(
                engine.Evaluate(
                    "фззду",
                    new UserCorrectionPolicy(
                        rules:
                        [
                            new UserCorrectionRule(
                                "фззду",
                                "явное")
                        ])),
                "notepad");
            Equal("явное", reverseUserRule.Replacement);
            EqualValue(
                TokenKind.UserRule,
                reverseUserRule.Classification.Kind);

            store.SetDecisionEnabled(
                store.Current.LearnedReplacementDecisions.Single(),
                enabled: false);
            False(
                resolver.HasCandidate(baseDecision),
                "disabled learned replacement leaves no source lookup");
            False(
                resolver.HasCandidate(reverseBase),
                "disabled learned replacement leaves no output lookup");
            EqualValue(
                RecognitionAction.Convert,
                resolver.Resolve(reverseBase, "notepad").Action);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Malformed learning data fails closed and remains replaceable", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "learning.json"),
                """{ "SchemaVersion": 99, "UndoSignals": [] }""");

            using (var diagnosticLog = new DiagnosticLog(
                       Path.Combine(directory, "logs")))
            {
                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                EqualInt(0, store.Current.UndoSignals.Count);
                var backup = Directory.GetFiles(
                    directory,
                    "learning.invalid-*.json").Single();
                True(
                    File.ReadAllText(backup).Contains(
                        "SchemaVersion\": 99",
                        StringComparison.Ordinal),
                    "invalid learning data is preserved");

                var now = DateTimeOffset.UtcNow;
                store.RecordUndo(
                    new CorrectionRecord(
                        "nfs",
                        "таы",
                        ' ',
                        DetectedLanguage.English,
                        DetectedLanguage.Russian,
                        (nint)10,
                        (nint)20,
                        now),
                    "notepad",
                    now);

                EqualInt(1, store.Current.UndoSignals.Count);
            }

            using var document = JsonDocument.Parse(
                File.ReadAllText(
                    Path.Combine(directory, "learning.json")));
            EqualInt(
                5,
                document.RootElement
                    .GetProperty("SchemaVersion")
                    .GetInt32());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Schema 1 learning data migrates to session-aware signals", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "learning.json"),
                """
                {
                  "SchemaVersion": 1,
                  "UndoSignals": [
                    {
                      "Token": "GHBDTN",
                      "SourceLanguage": "English",
                      "TargetLanguage": "Russian",
                      "Application": "Notepad.exe",
                      "UndoCount": 1,
                      "FirstObservedAt": "2026-07-25T10:00:00+00:00",
                      "LastObservedAt": "2026-07-25T10:00:00+00:00"
                    }
                  ]
                }
                """);

            using (var diagnosticLog = new DiagnosticLog(
                       Path.Combine(directory, "logs")))
            {
                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                var loaded = store.Current.UndoSignals.Single();
                Equal("ghbdtn", loaded.Token);
                EqualInt(1, loaded.SessionCount);

                var now = new DateTimeOffset(
                    2026,
                    7,
                    26,
                    10,
                    0,
                    0,
                    TimeSpan.Zero);
                var updated = store.RecordUndo(
                    new CorrectionRecord(
                        "ghbdtn",
                        "привет",
                        ' ',
                        DetectedLanguage.English,
                        DetectedLanguage.Russian,
                        (nint)10,
                        (nint)20,
                        now),
                    "notepad",
                    now);
                EqualInt(2, updated.UndoCount);
                EqualInt(2, updated.SessionCount);
            }

            using var document = JsonDocument.Parse(
                File.ReadAllText(
                    Path.Combine(directory, "learning.json")));
            EqualInt(
                5,
                document.RootElement
                    .GetProperty("SchemaVersion")
                    .GetInt32());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Personalization window keeps sort and multiple selection on refresh", PersonalizationInteractionTests.KeepsSortAndSelectionOnRefresh),
    ("Personalization window ignores store updates during disposal", PersonalizationInteractionTests.IgnoresStoreUpdatesDuringDisposal),
    ("Personalization window ignores queued refresh after closing", PersonalizationInteractionTests.IgnoresQueuedRefreshAfterClose),
    ("Personalization window deletes selected rows in one update", PersonalizationInteractionTests.DeletesOnlySelectedRowsInOneUpdate),
    ("Personalization window applies selected proposals as one command", PersonalizationInteractionTests.AppliesSelectedProposalsWithoutTogglingEnabledRows),
    ("Personalization window sorts counts and selects only visible rows", PersonalizationInteractionTests.SortsCountsAndSelectsOnlyVisibleRows),
    ("Personalization window shows and removes saved signals", () =>
    {
        var remaining = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var firstStore = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                var now = DateTimeOffset.UtcNow;
                var correction = new CorrectionRecord(
                    "ghbdtn",
                    "привет",
                    ' ',
                    DetectedLanguage.English,
                    DetectedLanguage.Russian,
                    (nint)10,
                    (nint)20,
                    now);
                firstStore.RecordUndo(
                    correction,
                    "notepad",
                    now);
                firstStore.RecordUndo(
                    correction,
                    "notepad",
                    now.AddMinutes(1));
                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                store.RecordUndo(
                    correction,
                    "notepad",
                    now.AddMinutes(2));

                using var form = new PersonalizationForm(store,
                [
                    new ForegroundApplicationIdentity(0, "notepad",
                        Path.Combine(Environment.SystemDirectory, "notepad.exe"))
                ]);
                True(form.FormBorderStyle == FormBorderStyle.FixedDialog &&
                    !form.MaximizeBox && !form.MinimizeBox && form.AutoScaleMode == AutoScaleMode.Dpi,
                    "personalization uses a fixed dialog while keeping Windows DPI scaling");
                form.Show();
                Application.DoEvents();
                var descendants = Descendants(form).ToArray();
                True(descendants.OfType<Label>().Any(label =>
                        label.Visible && label.Text == "Предложения по исправлению"),
                    "the suggestions dialog keeps the same name as its settings card");
                True(descendants.OfType<Label>().Any(label =>
                        label.Visible && label.Text == "Как это работает"),
                    "personalization shows the rule explanation in a separate block");
                True(descendants.OfType<Label>().Count(label =>
                        label.Visible && label.Font.Name == "Segoe MDL2 Assets") >= 3,
                    "personalization shows icons in the heading, help and search");
                var grid = descendants
                    .OfType<DataGridView>()
                    .Single();
                EqualInt(1, grid.Rows.Count);
                EqualInt(6, grid.Columns.Count);
                True(grid.Columns[2].DefaultCellStyle.Padding.Left > grid.DefaultCellStyle.Padding.Left &&
                    grid.Columns[5].DefaultCellStyle.Padding.Left > grid.DefaultCellStyle.Padding.Left,
                    "personalization reserves icon space without replacing application and state text");
                False(
                    grid.EnableHeadersVisualStyles,
                    "personalization table uses the shared header style");
                True(
                    grid.ColumnHeadersDefaultCellStyle.BackColor !=
                    SystemColors.Window,
                    "personalization table header differs from its body");
                form.Scale(new SizeF(2F, 2F));
                form.Size = form.MinimumSize;
                PerformLayoutRecursively(form);
                var allActionsFit = descendants
                    .Where(control =>
                        control is Button or DataGridView)
                    .All(control =>
                    {
                        var bounds = GetBoundsRelativeTo(control, form);
                        return bounds.Left >= form.ClientRectangle.Left &&
                               bounds.Right <=
                               form.ClientRectangle.Right;
                    });
                True(
                    allActionsFit,
                    "personalization actions fit at simulated 200 percent: " +
                    string.Join("; ", descendants.OfType<Button>().Select(button =>
                        $"{button.Text}={GetBoundsRelativeTo(button, form)}")) + $" client={form.ClientRectangle}");
                var actionBounds = descendants.OfType<Button>()
                    .Select(button => GetBoundsRelativeTo(button, form)).ToArray();
                True(!actionBounds.Where((bounds, index) => actionBounds.Skip(index + 1)
                        .Any(other => bounds.IntersectsWith(other))).Any(),
                    "personalization actions do not overlap at simulated 200 percent");

                grid.CurrentCell = grid.Rows[0].Cells[0];
                grid.Rows[0].Selected = true;
                Equal(
                    "Требует решения",
                    Convert.ToString(grid.Rows[0].Cells[5].Value)
                    ?? string.Empty);
                var dismiss = descendants
                    .OfType<Button>()
                    .Single(button =>
                        button.Text == "Отклонить");
                True(
                    dismiss.Enabled,
                    "new suggestion can be dismissed");
                dismiss.PerformClick();
                EqualValue(
                    LearnedDecisionState.Dismissed,
                    store.Current.LearnedDecisions.Single().State);

                var decisionAction = descendants
                    .OfType<Button>()
                    .Single(button =>
                        button.Text == "Применить");
                decisionAction.PerformClick();
                EqualValue(
                    LearnedDecisionState.Enabled,
                    store.Current.LearnedDecisions.Single().State);
                Equal(
                    "Отключить",
                    decisionAction.Text);
                decisionAction.PerformClick();
                EqualValue(
                    LearnedDecisionState.Disabled,
                    store.Current.LearnedDecisions.Single().State);

                var delete = descendants
                    .OfType<Button>()
                    .Single(button =>
                        button.Text == "Удалить сигнал");
                True(delete.Enabled, "selected signal can be deleted");
                delete.PerformClick();

                EqualInt(0, store.Current.UndoSignals.Count);
                store.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "notepad",
                    now.AddMinutes(3));
                Application.DoEvents();

                EqualInt(1, grid.Rows.Count);
                Equal(
                    "руддщ",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);
                Equal(
                    "hello",
                    Convert.ToString(grid.Rows[0].Cells[1].Value)
                    ?? string.Empty);
                Equal(
                    "1 ручных",
                    Convert.ToString(grid.Rows[0].Cells[3].Value)
                    ?? string.Empty);
                Equal(
                    "Наблюдение",
                    Convert.ToString(grid.Rows[0].Cells[5].Value)
                    ?? string.Empty);
                grid.CurrentCell = grid.Rows[0].Cells[0];
                grid.Rows[0].Selected = true;
                False(
                    decisionAction.Enabled,
                    "manual observation cannot be applied as a rule");
                False(
                    dismiss.Enabled,
                    "manual observation has no proposal to dismiss");
                True(delete.Enabled, "manual observation can be deleted");
                delete.PerformClick();

                return store.Current.UndoSignals.Count +
                       store.Current.ManualCorrectionSignals.Count;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualInt(0, remaining);
    }),
    ("Personalization window filters signals without changing data", () =>
    {
        var completed = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var now = DateTimeOffset.UtcNow;
                var firstStore = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                firstStore.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "chatgpt",
                    now);
                firstStore.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "chatgpt",
                    now.AddMinutes(1));
                firstStore.RecordManualCorrection(
                    "apple",
                    "фззду",
                    DetectedLanguage.English,
                    DetectedLanguage.Russian,
                    "notepad",
                    now.AddMinutes(2));

                var undoCorrection = new CorrectionRecord(
                    "nfs",
                    "таы",
                    ' ',
                    DetectedLanguage.English,
                    DetectedLanguage.Russian,
                    (nint)10,
                    (nint)20,
                    now.AddMinutes(3));
                firstStore.RecordUndo(
                    undoCorrection,
                    "code",
                    now.AddMinutes(3));
                firstStore.RecordUndo(
                    undoCorrection,
                    "code",
                    now.AddMinutes(4));

                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                store.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "chatgpt",
                    now.AddDays(1));
                store.ApplySuggestion(
                    store.Current.LearnedReplacementDecisions.Single());
                store.RecordUndo(
                    undoCorrection,
                    "code",
                    now.AddDays(1).AddMinutes(1));

                var undoCount = store.Current.UndoSignals.Count;
                var manualCount =
                    store.Current.ManualCorrectionSignals.Count;
                var enabledReplacementCount =
                    store.Current.LearnedReplacementDecisions.Count(
                        decision =>
                            decision.State ==
                            LearnedDecisionState.Enabled);
                var proposedSuppressionCount =
                    store.Current.LearnedDecisions.Count(
                        decision =>
                            decision.State ==
                            LearnedDecisionState.Proposed);

                using var form = new PersonalizationForm(store);
                form.Show();
                Application.DoEvents();
                var descendants = Descendants(form).ToArray();
                var grid = descendants
                    .OfType<DataGridView>()
                    .Single();
                var search = descendants
                    .OfType<TextBox>()
                    .Single(textBox =>
                        textBox.PlaceholderText.StartsWith(
                            "Поиск",
                            StringComparison.Ordinal));
                var stateFilter = descendants
                    .OfType<ComboBox>()
                    .Single();
                Equal("Поиск по слову или приложению…", search.PlaceholderText);
                search.Focus();
                Application.DoEvents();
                True(IsSearchHintRendered(search), "empty focused personalization search shows its hint");
                var summary = descendants
                    .OfType<Label>()
                    .Single(label =>
                        label.Text.StartsWith(
                            "Показано",
                            StringComparison.Ordinal));
                True(Math.Abs(GetBoundsRelativeTo(search, form).Top -
                        GetBoundsRelativeTo(stateFilter, form).Top) <= 4 &&
                    Math.Abs(GetBoundsRelativeTo(search, form).Top -
                        GetBoundsRelativeTo(summary, form).Top) <= 12 &&
                    descendants.OfType<Label>().Any(label => label.Text == "Состояние:"),
                    "search, named state filter and count form one toolbar");

                EqualInt(3, grid.Rows.Count);
                Equal("Показано 3 из 3", summary.Text);
                var initialRow = grid.Rows.Cast<DataGridViewRow>().Single(row =>
                    Equals(row.Cells[0].Value, "руддщ")).Tag;

                search.Text = "hello";
                Application.DoEvents();
                EqualInt(1, grid.Rows.Count);
                Equal(
                    "руддщ",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);
                Equal("Показано 1 из 3", summary.Text);
                True(ReferenceEquals(initialRow, grid.Rows[0].Tag),
                    "filtering reuses the projected row while the learning data is unchanged");

                search.Text = "notepad";
                Application.DoEvents();
                EqualInt(1, grid.Rows.Count);
                Equal(
                    "apple",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);

                search.Text = "ничего-нет";
                Application.DoEvents();
                EqualInt(0, grid.Rows.Count);
                True(
                    descendants
                        .OfType<Label>()
                        .Any(label =>
                            label.Visible &&
                            label.Text ==
                            "По заданному фильтру ничего не найдено."),
                    "filtered empty state is shown");
                True(
                    descendants
                        .OfType<Button>()
                        .Single(button =>
                            button.Text == "Очистить всё…")
                        .Enabled,
                    "clear all stays available when a filter hides rows");

                var gridUpdates = 0;
                grid.RowsAdded += (_, _) => gridUpdates++;
                search.Clear();
                EqualInt(3, grid.Rows.Count);
                True(gridUpdates == 1, $"restoring three rows should be one table update, got {gridUpdates}");
                stateFilter.SelectedIndex = 1;
                Application.DoEvents();
                EqualInt(1, grid.Rows.Count);
                Equal(
                    "nfs",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);

                stateFilter.SelectedIndex = 2;
                Application.DoEvents();
                EqualInt(1, grid.Rows.Count);
                Equal(
                    "руддщ",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);

                stateFilter.SelectedIndex = 5;
                Application.DoEvents();
                EqualInt(1, grid.Rows.Count);
                Equal(
                    "apple",
                    Convert.ToString(grid.Rows[0].Cells[0].Value)
                    ?? string.Empty);

                stateFilter.SelectedIndex = 0;
                Application.DoEvents();
                EqualInt(3, grid.Rows.Count);

                form.Scale(new SizeF(2F, 2F));
                form.Size = form.MinimumSize;
                PerformLayoutRecursively(form);
                True(
                    new Control[] { search, stateFilter, grid }
                        .All(control =>
                        {
                            var bounds =
                                GetBoundsRelativeTo(control, form);
                            return bounds.Left >=
                                   form.ClientRectangle.Left &&
                                   bounds.Right <=
                                   form.ClientRectangle.Right;
                        }),
                    "personalization filters fit at simulated 200 percent");

                EqualInt(
                    undoCount,
                    store.Current.UndoSignals.Count);
                EqualInt(
                    manualCount,
                    store.Current.ManualCorrectionSignals.Count);
                EqualInt(
                    enabledReplacementCount,
                    store.Current.LearnedReplacementDecisions.Count(
                        decision =>
                            decision.State ==
                            LearnedDecisionState.Enabled));
                EqualInt(
                    proposedSuppressionCount,
                    store.Current.LearnedDecisions.Count(
                        decision =>
                            decision.State ==
                            LearnedDecisionState.Proposed));
                return true;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        True(completed, "personalization filtering completed");
    }),
    ("Personalization window manages learned replacement proposals", () =>
    {
        var remaining = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var now = DateTimeOffset.UtcNow;
                var firstStore = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                firstStore.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "notepad",
                    now);
                firstStore.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "notepad",
                    now.AddMinutes(1));

                var store = new LearningSignalStore(
                    diagnosticLog,
                    directory);
                store.RecordManualCorrection(
                    "руддщ",
                    "hello",
                    DetectedLanguage.Russian,
                    DetectedLanguage.English,
                    "notepad",
                    now.AddDays(1));

                using var form = new PersonalizationForm(store);
                form.Show();
                Application.DoEvents();
                var descendants = Descendants(form).ToArray();
                var grid = descendants
                    .OfType<DataGridView>()
                    .Single();
                grid.CurrentCell = grid.Rows[0].Cells[0];
                grid.Rows[0].Selected = true;
                Equal(
                    "Требует решения",
                    Convert.ToString(grid.Rows[0].Cells[5].Value)
                    ?? string.Empty);

                var apply = descendants
                    .OfType<Button>()
                    .Single(button => button.Text == "Применить");
                var dismiss = descendants
                    .OfType<Button>()
                    .Single(button => button.Text == "Отклонить");
                True(apply.Enabled, "manual proposal can be applied");
                True(dismiss.Enabled, "manual proposal can be dismissed");
                apply.PerformClick();
                EqualValue(
                    LearnedDecisionState.Enabled,
                    store.Current.LearnedReplacementDecisions
                        .Single()
                        .State);
                True(
                    store.TryGetLearnedReplacement(
                        "руддщ",
                        "notepad",
                        out _),
                    "applied manual proposal becomes active");
                Equal("Отключить", apply.Text);

                apply.PerformClick();
                EqualValue(
                    LearnedDecisionState.Disabled,
                    store.Current.LearnedReplacementDecisions
                        .Single()
                        .State);
                False(
                    store.TryGetLearnedReplacement(
                        "руддщ",
                        "notepad",
                        out _),
                    "disabled manual proposal stops applying");

                var delete = descendants
                    .OfType<Button>()
                    .Single(button => button.Text == "Удалить сигнал");
                delete.PerformClick();
                return store.Current.ManualCorrectionSignals.Count +
                       store.Current.LearnedReplacementDecisions.Count;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualInt(0, remaining);
    }),
    ("Usage statistics window shows periods and collection state", () =>
    {
        var completed = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));
            var now = DateTimeOffset.Now.AddDays(-40);

            try
            {
                using var store = new UsageStatisticsStore(
                    directory,
                    () => now,
                    startFlushTimer: false);
                store.RecordDiagnosticEvent("ApplicationStarted");
                store.RecordDiagnosticEvent(
                    "AutomaticCorrectionCompleted");
                now = DateTimeOffset.Now;
                store.RecordDiagnosticEvent("ApplicationStarted");
                store.RecordDiagnosticEvent(
                    "AutomaticCorrectionCompleted");
                store.RecordRuntimeCheckpoint();
                var observedWord = decisionEngine.Evaluate("ghbdtn");
                for (var index = 0; index < 25_110; index++)
                {
                    store.RecordAnalysis(observedWord);
                }

                using var form = new UsageStatisticsForm(store);
                True(form.FormBorderStyle == FormBorderStyle.FixedDialog &&
                    !form.MaximizeBox && !form.MinimizeBox && form.AutoScaleMode == AutoScaleMode.Dpi,
                    "statistics uses a fixed dialog while keeping Windows DPI scaling");
                form.Show();
                Application.DoEvents();
                var descendants = Descendants(form).ToArray();
                True(descendants.OfType<Label>().Any(label =>
                        label.Visible && label.Text == "Статистика работы"),
                    "statistics shows an in-window title");
                True(descendants.OfType<Label>().Count(label =>
                        label.Visible && label.Font.Name == "Segoe MDL2 Assets") >= 5,
                    "statistics shows icons in the heading and the four summaries");
                foreach (var name in new[] { "Запусков программы", "Накопленное время работы",
                             "Проанализировано слов", "Решений исправить" })
                {
                    True(descendants.OfType<Label>().Any(label =>
                            label.Visible && label.AccessibleName == name && label.Text.Length > 0),
                        $"statistics shows a summary value for {name}");
                }
                var sessions = descendants.OfType<Label>().Single(label =>
                    label.AccessibleName == "Запусков программы");
                Equal("1", sessions.Text);
                foreach (var value in descendants.OfType<Label>().Where(label =>
                             label.AccessibleName is "Запусков программы" or "Накопленное время работы" or
                                 "Проанализировано слов" or "Решений исправить"))
                {
                    True(value.TextAlign == ContentAlignment.MiddleCenter,
                        "summary values have one centered alignment");
                    True(value.Font.SizeInPoints >= (value.AccessibleName == "Накопленное время работы" ? 14F : 18F),
                        $"summary '{value.AccessibleName}' is visually prominent at the default size: {value.Font.SizeInPoints}pt; " +
                        $"value bounds={value.Bounds}, card bounds={value.Parent!.Bounds}");
                }
                var grid = descendants
                    .OfType<DataGridView>()
                    .Single();
                var period = descendants
                    .OfType<ComboBox>()
                    .Single();
                var collection = descendants
                    .OfType<CheckBox>()
                    .Single();
                var clear = descendants
                    .OfType<Button>()
                    .Single(button =>
                        button.Text == "Очистить статистику…");

                var analyzed = descendants.OfType<Label>().Single(label =>
                    label.AccessibleName == "Проанализировано слов");
                var runtime = descendants.OfType<Label>().Single(label =>
                    label.AccessibleName == "Накопленное время работы");
                Equal(25_110.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), analyzed.Text);
                True(runtime.Text.Contains(" ч ", StringComparison.Ordinal), "runtime fixture includes hours");
                foreach (var width in new[] { 840, 748, 610, 840 })
                {
                    form.ClientSize = new Size(width, 650);
                    PerformLayoutRecursively(form);
                    Application.DoEvents();
                    CheckSummaryLayout(width);
                }

                void CheckSummaryLayout(int width)
                {
                    foreach (var caption in descendants.OfType<Label>().Where(label =>
                                 label.Text is "Запусков" or "Проверено слов" or "Решений исправить"))
                    {
                        var longestWord = caption.Text.Split(' ').Max(word => TextRenderer.MeasureText(
                            word, caption.Font, Size.Empty, TextFormatFlags.SingleLine).Width);
                        True(longestWord <= caption.ClientSize.Width,
                            $"summary caption '{caption.Text}' is not split inside words at {width}px");
                    }
                    foreach (var value in new[] { analyzed, runtime })
                    {
                        var textWidth = TextRenderer.MeasureText(value.Text, value.Font, Size.Empty,
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                        True(textWidth <= value.ClientSize.Width,
                            $"summary '{value.Text}' at {width}px needs {textWidth}px, has {value.ClientSize.Width}px; " +
                            $"card height={value.Parent!.Height}, grid height={grid.Height}");
                        True(value.ClientSize.Height >= value.Font.Height,
                            $"summary value is not clipped vertically at {width}px");
                        True(value.Parent!.Height <= 120 * value.DeviceDpi / 96,
                            $"summary cards stay compact at {width}px; card height={value.Parent.Height}");
                    }
                    True(grid.DisplayedRowCount(includePartialRow: false) >= 4,
                        $"statistics keeps at least four complete table rows visible at {width}px; grid height={grid.Height}, " +
                        $"header={grid.ColumnHeadersHeight}, rows={string.Join(',', grid.Rows.Cast<DataGridViewRow>().Take(4).Select(row => row.Height))}, " +
                        $"scrolls={string.Join(',', grid.Controls.OfType<ScrollBar>().Select(bar => $"{bar.GetType().Name}:{bar.Visible}"))}");
                }

                var tabs = descendants.OfType<TabControl>().Single();
                Equal("Основные показатели", tabs.TabPages[0].Text);
                Equal("Технические показатели", tabs.TabPages[1].Text);
                var primaryMetrics = grid.Rows.Cast<DataGridViewRow>()
                    .Select(row => Convert.ToString(row.Cells[0].Value)).ToArray();
                True(!primaryMetrics.Contains("Пик рабочей памяти"), "technical peaks stay off the main tab");
                tabs.SelectedIndex = 1;
                Application.DoEvents();
                var technicalMetrics = grid.Rows.Cast<DataGridViewRow>()
                    .Select(row => Convert.ToString(row.Cells[0].Value)).ToArray();
                True(technicalMetrics.Contains("Пик рабочей памяти"), "technical tab shows resource peaks");
                True(descendants.OfType<Label>().Any(label => label.Visible &&
                        label.Text.Contains("дескриптор", StringComparison.OrdinalIgnoreCase) &&
                        label.Text.Contains("ошиб", StringComparison.OrdinalIgnoreCase) &&
                        !label.Text.Contains("Доля отмен", StringComparison.Ordinal)),
                    "technical metrics have their own explanation");
                EqualInt(22, primaryMetrics.Concat(technicalMetrics).Distinct().Count());
                tabs.SelectedIndex = 0;
                Application.DoEvents();
                True(descendants.OfType<Label>().Any(label => label.Visible &&
                        label.Text.StartsWith("Доля отмен", StringComparison.Ordinal)),
                    "switching back restores the primary explanation");
                Equal(
                    "1",
                    Convert.ToString(
                        grid.Rows
                            .Cast<DataGridViewRow>()
                            .Single(row =>
                                Convert.ToString(
                                    row.Cells[0].Value) ==
                                "Автоматических исправлений")
                            .Cells[1].Value)
                    ?? string.Empty);
                True(collection.Checked, "collection starts enabled");
                True(clear.Enabled, "stored statistics can be cleared");

                period.SelectedIndex = 2;
                Application.DoEvents();
                Equal("2", sessions.Text);
                Equal(
                    "2",
                    Convert.ToString(
                        grid.Rows
                            .Cast<DataGridViewRow>()
                            .Single(row =>
                                Convert.ToString(
                                    row.Cells[0].Value) ==
                                "Автоматических исправлений")
                            .Cells[1].Value)
                    ?? string.Empty);

                collection.Checked = false;
                Application.DoEvents();
                False(
                    store.CollectionEnabled,
                    "collection can be paused");
                collection.Checked = true;
                Application.DoEvents();
                True(
                    store.CollectionEnabled,
                    "collection can be resumed");

                form.Scale(new SizeF(2F, 2F));
                form.Size = form.MinimumSize;
                PerformLayoutRecursively(form);
                True(
                    new Control[] { period, collection, grid, clear }
                        .All(control =>
                        {
                            var bounds =
                                GetBoundsRelativeTo(control, form);
                            return bounds.Left >=
                                   form.ClientRectangle.Left &&
                                   bounds.Right <=
                                   form.ClientRectangle.Right;
                        }),
                    "statistics controls fit at simulated 200 percent");
                return true;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        True(completed, "statistics window verification completed");
    }),
    ("Settings failed file replacement keeps the last saved state and cleans up", () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(log, directory);
            store.Save(new LanguageSwitcherSettings { DefaultMode = ApplicationCorrectionMode.ManualOnly });
            var original = File.ReadAllText(store.SettingsPath);
            var failed = false;
            using (File.Open(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    store.Save(new LanguageSwitcherSettings { DefaultMode = ApplicationCorrectionMode.Disabled });
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failed = true;
                }
            }

            True(failed, "the open destination must prevent replacement");
            Equal(original, File.ReadAllText(store.SettingsPath));
            EqualValue(ApplicationCorrectionMode.ManualOnly, store.Current.DefaultMode);
            EqualInt(0, Directory.GetFiles(directory, "*.tmp").Length);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }),
    ("Settings export and import round trip", () =>
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        var sourceDirectory = Path.Combine(root, "source");
        var targetDirectory = Path.Combine(root, "target");
        var exportPath = Path.Combine(root, "backup.json");

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(root, "logs"));
            var sourceStore = new UserSettingsStore(
                diagnosticLog,
                sourceDirectory);
            sourceStore.Save(new LanguageSwitcherSettings
            {
                DefaultMode = ApplicationCorrectionMode.ManualOnly,
                StartMinimizedToTray = true,
                ApplicationProfiles =
                [
                    new ApplicationProfile(
                        "notepad",
                        ApplicationCorrectionMode.Disabled)
                ],
                UnverifiedInputApplications =
                [
                    new UnverifiedInputApplication(
                        "overwatch",
                        @"D:\Games\Overwatch\Overwatch.exe",
                        UnverifiedInputDecision.Allowed)
                ],
                ManualCorrectionHotkey = new HotkeyGesture(
                    0x78,
                    KeyboardModifiers.Shift),
                SelectionCorrectionHotkey = new HotkeyGesture(
                    0x79,
                    KeyboardModifiers.Alt),
                ExcludedWords = ["ghbdtn"],
                UserRules =
                [
                    new UserCorrectionRule("djpmvb", "возьми")
                ]
            });
            sourceStore.Export(exportPath);

            var targetStore = new UserSettingsStore(
                diagnosticLog,
                targetDirectory);
            targetStore.Import(exportPath);

            EqualValue(
                ApplicationCorrectionMode.Disabled,
                targetStore.Current.GetApplicationMode("NOTEPAD.EXE"));
            True(
                targetStore.Current.StartMinimizedToTray,
                "imported start-minimized preference");
            EqualValue(
                UnverifiedInputDecision.Allowed,
                targetStore.Current.GetUnverifiedInputDecision(
                    "overwatch",
                    @"D:\Games\Overwatch\Overwatch.exe")!.Value);
            True(
                targetStore.Current.ManualCorrectionHotkey.Matches(
                    0x78,
                    KeyboardModifiers.Shift),
                "imported Shift+F9");
            True(
                targetStore.Current.SelectionCorrectionHotkey.Matches(
                    0x79,
                    KeyboardModifiers.Alt),
                "imported Alt+F10 selection hotkey");
            True(
                targetStore.Current.UserPolicy.IsExcludedWord("ghbdtn"),
                "imported excluded word");
            True(
                targetStore.Current.UserPolicy.TryGetReplacement(
                    "djpmvb",
                    out var replacement),
                "imported rule");
            Equal("возьми", replacement);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }),
    ("Schema 1 settings migrate to disabled profiles", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "SchemaVersion": 1,
                  "ExcludedApplications": ["notepad.exe"],
                  "ExcludedWords": ["ghbdtn"],
                  "UserRules": [
                    { "Source": "djpmvb", "Replacement": "возьми" }
                  ]
                }
                """);

            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                directory);
            var migrated = store.Current;

            EqualValue(
                ApplicationCorrectionMode.Disabled,
                migrated.GetApplicationMode("NOTEPAD"));
            True(
                migrated.UserPolicy.IsExcludedWord("ghbdtn"),
                "migrated excluded word");
            True(
                migrated.UserPolicy.TryGetReplacement(
                    "djpmvb",
                    out var replacement),
                "migrated user rule");
            Equal("возьми", replacement);
            True(
                migrated.ManualCorrectionHotkey.Matches(
                    0x13,
                    KeyboardModifiers.None),
                "migrated manual hotkey");
            True(
                migrated.SelectionCorrectionHotkey.Matches(
                    0x13,
                    KeyboardModifiers.Shift),
                "migrated selection hotkey");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Schema 2 settings receive a non-conflicting selection hotkey", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "SchemaVersion": 2,
                  "DefaultMode": "Automatic",
                  "ManualCorrectionHotkey": {
                    "VirtualKeyCode": 19,
                    "Modifiers": "Shift"
                  },
                  "UndoHotkey": {
                    "VirtualKeyCode": 19,
                    "Modifiers": "Control"
                  }
                }
                """);

            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                directory);
            var migrated = store.Current;

            True(
                migrated.ManualCorrectionHotkey.Matches(
                    0x13,
                    KeyboardModifiers.Shift),
                "schema 2 manual hotkey");
            True(
                migrated.SelectionCorrectionHotkey.Matches(
                    0x13,
                    KeyboardModifiers.Alt),
                "schema 2 fallback selection hotkey");
            store.Save(migrated.ToEditable());
            False(
                File.ReadAllText(store.SettingsPath).Contains(
                    "UndoHotkey",
                    StringComparison.Ordinal),
                "legacy undo hotkey is removed after saving");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Settings replacement reference editor stays comfortable across themes and scales", ReplacementsVisualTests.EditorRemainsComfortableAndContained),
    ("Settings replacement reference fits the actual main window in both themes", AppearanceTests.ReplacementReferenceInMainWindow),
    ("Settings replacement framed fields keep accessible names and click focus", ReplacementsVisualTests.FramedInputsKeepNamesAndFocus),
    ("Settings About aligns cards and scrolls to updates only when needed", AppearanceTests.AboutCardsAlignAndKeepUpdatesReachable),
    ("Settings About copies the full build identifier", AppearanceTests.AboutCopiesTheFullBuild),
    ("Settings visual reference reaches every page", AppearanceTests.ReferenceStyleReachesEveryPage),
    ("Settings update check selects the newest eligible release", UpdateCheckTests.SelectsNewestEligibleRelease),
    ("Settings update check uses the public release feed", UpdateCheckTests.ReadsPublicReleaseFeedWithoutApiQuota),
    ("Settings update button size stays stable across checks", AppearanceTests.UpdateButtonKeepsItsSizeAcrossChecks),
    ("Settings update button confirms a manual download only once", AppearanceTests.ManualUpdateButtonRequestsConfirmationOnce),
    ("Settings update check handles stable and current versions", UpdateCheckTests.StableAndCurrentVersions),
    ("Settings update check reports unavailable channels", UpdateCheckTests.UnavailableChannel),
    ("Settings update installation verifies release files", UpdateCheckTests.VerifiesInstallerBeforeStaging),
    ("Settings update cache keeps new busy and unrelated files", UpdateCheckTests.UpdateCacheKeepsNewBusyAndUnrelatedFiles),
    ("Settings update cache does not follow directory links", UpdateCheckTests.UpdateCacheDoesNotFollowDirectoryLinks),
    ("Settings automatic update requires signed silent support", UpdateCheckTests.VerifiesSilentProtocol),
    ("Settings automatic update launch is silent and targets the same folder", UpdateCheckTests.AutomaticLaunchArguments),
    ("Settings automatic update only starts with saved consent", AppearanceTests.StartupAutomaticUpdateUsesOnlySavedConsent),
    ("Settings update check starts even for old manual profiles", AppearanceTests.StartupUpdateChecksEvenForOldManualProfiles),
    ("Settings applications refreshes discovery on opening its list", AppearanceTests.DetectedApplicationsRefreshOnOpenWithoutAnExtraButton),
    ("Settings update check times out safely", UpdateCheckTests.TreatsTimeoutAsUnavailable),
    ("Settings update check cancels when the window is disposed", AppearanceTests.ClosingCancelsPendingUpdateCheck),
    ("Settings quick actions and secondary pages are reachable without saving", AppearanceTests.SettingsExposeQuickActionsWithoutSaving),
    ("Settings keyboard arrows follow the focused navigation item", AppearanceTests.NavigationArrowsStartAtFocusedPage),
    ("Settings opening updates reveals the selected navigation item", AppearanceTests.OpeningUpdatesRevealsNavigationSelection),
    ("Settings exit protects unfinished rule drafts", AppearanceTests.ExitingPreservesUnfinishedRuleOnCancel),
    ("Settings export never applies pending changes", AppearanceTests.ExportDoesNotApplyPendingChanges),
    ("Settings hotkey capture clears temporary warning when leaving", AppearanceTests.LeavingHotkeyCaptureClearsTemporaryWarning),
    ("Settings visual reference reaches auxiliary windows", AppearanceTests.ReferenceStyleReachesAuxiliaryWindows),
    ("Settings navigation reports section switch timing", AppearanceTests.ReportNavigationTiming),
    ("Settings navigation avoids rebuilding General repeatedly", AppearanceTests.NavigationDoesNotRebuildGeneralRepeatedly),
    ("Settings general cards fit after hidden resize in both themes", AppearanceTests.GeneralCardsFitAfterHiddenResize),
    ("Settings ordinary edits do not reapply the theme", AppearanceTests.OrdinaryEditsDoNotReapplyTheme),
    ("Settings statistics tabs keep their selection accent", AppearanceTests.StatisticsTabsKeepTheirAccent),
    ("Settings polish applications fit and path remains readable", AppearanceTests.PolishApplicationsFitAndPathIsReadable),
    ("Settings polish buttons strengthen text without locking size", AppearanceTests.PolishButtonsUseStrongerInkAndInheritSize),
    ("Settings polish navigation disclosure stays crisp", AppearanceTests.PolishNavigationUsesCrispDisclosure),
    ("Settings attention status follows badge background in both themes", UiAttentionTests.StatusFollowsBadgeBackground),
    ("Settings header shows only the compact runtime status", UiAttentionTests.HeaderOnlyShowsCompactStatus),
    ("Settings runtime status shares section heading without top gap", AppearanceTests.StatusSharesSectionHeadingWithoutTopGap),
    ("Settings attention pending count is accented only above zero", UiAttentionTests.PendingCountUsesAttentionOnlyAboveZero),
    ("Settings closing window ignores UI updates", AppearanceTests.ClosingWindowIgnoresUiUpdates),
    ("Settings handle loss never runs worker updates inline", AppearanceTests.WindowWithoutHandleDoesNotRunWorkerUpdates),
    ("Settings theme preference round trips with legacy defaults", AppearanceTests.ThemeRoundTripsWithLegacyDefaults),
    ("Settings theme applies and persists immediately", AppearanceTests.ThemeAppliesAndPersists),
    ("Settings rules persist only after explicit actions", AppearanceTests.RulesSaveOnlyAfterAction),
    ("Settings failed writes preserve committed values and drafts", AppearanceTests.FailedSettingsWriteKeepsPreviousValues),
    ("Settings theme repaints the native caption immediately", AppearanceTests.ThemeRepaintsNativeCaptionImmediately),
    ("Settings theme reaches dialogs and keeps readable grids", AppearanceTests.ThemeReachesDialogsAndKeepsReadableGrids),
    ("Settings theme follows detached settings pages", AppearanceTests.ThemeFollowsDetachedPages),
    ("Settings theme keeps validation warnings readable", AppearanceTests.ThemeKeepsValidationReadable),
    ("Settings application assembly uses the public executable name", () =>
        Equal("KL-Corrector", typeof(MainForm).Assembly.GetName().Name ?? string.Empty)),
    ("Settings window initializes", () =>
    {
        var window = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker = new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                return (
                    form.Text,
                    form.Controls.Count,
                    form.ClientSize,
                    WindowIconSize: form.Icon?.Size ?? Size.Empty,
                    TrayIconSize: AppIconProvider.ForTray.Size);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        Equal("KL Corrector — настройки", window.Text);
        GreaterOrEqualInt(window.Count, 1);
        True(
            window.ClientSize.Width >= 760 &&
            window.ClientSize.Height >= 560,
            "settings window minimum client size");
        Equal(
            SystemInformation.IconSize.ToString(),
            window.WindowIconSize.ToString());
        Equal(
            SystemInformation.SmallIconSize.ToString(),
            window.TrayIconSize.ToString());
    }),
    ("Short phrase setting is explicit and keyboard-editable", () =>
    {
        var state = RunSta(() =>
        {
            using var control = new GeneralSettingsControl();
            control.LoadValues(
                ApplicationCorrectionMode.Automatic,
                autoStart: false,
                startMinimizedToTray: false,
                showAccessRequestNotifications: true,
                playBlockedHotkeySound: true,
                enableShortPhraseCorrection: true);
            var changed = 0;
            control.Changed += () => changed++;
            var checkbox = Descendants(control)
                .OfType<CheckBox>()
                .Single(candidate => candidate.Text ==
                    "Исправлять короткие русские слова по контексту");
            checkbox.Checked = false;
            return (
                checkbox.Text,
                control.EnableShortPhraseCorrection,
                changed,
                checkbox.TabStop);
        });

        Equal(
            "Исправлять короткие русские слова по контексту",
            state.Text);
        False(state.EnableShortPhraseCorrection, "checkbox toggles off");
        EqualInt(1, state.changed);
        True(state.TabStop, "checkbox stays reachable from the keyboard");
    }),
    ("Settings window follows the redesigned interaction contract", () =>
    {
        var contract = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                var descendants = Descendants(form).ToArray();
                var navigation = descendants
                    .OfType<SettingsNavigationControl>()
                    .Single();
                var navigationHierarchy =
                    navigation.NavigationHierarchy;
                var initialNavigationPage =
                    navigation.SelectedPageTitle;
                var initialNavigationPageHighlighted =
                    navigation.SelectedPageButton?.BackColor ==
                        SystemColors.Highlight &&
                    navigation.SelectedPageButton?.ForeColor ==
                        SystemColors.HighlightText;
                navigation.ProcessNavigationKey(Keys.Down);
                var keyboardNavigationHighlighted =
                    navigation.SelectedPageTitle ==
                        "Приложения" &&
                    navigation.SelectedPageButton?.BackColor ==
                        SystemColors.Highlight &&
                    navigation.SelectedPageButton?.ForeColor ==
                        SystemColors.HighlightText;
                navigation.SelectPage(
                    descendants
                        .OfType<GeneralSettingsControl>()
                        .Single());
                var categoryStayedUnselected =
                    navigation.CategoryButtons.All(button =>
                        button.BackColor != SystemColors.Highlight);
                navigation.ActivateCategory(1);
                var categoryOpenedMatchingPage =
                    navigation.SelectedPageTitle ==
                    "Исключения";
                var categoryNavigationHighlighted =
                    navigation.SelectedPageButton?.BackColor ==
                        SystemColors.Highlight &&
                    navigation.SelectedPageButton?.ForeColor ==
                        SystemColors.HighlightText;
                var applications = descendants
                    .OfType<ApplicationsSettingsControl>()
                    .Single();
                navigation.SelectPage(applications);
                navigation.SetPageTitle(
                    applications,
                    "Приложения (1)");
                var renamedNavigationPageHighlighted =
                    navigation.SelectedPageTitle ==
                        "Приложения (1)" &&
                    navigation.SelectedPageButton?.BackColor ==
                        SystemColors.Highlight &&
                    navigation.SelectedPageButton?.ForeColor ==
                        SystemColors.HighlightText;
                var renamedNavigationNode =
                    navigation.SelectedPageButton;
                navigation.SetPageTitle(
                    applications,
                    "Приложения");
                navigation.SelectPage(
                    descendants
                        .OfType<GeneralSettingsControl>()
                        .Single());
                var previousNavigationHighlightCleared =
                    renamedNavigationNode?.BackColor ==
                        UiColors.Sidebar &&
                    renamedNavigationNode?.ForeColor ==
                        UiColors.DialogText;
                var grids = descendants
                    .OfType<DataGridView>()
                    .ToArray();
                var applicationProfilesGrid = grids.Single(grid =>
                    grid.Columns.Count == 3 &&
                    grid.Columns[1] is DataGridViewComboBoxColumn);
                var inactiveButtons = descendants
                    .OfType<Button>()
                    .Where(button => button.Text is
                        "Удалить настройки" or
                        "Удалить" or
                        "Обновить строку")
                    .All(button => !button.Enabled);
                var hotkeyFields = descendants
                    .OfType<HotkeyCaptureTextBox>()
                    .Select(field => field.Text)
                    .ToArray();
                var hasStatisticsButton = descendants
                    .OfType<Button>()
                    .Any(button =>
                        button.Text == "Посмотреть статистику…");
                var hasDiagnosticsButton = descendants
                    .OfType<Button>()
                    .Any(button =>
                        button.Text == "Открыть отчёты о сбоях…");
                var hasRedundantAccessButton = descendants
                    .OfType<Button>()
                    .Any(button =>
                        button.Text == "Настроить доступ…");
                descendants
                    .OfType<ApplicationsSettingsControl>()
                    .Single()
                    .SetCurrentApplication("notepad");
                var hasAboutBuild = descendants
                    .OfType<Label>()
                    .Any(label =>
                        label.Text ==
                        $"Сборка: {AppVersionInfo.ShortBuildLabel}");
                var startMinimized = descendants
                    .OfType<CheckBox>()
                    .Single(checkBox =>
                        checkBox.Text ==
                        "Сворачивать в трей при запуске");
                startMinimized.Checked = true;

                return (
                    form.ClientSize,
                    form.MinimumSize,
                    navigationHierarchy,
                    NavigationCategoriesExpanded:
                        navigation.CategoriesExpanded,
                    SelectedNavigationPage:
                        navigation.SelectedPageTitle,
                    InitialNavigationPageHighlighted:
                        initialNavigationPageHighlighted,
                    KeyboardNavigationHighlighted:
                        keyboardNavigationHighlighted,
                    CategoryStayedUnselected:
                        categoryStayedUnselected,
                    CategoryOpenedMatchingPage:
                        categoryOpenedMatchingPage,
                    CategoryNavigationHighlighted:
                        categoryNavigationHighlighted,
                    RenamedNavigationPageHighlighted:
                        renamedNavigationPageHighlighted,
                    PreviousNavigationHighlightCleared:
                        previousNavigationHighlightCleared,
                    ExplorerStyleNavigation:
                        navigation.HasExpansionControls,
                    NavigationScrollbarsDisabled:
                        !navigation.NavigationScrollbarsEnabled,
                    NavigationHoverHighlightDisabled:
                        navigation.CategoryButtons.All(button =>
                            button.FlatAppearance
                                .MouseOverBackColor ==
                            UiColors.Sidebar),
                    PersistentNavigationSelection:
                        navigation.SelectedPageButton?.BackColor ==
                            SystemColors.Highlight &&
                        navigation.SelectedPageButton?.ForeColor ==
                            SystemColors.HighlightText,
                    CategoriesUseBoldNavigationFont:
                        navigation.CategoryButtons
                            .All(category =>
                                category.Font.Bold &&
                                category.Font.FontFamily.Name ==
                                navigation.Font.FontFamily.Name &&
                                Math.Abs(
                                    category.Font.Size -
                                    navigation.Font.Size) < 0.01F),
                    HasLegacyTabs: descendants
                        .OfType<TabControl>()
                        .Any(),
                    GridContract: grids.All(grid =>
                        !grid.AllowUserToAddRows &&
                        !grid.AllowUserToDeleteRows &&
                        !grid.MultiSelect &&
                        grid.SelectionMode ==
                        DataGridViewSelectionMode.FullRowSelect),
                    GridCount: grids.Length,
                    ProfileGridEditMode:
                        applicationProfilesGrid.EditMode,
                    ProfileGridEditingAtRest:
                        applicationProfilesGrid.IsCurrentCellInEditMode,
                    inactiveButtons,
                    hasStatisticsButton,
                    hasDiagnosticsButton,
                    hasRedundantAccessButton,
                    hasAboutBuild,
                    CollectedStartMinimized:
                        store.Current.StartMinimizedToTray,
                    hotkeyFields);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualInt(1050, contract.ClientSize.Width);
        EqualInt(720, contract.ClientSize.Height);
        EqualInt(720, contract.MinimumSize.Width);
        EqualInt(500, contract.MinimumSize.Height);
        Equal(
            "Основные[Общие,Приложения]|" +
            "Правила текста[Исключения,Замены,Предложения]|" +
            "Управление[Горячие клавиши]|" +
            "Информация[Диагностика,О программе]",
            string.Join('|', contract.navigationHierarchy));
        True(
            contract.NavigationCategoriesExpanded,
            "settings navigation categories start expanded");
        Equal("Общие", contract.SelectedNavigationPage ?? string.Empty);
        True(
            contract.InitialNavigationPageHighlighted,
            "initial settings page starts visibly highlighted");
        True(
            contract.KeyboardNavigationHighlighted,
            "keyboard navigation keeps the selected page highlighted");
        True(
            contract.CategoryStayedUnselected,
            "navigation category headings cannot be selected");
        True(
            contract.CategoryOpenedMatchingPage,
            "category headings open their own first page");
        True(
            contract.CategoryNavigationHighlighted,
            "category navigation keeps the matching page highlighted");
        True(
            contract.RenamedNavigationPageHighlighted,
            "renaming a selected page keeps its highlight");
        True(
            contract.PreviousNavigationHighlightCleared,
            "moving to another page clears the previous highlight");
        True(
            contract.ExplorerStyleNavigation,
            "navigation uses explorer-style expansion controls");
        True(
            contract.NavigationScrollbarsDisabled,
            "settings navigation does not show redundant scrollbars");
        True(
            contract.NavigationHoverHighlightDisabled,
            "navigation category headings do not highlight on hover");
        True(
            contract.PersistentNavigationSelection,
            "selected settings page stays visibly highlighted");
        True(
            contract.CategoriesUseBoldNavigationFont,
            "navigation categories use aligned bold headings");
        False(contract.HasLegacyTabs, "legacy tabs are removed");
        EqualInt(3, contract.GridCount);
        Equal(
            DataGridViewEditMode.EditProgrammatically.ToString(),
            contract.ProfileGridEditMode.ToString());
        False(
            contract.ProfileGridEditingAtRest,
            "application profile mode editor stays inactive at rest");
        True(contract.GridContract, "all settings grids");
        True(
            contract.inactiveButtons,
            "delete and edit buttons start disabled");
        True(
            contract.hasStatisticsButton,
            "general settings expose local statistics");
        True(
            contract.hasDiagnosticsButton,
            "general settings expose local crash reports");
        False(
            contract.hasRedundantAccessButton,
            "redundant unknown-field access button is removed");
        True(
            contract.hasAboutBuild,
            "about tab exposes the exact build identifier");
        True(
            contract.CollectedStartMinimized,
            "start-minimized checkbox maps to settings");
        Equal(
            "Break|Shift + Break",
            string.Join('|', contract.hotkeyFields));
    }),
    ("Startup preference controls initial window visibility", () =>
    {
        var state = RunSta(() =>
        {
            using var hiddenContext = new ApplicationContext();
            using var hiddenWindow = new Form();
            TrayApplicationContext.InitializeMainWindowVisibility(
                hiddenContext,
                hiddenWindow,
                startMinimizedToTray: true);
            var hiddenHandleCreatedBeforeLoop =
                hiddenWindow.IsHandleCreated;

            var hiddenVisibleAfterMessageLoopStarted = true;
            var hiddenRegisteredAsMainWindow = false;
            using var timer = new System.Windows.Forms.Timer
            {
                Interval = 50
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                hiddenVisibleAfterMessageLoopStarted =
                    hiddenWindow.Visible;
                hiddenRegisteredAsMainWindow =
                    ReferenceEquals(
                        hiddenContext.MainForm,
                        hiddenWindow);
                hiddenContext.ExitThread();
            };
            timer.Start();
            Application.Run(hiddenContext);

            using var visibleContext = new ApplicationContext();
            using var visibleWindow = new Form();
            TrayApplicationContext.InitializeMainWindowVisibility(
                visibleContext,
                visibleWindow,
                startMinimizedToTray: false);

            return (
                HiddenHandleCreated: hiddenHandleCreatedBeforeLoop,
                hiddenVisibleAfterMessageLoopStarted,
                hiddenRegisteredAsMainWindow,
                VisibleWindowVisible: visibleWindow.Visible);
        });

        True(
            state.HiddenHandleCreated,
            "hidden startup creates a UI-thread handle");
        False(
            state.hiddenVisibleAfterMessageLoopStarted,
            "hidden startup stays hidden after the message loop starts");
        True(
            state.hiddenRegisteredAsMainWindow,
            "hidden startup registers the main window after startup");
        True(
            state.VisibleWindowVisible,
            "normal startup shows the settings window");
    }),
    ("Minimize hides the settings window to tray", () =>
    {
        var state = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);
                var hiddenToTray = false;
                form.HiddenToTray += () => hiddenToTray = true;

                form.Show();
                form.WindowState = FormWindowState.Minimized;
                Application.DoEvents();

                return (
                    Visible: form.Visible,
                    HiddenToTray: hiddenToTray);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        False(state.Visible, "minimized settings window visibility");
        True(state.HiddenToTray, "minimize notification");
    }),
    ("Polished settings layout keeps one-line footer and sortable lists", () =>
    {
        var layout = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                form.Size = form.MinimumSize;
                form.CreateControl();
                PerformLayoutRecursively(form);

                var footer = Descendants(form)
                    .OfType<SettingsFooterControl>()
                    .Single();
                var footerLayout = footer.Controls
                    .OfType<TableLayoutPanel>()
                    .Single();
                var footerItems = Descendants(footer)
                    .Where(control =>
                        control is Button ||
                        control is Label label &&
                        label.Text == "Настройки сохраняются автоматически")
                    .Select(control =>
                        GetBoundsRelativeTo(control, footer))
                    .ToArray();
                var centers = footerItems
                    .Select(bounds =>
                        bounds.Top + bounds.Height / 2)
                    .ToArray();
                var sortableColumns = Descendants(form)
                    .OfType<DataGridView>()
                    .SelectMany(grid =>
                        grid.Columns
                            .Cast<DataGridViewColumn>())
                    .Count(column =>
                        column.SortMode ==
                        DataGridViewColumnSortMode.Automatic);
                var headerTexts = Descendants(form)
                    .OfType<HeaderPanel>()
                    .SelectMany(Descendants)
                    .OfType<Label>()
                    .Select(label => label.Text)
                    .ToArray();
                var header = Descendants(form)
                    .OfType<HeaderPanel>()
                    .Single();
                var statusIndicator = Descendants(header)
                    .OfType<StatusIndicator>()
                    .Single();
                var stateText = Descendants(header)
                    .OfType<Label>()
                    .Single(label =>
                        label.Text == "На паузе");
                var indicatorBounds =
                    GetBoundsRelativeTo(statusIndicator, header);
                var stateTextBounds =
                    GetBoundsRelativeTo(stateText, header);
                var statusIndicatorAligned =
                    Math.Abs(
                        indicatorBounds.Top * 2 +
                        indicatorBounds.Height -
                        stateTextBounds.Top * 2 -
                        stateTextBounds.Height) <= 1;
                var applications = Descendants(form)
                    .OfType<ApplicationsSettingsControl>()
                    .Single();
                var navigation = Descendants(form)
                    .OfType<SettingsNavigationControl>()
                    .Single();
                navigation.SelectPage(applications);
                PerformLayoutRecursively(form);
                var applicationsGrid = Descendants(applications)
                    .OfType<DataGridView>()
                    .Single();
                var tableHost = applicationsGrid.Parent!;
                var tableHostBounds = GetBoundsRelativeTo(tableHost, applications);
                var pageCanvasBounds = GetBoundsRelativeTo(tableHost.Parent!, applications);
                var applicationTableBounds =
                    $"grid={applicationsGrid.Bounds}, card={tableHostBounds}, " +
                    $"padding={tableHost.Padding}, page={applications.ClientSize}";
                var applicationsGridUsesAvailableHeight =
                    applicationsGrid.Height > 0 &&
                    applicationsGrid.Bottom ==
                        tableHost.ClientSize.Height - tableHost.Padding.Bottom &&
                    tableHostBounds.Bottom == pageCanvasBounds.Bottom &&
                    pageCanvasBounds.Height >= applications.ClientSize.Height;
                applications.SetCurrentApplication("x");
                var applicationToolTip =
                    (ToolTip)(typeof(ApplicationsSettingsControl)
                        .GetField(
                            "_toolTip",
                            BindingFlags.Instance |
                            BindingFlags.NonPublic)
                        ?.GetValue(applications)
                        ?? throw new InvalidOperationException(
                            "Application tooltip was not found."));
                var shortApplicationToolTipsHidden =
                    Descendants(applications)
                        .OfType<Label>()
                        .Where(label => label.AutoEllipsis)
                        .All(label =>
                            string.IsNullOrEmpty(
                                applicationToolTip.GetToolTip(label)));
                applications.SetCurrentApplication(
                    new string('x', 120));
                var applicationIconAvailable =
                    Descendants(applications)
                        .OfType<PictureBox>()
                        .Single()
                        .Image is not null;
                var ellipsizedApplicationLabels =
                    Descendants(applications)
                        .OfType<Label>()
                        .Count(label => label.AutoEllipsis);
                var longApplicationToolTips =
                    Descendants(applications)
                        .OfType<Label>()
                        .Where(label => label.AutoEllipsis)
                        .All(label =>
                            applicationToolTip.GetToolTip(label) ==
                            label.Text);
                var cellToolTipsEnabled = Descendants(form)
                    .OfType<DataGridView>()
                    .All(grid => grid.ShowCellToolTips);
                var tableHeadersAreDistinct = Descendants(form)
                    .OfType<DataGridView>()
                    .All(grid =>
                        !grid.EnableHeadersVisualStyles &&
                        grid.ColumnHeadersDefaultCellStyle.BackColor !=
                        SystemColors.Window);

                return (
                    footerLayout.RowCount,
                    Aligned:
                        centers.Max() - centers.Min() <=
                        UiSpacing.Small,
                    statusIndicatorAligned,
                    sortableColumns,
                    headerTexts,
                    applicationIconAvailable,
                    ellipsizedApplicationLabels,
                    shortApplicationToolTipsHidden,
                    longApplicationToolTips,
                    cellToolTipsEnabled,
                    tableHeadersAreDistinct,
                    applicationsGridUsesAvailableHeight,
                    applicationTableBounds);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualInt(1, layout.RowCount);
        True(layout.Aligned, "footer items share one horizontal row");
        True(
            layout.statusIndicatorAligned,
            "status indicator is centered on the state text");
        EqualInt(4, layout.sortableColumns);
        True(
            layout.headerTexts.Contains("На паузе"),
            "paused status wording");
        EqualInt(1, layout.headerTexts.Length);
        True(
            layout.applicationIconAvailable,
            "application block always has an icon");
        GreaterOrEqualInt(
            layout.ellipsizedApplicationLabels,
            1);
        True(
            layout.shortApplicationToolTipsHidden,
            "tooltips stay hidden for text that fits");
        True(
            layout.longApplicationToolTips,
            "full application text is available through tooltips");
        True(
            layout.cellToolTipsEnabled,
            "long table values expose native tooltips");
        True(
            layout.tableHeadersAreDistinct,
            "table headers differ from the white working area");
        True(
            layout.applicationsGridUsesAvailableHeight,
            "applications table fills the remaining page height: " +
            layout.applicationTableBounds);
    }),
    ("Input action rows keep related controls vertically centered", () =>
    {
        var alignment = RunSta(() =>
        {
            using var control = new ExceptionsSettingsControl
            {
                Size = new Size(700, 400)
            };
            control.CreateControl();
            PerformLayoutRecursively(control);

            var normalDifference = MeasureCenterDifference(control);

            control.Scale(new SizeF(2F, 2F));
            control.Size = new Size(1400, 800);
            PerformLayoutRecursively(control);
            var scaledDifference = MeasureCenterDifference(control);

            return (normalDifference, scaledDifference);

            static int MeasureCenterDifference(
                ExceptionsSettingsControl owner)
            {
                var field = Descendants(owner)
                    .OfType<TextBox>()
                    .Single();
                var buttons = Descendants(owner)
                    .OfType<Button>()
                    .Where(button => button.Text is "Добавить" or "Удалить")
                    .ToArray();
                var fieldBounds = GetBoundsRelativeTo(field, owner);
                var fieldCenterX2 = fieldBounds.Top * 2 + fieldBounds.Height;
                return buttons.Max(button => Math.Abs(
                    fieldCenterX2 -
                    (GetBoundsRelativeTo(button, owner).Top * 2 + button.Height)));
            }
        });

        True(
            alignment.normalDifference <= 1,
            $"normal DPI center difference: {alignment.normalDifference}");
        True(
            alignment.scaledDifference <= 1,
            $"scaled DPI center difference: {alignment.scaledDifference}");
    }),
    ("Hotkey labels stay centered on their capture fields", () =>
    {
        var alignment = RunSta(() =>
        {
            using var control = new HotkeysSettingsControl
            {
                Size = new Size(700, 400)
            };
            control.CreateControl();
            PerformLayoutRecursively(control);

            var normalDifference = MeasureCenterDifference(control);

            control.Scale(new SizeF(2F, 2F));
            control.Size = new Size(1400, 800);
            PerformLayoutRecursively(control);
            var scaledDifference = MeasureCenterDifference(control);

            return (normalDifference, scaledDifference);

            static int MeasureCenterDifference(
                HotkeysSettingsControl owner)
            {
                var fields = Descendants(owner)
                    .OfType<HotkeyCaptureTextBox>()
                    .ToArray();
                var labels = Descendants(owner)
                    .OfType<Label>()
                    .Where(label => fields.Any(field =>
                        field.AccessibleName == label.Text))
                    .ToArray();
                return fields.Max(field =>
                {
                    var label = labels.Single(candidate =>
                        candidate.Text == field.AccessibleName);
                    return Math.Abs(
                        GetBoundsRelativeTo(field, owner).Top * 2 + field.Height -
                        GetBoundsRelativeTo(label, owner).Top * 2 - label.Height);
                });
            }
        });

        True(
            alignment.normalDifference <= 1,
            $"normal DPI hotkey center difference: " +
            alignment.normalDifference);
        True(
            alignment.scaledDifference <= 1,
            $"scaled DPI hotkey center difference: " +
            alignment.scaledDifference);
    }),
    ("Hotkey capture shows waiting state and restores on Escape", () =>
    {
        var capture = RunSta(() =>
        {
            using var field = new HotkeyCaptureTextBox
            {
                Gesture = HotkeyGesture.DefaultManual
            };

            InvokeNonPublic(field, "OnEnter", EventArgs.Empty);
            var waitingText = field.Text;
            InvokeNonPublic(
                field,
                "OnKeyDown",
                new KeyEventArgs(Keys.Escape));
            var restoredText = field.Text;

            InvokeNonPublic(field, "OnEnter", EventArgs.Empty);
            InvokeNonPublic(
                field,
                "OnKeyDown",
                new KeyEventArgs(Keys.Control | Keys.F8));

            return (
                waitingText,
                restoredText,
                CapturedText: field.Text,
                field.ReadOnly);
        });

        Equal("Нажмите сочетание…", capture.waitingText);
        Equal("Break", capture.restoredText);
        Equal("Ctrl + F8", capture.CapturedText);
        True(capture.ReadOnly, "hotkey field is not freely editable");
    }),
    ("Hotkey conflict leaves committed settings active and fixed key persists", () =>
    {
        var state = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                var fields = Descendants(form)
                    .OfType<HotkeyCaptureTextBox>()
                    .ToArray();
                var initialSelection = store.Current.SelectionCorrectionHotkey;

                InvokeNonPublic(fields[0], "OnEnter", EventArgs.Empty);
                InvokeNonPublic(
                    fields[0],
                    "OnKeyDown",
                    new KeyEventArgs(Keys.F8));
                InvokeNonPublic(fields[1], "OnEnter", EventArgs.Empty);
                InvokeNonPublic(
                    fields[1],
                    "OnKeyDown",
                    new KeyEventArgs(Keys.F8));

                var conflictKeptPrevious = store.Current.SelectionCorrectionHotkey == initialSelection;
                var darkTheme = Descendants(form).OfType<CheckBox>().Single(box => box.Text == "Тёмная тема");
                darkTheme.Checked = true;
                var otherEditSaved = store.Current.UseDarkTheme;
                darkTheme.Checked = false;
                var conflictFieldMarked =
                    fields.Any(field =>
                        field.BackColor == UiColors.ErrorSurface);

                InvokeNonPublic(fields[1], "OnEnter", EventArgs.Empty);
                InvokeNonPublic(
                    fields[1],
                    "OnKeyDown",
                    new KeyEventArgs(Keys.Control | Keys.F8));
                var reloaded = new UserSettingsStore(diagnosticLog, directory).Current;
                InvokeNonPublic(fields[1], "OnKeyDown", new KeyEventArgs(Keys.Escape));
                True(fields[1].Gesture == reloaded.SelectionCorrectionHotkey,
                    "Escape after committing a valid gesture must not display an old value");
                return (conflictKeptPrevious, otherEditSaved, conflictFieldMarked,
                    StoredManual: reloaded.ManualCorrectionHotkey,
                    StoredSelection: reloaded.SelectionCorrectionHotkey);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        True(state.conflictKeptPrevious, "hotkey conflict leaves the previous gesture active");
        True(state.otherEditSaved, "hotkey conflicts do not block unrelated settings");
        True(state.conflictFieldMarked, "conflicting hotkey field is marked");
        True(state.StoredSelection.Matches(0x77, KeyboardModifiers.Control),
            "correcting the conflict persists the new selection hotkey");
        True(
            state.StoredManual.Matches(
                0x77,
                KeyboardModifiers.None),
            "saved manual hotkey is F8");
    }),
    ("Replacement rows edit through the fields", () =>
    {
        var edited = RunSta(() =>
        {
            using var control = new ReplacementsSettingsControl();
            control.LoadRules(
            [
                new UserCorrectionRule("abc", "first"),
                new UserCorrectionRule("def", "second")
            ]);

            var grid = Descendants(control)
                .OfType<DataGridView>()
                .Single();
            var inputs = Descendants(control)
                .OfType<TextBox>()
                .ToArray();
            var editButton = Descendants(control)
                .OfType<Button>()
                .Single(button => button.Text == "Обновить строку");
            var addButton = Descendants(control)
                .OfType<Button>()
                .Single(button =>
                    button.Text == "Добавить замену");

            grid.Rows[0].Selected = true;
            grid.CurrentCell = grid.Rows[0].Cells[0];
            var loaded =
                $"{inputs[0].Text}|{inputs[1].Text}";
            inputs[1].Text = "updated";
            editButton.PerformClick();
            var rowToLeave = grid.Rows
                .Cast<DataGridViewRow>()
                .Single(row =>
                    Convert.ToString(row.Cells[0].Value) == "def");
            rowToLeave.Selected = true;
            grid.CurrentCell = rowToLeave.Cells[0];
            Equal("Новое правило", addButton.Text);
            addButton.PerformClick();

            return (
                loaded,
                Rules: control.Rules,
                InputsCleared:
                    inputs.All(input => input.Text.Length == 0),
                SelectionCleared: grid.SelectedRows.Count == 0,
                EditDisabled: !editButton.Enabled,
                AddModeDidNotCreateRule:
                    control.Rules.Count == 2);
        });

        Equal("abc|first", edited.loaded);
        Equal("abc", edited.Rules[0].Source);
        Equal("updated", edited.Rules[0].Replacement);
        True(edited.InputsCleared, "replacement inputs clear after edit");
        True(
            edited.SelectionCleared,
            "replacement selection clears after edit");
        True(edited.EditDisabled, "edit button disables after edit");
        True(
            edited.AddModeDidNotCreateRule,
            "add action leaves selected replacement before adding");
    }),
    ("Settings replacement paints only the current primary action in blue", () =>
    {
        RunSta(() =>
        {
            using var control = new ReplacementsSettingsControl { Size = new Size(700, 400) };
            control.CreateControl();
            PerformLayoutRecursively(control);
            if (SystemInformation.HighContrast)
            {
                return true;
            }

            var buttons = Descendants(control).OfType<Button>().ToArray();
            var add = buttons.Single(button => button.Text == "Добавить замену");
            var edit = buttons.Single(button => button.Text == "Обновить строку");
            var delete = buttons.Single(button => button.Text == "Удалить");
            True(IsBlue(add), "add is the primary action in new-rule mode");
            False(IsBlue(edit), "unavailable edit is not the primary action");
            control.LoadRules([new UserCorrectionRule("abc", "first")]);
            var grid = Descendants(control).OfType<DataGridView>().Single();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            grid.Rows[0].Selected = true;
            True(IsBlue(edit), "apply is the primary action in edit mode");
            False(IsBlue(add), "new-rule navigation is secondary during an edit");
            False(IsBlue(delete), "deletion is never a primary action");
            return true;

            static bool IsBlue(Button button)
            {
                using var bitmap = new Bitmap(button.Width, button.Height);
                button.DrawToBitmap(bitmap, button.ClientRectangle);
                return bitmap.GetPixel(button.Width / 2, 5).ToArgb() ==
                    SystemColors.Highlight.ToArgb();
            }
        });
    }),
    ("Settings editor cards fit their content without empty rows", () =>
    {
        RunSta(() =>
        {
            using var hotkeys = new HotkeysSettingsControl { Size = new Size(700, 420) };
            using var replacements = new ReplacementsSettingsControl { Size = new Size(700, 420) };
            Check(hotkeys, "Восстановить сочетания по умолчанию");
            Check(replacements, "Добавить замену");
            return true;

            static void Check(Control editor, string action)
            {
                editor.CreateControl();
                PerformLayoutRecursively(editor);
                var card = Descendants(editor).OfType<SettingsCard>()
                    .Single(candidate => Descendants(candidate).OfType<Button>()
                        .Any(button => button.Text == action));
                var lastAction = Descendants(card).OfType<Button>()
                    .Max(button => GetBoundsRelativeTo(button, card).Bottom);
                True(card.Height - lastAction <= card.Padding.Bottom + 8,
                    $"{action}: empty space below actions is {card.Height - lastAction}px");
            }
        });
    }),
    ("Settings replacement Enter applies the current editor action", () =>
    {
        RunSta(() =>
        {
            using var control = new ReplacementsSettingsControl();
            control.LoadRules([new UserCorrectionRule("abc", "first")]);
            var grid = Descendants(control).OfType<DataGridView>().Single();
            var inputs = Descendants(control).OfType<TextBox>().ToArray();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            grid.Rows[0].Selected = true;

            inputs[1].Text = "updated";
            InvokeNonPublic(inputs[1], "OnKeyDown", new KeyEventArgs(Keys.Enter));
            Equal("updated", control.Rules.Single().Replacement);

            inputs[0].Text = "def";
            inputs[1].Text = "second";
            InvokeNonPublic(inputs[1], "OnKeyDown", new KeyEventArgs(Keys.Enter));
            EqualInt(2, control.Rules.Count);

            grid.CurrentCell = grid.Rows[0].Cells[0];
            grid.Rows[0].Selected = true;
            inputs[0].Text = "def";
            inputs[1].Text = "draft";
            InvokeNonPublic(inputs[1], "OnKeyDown", new KeyEventArgs(Keys.Enter));
            Equal("def", inputs[0].Text);
            Equal("draft", inputs[1].Text);
            Equal("updated", control.Rules[0].Replacement);
            return true;
        });
    }),
    ("Duplicate profile and exception actions stay safe", () =>
    {
        var state = RunSta(() =>
        {
            using var applications =
                new ApplicationsSettingsControl();
            applications.SetCurrentApplication("notepad");
            applications.LoadApplications(
            [
                new ApplicationProfile(
                    "notepad",
                    ApplicationCorrectionMode.ManualOnly)
            ],
            [
                new UnverifiedInputApplication(
                    "notepad",
                    @"C:\Windows\notepad.exe",
                    UnverifiedInputDecision.Allowed)
            ]);
            var addProfileEnabled = Descendants(applications)
                .OfType<Button>()
                .Single(button =>
                    button.Text == "Добавить профиль")
                .Enabled;
            var profileGrid = Descendants(applications)
                .OfType<DataGridView>()
                .Single();
            var deleteProfile = Descendants(applications)
                .OfType<Button>()
                .Single(button =>
                    button.Text == "Удалить настройки");
            profileGrid.Rows[0].Selected = true;
            profileGrid.CurrentCell = profileGrid.Rows[0].Cells[0];
            deleteProfile.PerformClick();
            var profileDeleteDisabled = !deleteProfile.Enabled;
            var addProfileEnabledAfterDelete =
                Descendants(applications)
                    .OfType<Button>()
                    .Single(button =>
                        button.Text == "Добавить профиль")
                    .Enabled;
            var applicationRowsAfterDelete = profileGrid.Rows.Count;
            var accessDecisionsAfterDelete =
                applications.UnverifiedInputApplications.Count;

            using var exceptions =
                new ExceptionsSettingsControl();
            var input = Descendants(exceptions)
                .OfType<TextBox>()
                .Single();
            var add = Descendants(exceptions)
                .OfType<Button>()
                .Single(button => button.Text == "Добавить");
            var grid = Descendants(exceptions)
                .OfType<DataGridView>()
                .Single();

            input.Text = " Test ";
            add.PerformClick();
            input.Text = "test";
            add.PerformClick();
            var duplicateMessage = Descendants(exceptions)
                .OfType<Label>()
                .First(label =>
                    label.Text.Contains(
                        "списке исключений",
                        StringComparison.Ordinal))
                .Text;
            var deleteWord = Descendants(exceptions)
                .OfType<Button>()
                .Single(button => button.Text == "Удалить");
            var wordCountBeforeDelete = grid.Rows.Count;
            var wordBeforeDelete = Convert.ToString(
                grid.Rows[0].Cells[0].Value);
            deleteWord.PerformClick();

            return (
                addProfileEnabled,
                profileDeleteDisabled,
                addProfileEnabledAfterDelete,
                applicationRowsAfterDelete,
                accessDecisionsAfterDelete,
                WordCount: wordCountBeforeDelete,
                Word: wordBeforeDelete,
                duplicateMessage,
                WordDeleteDisabled: !deleteWord.Enabled,
                WordCountAfterDelete: grid.Rows.Count);
        });

        False(
            state.addProfileEnabled,
            "duplicate application profile cannot be added");
        True(
            state.profileDeleteDisabled,
            "profile delete disables after deletion");
        True(
            state.addProfileEnabledAfterDelete,
            "profile can be added again after deletion");
        EqualInt(0, state.applicationRowsAfterDelete);
        EqualInt(0, state.accessDecisionsAfterDelete);
        EqualInt(1, state.WordCount);
        Equal("Test", state.Word ?? string.Empty);
        Equal(
            "Это слово уже находится в списке исключений.",
            state.duplicateMessage);
        True(
            state.WordDeleteDisabled,
            "word delete disables after deletion");
        EqualInt(0, state.WordCountAfterDelete);
    }),
    ("Applications expose the same three profile modes consistently", () =>
    {
        var state = RunSta(() =>
        {
            using var applications =
                new ApplicationsSettingsControl();
            applications.LoadApplications(
                [
                    new ApplicationProfile(
                        "gameclient",
                        ApplicationCorrectionMode.ManualOnly)
                ],
                []);

            var grid = Descendants(applications)
                .OfType<DataGridView>()
                .Single();
            var modeColumn =
                (DataGridViewComboBoxColumn)grid.Columns[1];
            var modeOptions =
                modeColumn.DataSource as IEnumerable<object>
                ?? throw new InvalidOperationException(
                    "Profile mode options were not found.");
            var optionTexts = modeOptions
                .Select(option =>
                    Convert.ToString(
                        option.GetType()
                            .GetProperty("Text")
                            ?.GetValue(option)) ?? string.Empty)
                .ToArray();

            var accessColumn =
                (DataGridViewComboBoxColumn)grid.Columns[2];
            var accessOptions =
                (accessColumn.DataSource as IEnumerable<object>
                    ?? throw new InvalidOperationException(
                        "Unknown-field access options were not found."))
                .Select(option =>
                    Convert.ToString(
                        option.GetType()
                            .GetProperty("Text")
                            ?.GetValue(option)) ?? string.Empty)
                .ToArray();

            applications.LoadApplications([], []);
            applications.SetCurrentApplication("gameclient");
            applications.AddCurrentProfile();
            return (
                NewProfile: applications.Profiles.Single(),
                OptionTexts: optionTexts,
                AccessOptions: accessOptions);
        });

        EqualInt(3, state.OptionTexts.Length);
        Equal(
            "Автоматически исправлять|Только ручное исправление|" +
            "Не обрабатывать ввод",
            string.Join('|', state.OptionTexts));
        False(
            state.OptionTexts.Any(text =>
                text.Contains(
                    "совместимость",
                    StringComparison.OrdinalIgnoreCase)),
            "compatibility must not be a separate profile mode");
        EqualValue(
            ApplicationCorrectionMode.Automatic,
            state.NewProfile.Mode);
        Equal(
            "Спрашивать|Блокировать|Разрешить",
            string.Join('|', state.AccessOptions));
    }),
    ("Unknown-field permission creates an automatic application profile", () =>
    {
        var state = RunSta(() =>
        {
            using var applications =
                new ApplicationsSettingsControl();
            applications.LoadApplications(
                [],
                [
                    new UnverifiedInputApplication(
                        "overwatch",
                        @"D:\Games\Overwatch\Overwatch.exe",
                        UnverifiedInputDecision.Allowed)
                ]);

            var grid = Descendants(applications)
                .OfType<DataGridView>()
                .Single();
            var modeCell =
                (DataGridViewComboBoxCell)grid.Rows[0].Cells[1];
            var initialModeText = modeCell.FormattedValue?.ToString();
            return (
                ProfileCount: applications.Profiles.Count,
                Profile: applications.Profiles.Single(),
                Permission:
                    applications.UnverifiedInputApplications.Single(),
                ModeText: initialModeText,
                ModeCellIsEditable:
                    grid.Rows[0].Cells[1] is DataGridViewComboBoxCell,
                AccessText: grid.Rows[0].Cells[2].FormattedValue?.ToString());
        });

        EqualInt(1, state.ProfileCount);
        EqualValue(
            ApplicationCorrectionMode.Automatic,
            state.Profile.Mode);
        Equal("Автоматически исправлять", state.ModeText ?? string.Empty);
        True(
            state.ModeCellIsEditable,
            "access decision uses the same editable mode selector");
        Equal("Разрешить", state.AccessText ?? string.Empty);
        EqualValue(
            UnverifiedInputDecision.Allowed,
            state.Permission.Decision);
    }),
    ("Unknown-field access notifications throttle only automatic input", () =>
    {
        var delay =
            GlobalInputController.AutomaticAccessNotificationDelayMilliseconds;

        True(
            GlobalInputController.ShouldNotifyUnverifiedInput(
                isExplicitCommand: false,
                now: 1_000,
                lastAutomaticHint: null),
            "first automatic notification is raised");
        False(
            GlobalInputController.ShouldNotifyUnverifiedInput(
                isExplicitCommand: false,
                now: 1_000 + delay - 1,
                lastAutomaticHint: 1_000),
            "automatic notification observes its delay");
        True(
            GlobalInputController.ShouldNotifyUnverifiedInput(
                isExplicitCommand: false,
                now: 1_000 + delay,
                lastAutomaticHint: 1_000),
            "automatic notification resumes after its delay");
        True(
            GlobalInputController.ShouldNotifyUnverifiedInput(
                isExplicitCommand: true,
                now: 1_001,
                lastAutomaticHint: 1_000),
            "explicit correction always raises the notification event");
    }),
    ("Pending access requests persist and respect reminder policy", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            using var log = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var now = new DateTimeOffset(
                2026,
                8,
                10,
                12,
                0,
                0,
                TimeSpan.Zero);
            var application = new ForegroundApplicationIdentity(
                42,
                "Overwatch",
                @"D:\Games\Overwatch\Overwatch.exe");
            var store = new PendingAccessRequestStore(log, directory);
            var request = store.Register(application, now);

            True(
                PendingAccessRequestStore.ShouldNotify(
                    request,
                    isExplicitCommand: false,
                    now),
                "first unresolved request is notified");
            store.MarkNotified(request, now);
            request = store.Current.Single();
            False(
                PendingAccessRequestStore.ShouldNotify(
                    request,
                    isExplicitCommand: false,
                    now + TimeSpan.FromHours(23)),
                "automatic reminder waits for a day");
            True(
                PendingAccessRequestStore.ShouldNotify(
                    request,
                    isExplicitCommand: true,
                    now + TimeSpan.FromMinutes(1)),
                "explicit Break bypasses reminder delay");
            store.Snooze(application, now);
            request = store.Current.Single();
            False(
                PendingAccessRequestStore.ShouldNotify(
                    request,
                    isExplicitCommand: false,
                    now + TimeSpan.FromHours(23)),
                "not-now snoozes automatic reminders");

            var reloaded = new PendingAccessRequestStore(log, directory);
            EqualInt(1, reloaded.Current.Count);
            reloaded.RemoveResolved(new LanguageSwitcherSettingsSnapshot(
                unverifiedInputApplications:
                [
                    new UnverifiedInputApplication(
                        "Overwatch",
                        application.ExecutablePath,
                        UnverifiedInputDecision.Allowed)
                ]));
            EqualInt(0, reloaded.Current.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Malformed pending access data is preserved before reset", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var pendingPath = Path.Combine(
                directory,
                "pending-access.json");
            File.WriteAllText(
                pendingPath,
                "{ invalid pending access",
                System.Text.Encoding.UTF8);
            using var log = new DiagnosticLog(
                Path.Combine(directory, "logs"));

            var store = new PendingAccessRequestStore(log, directory);

            EqualInt(0, store.Current.Count);
            True(
                Directory.GetFiles(
                    directory,
                    "pending-access.invalid-*.json").Length == 1,
                "invalid pending access data was not preserved");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Access notification waits until the application loses focus", () =>
    {
        var queue = new DeferredAccessNotificationQueue();
        var overwatch = new ForegroundApplicationIdentity(
            42,
            "Overwatch",
            @"D:\Games\Overwatch\Overwatch.exe");
        var context = new UnverifiedInputContext(
            overwatch,
            "TestAutomaticInput");

        True(queue.Schedule(context), "first automatic request is queued");
        True(queue.HasPending, "request remains pending while the game is active");
        True(
            queue.TakeAfterFocusLoss(new ForegroundApplicationIdentity(
                84,
                "Overwatch",
                @"D:\Games\Overwatch\Overwatch.exe")) is null,
            "same executable remains the active application");

        var shown = queue.TakeAfterFocusLoss(
            new ForegroundApplicationIdentity(
                7,
                "explorer",
                @"C:\Windows\explorer.exe"));
        Equal("TestAutomaticInput", shown?.Evidence ?? string.Empty);
        False(queue.HasPending, "request is removed after focus loss");
        False(
            queue.Schedule(context),
            "automatic request is not repeated in the same session");

        True(
            queue.Schedule(context with { IsExplicitCommand = true }),
            "explicit Break can schedule another notification");
        queue.Remove(overwatch);
        False(queue.HasPending, "resolved request removes the queued notification");
    }),
    ("Applications picker keeps detected access requests", () =>
    {
        var state = RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            var overwatch = new ForegroundApplicationIdentity(
                42,
                "Overwatch",
                @"D:\Games\Overwatch\Overwatch.exe");
            applications.AddDetectedApplication(
                overwatch,
                requiresDecision: true,
                select: true);
            var picker = Descendants(applications)
                .OfType<ComboBox>()
                .Single(combo => combo.AccessibleName != "Фильтр доступа");
            var pendingText = picker.SelectedItem?.ToString();
            var pendingStatus = Descendants(applications)
                .OfType<Label>()
                .Any(label => label.Text.Contains(
                    "Требуется решение",
                    StringComparison.Ordinal));
            var pendingNotice = Descendants(applications)
                .OfType<Label>()
                .Any(label => label.Text ==
                    "Требуется решение для 1 приложения.");
            var resolveAction = Descendants(applications)
                .OfType<Button>()
                .Any(button => button.Text == "Решить…");
            var pendingCount = applications.PendingApplicationCount;
            var oldCaptionPresent = Descendants(applications)
                .OfType<Label>()
                .Any(label => label.Text ==
                    "Последнее активное приложение");

            applications.MarkApplicationResolved(overwatch);
            return (
                pendingText,
                pendingStatus,
                pendingNotice,
                resolveAction,
                pendingCount,
                oldCaptionPresent,
                ResolvedText: picker.SelectedItem?.ToString(),
                ResolvedCount: applications.PendingApplicationCount,
                applications.CurrentApplication,
                applications.CurrentExecutablePath);
        });

        True(
            state.pendingText?.Contains(
                "требуется решение",
                StringComparison.OrdinalIgnoreCase) == true,
            "pending application is identified in the picker");
        True(state.pendingStatus, "pending application shows its reason");
        True(state.pendingNotice, "pending application shows a clear notice");
        True(state.resolveAction, "pending notice exposes a direct action");
        EqualInt(1, state.pendingCount);
        False(state.oldCaptionPresent, "last-active card is removed");
        False(
            state.ResolvedText?.Contains(
                "требуется решение",
                StringComparison.OrdinalIgnoreCase) == true,
            "resolved application leaves the pending state");
        EqualInt(0, state.ResolvedCount);
        Equal("Overwatch", state.CurrentApplication ?? string.Empty);
        Equal(
            @"D:\Games\Overwatch\Overwatch.exe",
            state.CurrentExecutablePath ?? string.Empty);
    }),
    ("Settings application profile reload keeps the precise pending executable", () =>
    {
        var state = RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            var pending = new ForegroundApplicationIdentity(42, "Editor", @"C:\Beta\Editor.exe");
            var other = new ForegroundApplicationIdentity(43, "Editor", @"C:\Stable\Editor.exe");
            applications.AddDetectedApplication(pending, requiresDecision: true, select: true);
            applications.AddDetectedApplication(other, requiresDecision: false);
            applications.LoadApplications([new ApplicationProfile("Editor", ApplicationCorrectionMode.Automatic)], []);
            ForegroundApplicationIdentity? requested = null;
            applications.AccessRequested += application => requested = application;
            Descendants(applications).OfType<Button>().Single(button => button.Text == "Решить…").PerformClick();
            var picker = Descendants(applications).OfType<ComboBox>()
                .Single(combo => combo.AccessibleName != "Фильтр доступа");
            var pendingPath = applications.CurrentExecutablePath;
            var count = picker.Items.Count;
            picker.SelectedIndex = picker.SelectedIndex == 0 ? 1 : 0;
            return (pendingPath, requested, count, OtherPath: applications.CurrentExecutablePath);
        });
        Equal(@"C:\Beta\Editor.exe", state.pendingPath ?? string.Empty);
        Equal(@"C:\Beta\Editor.exe", state.requested?.ExecutablePath ?? string.Empty);
        EqualInt(2, state.count);
        Equal(@"C:\Stable\Editor.exe", state.OtherPath ?? string.Empty);
    }),
    ("Settings application profile keeps an explicit block without an executable path", () =>
    {
        var access = RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            applications.LoadApplications(
                [new ApplicationProfile("Editor", ApplicationCorrectionMode.Automatic)],
                [new UnverifiedInputApplication("Editor", @"C:\Beta\Editor.exe", UnverifiedInputDecision.Blocked)]);
            applications.SetUnverifiedInputDecision("Editor", null, UnverifiedInputDecision.Blocked);
            return applications.UnverifiedInputApplications.Single();
        });
        EqualValue(UnverifiedInputDecision.Blocked, access.Decision);
        True(access.ExecutablePath is null, "saving profiles would restore the previous executable scope");
    }),
    ("Settings application profile can replace a name-wide block with an explicitly chosen path", () =>
    {
        var state = RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            applications.LoadApplications(
                [new ApplicationProfile("Editor", ApplicationCorrectionMode.Automatic)],
                [new UnverifiedInputApplication("Editor", null, UnverifiedInputDecision.Blocked)]);
            applications.AddDetectedApplication(new ForegroundApplicationIdentity(42, "Editor", @"C:\Beta\Editor.exe"),
                requiresDecision: false, select: true);
            var allowWasEnabled = false;
            applications.ConfirmAccess = dialog =>
            {
                var allow = Descendants(dialog).OfType<Button>().Single(button => button.Text == "Разрешить");
                allowWasEnabled = allow.Enabled;
                if (allowWasEnabled)
                {
                    typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(allow, [EventArgs.Empty]);
                }
            };
            var cell = Descendants(applications).OfType<DataGridView>().Single().Rows[0].Cells[2];
            cell.Value = Enum.Parse(cell.Value!.GetType(), "Allow");
            return (allowWasEnabled, Access: applications.UnverifiedInputApplications.SingleOrDefault());
        });
        True(state.allowWasEnabled, "the dialog should use the explicitly selected executable");
        True(state.Access is { Decision: UnverifiedInputDecision.Allowed }, "the confirmed permission must be saved");
        Equal(@"C:\Beta\Editor.exe", state.Access?.ExecutablePath ?? string.Empty);
    }),
    ("Resolve action targets a pending application explicitly", () =>
    {
        var state = RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            var current = new ForegroundApplicationIdentity(
                1,
                "CurrentApp",
                @"C:\Apps\CurrentApp.exe");
            var zetaPending = new ForegroundApplicationIdentity(
                2,
                "ZetaPending",
                @"C:\Apps\ZetaPending.exe");
            var alphaPending = new ForegroundApplicationIdentity(
                3,
                "AlphaPending",
                @"C:\Apps\AlphaPending.exe");

            applications.AddDetectedApplication(
                current,
                requiresDecision: false,
                select: true);
            applications.AddDetectedApplication(
                zetaPending,
                requiresDecision: true);
            applications.AddDetectedApplication(
                alphaPending,
                requiresDecision: true);

            ForegroundApplicationIdentity? requested = null;
            var redirected = false;
            applications.ApplicationSelectionChanged += () =>
            {
                if (!redirected &&
                    applications.CurrentApplication == "AlphaPending")
                {
                    redirected = true;
                    applications.SetCurrentApplication(current);
                }
            };
            applications.AccessRequested += application =>
                requested = application;

            var resolve = Descendants(applications)
                .OfType<Button>()
                .Single(button => button.Text == "Решить…");
            True(Descendants(applications).OfType<Label>().Any(label =>
                    label.Text.Contains("AlphaPending.exe", StringComparison.OrdinalIgnoreCase)),
                "the pending notice names the application the button will open");
            resolve.PerformClick();

            return (
                Current: applications.CurrentApplication,
                Requested: requested);
        });

        Equal("CurrentApp", state.Current ?? string.Empty);
        Equal(
            "AlphaPending",
            state.Requested?.ProcessName ?? string.Empty);
        Equal(
            @"C:\Apps\AlphaPending.exe",
            state.Requested?.ExecutablePath ?? string.Empty);
    }),
    ("Unknown-field prompt is concise and defaults to no decision", () =>
    {
        var state = RunSta(() =>
        {
            using var dialog = new UnverifiedInputDialog(
                "Overwatch.exe",
                @"D:\Games\Overwatch\Overwatch.exe");
            var buttons = Descendants(dialog)
                .OfType<Button>()
                .ToArray();
            var message = Descendants(dialog)
                .OfType<Label>()
                .Single();
            dialog.CreateControl();
            PerformLayoutRecursively(dialog);
            var controlsInside =
                buttons.Cast<Control>()
                    .Append(message)
                    .All(control =>
                        dialog.ClientRectangle.Contains(
                            GetBoundsRelativeTo(control, dialog)));
            dialog.Scale(new SizeF(2F, 2F));
            PerformLayoutRecursively(dialog);
            var scaledControlsInside =
                buttons.Cast<Control>()
                    .Append(message)
                    .All(control =>
                        dialog.ClientRectangle.Contains(
                            GetBoundsRelativeTo(control, dialog)));
            return (
                ButtonTexts: buttons.Select(button => button.Text).ToArray(),
                AcceptText: ((Button)dialog.AcceptButton!).Text,
                CancelText: ((Button)dialog.CancelButton!).Text,
                Message: message.Text,
                MessageWraps: !message.AutoSize,
                controlsInside,
                scaledControlsInside,
                dialog.Choice);
        });

        Equal(
            "Разрешить|Блокировать|Не сейчас",
            string.Join('|', state.ButtonTexts));
        Equal("Не сейчас", state.AcceptText);
        Equal("Не сейчас", state.CancelText);
        True(
            state.Message.Contains(
                "неопределённых полях",
                StringComparison.Ordinal),
            "dialog explains whole-process scope");
        True(
            state.Message.Contains(
                @"D:\Games\Overwatch\Overwatch.exe",
                StringComparison.Ordinal),
            "dialog identifies the exact executable path");
        True(state.MessageWraps, "dialog message wraps inside its width");
        True(
            state.controlsInside,
            "dialog message and buttons stay inside the client area");
        True(
            state.scaledControlsInside,
            "scaled dialog controls stay inside the client area");
        EqualValue(UnverifiedInputChoice.Later, state.Choice);
    }),
    ("Settings window restores saved dropdown values", () =>
    {
        var restored = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                store.Save(new LanguageSwitcherSettings
                {
                    DefaultMode =
                        ApplicationCorrectionMode.ManualOnly,
                    ManualCorrectionHotkey = new HotkeyGesture(
                        0x77,
                        KeyboardModifiers.None),
                    SelectionCorrectionHotkey = new HotkeyGesture(
                        0x78,
                        KeyboardModifiers.Shift)
                });

                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                var general = Descendants(form).OfType<GeneralSettingsControl>().Single();
                var hotkeys = Descendants(form).OfType<HotkeysSettingsControl>().Single();
                return (general.DefaultMode, ManualCorrectionHotkey: hotkeys.ManualHotkey!,
                    SelectionCorrectionHotkey: hotkeys.SelectionHotkey!);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualValue(
            ApplicationCorrectionMode.ManualOnly,
            restored.DefaultMode);
        True(
            restored.ManualCorrectionHotkey.Matches(
                0x77,
                KeyboardModifiers.None),
            "restored F8 manual hotkey");
        True(
            restored.SelectionCorrectionHotkey.Matches(
                0x78,
                KeyboardModifiers.Shift),
            "restored Shift+F9 selection hotkey");
    }),
    ("Settings application summary shows saved mode and exact-path access", () =>
    {
        RunSta(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(),
                "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
            try
            {
                using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(log, directory);
                var app = new ForegroundApplicationIdentity(
                    1, "Sample", @"C:\Apps\Sample.exe");
                var allowedApp = new ForegroundApplicationIdentity(
                    2, "Trusted", @"C:\Apps\Trusted.exe");
                store.Save(new LanguageSwitcherSettings
                {
                    DefaultMode = ApplicationCorrectionMode.ManualOnly,
                    ApplicationProfiles =
                    [
                        new ApplicationProfile("Trusted", ApplicationCorrectionMode.Automatic)
                    ],
                    UnverifiedInputApplications =
                    [
                        new UnverifiedInputApplication(
                            "Trusted", allowedApp.ExecutablePath, UnverifiedInputDecision.Allowed)
                    ]
                });
                using var tracker = new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(log, store, tracker);
                using var form = new MainForm(log, controller, store,
                    new AutoStartService(), tracker);
                var applications = Descendants(form)
                    .OfType<ApplicationsSettingsControl>().Single();
                var saves = 0;
                store.SettingsChanged += _ => saves++;
                bool Has(string text) => Descendants(applications)
                    .OfType<Label>().Any(label => label.Text.Contains(
                        text, StringComparison.OrdinalIgnoreCase));

                applications.AddDetectedApplication(app, false, select: true);
                True(Has("общий") && Has("Только ручное исправление"),
                    "unprofiled application shows the saved general mode");
                applications.AddDetectedApplication(allowedApp, false, select: true);
                True(Has("профиль") && Has("Автоматически исправлять"),
                    "saved profile is shown independently of access");
                True(Has("разрешено"), "exact executable path has access");

                applications.AddDetectedApplication(
                    allowedApp with { ExecutablePath = @"C:\Other\Trusted.exe" },
                    requiresDecision: true, select: true);
                False(Has("разрешено"), "same name at another path does not inherit access");
                True(Has("тип поля не определён"), "unresolved access shows the reason");
                Equal(@"C:\Apps\Trusted.exe",
                    store.Current.UnverifiedInputApplications.Single().ExecutablePath!);

                applications.AddDetectedApplication(app, false, select: true);
                applications.AddCurrentProfile();
                True(Has("профиль") && Has("Автоматически исправлять"),
                    "the profile is active as soon as it is added");
                EqualInt(1, saves);
                EqualValue(ApplicationCorrectionMode.Automatic,
                    new UserSettingsStore(log, directory).Current.ApplicationProfiles.Single(profile =>
                        profile.ProcessName == app.ProcessName).Mode);
                return true;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });
    }),
    ("Settings actions stay inside the minimum window size", () =>
    {
        var layout = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);

                form.Size = form.MinimumSize;
                form.CreateControl();
                PerformLayoutRecursively(form);

                var actionBounds = Descendants(form)
                    .OfType<Button>()
                    .Where(button => button.Text == "Импорт и экспорт ▾")
                    .Select(button => new
                    {
                        button.Text,
                        Bounds = GetBoundsRelativeTo(button, form)
                    })
                    .ToArray();

                return (form.ClientRectangle, actionBounds);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        EqualInt(1, layout.actionBounds.Length);
        foreach (var action in layout.actionBounds)
        {
            True(
                layout.ClientRectangle.Contains(action.Bounds),
                $"{action.Text} inside {layout.ClientRectangle}, " +
                $"actual {action.Bounds}");
        }
    }),
    ("Settings navigation keeps scaled metrics after title and font changes", () =>
    {
        RunSta(() =>
        {
            SettingsNavigationLayoutTests.TitleAndFontChangesAfterScaling();
            return true;
        });
    }),
    ("Settings pages show the current section title", () =>
    {
        RunSta(() =>
        {
            using var navigation = new SettingsNavigationControl();
            var general = new Panel();
            var applications = new Panel();
            navigation.AddCategory("Основные",
                new SettingsNavigationPage("Общие", general),
                new SettingsNavigationPage("Приложения", applications));
            navigation.SelectPage(general);
            True(Descendants(navigation).OfType<Label>()
                .Any(label => label.Visible && label.Text == "Общие"),
                "the visible page has its own heading");
            navigation.SelectPage(applications);
            True(Descendants(navigation).OfType<Label>()
                .Any(label => label.Visible && label.Text == "Приложения"),
                "the heading follows navigation");
            False(Descendants(navigation).OfType<Label>()
                .Any(label => label.Visible && label.Text == "Общие"),
                "only the current heading is visible");
            return true;
        });
    }),
    ("Settings general cards adapt to the available width", () =>
    {
        RunSta(() =>
        {
            using var general = new GeneralSettingsControl { Size = new Size(950, 780) };
            general.CreateControl();
            PerformLayoutRecursively(general);
            Application.DoEvents();
            SettingsCard Find(string title) => Descendants(general).OfType<SettingsCard>()
                .Single(card => Descendants(card).OfType<Label>()
                    .Any(label => label.Text == title));
            var mode = Find("Режим работы");
            var notifications = Find("Уведомления");
            True(GetBoundsRelativeTo(notifications, general).Left >
                GetBoundsRelativeTo(mode, general).Left,
                "a wide General page shows two columns");
            var reparentCount = 0;
            notifications.ParentChanged += (_, _) => reparentCount++;
            general.Width = 450;
            general.Width = 950;
            Application.DoEvents();
            EqualInt(0, reparentCount);
            general.Width = 450;
            Application.DoEvents();
            PerformLayoutRecursively(general);
            var modeBounds = GetBoundsRelativeTo(mode, general);
            var notificationsBounds = GetBoundsRelativeTo(notifications, general);
            EqualInt(modeBounds.Left, notificationsBounds.Left);
            True(notificationsBounds.Top > modeBounds.Top,
                "a narrow General page stacks the same controls");
            return true;
        });
    }),
    ("Settings application filters never drop hidden profiles", () =>
    {
        RunSta(() =>
        {
            using var applications = new ApplicationsSettingsControl();
            applications.LoadApplications(
            [
                new ApplicationProfile("FirstApp", ApplicationCorrectionMode.Automatic),
                new ApplicationProfile("SecondApp", ApplicationCorrectionMode.ManualOnly)
            ],
            [
                new UnverifiedInputApplication(
                    "SecondApp", @"C:\Apps\SecondApp.exe", UnverifiedInputDecision.Blocked)
            ]);
            var search = Descendants(applications).OfType<TextBox>()
                .SingleOrDefault(field => field.AccessibleName == "Поиск по профилям приложений");
            var filter = Descendants(applications).OfType<ComboBox>()
                .SingleOrDefault(field => field.AccessibleName == "Фильтр доступа");
            True(search is not null && filter is not null, "search and filter are available");
            using var host = new Form { ClientSize = new Size(1050, 720) };
            applications.Dock = DockStyle.Fill;
            host.Controls.Add(applications);
            host.Show();
            Application.DoEvents();
            Equal("Поиск по профилям…", search!.PlaceholderText);
            search.Focus();
            Application.DoEvents();
            True(IsSearchHintRendered(search), "empty focused application search shows its hint");
            var grid = Descendants(applications).OfType<DataGridView>().Single();
            var changed = 0;
            applications.Changed += () => changed++;
            search!.Text = "firstAPP";
            EqualInt(1, grid.Rows.GetRowCount(DataGridViewElementStates.Visible));
            True(grid.Rows.Cast<DataGridViewRow>().Single(row => row.Visible)
                .Cells[0].Value?.ToString()?.Contains("firstapp", StringComparison.OrdinalIgnoreCase) == true,
                "search matches the executable name");
            filter!.SelectedIndex = 3;
            EqualInt(0, grid.Rows.GetRowCount(DataGridViewElementStates.Visible));
            search.Clear();
            EqualInt(1, grid.Rows.GetRowCount(DataGridViewElementStates.Visible));
            True(IsSearchHintRendered(search), "clearing application search restores the hint without query text");
            EqualInt(2, applications.Profiles.Count);
            EqualInt(1, applications.UnverifiedInputApplications.Count);
            EqualInt(0, changed);
            filter.SelectedIndex = 0;
            EqualInt(2, grid.Rows.GetRowCount(DataGridViewElementStates.Visible));
            return true;
        });
    }),
    ("Settings application actions fit after scaling and resizing", () =>
    {
        RunSta(() =>
        {
            ApplicationsSettingsLayoutTests.ActionsFitAfterScalingAndResizing(
                Environment.GetEnvironmentVariable("LS_UI_CAPTURE_DIRECTORY"));
            return true;
        });
    }),
    ("Settings layout remains usable at simulated 200 percent scale", () =>
    {
        var scaled = RunSta(() =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));

            try
            {
                using var diagnosticLog = new DiagnosticLog(
                    Path.Combine(directory, "logs"));
                var store = new UserSettingsStore(
                    diagnosticLog,
                    directory);
                using var tracker =
                    new ForegroundApplicationTracker();
                using var controller = new GlobalInputController(
                    diagnosticLog,
                    store,
                    tracker);
                using var form = new MainForm(
                    diagnosticLog,
                    controller,
                    store,
                    new AutoStartService(),
                    tracker);
                var now = DateTimeOffset.UtcNow;
                form.RegisterPendingAccessRequests(
                [
                    new PendingAccessRequest(
                        "Overwatch",
                        @"D:\Games\Overwatch\Overwatch.exe",
                        now,
                        now)
                ]);

                form.ShowInTaskbar = false;
                form.Opacity = 0D;
                form.Show();
                Application.DoEvents();
                var navigation = Descendants(form)
                    .OfType<SettingsNavigationControl>()
                    .Single();
                var initialPage = navigation.SelectedPageButton ??
                    throw new InvalidOperationException(
                        "Initial navigation page is not selected.");
                form.ActiveControl = null;
                Application.DoEvents();
                var initialPageVisiblyHighlighted =
                    IsNavigationButtonVisiblyHighlighted(
                        navigation);
                var everyNormalPageVisiblyHighlighted = true;
                foreach (var pageButton in navigation.PageButtons)
                {
                    pageButton.PerformClick();
                    form.ActiveControl = null;
                    Application.DoEvents();
                    everyNormalPageVisiblyHighlighted &=
                        ReferenceEquals(
                            navigation.SelectedPageButton,
                            pageButton) &&
                        IsNavigationButtonVisiblyHighlighted(
                            navigation);
                }

                initialPage.PerformClick();
                form.ActiveControl = null;
                Application.DoEvents();
                var normalPageTitleFailures =
                    navigation.PageButtons
                        .Where(button =>
                            !IsNavigationButtonTitleRendered(
                                button))
                        .Select(button => button.Text)
                        .ToArray();
                form.Scale(new SizeF(2F, 2F));
                form.Size = form.MinimumSize;
                PerformLayoutRecursively(form);
                var checkedControls =
                    new List<(string Description, Rectangle Bounds)>();
                var minimumHotkeyWidth = int.MaxValue;
                var everyScaledPageHighlighted = true;
                var everyScaledPageVisiblyHighlighted = true;
                foreach (var pageButton in navigation.PageButtons)
                {
                    pageButton.PerformClick();
                    form.ActiveControl = null;
                    PerformLayoutRecursively(form);
                    Application.DoEvents();
                    everyScaledPageHighlighted &=
                        pageButton.BackColor ==
                            SystemColors.Highlight &&
                        pageButton.ForeColor ==
                            SystemColors.HighlightText;
                    everyScaledPageVisiblyHighlighted &=
                        ReferenceEquals(
                            navigation.SelectedPageButton,
                            pageButton) &&
                        IsNavigationButtonVisiblyHighlighted(
                            navigation);
                    CaptureCurrentPage();
                }

                var scaledPageTitleFailures =
                    navigation.PageButtons
                        .Where(button =>
                            !IsNavigationButtonTitleRendered(
                                button))
                        .Select(button => button.Text)
                        .ToArray();

                void CaptureCurrentPage()
                {
                    var currentPage = navigation.CurrentPageContent ??
                        throw new InvalidOperationException(
                            "Navigation page is not selected.");
                    PerformLayoutRecursively(currentPage);
                    foreach (var control in Descendants(currentPage)
                                 .Where(control =>
                                     control is Button or
                                         TextBox or
                                         DataGridView ||
                                     control is Label && control.Visible &&
                                     (control.Text.StartsWith("Сохранённый режим", StringComparison.Ordinal) ||
                                      control.Text.StartsWith("Исправление заблокировано. Запрос", StringComparison.Ordinal))))
                    {
                        checkedControls.Add((
                            $"{control.GetType().Name}: {control.Text} " +
                            $"AccessibleName={control.AccessibleName} " +
                            $"Parents={control.Parent?.GetType().Name}/" +
                            $"{control.Parent?.Parent?.GetType().Name}/" +
                            $"{control.Parent?.Parent?.Parent?.GetType().Name} " +
                            $"ParentBounds={GetBoundsRelativeTo(control.Parent!, form)} " +
                            $"OwnerBounds={GetBoundsRelativeTo(control.Parent!.Parent!, form)}",
                            GetBoundsRelativeTo(control, form)));

                        if (control is HotkeyCaptureTextBox hotkey)
                        {
                            minimumHotkeyWidth = Math.Min(
                                minimumHotkeyWidth,
                                hotkey.Width);
                        }
                    }
                }

                var insideHorizontally = checkedControls.All(control =>
                    control.Bounds.Left >=
                    form.ClientRectangle.Left &&
                    control.Bounds.Right <=
                    form.ClientRectangle.Right);
                var firstOverflow = checkedControls.FirstOrDefault(
                    control =>
                        control.Bounds.Left <
                        form.ClientRectangle.Left ||
                        control.Bounds.Right >
                        form.ClientRectangle.Right);
                var navigationButtons = navigation.CategoryButtons
                    .Concat(navigation.PageButtons)
                    .ToArray();
                var navigationOverflow = new List<string>();
                var navigationContentFits =
                    navigationButtons.All(button =>
                    {
                        var bounds = GetBoundsRelativeTo(
                            button,
                            navigation);
                        var availableTextWidth =
                            button.ClientSize.Width -
                            button.Padding.Horizontal;
                        var requiredTextWidth =
                            TextRenderer.MeasureText(
                                button.Text,
                                button.Font,
                                Size.Empty,
                                TextFormatFlags.NoPadding |
                                TextFormatFlags.NoPrefix |
                                TextFormatFlags.SingleLine).Width;
                        var fits = bounds.Left >= 0 &&
                            bounds.Right <=
                                navigation.ClientSize.Width &&
                            bounds.Top >= 0 &&
                            bounds.Bottom <=
                                navigation.ClientSize.Height &&
                            requiredTextWidth <=
                                availableTextWidth;
                        if (!fits)
                            navigationOverflow.Add(
                                $"{button.Text}: bounds={bounds}, host={navigation.ClientSize}, " +
                                $"text={requiredTextWidth}, available={availableTextWidth}, " +
                                $"padding={button.Padding}, font={button.Font}, dpi={button.DeviceDpi}");
                        return fits;
                    });

                return (
                    insideHorizontally,
                    navigationContentFits,
                    NavigationOverflow: string.Join("; ", navigationOverflow),
                    initialPageVisiblyHighlighted,
                    everyNormalPageVisiblyHighlighted,
                    NormalPageTitleFailures:
                        string.Join(", ", normalPageTitleFailures),
                    everyScaledPageHighlighted,
                    everyScaledPageVisiblyHighlighted,
                    ScaledPageTitleFailures:
                        string.Join(", ", scaledPageTitleFailures),
                    minimumHotkeyWidth,
                    CheckedCount: checkedControls.Count,
                    Overflow: insideHorizontally
                        ? string.Empty
                        : $"{firstOverflow.Description} " +
                          $"{firstOverflow.Bounds} outside " +
                          $"{form.ClientRectangle}; navigation=" +
                          $"{GetBoundsRelativeTo(navigation, form)}; " +
                          $"page={GetBoundsRelativeTo(navigation.CurrentPageContent!, form)}");
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });

        True(
            scaled.insideHorizontally,
            "scaled controls stay within the window width: " +
            scaled.Overflow);
        True(
            scaled.navigationContentFits,
            "navigation text fits without scrollbars at 200 percent scale: " +
            scaled.NavigationOverflow);
        True(
            scaled.initialPageVisiblyHighlighted,
            "initial navigation page is visibly highlighted at 100 percent scale");
        True(
            scaled.everyNormalPageVisiblyHighlighted,
            "every navigation title is fully rendered at 100 percent scale");
        True(
            string.IsNullOrEmpty(
                scaled.NormalPageTitleFailures),
            "selected and unselected navigation titles stay on one line at 100 percent scale: " +
            scaled.NormalPageTitleFailures);
        True(
            scaled.everyScaledPageHighlighted,
            "every navigation page stays highlighted at 200 percent scale");
        True(
            scaled.everyScaledPageVisiblyHighlighted,
            "every navigation page is visibly highlighted without focus");
        True(
            string.IsNullOrEmpty(
                scaled.ScaledPageTitleFailures),
            "selected and unselected navigation titles stay on one line at 200 percent scale: " +
            scaled.ScaledPageTitleFailures);
        GreaterOrEqualInt(scaled.minimumHotkeyWidth, 175);
        GreaterOrEqualInt(scaled.CheckedCount, 19);
    }),
    ("Second instance forwards manual requests but not a background startup", () =>
    {
        var instanceName =
            $"LanguageSwitcher.Tests.{Guid.NewGuid():N}";
        using var activations = new System.Collections.Concurrent.BlockingCollection<LaunchIntent>();
        using var primary = new SingleInstanceCoordinator(instanceName);
        using var secondary = new SingleInstanceCoordinator(instanceName);

        True(primary.IsPrimaryInstance, "first instance is primary");
        False(secondary.IsPrimaryInstance, "second instance is secondary");

        primary.ActivationRequested += activations.Add;
        primary.StartListening();
        secondary.NotifyPrimaryInstance(LanguageSwitcher.Program.GetLaunchIntent(["--autostart"]));
        False(activations.TryTake(out _, 150), "background startup must not publish a window activation");

        secondary.NotifyPrimaryInstance(LanguageSwitcher.Program.GetLaunchIntent(["--show-settings"]));
        True(activations.TryTake(out var explicitIntent, 2000), "primary received an explicit shortcut request");
        EqualValue(LaunchIntent.ShowSettings, explicitIntent);

        secondary.NotifyPrimaryInstance(LanguageSwitcher.Program.GetLaunchIntent([]));
        True(activations.TryTake(out var normalIntent, 2000), "primary received a legacy launch request");
        EqualValue(LaunchIntent.Normal, normalIntent);
    }),
    ("Startup window suppresses early duplicate but allows explicit opening", () =>
    {
        var afterNineSeconds = TimeSpan.FromSeconds(9);
        False(TrayApplicationContext.ShouldShowWindowForActivation(LaunchIntent.Normal, true, afterNineSeconds),
            "duplicate observed during sign-in must stay in the tray");
        True(TrayApplicationContext.ShouldShowWindowForActivation(LaunchIntent.ShowSettings, true, afterNineSeconds),
            "explicit shortcut opens immediately in the same interval");
        True(TrayApplicationContext.ShouldShowWindowForActivation(LaunchIntent.Normal, false, afterNineSeconds),
            "do not block a normal activation after an initially visible start");
        True(TrayApplicationContext.ShouldShowWindowForActivation(LaunchIntent.Normal, true, TimeSpan.FromSeconds(20)),
            "normal repeated launches still open a running app after the startup interval");
        False(TrayApplicationContext.ShouldShowWindowForActivation(LaunchIntent.Background, true, TimeSpan.FromMinutes(1)),
            "a marked background relaunch never opens settings");
    }),
    ("Input keyboard matrix covers Russian and Latin QWERTY keys", () =>
        InputScenarioMatrix.ValidateKeyboardMatrix()),
    ("Input numeric keypad preserves physical alternatives", () =>
        InputScenarioMatrix.ValidateNumericKeypad()),
    ("Input direct replacement selects only loaded keyboard layouts", () =>
    {
        nint polish = 0x0415;
        nint english = 0x0409;
        nint russian = 0x0419;
        var service = new KeyboardLayoutService();
        service.GetLanguage(polish);

        True(service.ResolveLoadedLayout(KeyboardLanguage.Latin, [english, russian]) == english,
            "an unloaded preference must yield to the available Latin layout");
        True(service.ResolveLoadedLayout(KeyboardLanguage.Latin, [english, russian, polish]) == polish,
            "a loaded preference should keep priority");
        True(service.ResolveLoadedLayout(KeyboardLanguage.Russian, [english, russian]) == russian,
            "the Latin preference must not override Russian");
        Throws<InvalidOperationException>(() => service.ResolveLoadedLayout(KeyboardLanguage.Latin, [russian]));
    }),
    ("Input rollover rechecks a confirmed focus promotion without weakening the boundary", () =>
    {
        var fallback = new InputFocusIdentity(1, 2, 3, "uia:runtime:fixture");
        var promoted = fallback with { FocusId = "uia:auto:composer" };
        var other = fallback with { FocusId = "uia:auto:other" };
        var observed = new InputPrivacyResult(InputPrivacyState.Safe, promoted, "fixture");
        var replay = new SpaceRolloverReplayCheck(fallback, _ => ValueTask.FromResult(observed));

        False(replay.VerifyAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
            "a different id without proof must not release held input");
        replay.UpdateAfterConfirmedPromotion(fallback, promoted);
        True(replay.VerifyAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
            "the confirmed promotion must survive a repeat probe with no second proof");
        replay.UpdateAfterConfirmedPromotion(fallback, other);
        observed = observed with { FocusIdentity = other };
        False(replay.VerifyAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
            "a stale promotion must not release held input into another field");
        observed = observed with { State = InputPrivacyState.Password, FocusIdentity = promoted };
        False(replay.VerifyAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
            "password classification must override a matching identity");
    }),
    ("Input rollover does not hold keys in an unverified allowed field", () =>
    {
        var knownField = new InputFocusIdentity(1, 2, 3, "uia:auto:composer");
        var allowedWithoutProof = knownField with { FocusId = "allowed-native:1:2" };
        True(SpaceRolloverReplayCheck.CanHoldInput(knownField), "verified fields still support fast input");
        False(SpaceRolloverReplayCheck.CanHoldInput(allowedWithoutProof),
            "permission by executable path does not prove which virtual field holds the input");
    }),
    ("Input numpad punctuation cannot become layout letters", () =>
        InputScenarioMatrix.ValidateNumpadPunctuationRecognition()),
    ("Input Polish QWERTY and numpad stay in one bounded token", () =>
        InputScenarioMatrix.ValidatePolishAndNumpadBuffer()),
    ("Input layout letters never split a whole token", () =>
        InputScenarioMatrix.ValidateLayoutLetterTokenBoundaries()),
    ("Input fast sequence fencing rejects stale corrections", () =>
        InputScenarioMatrix.ValidateInputFenceMatrix()),
    ("Input replacement sequence always deletes the complete token", () =>
        InputScenarioMatrix.ValidateReplacementSequenceMatrix()),
    ("Clipboard snapshot falls back from unavailable native formats", () =>
        InputScenarioMatrix.ValidateClipboardFormatFallback()),
    ("Input word buffer follows generated state transitions", () =>
        InputScenarioMatrix.ValidateWordBufferStateMachine()),
    ("Input controller keeps whole tokens across focus refresh", () =>
        InputScenarioMatrix.ValidateCompleteTokensAcrossFocusRefresh()),
    ("Input controller rejects word suffixes after focus identity churn", InputScenarioMatrix.ValidateFocusChurnCannotAnalyzeWordSuffix),
    ("Input controller keeps a word when focus identity gains AutomationId", InputScenarioMatrix.ValidateFocusIdentityPromotionKeepsWord),
    ("Input controller resets a word when focus identity promotion is unproven", InputScenarioMatrix.ValidateUnprovenFocusIdentityPromotionResetsWord),
    ("Input controller diagnoses continuity loss without recording field identity", InputScenarioMatrix.ValidateFocusContinuityDiagnostics),
    ("Input controller resumes after focus churn on a reliable boundary", InputScenarioMatrix.ValidateFocusChurnAtBoundaryRecovers),
    ("Input controller excludes user-protected short phrase prefixes", () =>
        InputScenarioMatrix.ValidateShortPhraseUserExclusions()),
    ("Input controller resets a repeated separator or unsafe rollover before Break", () =>
        InputScenarioMatrix.ValidateRepeatedBoundaryReset()),
    ("Input controller reopens automatic analysis after deleting one separator", () =>
        InputScenarioMatrix.ValidateBackspaceReopensAnalysis()),
    ("Input controller preserves a word across lock keys", () =>
        InputScenarioMatrix.ValidateLockKeysKeepWholeToken()),
    ("Input controller edits a token with Backspace", () =>
        InputScenarioMatrix.ValidateBackspaceWithinToken()),
    ("Input controller respects real field and password boundaries", () =>
        InputScenarioMatrix.ValidateRealFieldAndPasswordBoundaries()),
    ("Input controller never corrects a partially observed token", () =>
        InputScenarioMatrix.ValidateInterruptedTokenIsNotPartiallyBuffered()),
    ("Explicit application access keeps input context stable", () =>
        InputScenarioMatrix.ValidateExplicitApplicationCompatibility()),
    ("Own window input bypasses privacy inspection", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                directory);
            using var tracker = new ForegroundApplicationTracker();
            var privacyGuard = new RecordingPrivacyGuard();
            using var controller = new GlobalInputController(
                diagnosticLog,
                store,
                tracker,
                privacyGuard);

            controller.ProcessEventAsync(CreateKeyboardEvent(
                    (nint)10,
                    (nint)20))
                .GetAwaiter()
                .GetResult();
            EqualInt(0, privacyGuard.CallCount);

            controller.ProcessEventAsync(CreateKeyboardEvent(
                    (nint)11,
                    (nint)21,
                    (uint)Environment.ProcessId + 1))
                .GetAwaiter()
                .GetResult();
            EqualInt(1, privacyGuard.CallCount);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("Non-text control keys bypass privacy inspection", () =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "LanguageSwitcher.Tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var diagnosticLog = new DiagnosticLog(
                Path.Combine(directory, "logs"));
            var store = new UserSettingsStore(
                diagnosticLog,
                directory);
            using var tracker = new ForegroundApplicationTracker();
            var privacyGuard = new RecordingPrivacyGuard();
            using var controller = new GlobalInputController(
                diagnosticLog,
                store,
                tracker,
                privacyGuard);
            var keyboardEvent = CreateKeyboardEvent(
                (nint)11,
                (nint)21,
                (uint)Environment.ProcessId + 1);

            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x12,
                    Modifiers = KeyboardModifiers.Alt
                })
                .GetAwaiter()
                .GetResult();
            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x09,
                    Modifiers = KeyboardModifiers.Alt
                })
                .GetAwaiter()
                .GetResult();
            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x0D
                })
                .GetAwaiter()
                .GetResult();
            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x20
                })
                .GetAwaiter()
                .GetResult();
            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x75
                })
                .GetAwaiter()
                .GetResult();
            EqualInt(0, privacyGuard.CallCount);

            controller.ProcessEventAsync(keyboardEvent with
                {
                    VirtualKeyCode = 0x13,
                    HotkeyCommand = HotkeyCommand.ManualCorrection
                })
                .GetAwaiter()
                .GetResult();
            EqualInt(1, privacyGuard.CallCount);

            controller.ProcessEventAsync(keyboardEvent)
                .GetAwaiter()
                .GetResult();
            EqualInt(2, privacyGuard.CallCount);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }),
    ("UI Automation focus identity survives runtime-id churn", () =>
    {
        var firstIdentity = UiAutomationFocusIdentity.Create(
            nativeWindowHandle: nint.Zero,
            controlTypeId: 50004,
            automationId: "prompt-textarea",
            runtimeId: [1, 2, 3]);
        var recreatedIdentity = UiAutomationFocusIdentity.Create(
            nativeWindowHandle: nint.Zero,
            controlTypeId: 50004,
            automationId: "prompt-textarea",
            runtimeId: [4, 5, 6]);
        var anotherFieldIdentity = UiAutomationFocusIdentity.Create(
            nativeWindowHandle: nint.Zero,
            controlTypeId: 50004,
            automationId: "search-box",
            runtimeId: [4, 5, 6]);

        Equal(
            firstIdentity!,
            recreatedIdentity!);
        False(
            string.Equals(
                firstIdentity,
                anotherFieldIdentity,
                StringComparison.Ordinal),
            "different AutomationId values must remain different fields");

        var firstFallback = UiAutomationFocusIdentity.Create(
            nativeWindowHandle: (nint)20,
            controlTypeId: 50004,
            automationId: null,
            runtimeId: [1, 2, 3]);
        var secondFallback = UiAutomationFocusIdentity.Create(
            nativeWindowHandle: (nint)20,
            controlTypeId: 50004,
            automationId: null,
            runtimeId: [1, 2, 4]);
        False(
            string.Equals(
                firstFallback,
                secondFallback,
                StringComparison.Ordinal),
            "runtime-id fallback must still separate unknown fields");
    }),
    ("Input context tracker separates fields and applications", () =>
    {
        var tracker = new InputContextTracker();
        var firstEvent = CreateKeyboardEvent(
            (nint)10,
            (nint)20,
            foregroundProcessId: 100);
        var firstFocus = new InputFocusIdentity(
            (nint)10,
            (nint)20,
            100,
            "field-a");

        EqualValue(
            InputContextObservation.Changed,
            tracker.Observe(firstEvent, firstFocus));
        EqualValue(
            InputContextObservation.Same,
            tracker.Observe(firstEvent, firstFocus));

        var secondFieldEvent = CreateKeyboardEvent(
            (nint)10,
            (nint)21,
            foregroundProcessId: 100);
        var secondFieldFocus = new InputFocusIdentity(
            (nint)10,
            (nint)21,
            100,
            "field-b");
        EqualValue(
            InputContextObservation.Changed,
            tracker.Observe(secondFieldEvent, secondFieldFocus));

        var virtualFieldFocus = secondFieldFocus with
        {
            FocusId = "field-c"
        };
        EqualValue(
            InputContextObservation.Changed,
            tracker.Observe(secondFieldEvent, virtualFieldFocus));

        var anotherApplicationEvent = CreateKeyboardEvent(
            (nint)30,
            (nint)40,
            foregroundProcessId: 200);
        var anotherApplicationFocus = new InputFocusIdentity(
            (nint)30,
            (nint)40,
            200,
            "field-a");
        EqualValue(
            InputContextObservation.Changed,
            tracker.Observe(
                anotherApplicationEvent,
                anotherApplicationFocus));
    }),
    ("Stale privacy context is rejected", () =>
    {
        var tracker = new InputContextTracker();
        var keyboardEvent = CreateKeyboardEvent(
            (nint)10,
            (nint)21,
            foregroundProcessId: 100);
        var staleFocus = new InputFocusIdentity(
            (nint)10,
            (nint)20,
            100,
            "old-field");

        False(
            InputContextTracker.MatchesNativeContext(
                keyboardEvent,
                staleFocus),
            "stale input target");
        EqualValue(
            InputContextObservation.Invalid,
            tracker.Observe(keyboardEvent, staleFocus));
        True(
            tracker.Current is null,
            "invalid context must clear the active field");
    }),
    ("Only verified safe privacy results are processable", () =>
    {
        var identity = new InputFocusIdentity(
            (nint)10,
            (nint)20,
            100,
            "verified-field");
        True(
            GlobalInputController.CanProcessPrivacyResult(
                new InputPrivacyResult(
                    InputPrivacyState.Safe,
                    identity,
                    "UiAutomationSafe")),
            "verified safe field");

        False(
            GlobalInputController.CanProcessPrivacyResult(
                InputPrivacyResult.Unknown("UiAutomationUnavailable")),
            "unknown field");
        False(
            GlobalInputController.CanProcessPrivacyResult(
                new InputPrivacyResult(
                    InputPrivacyState.Password,
                    identity,
                    "UiAutomationIsPassword")),
            "password field");
        False(
            GlobalInputController.CanProcessPrivacyResult(
                new InputPrivacyResult(
                    InputPrivacyState.Safe,
                    null,
                    "MissingIdentity")),
            "safe state without a verified identity");
    }),
    ("Pointer hook recognizes editing boundaries", () =>
    {
        True(
            PointerHook.IsPointerPressMessage(0x0201),
            "left button down");
        True(
            PointerHook.IsPointerPressMessage(0x0204),
            "right button down");
        True(
            PointerHook.IsPointerPressMessage(0x0207),
            "middle button down");
        True(
            PointerHook.IsPointerPressMessage(0x020B),
            "extra button down");
        False(
            PointerHook.IsPointerPressMessage(0x0200),
            "mouse movement");
        False(
            PointerHook.IsPointerPressMessage(0x0202),
            "left button up");
        False(
            PointerHook.IsPointerPressMessage(0x020A),
            "mouse wheel");
    }),
    ("Input stream distinguishes keys from pointer boundaries", () =>
    {
        var keyboardEvent = CreateKeyboardEvent(
            (nint)10,
            (nint)20,
            foregroundProcessId: 100) with
        {
            BoundaryDecisionGateId = 41
        };
        var keyboardInput =
            InputStreamEvent.FromKeyboard(
                keyboardEvent,
                runGeneration: 3,
                sequence: 12,
                boundaryGeneration: 7);
        True(
            ReferenceEquals(
                keyboardEvent,
                keyboardInput.KeyboardEvent),
            "keyboard event identity");
        True(
            keyboardInput.BoundaryReason is null,
            "keyboard is not a boundary");
        True(
            keyboardInput.BoundaryGeneration == 7,
            "keyboard captures its input boundary generation");
        True(
            keyboardInput.KeyboardEvent?.BoundaryDecisionGateId == 41,
            "keyboard carries its decision gate");
        True(
            GlobalInputController.IsCurrentInputEvent(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 12,
                acceptInput: true,
                requireLatestSequence: true),
            "latest event in the active run");
        False(
            GlobalInputController.IsCurrentInputEvent(
                keyboardInput,
                runGeneration: 4,
                latestInputSequence: 12,
                acceptInput: true,
                requireLatestSequence: false),
            "event from a stopped run");
        False(
            GlobalInputController.IsCurrentInputEvent(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 13,
                acceptInput: true,
                requireLatestSequence: true),
            "event followed by newer input");
        True(
            GlobalInputController.IsCurrentInputEvent(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 13,
                acceptInput: true,
                requireLatestSequence: false),
            "older events still build the current token");
        True(
            GlobalInputController.IsCurrentReplacementTransaction(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 13,
                acceptInput: true,
                expectedBoundaryGeneration: 7,
                currentBoundaryGeneration: 7,
                requireLatestSequence: false),
            "deferred key is allowed inside the same replacement transaction");
        False(
            GlobalInputController.IsCurrentReplacementTransaction(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 13,
                acceptInput: true,
                expectedBoundaryGeneration: 7,
                currentBoundaryGeneration: 8,
                requireLatestSequence: false),
            "pointer or context boundary cancels the replacement transaction");
        False(
            GlobalInputController.IsCurrentInputEvent(
                keyboardInput,
                runGeneration: 3,
                latestInputSequence: 12,
                acceptInput: false,
                requireLatestSequence: false),
            "paused input is rejected");

        var pointerInput =
            InputStreamEvent.Boundary(
                "PointerPressed",
                runGeneration: 3,
                sequence: 13);
        True(
            pointerInput.KeyboardEvent is null,
            "pointer boundary has no key");
        Equal("PointerPressed", pointerInput.BoundaryReason ?? string.Empty);
        Throws<ArgumentException>(() =>
            InputStreamEvent.Boundary(string.Empty));
    }),
    ("Input boundary decision gate has one owner and always releases", () =>
    {
        using var hook = new KeyboardHook();
        var gateId = hook.TryBeginBoundaryDecisionGate();
        True(gateId != 0, "gate opened");
        True(
            hook.TryBeginBoundaryDecisionGate() == 0,
            "second gate was rejected");

        var usedGatePredicate = false;
        var usedStrictPredicate = false;
        var operationRan = false;
        var transaction = hook.TryRunWithDeferredPhysicalInput(
                gateId,
                () =>
                {
                    usedGatePredicate = true;
                    return true;
                },
                () =>
                {
                    usedStrictPredicate = true;
                    return true;
                },
                () => operationRan = true);
        True(
            transaction.Dispatched,
            "live gate continued as the replacement transaction");
        Equal(
            DeferredInputTransactionPath.ContinuedBoundaryGate.ToString(),
            transaction.Path.ToString());
        True(usedGatePredicate, "gate predicate was used");
        False(usedStrictPredicate, "strict predicate was not used");
        True(operationRan, "replacement operation ran");

        var rejectedGateId = hook.TryBeginBoundaryDecisionGate();
        var rejectedGate = hook.TryRunWithDeferredPhysicalInput(
            rejectedGateId,
            () => false,
            () => true,
            () => throw new InvalidOperationException(
                "rejected operation must not run"));
        False(rejectedGate.Dispatched, "rejected live gate was dispatched");
        Equal(
            DeferredInputTransactionPath.BoundaryPredicateRejected.ToString(),
            rejectedGate.Path.ToString());

        var strictRejection = hook.TryRunWithDeferredPhysicalInput(
            0,
            () => true,
            () => false,
            () => throw new InvalidOperationException(
                "rejected strict transaction must not run"));
        False(strictRejection.Dispatched,
            "rejected strict transaction was dispatched");
        Equal(
            DeferredInputTransactionPath.StrictPredicateRejected.ToString(),
            strictRejection.Path.ToString());

        var busyGateId = hook.TryBeginBoundaryDecisionGate();
        var busy = hook.TryRunWithDeferredPhysicalInput(
            busyGateId + 1,
            () => true,
            () => true,
            () => throw new InvalidOperationException(
                "busy transaction must not run"));
        False(busy.Dispatched, "busy transaction was dispatched");
        Equal(
            DeferredInputTransactionPath.Busy.ToString(),
            busy.Path.ToString());
        True(hook.ReleaseBoundaryDecisionGate(busyGateId),
            "busy owner gate released");

        var releasedGateId = hook.TryBeginBoundaryDecisionGate();
        True(releasedGateId != 0, "release gate opened");
        True(
            hook.ReleaseBoundaryDecisionGate(releasedGateId),
            "gate released");
        False(
            hook.ReleaseBoundaryDecisionGate(releasedGateId),
            "second release is harmless");
    }),
    ("Input transaction preserves diagnostics before dispatch and after replay failure", () =>
    {
        using var hook = new KeyboardHook();
        var observed = default(DeferredInputTransactionResult);
        var expectedFailure = new InvalidOperationException("BeforeDispatch");
        try
        {
            hook.TryRunWithDeferredPhysicalInput(
                0,
                () => true,
                () => true,
                () => throw expectedFailure,
                out observed);
            throw new InvalidOperationException("Expected injection failure");
        }
        catch (InvalidOperationException exception)
            when (ReferenceEquals(exception, expectedFailure))
        {
        }
        False(observed.Dispatched, "failed operation was dispatched");
        Equal("Fresh", observed.Path.ToString());
        Equal("Injection", observed.FailureStage ?? string.Empty);

        // A release survives the focus-loss filter as well as ordinary replay.
        // Its invalid virtual key fails before either branch can emit native input.
        var deferredType = typeof(KeyboardHook).GetNestedType(
            "DeferredKeyEvent", BindingFlags.NonPublic)!;
        var deferred = (System.Collections.IList)typeof(KeyboardHook)
            .GetField("_deferredPhysicalInput", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(hook)!;
        Throws<OverflowException>(() =>
            hook.TryRunWithDeferredPhysicalInput(
                0,
                () => true,
                () => true,
                () => deferred.Add(Activator.CreateInstance(
                    deferredType, new object[] { uint.MaxValue, 0U, false, true })!),
                out observed));
        True(observed.Dispatched,
            "completed operation was lost after replay failure");
        Equal("Fresh", observed.Path.ToString());
        Equal("DeferredReplay", observed.FailureStage ?? string.Empty);
        EqualInt(1, observed.DeferredEventCount);
        EqualInt(0, deferred.Count);
        var gateId = hook.TryBeginBoundaryDecisionGate();
        True(gateId != 0, "replay failure left physical input held");
        True(hook.ReleaseBoundaryDecisionGate(gateId), "reopened gate released");
    }),
    ("Input expired boundary decision gate falls back to strict dispatch", () =>
    {
        using var hook = new KeyboardHook();
        using var expired = new ManualResetEventSlim();
        Exception? expirationFailure = null;
        hook.BoundaryDecisionGateFinished += (wasExpired, failure) =>
        {
            if (!wasExpired) return;
            expirationFailure = failure;
            expired.Set();
        };

        var gateId = hook.TryBeginBoundaryDecisionGate();
        True(gateId != 0, "gate opened");
        True(
            expired.Wait(TimeSpan.FromSeconds(1)),
            "gate expired within its fail-open limit");
        True(
            expirationFailure is null,
            "expiration replay did not fail");

        var usedGatePredicate = false;
        var usedStrictPredicate = false;
        var transaction = hook.TryRunWithDeferredPhysicalInput(
                gateId,
                () =>
                {
                    usedGatePredicate = true;
                    return true;
                },
                () =>
                {
                    usedStrictPredicate = true;
                    return true;
                },
                () => { });
        True(
            transaction.Dispatched,
            "expired gate used a fresh strict transaction");
        Equal(
            DeferredInputTransactionPath.FreshAfterExpiredBoundaryGate.ToString(),
            transaction.Path.ToString());
        False(usedGatePredicate, "expired gate was not trusted");
        True(usedStrictPredicate, "strict predicate was used");
    }),
    ("Input boundary decision gate only covers automatic correction boundaries", () =>
    {
        True(
            GlobalInputController.IsBoundaryDecisionGateTrigger(
                0x20,
                KeyboardModifiers.None),
            "Space");
        True(
            GlobalInputController.IsBoundaryDecisionGateTrigger(
                0x0D,
                KeyboardModifiers.Shift),
            "Shift+Enter");
        False(
            GlobalInputController.IsBoundaryDecisionGateTrigger(
                0x0D,
                KeyboardModifiers.None),
            "plain Enter");
        False(
            GlobalInputController.IsBoundaryDecisionGateTrigger(
                0x09,
                KeyboardModifiers.None),
            "Tab");
    }),
    ("Clipboard snapshot preserves non-text formats independently", () =>
    {
        using var image = new System.Drawing.Bitmap(3, 2);
        var files = new[] { @"C:\Temp\image.png" };
        var binary = new MemoryStream([1, 2, 3, 4]);
        var source = new DataObject();
        source.SetData(DataFormats.UnicodeText, false, "clipboard text");
        source.SetData(DataFormats.Bitmap, false, image);
        source.SetData(DataFormats.FileDrop, false, files);
        source.SetData("LanguageSwitcher.Test.Binary", false, binary);

        using var snapshot = ClipboardDataSnapshot.Capture(source);
        var copy = snapshot.DataObject!;

        Equal(
            "clipboard text",
            (string)copy.GetData(
                DataFormats.UnicodeText,
                autoConvert: false)!);

        var copiedImage = (System.Drawing.Image)copy.GetData(
            DataFormats.Bitmap,
            autoConvert: false)!;
        EqualInt(3, copiedImage.Width);
        EqualInt(2, copiedImage.Height);
        False(
            ReferenceEquals(image, copiedImage),
            "image data must not depend on the original clipboard object");

        files[0] = @"C:\Temp\changed.png";
        var copiedFiles = (string[])copy.GetData(
            DataFormats.FileDrop,
            autoConvert: false)!;
        Equal(@"C:\Temp\image.png", copiedFiles[0]);

        binary.Position = 0;
        binary.WriteByte(9);
        var copiedBinary = (Stream)copy.GetData(
            "LanguageSwitcher.Test.Binary",
            autoConvert: false)!;
        EqualInt(1, copiedBinary.ReadByte());
    }),
    ("Input direct-key replacement validates the complete batch", () => KeyboardReplacementTests.Matrix()),
    ("Input direct-key builder bounds preparation allocations", KeyboardReplacementTests.BoundsPreparationAllocations),
    ("Input direct-key builder preserves independent key batches", KeyboardReplacementTests.PreservesIndependentKeyBatches),
#if EXPERIMENTAL_DIRECT_INPUT
    ("Input direct-key replacement rejects changed layout before deletion", KeyboardReplacementTests.RejectsChangedLayoutBeforeDeletion),
    ("Input direct-key layout activation respects cancellation", KeyboardReplacementTests.CancelsLayoutActivationBeforePosting),
#endif
    ("Unified injection releases hotkey modifiers before replacement", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 2,
                KeyboardModifiers.Control |
                KeyboardModifiers.Shift);

        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            sequence[0].Action);
        EqualInt(0x10, sequence[0].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            sequence[1].Action);
        EqualInt(0x11, sequence[1].Value);

        var firstDeletionKey = sequence
            .Select((step, index) => (step, index))
            .First(item =>
                item.step.Action == InputSequenceAction.VirtualKeyDown &&
                item.step.Value == 0x08);
        GreaterOrEqualInt(firstDeletionKey.index, 2);

        EqualInt(
            2,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x08));

        var allModifiers =
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 1,
                KeyboardModifiers.Control |
                KeyboardModifiers.Alt |
                KeyboardModifiers.Shift);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            allModifiers[0].Action);
        EqualInt(0x10, allModifiers[0].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            allModifiers[1].Action);
        EqualInt(0x12, allModifiers[1].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            allModifiers[2].Action);
        EqualInt(0x11, allModifiers[2].Value);
        Throws<ArgumentOutOfRangeException>(() =>
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 1,
                KeyboardModifiers.Windows));
    }),
    ("Unified clipboard injection deletes the token and pastes it", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 3,
                KeyboardModifiers.None);

        EqualInt(
            3,
            sequence.Count(step =>
                step.Action ==
                    InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x08));

        var controlDown = sequence.FindIndex(step =>
            step.Action == InputSequenceAction.VirtualKeyDown &&
            step.Value == 0x11);
        var paste = sequence.FindIndex(step =>
            step.Action == InputSequenceAction.VirtualKeyDown &&
            step.Value == 0x56);
        var controlUp = sequence.FindLastIndex(step =>
            step.Action == InputSequenceAction.VirtualKeyUp &&
            step.Value == 0x11);

        True(
            controlDown < paste &&
            paste < controlUp,
            "deletion must finish before Ctrl+V");

        var copySequence =
            InputInjector.CreateClipboardCopySequence();
        EqualInt(4, copySequence.Count);
        var selectWord = InputInjector.CreateClipboardCopySequence(selectPreviousWord: true);
        True(selectWord.Select(step => (int)step.Value).SequenceEqual(
            new[] { 0x11, 0x10, 0x25, 0x25, 0x10, 0x43, 0x43, 0x11 }),
            "Select one word, release Shift before copying and release Ctrl.");
        EqualInt(0x11, copySequence[0].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyDown,
            copySequence[0].Action);
        EqualInt(0x43, copySequence[1].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyDown,
            copySequence[1].Action);
        EqualInt(0x43, copySequence[2].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            copySequence[2].Action);
        EqualInt(0x11, copySequence[3].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            copySequence[3].Action);

        var shiftedCopySequence =
            InputInjector.CreateClipboardCopySequence(
                KeyboardModifiers.Shift);
        EqualInt(5, shiftedCopySequence.Count);
        EqualInt(0x10, shiftedCopySequence[0].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            shiftedCopySequence[0].Action);
        EqualInt(0x11, shiftedCopySequence[1].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyDown,
            shiftedCopySequence[1].Action);

        EqualValue(
            SelectedTextState.Success,
            InputInjector.ClassifyClipboardSelection(
                "ghbdtn",
                "marker").State);
        EqualValue(
            SelectedTextState.NoSelection,
            InputInjector.ClassifyClipboardSelection(
                "marker",
                "marker").State);
        EqualValue(
            SelectedTextState.MultiLine,
            InputInjector.ClassifyClipboardSelection(
                "one\ntwo",
                "marker").State);
        True(
            InputInjector.ShouldRestoreClipboard(42, 42),
            "unchanged owned clipboard");
        False(
            InputInjector.ShouldRestoreClipboard(42, 43),
            "newer clipboard content must be preserved");
        False(
            InputInjector.ShouldRestoreClipboard(0, 0),
            "unknown clipboard ownership must fail closed");
    }),
    ("Unified injection sends the entire deletion and paste as one native batch", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 12,
                KeyboardModifiers.None);
        var batch = InputInjector.CreateNativeInputBatch(sequence);
        EqualInt(sequence.Count, batch.Length);
        EqualInt(IntPtr.Size == 8 ? 40 : 28,
            System.Runtime.InteropServices.Marshal.SizeOf<InputInjector.NativeInput>());
        for (var index = 0; index < sequence.Count; index++)
        {
            EqualInt(sequence[index].Value, batch[index].Data.Keyboard.VirtualKey);
            True(batch[index].Type == 1, "batch contains a non-keyboard event");
            True(batch[index].Data.Keyboard.ExtraInfo == InputConstants.SyntheticInputMarker,
                "own input marker was lost");
            True((batch[index].Data.Keyboard.Flags & 2) != 0 ==
                (sequence[index].Action == InputSequenceAction.VirtualKeyUp), "key up was changed");
        }
        for (var sent = 0; sent <= sequence.Count; sent++)
        {
            var pressed = new HashSet<ushort>();
            foreach (var step in sequence.Take(sent))
            {
                if (step.Action == InputSequenceAction.VirtualKeyDown) pressed.Add(step.Value);
                else pressed.Remove(step.Value);
            }
            var releases = InputInjector.CreateInterruptedBatchReleases(sequence, sent);
            EqualInt(pressed.Count, releases.Length);
            True(releases.All(item => (item.Data.Keyboard.Flags & 2) != 0 &&
                pressed.Contains(item.Data.Keyboard.VirtualKey)), "cleanup changes an unrelated key");
        }
    }),
    ("Replacement clipboard publishes ready Unicode text", () =>
    {
        var data = InputInjector.CreateReplacementClipboardData(
            "привет");
        True(
            data.GetDataPresent(
                DataFormats.UnicodeText,
                autoConvert: false),
            "Unicode text was not materialized");
        Equal(
            "привет",
            data.GetData(
                DataFormats.UnicodeText,
                autoConvert: false) as string ?? string.Empty);
    }),
    ("Clipboard lease preserves the original across rapid replacements", () =>
    {
        True(
            InputInjector.ShouldContinueClipboardLease(42, 42),
            "matching replacement sequence started a new clipboard root");
        False(
            InputInjector.ShouldContinueClipboardLease(41, 42),
            "external clipboard change reused a stale clipboard root");
        False(
            InputInjector.ShouldContinueClipboardLease(0, 0),
            "an unavailable sequence was treated as owned");
    }),
    ("Input dispatch rechecks that the captured input is current", () =>
    {
        var order = new List<string>();
        InputInjector.DispatchIfCurrent(
            () =>
            {
                order.Add("check");
                return true;
            },
            () => order.Add("input"));
        Equal("check,input", string.Join(',', order));

        order.Clear();
        Throws<InputSupersededException>(() =>
            InputInjector.DispatchIfCurrent(
                () =>
                {
                    order.Add("check");
                    return false;
                },
                () => order.Add("input")));
        Equal("check", string.Join(',', order));
    }),
    ("Only Shift+Enter is treated as a soft line break", () =>
    {
        True(
            GlobalInputController.IsSoftLineBreak(
                0x0D,
                KeyboardModifiers.Shift),
            "Shift+Enter must be recognized.");
        False(
            GlobalInputController.IsSoftLineBreak(
                0x0D,
                KeyboardModifiers.None),
            "Plain Enter must remain unchanged.");
        False(
            GlobalInputController.IsSoftLineBreak(
                0x0D,
                KeyboardModifiers.Control),
            "Ctrl+Enter must remain unchanged.");
        False(
            GlobalInputController.IsSoftLineBreak(
                0x0D,
                KeyboardModifiers.Control |
                KeyboardModifiers.Shift),
            "Ctrl+Shift+Enter must remain unchanged.");
        False(
            GlobalInputController.IsSoftLineBreak(
                0x20,
                KeyboardModifiers.Shift),
            "Shift+Space is not a soft line break.");
    }),
    ("Soft line break replacement restores Shift+Enter", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
                charactersToReplace: 7,
                KeyboardModifiers.Shift,
                restoreSoftLineBreak: true);

        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            sequence[0].Action);
        EqualInt(0x10, sequence[0].Value);
        EqualInt(
            7,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x08));

        var enterDownIndex = sequence
            .Select((step, index) => (step, index))
            .Single(item =>
                item.step.Action == InputSequenceAction.VirtualKeyDown &&
                item.step.Value == 0x0D)
            .index;
        EqualValue(
            InputSequenceAction.VirtualKeyDown,
            sequence[enterDownIndex - 1].Action);
        EqualInt(0x10, sequence[enterDownIndex - 1].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            sequence[enterDownIndex + 1].Action);
        EqualInt(0x0D, sequence[enterDownIndex + 1].Value);
        EqualValue(
            InputSequenceAction.VirtualKeyUp,
            sequence[enterDownIndex + 2].Action);
        EqualInt(0x10, sequence[enterDownIndex + 2].Value);
        EqualInt(
            1,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x10));
    }),
    ("Selection replacement pastes into the active selection", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
            charactersToReplace: 0,
            KeyboardModifiers.None,
            replacementCaretUnits: 6);

        EqualInt(
            1,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x56));
        EqualInt(
            6,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x25));
        True(
            sequence.Any(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x10),
            "selection replacement must press Shift");
        True(
            sequence.Any(step =>
                step.Action == InputSequenceAction.VirtualKeyUp &&
                step.Value == 0x10),
            "selection replacement must release Shift");
    }),
    ("Selection preservation counts text elements", () =>
    {
        var sequence =
            InputInjector.CreateClipboardPasteSequence(
            charactersToReplace: 0,
            KeyboardModifiers.None,
            replacementCaretUnits: 6);

        EqualInt(
            6,
            sequence.Count(step =>
                step.Action == InputSequenceAction.VirtualKeyDown &&
                step.Value == 0x25));
    }),
    ("Manual correction cycle is tied to one input context", () =>
    {
        var focus = new InputFocusIdentity(
            (nint)1,
            (nint)2,
            3,
            "test-focus");
        var original = new CorrectionCandidate("ghbdtn", ' ');
        var cycle = ManualCorrectionCycle.AfterCorrection(
            focus,
            original,
            "привет",
            KeyboardLanguage.Russian,
            KeyboardLanguage.Latin);

        True(
            cycle.TryGetAlternate(
                focus,
                new CorrectionCandidate("привет", ' '),
                out var alternate,
                out var alternateLayout),
            "the corrected word must remain toggleable");
        Equal("ghbdtn", alternate);
        EqualValue(KeyboardLanguage.Latin, alternateLayout);

        False(
            cycle.TryGetAlternate(
                focus with { FocusId = "another-focus" },
                new CorrectionCandidate("привет", ' '),
                out _),
            "the cycle must not cross input fields");
    }),
    ("Input manual cycle keeps the original keypad punctuation", () =>
    {
        var buffer = new AnalysisTokenBuffer();
        foreach (var character in "k.,k") buffer.Append(character);
        buffer.Append('.', literalPunctuation: true);
        Equal("k.,k.", buffer.Complete(out var originalLiteralIndex) ?? string.Empty);

        var focus = new InputFocusIdentity((nint)1, (nint)2, 3, "keypad-focus");
        var original = new CorrectionCandidate("k.,k.", ' ');
        var cycle = ManualCorrectionCycle.AfterCorrection(
            focus, original, "люблю", alternateLiteralPunctuationIndex: originalLiteralIndex);
        True(cycle.TryGetAlternate(
            focus, new CorrectionCandidate("люблю", ' '), out var alternate, out _),
            "manual cycle did not restore the typed word");

        buffer.RestoreWord(alternate, cycle.AlternateLiteralPunctuationIndex, afterSpace: true);
        buffer.ReopenAfterSpace(alternate);
        Equal("k.,k.", buffer.Complete(out var restoredLiteralIndex) ?? string.Empty);
        EqualInt(4, restoredLiteralIndex);
    }),
    ("Input keypad punctuation survives replacing the word beside it", () =>
    {
        EqualInt(4, CorrectionTextComposer.PreservePunctuationIndex("любл.", "любл", 4, 4));
        EqualInt(4, CorrectionTextComposer.PreservePunctuationIndex("люблю.", "люблю", 4, 5));
        EqualInt(0, CorrectionTextComposer.PreservePunctuationIndex(".люблю", "люблю", 4, 0));
        EqualInt(-1, CorrectionTextComposer.PreservePunctuationIndex("люблю.", "люблю.", 4, 5));
    }),
    ("Input manual Break uses a physical alternative only without text direction", () =>
    {
        var decimalCandidate = new CorrectionCandidate(
            "12,5",
            null,
            "12.5",
            LayoutConversionDirection.None);
        True(
            GlobalInputController.TryResolvePhysicalManualCorrection(
                decimalCandidate,
                LayoutConversionDirection.None,
                out var decimalReplacement,
                out var decimalLayout),
            "numpad decimal alternative was rejected");
        Equal("12.5", decimalReplacement);
        EqualValue(KeyboardLanguage.Unknown, decimalLayout);

        var symbolCandidate = new CorrectionCandidate(
            "@",
            null,
            "\"",
            LayoutConversionDirection.EnglishToRussian);
        True(
            GlobalInputController.TryResolvePhysicalManualCorrection(
                symbolCandidate,
                LayoutConversionDirection.None,
                out var symbolReplacement,
                out var symbolLayout),
            "standalone physical symbol alternative was rejected");
        Equal("\"", symbolReplacement);
        EqualValue(KeyboardLanguage.Russian, symbolLayout);

        False(
            GlobalInputController.TryResolvePhysicalManualCorrection(
                symbolCandidate,
                LayoutConversionDirection.EnglishToRussian,
                out _,
                out _),
            "physical fallback overrode a text-directed correction");
    }),
    ("Classic password fields are protected", () =>
    {
        var states = RunSta(() =>
        {
            using var form = new Form();
            using var normalTextBox = new TextBox();
            using var passwordTextBox = new TextBox
            {
                UseSystemPasswordChar = true
            };
            form.Controls.Add(normalTextBox);
            form.Controls.Add(passwordTextBox);

            var foregroundWindow = form.Handle;
            var normalWindow = normalTextBox.Handle;
            var passwordWindow = passwordTextBox.Handle;
            var probe = new ClassicPasswordProbe();

            var normal = probe.Check(CreateKeyboardEvent(
                foregroundWindow,
                normalWindow));
            var password = probe.Check(CreateKeyboardEvent(
                foregroundWindow,
                passwordWindow));

            return (
                normal?.State ?? InputPrivacyState.Unknown,
                password?.State ?? InputPrivacyState.Unknown);
        });

        EqualValue(InputPrivacyState.Safe, states.Item1);
        EqualValue(InputPrivacyState.Password, states.Item2);
    }),
    ("Correction preserves surrounding punctuation", () =>
    {
        Equal(
            "\"привет,\"",
            CorrectionTextComposer.ReplaceCore(
                "\"ghbdtn,\"",
                "ghbdtn",
                "привет"));
    }),
    ("Undo service returns correction in the same input context", () =>
    {
        var now = DateTimeOffset.UtcNow;
        var undo = new UndoService();
        var correction = new CorrectionRecord(
            "ghbdtn",
            "привет",
            ' ',
            DetectedLanguage.English,
            DetectedLanguage.Russian,
            (nint)10,
            (nint)20,
            now);

        undo.Store(correction);

        True(
            undo.TryGet((nint)10, (nint)20, now, out var restored),
            "Undo record should be available.");
        Equal(
            "ghbdtn",
            restored?.OriginalToken
                ?? throw new InvalidOperationException("Undo record was not returned."));
    }),
    ("Undo service preserves a soft line break correction", () =>
    {
        var now = DateTimeOffset.UtcNow;
        var undo = new UndoService();
        undo.Store(new CorrectionRecord(
            "куыгде",
            "result",
            '\n',
            DetectedLanguage.Russian,
            DetectedLanguage.English,
            (nint)10,
            (nint)20,
            now,
            IsSoftLineBreak: true));

        True(
            undo.TryGet((nint)10, (nint)20, now, out var restored),
            "Soft line break correction should be available.");
        True(
            restored?.IsSoftLineBreak == true,
            "Soft line break state was lost.");
    }),
    ("Undo service preserves a complete phrase correction", () =>
    {
        var now = DateTimeOffset.UtcNow;
        var undo = new UndoService();
        undo.Store(new CorrectionRecord(
            "z yt pyf.",
            "я не знаю",
            ' ',
            DetectedLanguage.English,
            DetectedLanguage.Russian,
            (nint)10,
            (nint)20,
            now,
            IsPhraseCorrection: true));

        True(
            undo.TryGet((nint)10, (nint)20, now, out var restored),
            "Phrase correction should be available for one undo.");
        True(
            restored?.IsPhraseCorrection == true,
            "Phrase correction state was lost.");
        Equal("z yt pyf.", restored?.OriginalToken ?? string.Empty);
        Equal("я не знаю", restored?.ReplacementToken ?? string.Empty);
        undo.Clear();
        False(
            undo.TryGet((nint)10, (nint)20, now, out _),
            "Cleared phrase correction must not be available again.");
    }),
    ("Undo service rejects another field and expired correction", () =>
    {
        var now = DateTimeOffset.UtcNow;
        var correction = new CorrectionRecord(
            "руддщ",
            "hello",
            ' ',
            DetectedLanguage.Russian,
            DetectedLanguage.English,
            (nint)10,
            (nint)20,
            now);

        var wrongContextUndo = new UndoService();
        wrongContextUndo.Store(correction);
        False(
            wrongContextUndo.TryGet((nint)10, (nint)21, now, out _),
            "another input field");

        var expiredUndo = new UndoService(TimeSpan.FromSeconds(1));
        expiredUndo.Store(correction);
        False(
            expiredUndo.TryGet(
                (nint)10,
                (nint)20,
                now.AddSeconds(2),
                out _),
            "expired correction");
    })
};

var selectedTests = tests
    .Where(test => options.Matches(test.Name))
    .ToArray();

if (options.ListOnly)
{
    foreach (var test in selectedTests)
    {
        Console.WriteLine(
            $"[{TestGroups.Classify(test.Name)}] {test.Name}");
    }

    Console.WriteLine();
    Console.WriteLine($"Selected: {selectedTests.Length}/{tests.Length}");
    return 0;
}

if (selectedTests.Length == 0)
{
    Console.Error.WriteLine("No tests matched the selected filters.");
    return 2;
}

var failures = new List<string>();
var timings = new List<(string Name, long Milliseconds)>();

foreach (var test in selectedTests)
{
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        test.Run();
        stopwatch.Stop();
        timings.Add((test.Name, stopwatch.ElapsedMilliseconds));
        Console.WriteLine(
            options.Timings
                ? $"PASS  {test.Name} ({stopwatch.ElapsedMilliseconds} ms)"
                : $"PASS  {test.Name}");
    }
    catch (Exception exception)
    {
        stopwatch.Stop();
        timings.Add((test.Name, stopwatch.ElapsedMilliseconds));
        failures.Add($"{test.Name}: {exception.Message}");
        Console.WriteLine(
            options.Timings
                ? $"FAIL  {test.Name} ({stopwatch.ElapsedMilliseconds} ms)"
                : $"FAIL  {test.Name}");
    }
}

Console.WriteLine();
Console.WriteLine(
    $"Passed: {selectedTests.Length - failures.Count}/" +
    $"{selectedTests.Length} " +
    $"(selected from {tests.Length})");

if (options.Timings)
{
    Console.WriteLine("Slowest selected tests:");
    foreach (var timing in timings
                 .OrderByDescending(item => item.Milliseconds)
                 .Take(10))
    {
        Console.WriteLine(
            $"  {timing.Milliseconds,6} ms  {timing.Name}");
    }
}

if (failures.Count == 0)
{
    return 0;
}

foreach (var failure in failures)
{
    Console.Error.WriteLine(failure);
}

return 1;

static void Equal(string expected, string actual)
{
    if (!string.Equals(expected, actual, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Expected \"{expected}\", actual \"{actual}\".");
    }
}

static void EqualInt(int expected, int actual)
{
    if (expected != actual)
    {
        throw new InvalidOperationException($"Expected \"{expected}\", actual \"{actual}\".");
    }
}

static void EqualChar(char expected, char? actual)
{
    if (expected != actual)
    {
        throw new InvalidOperationException($"Expected \"{expected}\", actual \"{actual}\".");
    }
}

static void EqualValue<T>(T expected, T actual)
    where T : struct, Enum
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected \"{expected}\", actual \"{actual}\".");
    }
}

static void True(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Expected true: {message}.");
    }
}

static void False(bool condition, string message)
{
    if (condition)
    {
        throw new InvalidOperationException($"Expected false: {message}.");
    }
}

static void GreaterOrEqual(double actual, double minimum)
{
    if (actual < minimum)
    {
        throw new InvalidOperationException(
            $"Expected at least {minimum}, actual {actual}.");
    }
}

static void Greater(double actual, double comparison)
{
    if (actual <= comparison)
    {
        throw new InvalidOperationException(
            $"Expected {actual} to be greater than {comparison}.");
    }
}

static void GreaterOrEqualInt(int actual, int minimum)
{
    if (actual < minimum)
    {
        throw new InvalidOperationException(
            $"Expected at least {minimum}, actual {actual}.");
    }
}

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(
        $"Expected exception {typeof(TException).Name}.");
}

static IEnumerable<Control> Descendants(Control root)
{
    foreach (Control child in root.Controls)
    {
        yield return child;

        foreach (var descendant in Descendants(child))
        {
            yield return descendant;
        }
    }
}

static Rectangle GetBoundsRelativeTo(
    Control control,
    Control ancestor)
{
    var location = control.Location;
    var parent = control.Parent;

    while (parent is not null && parent != ancestor)
    {
        location.Offset(parent.Location);
        parent = parent.Parent;
    }

    if (parent != ancestor)
    {
        throw new InvalidOperationException(
            "Control is not a descendant of the requested ancestor.");
    }

    return new Rectangle(location, control.Size);
}

static bool IsSearchHintRendered(TextBox field)
{
    var hint = field.PlaceholderText;
    using var withHint = new Bitmap(field.Width, field.Height);
    field.DrawToBitmap(withHint, new Rectangle(Point.Empty, withHint.Size));
    field.PlaceholderText = string.Empty;
    using var blank = new Bitmap(field.Width, field.Height);
    try
    {
        field.DrawToBitmap(blank, new Rectangle(Point.Empty, blank.Size));
    }
    finally
    {
        field.PlaceholderText = hint;
    }
    var changedPixels = 0;
    for (var y = 3; y < field.Height - 3; y++)
    {
        for (var x = 7; x < field.Width - 3; x++)
        {
            if (withHint.GetPixel(x, y) != blank.GetPixel(x, y)) changedPixels++;
        }
    }
    return changedPixels > 12 && field.Text.Length == 0;
}

static bool IsNavigationButtonVisiblyHighlighted(
    SettingsNavigationControl navigation)
{
    var button = navigation.SelectedPageButton;
    if (button is null ||
        !button.Visible ||
        button.Width < 5 ||
        button.Height < 3 ||
        button.BackColor != SystemColors.Highlight ||
        button.ForeColor != SystemColors.HighlightText ||
        button.AutoEllipsis)
    {
        return false;
    }

    using var bitmap = new Bitmap(
        button.ClientSize.Width,
        button.ClientSize.Height);
    button.DrawToBitmap(
        bitmap,
        button.ClientRectangle);
    return bitmap.GetPixel(
            button.ClientSize.Width - 4,
            button.ClientSize.Height / 2)
        .ToArgb() == SystemColors.Highlight.ToArgb();
}

static bool IsNavigationButtonTitleRendered(Button button)
{
    if (!button.Visible ||
        button.AutoEllipsis)
    {
        return false;
    }

    var firstSpace = button.Text.IndexOf(' ');
    if (firstSpace < 0)
    {
        return true;
    }

    const TextFormatFlags textFlags =
        TextFormatFlags.NoPadding |
        TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine;
    var firstPartWidth = TextRenderer.MeasureText(
        button.Text[..(firstSpace + 1)],
        button.Font,
        Size.Empty,
        textFlags).Width;
    var fullTextWidth = TextRenderer.MeasureText(
        button.Text,
        button.Font,
        Size.Empty,
        textFlags).Width;
    using var bitmap = new Bitmap(
        button.ClientSize.Width,
        button.ClientSize.Height);
    button.DrawToBitmap(
        bitmap,
        button.ClientRectangle);
    var backgroundArgb = button.BackColor.ToArgb();
    var startX = Math.Clamp(
        button.Padding.Left + firstPartWidth + 1,
        0,
        bitmap.Width - 1);
    var endX = Math.Clamp(
        button.Padding.Left + fullTextWidth + UiSpacing.Small,
        startX + 1,
        bitmap.Width);
    for (var x = startX; x < endX; x++)
    {
        for (var y = 2; y < bitmap.Height - 2; y++)
        {
            if (bitmap.GetPixel(x, y).ToArgb() !=
                backgroundArgb)
            {
                return true;
            }
        }
    }

    return false;
}

static void PerformLayoutRecursively(Control root)
{
    root.PerformLayout();
    foreach (Control child in root.Controls)
    {
        PerformLayoutRecursively(child);
    }
}

static void InvokeNonPublic(
    object target,
    string methodName,
    EventArgs eventArgs)
{
    var method = target.GetType().GetMethod(
        methodName,
        BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(
            $"Method {methodName} was not found.");
    method.Invoke(target, [eventArgs]);
}

static KeyboardEvent CreateKeyboardEvent(
    nint foregroundWindow,
    nint inputTargetWindow,
    uint? foregroundProcessId = null) =>
    new(
        VirtualKeyCode: 0x41,
        ScanCode: 0,
        KeyboardModifiers.None,
        CapsLock: false,
        IsExtended: false,
        IsInjected: false,
        ExtraInfo: 0,
        foregroundWindow,
        inputTargetWindow,
        KeyboardLayout: nint.Zero,
        ForegroundProcessId:
            foregroundProcessId ?? (uint)Environment.ProcessId,
        HotkeyCommand.None);

static T RunSta<T>(Func<T> action)
{
    T? result = default;
    Exception? failure = null;
    using var completed = new ManualResetEventSlim();
    var thread = new Thread(() =>
    {
        try
        {
            result = action();
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            completed.Set();
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    completed.Wait();
    thread.Join();

    if (failure is not null)
    {
        throw new InvalidOperationException(
            $"STA test failed: {failure.Message}",
            failure);
    }

    return result!;
}

sealed class RecordingPrivacyGuard : IInputPrivacyGuard
{
    public int CallCount { get; private set; }

    public ValueTask<InputPrivacyResult> CheckAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken)
    {
        CallCount++;
        return ValueTask.FromResult(
            InputPrivacyResult.Unknown("RecordingGuard"));
    }

    public void Dispose()
    {
    }
}
