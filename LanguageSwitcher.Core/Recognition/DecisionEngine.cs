using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Сравнивает исходное слово с преобразованным вариантом и возвращает
/// объяснимое решение: оставить, преобразовать или признать неоднозначным.
/// </summary>
public sealed class DecisionEngine
{
    private readonly LayoutMapper _layoutMapper = new();
    private readonly LanguageDetector _languageDetector;
    private readonly TokenClassifier _tokenClassifier;
    private readonly RecognitionSettings _settings;
    private readonly RecognitionPolicyData _recognitionPolicy;

    public DecisionEngine(
        RecognitionSettings? settings = null,
        IRecognitionDataProvider? dataProvider = null)
    {
        _settings = settings ?? new RecognitionSettings();
        var provider =
            dataProvider ?? EmbeddedRecognitionDataProvider.Instance;
        _recognitionPolicy = provider.GetData().Policy;
        _languageDetector = new LanguageDetector(provider);
        _tokenClassifier = new TokenClassifier(provider);
    }

    public CorrectionDecision Evaluate(
        string token,
        UserCorrectionPolicy? userPolicy = null) =>
        Evaluate(token, userPolicy, DetectedLanguage.Unknown);

    public CorrectionDecision Evaluate(
        string token,
        UserCorrectionPolicy? userPolicy,
        DetectedLanguage preferredLanguage) =>
        Evaluate(token, userPolicy, preferredLanguage, hasLiteralPunctuation: false);

    public CorrectionDecision Evaluate(
        string token,
        UserCorrectionPolicy? userPolicy,
        DetectedLanguage preferredLanguage,
        bool hasLiteralPunctuation)
        => Evaluate(token, userPolicy, preferredLanguage, hasLiteralPunctuation, null);

    public CorrectionDecision Evaluate(
        string token,
        UserCorrectionPolicy? userPolicy,
        DetectedLanguage preferredLanguage,
        bool hasLiteralPunctuation,
        char? lastKeyAlternative)
    {
        var whole = EvaluateWord(token, userPolicy, preferredLanguage, hasLiteralPunctuation);
        if (hasLiteralPunctuation || token.Length <= _recognitionPolicy.MinimumWordLength ||
            whole.Classification.Kind == TokenKind.UserExcludedWord ||
            whole.Classification.Kind == TokenKind.UserRule && whole.Original == token)
            return whole;

        var physical = lastKeyAlternative is '.' or ',' or '?' or '!';
        if (!physical && token[^1] is not ('.' or ',' or '?' or '!'))
            return whole;
        // A physical letter may complete a known word. Do not remove its
        // last letter merely because the prefix is also a dictionary word.
        if (whole.OriginalIsKnownWord ||
            !physical && lastKeyAlternative.HasValue && whole.ShouldCorrect && whole.ReplacementIsKnownWord)
            return whole;

        // Only split one final key. A second punctuation-shaped key can be
        // part of the word (e.g. the Russian letter ю), never recurse.
        var stem = token[..^1];
        var policy = userPolicy ?? UserCorrectionPolicy.Empty;
        if (policy.IsExcludedWord(stem))
            return CreateExcludedDecision(new TokenClassification(
                TokenKind.UserExcludedWord, true, stem, "UserExcludedWord"), "Excluded:UserExcludedWord");

        var word = EvaluateWord(stem, policy, preferredLanguage, false);
        if (word.Original == stem && !word.Classification.IsExcluded &&
            policy.TryGetReplacement(token, out var exact))
            return CreateUserRuleDecision(token, exact);
        var userRule = word.Classification.Kind == TokenKind.UserRule;
        if (!word.ShouldCorrect || word.Original != stem ||
            !userRule && (word.OriginalIsKnownWord || !word.Replacement.All(char.IsLetter)))
            return whole;
        if (!physical)
        {
            if (word.ReplacementIsKnownWord) return word;
            return whole.ShouldCorrect && (whole.ReplacementIsKnownWord ||
                whole.ReplacementScore >= word.ReplacementScore) ? whole : word;
        }

        var map = _layoutMapper.DetectDirection(stem) == LayoutConversionDirection.EnglishToRussian
            ? LayoutMap.EnglishToRussian : LayoutMap.RussianToEnglish;
        if (!map.TryGetValue(token[^1], out var mapped) || mapped != lastKeyAlternative ||
            (!userRule && !word.ReplacementIsKnownWord && !whole.ShouldCorrect))
            return whole;
        if (userRule && char.IsLetter(token[^1]))
        {
            var independent = EvaluateWord(stem, null, preferredLanguage, false);
            if (!independent.ShouldCorrect || !independent.ReplacementIsKnownWord ||
                independent.OriginalIsKnownWord || independent.Original != stem)
                return whole;
        }
        if (userRule)
            return CreateUserRuleDecision(token, word.Replacement + mapped);

        return word with
        {
            Original = token,
            Replacement = word.Replacement + mapped,
            Classification = word.Classification with { CoreWord = token }
        };
    }

    private CorrectionDecision EvaluateWord(
        string token,
        UserCorrectionPolicy? userPolicy,
        DetectedLanguage preferredLanguage,
        bool hasLiteralPunctuation)
    {
        ArgumentNullException.ThrowIfNull(token);

        var minimumWordLength =
            _settings.MinimumWordLength ??
            _recognitionPolicy.MinimumWordLength;
        var classification = _tokenClassifier.Classify(
            token,
            minimumWordLength);
        var policy = userPolicy ?? UserCorrectionPolicy.Empty;
        var punctuationCore = TokenClassifier.TrimOuterPunctuation(classification.CoreWord);

        var exactExclusion = policy.IsExcludedWord(token);
        if (exactExclusion || policy.IsExcludedWord(classification.CoreWord) ||
            policy.IsExcludedWord(punctuationCore))
        {
            var excludedClassification = new TokenClassification(
                TokenKind.UserExcludedWord,
                IsExcluded: true,
                exactExclusion ? token.Trim() : classification.CoreWord,
                "UserExcludedWord");

            return CreateExcludedDecision(
                excludedClassification,
                "Excluded:UserExcludedWord");
        }

        if (classification.Kind is TokenKind.NormalWord or TokenKind.TooShort &&
            TryGetUserReplacement(
                policy,
                token,
                classification.CoreWord,
                out var userRuleSource,
                out var userReplacement))
        {
            return CreateUserRuleDecision(userRuleSource, userReplacement);
        }

#if BETA_DIAGNOSTICS
        CorrectionDecision? rejectedLayoutCandidate = null;
#endif
        if (TokenClassifier.TryClassifyLayoutKeyCandidate(
                token,
                minimumWordLength,
                out var layoutKeyClassification))
        {
            var layoutKeyDecision = EvaluateCandidate(
                layoutKeyClassification,
                preferredLanguage,
                allowContextualCandidate: false);
            var punctuationInterpretation = classification;
            if (classification.Kind == TokenKind.CodeOrCommand &&
                punctuationCore != layoutKeyClassification.CoreWord &&
                TokenClassifier.TryClassifyLayoutKeyCandidate(
                    punctuationCore, minimumWordLength, out var trimmedLayoutCandidate))
            {
                punctuationInterpretation = trimmedLayoutCandidate;
            }
            if (TryResolveLayoutKeyCandidate(
                    layoutKeyDecision,
                    punctuationInterpretation,
                    preferredLanguage,
                    out var resolvedLayoutKeyDecision))
            {
                if (resolvedLayoutKeyDecision.ShouldCorrect &&
                    TryGetUserReplacement(policy, token, resolvedLayoutKeyDecision.Original,
                        out var layoutKeySource,
                        out var layoutKeyReplacement))
                {
                    return CreateUserRuleDecision(layoutKeySource, layoutKeyReplacement);
                }

                if (!hasLiteralPunctuation)
                {
                    return resolvedLayoutKeyDecision;
                }
            }
#if BETA_DIAGNOSTICS
            rejectedLayoutCandidate = layoutKeyDecision;
#endif
        }

        if (classification.IsExcluded)
        {
            var excludedDecision = CreateExcludedDecision(
                classification,
                $"Excluded:{classification.Kind}");
#if BETA_DIAGNOSTICS
            excludedDecision = excludedDecision with
            {
                DiagnosticLayoutCandidate = rejectedLayoutCandidate
            };
#endif
            return excludedDecision;
        }

        return EvaluateCandidate(classification, preferredLanguage);
    }

    private static CorrectionDecision CreateUserRuleDecision(string source, string replacement)
    {
        var classification = new TokenClassification(
            TokenKind.UserRule, IsExcluded: false, source, "UserRule");
        return new CorrectionDecision(
            RecognitionAction.Convert, source, replacement, DetectLanguage(replacement),
            OriginalScore: 0, ReplacementScore: 100, Confidence: 100, "UserRule", classification,
            OriginalHeuristicScore: 0, ReplacementHeuristicScore: 100,
            OriginalNGramScore: 0, ReplacementNGramScore: 100,
            OriginalFrequencyScore: 0, ReplacementFrequencyScore: 0);
    }

    private static bool TryGetUserReplacement(
        UserCorrectionPolicy policy,
        string token,
        string coreWord,
        out string source,
        out string replacement)
    {
        source = token.Trim();
        if (policy.TryGetReplacement(source, out replacement))
        {
            return true;
        }

        source = coreWord;
        return policy.TryGetReplacement(source, out replacement);
    }

    private bool TryResolveLayoutKeyCandidate(
        CorrectionDecision layoutKeyDecision,
        TokenClassification punctuationInterpretation,
        DetectedLanguage preferredLanguage,
        out CorrectionDecision decision)
    {
        var sentencePeriod = layoutKeyDecision.Original.EndsWith('.');
        if (!sentencePeriod && layoutKeyDecision.ShouldCorrect && layoutKeyDecision.ReplacementIsKnownWord)
        {
            decision = layoutKeyDecision;
            return true;
        }
        var punctuationDecision = punctuationInterpretation.IsExcluded
            ? null
            : EvaluateCandidate(punctuationInterpretation, DetectedLanguage.Unknown);
        // A sentence period can also be the Russian letter ю. Prefer a
        // known, confidently retained word when both readings are valid.
        if (sentencePeriod &&
            punctuationDecision is { OriginalIsKnownWord: true, Action: RecognitionAction.Keep } &&
            layoutKeyDecision.Original.Length == punctuationDecision.Original.Length + 1)
        {
            decision = punctuationDecision;
            return true;
        }
        // A confirmed word plus ordinary punctuation beats an unknown word
        // obtained by treating that punctuation as one more Russian letter.
        if (punctuationDecision is not null && !layoutKeyDecision.ReplacementIsKnownWord &&
            (punctuationDecision.OriginalIsKnownWord ||
                punctuationDecision.ShouldCorrect && punctuationDecision.ReplacementIsKnownWord))
        {
            decision = punctuationDecision;
            return true;
        }
        if (layoutKeyDecision.ShouldCorrect)
        {
            decision = layoutKeyDecision;
            return true;
        }
        if (_settings.MinimumReplacementScore is not null ||
            _settings.MinimumScoreDifference is not null)
        {
            decision = layoutKeyDecision;
            return false;
        }
        var originalScore = punctuationDecision?.OriginalScore ??
            layoutKeyDecision.OriginalScore;
        var contextThresholds = _recognitionPolicy.ContextualCandidate;

        if (layoutKeyDecision.ReplacementIsKnownWord &&
            layoutKeyDecision.TargetLanguage == preferredLanguage &&
            layoutKeyDecision.ReplacementScore >=
                contextThresholds.MinimumReplacementScore &&
            layoutKeyDecision.ReplacementScore - originalScore >=
                contextThresholds.MinimumScoreDifference &&
            layoutKeyDecision.ReplacementHeuristicScore >=
                contextThresholds.MinimumHeuristicScore)
        {
            decision = layoutKeyDecision with
            {
                Action = RecognitionAction.Convert,
                OriginalScore = originalScore,
                Confidence = layoutKeyDecision.ReplacementScore,
                Reason = "ContextualCandidate"
            };
            return true;
        }

        // Two readings of a layout-shaped punctuation key can both favour
        // Russian while each misses its length-dependent score threshold.
        // Require agreement and the ordinary score gap, never a lone weak
        // heuristic or a plausible English original.
        var ordinaryThresholds = _recognitionPolicy.GetThresholds(
            LayoutConversionDirection.EnglishToRussian,
            Math.Max(layoutKeyDecision.Original.Length, _recognitionPolicy.MinimumWordLength));
        if (preferredLanguage == DetectedLanguage.Unknown &&
            punctuationDecision is
            {
                Action: RecognitionAction.Ambiguous,
                TargetLanguage: DetectedLanguage.Russian
            } &&
            layoutKeyDecision.TargetLanguage == DetectedLanguage.Russian &&
            layoutKeyDecision.ReplacementScore - originalScore >=
                ordinaryThresholds.MinimumScoreDifference &&
            punctuationDecision.ScoreDifference >= ordinaryThresholds.MinimumScoreDifference &&
            Math.Max(layoutKeyDecision.ReplacementScore, punctuationDecision.ReplacementScore) >=
                ordinaryThresholds.MinimumReplacementScore &&
            layoutKeyDecision.ReplacementHeuristicScore >= contextThresholds.MinimumHeuristicScore)
        {
            decision = layoutKeyDecision with
            {
                Action = RecognitionAction.Convert,
                OriginalScore = originalScore,
                Reason = "CorroboratedLayoutKeyCandidate"
            };
            return true;
        }

        var standaloneThresholds =
            _recognitionPolicy.StandaloneLayoutKeyCandidate;
        if (preferredLanguage == DetectedLanguage.Unknown &&
            layoutKeyDecision.Original.Length >=
                standaloneThresholds.MinimumLength &&
            layoutKeyDecision.ReplacementScore >=
                standaloneThresholds.MinimumReplacementScore &&
            layoutKeyDecision.ReplacementScore - originalScore >=
                standaloneThresholds.MinimumScoreDifference &&
            layoutKeyDecision.ReplacementHeuristicScore >=
                standaloneThresholds.MinimumHeuristicScore)
        {
            decision = layoutKeyDecision with
            {
                Action = RecognitionAction.Convert,
                OriginalScore = originalScore,
                Confidence = layoutKeyDecision.ReplacementScore,
                Reason = "StandaloneLayoutKeyCandidate"
            };
            return true;
        }

        decision = layoutKeyDecision;
        return false;
    }

    /// <summary>
    /// Chooses which part of a token an explicit manual correction should
    /// convert. A punctuation-shaped physical key is treated as a Russian
    /// letter only when that produces a more plausible word than treating it
    /// as surrounding punctuation.
    /// </summary>
    public string ResolveManualConversionCore(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        var minimumWordLength =
            _settings.MinimumWordLength ??
            _recognitionPolicy.MinimumWordLength;
        var classification = _tokenClassifier.Classify(
            token,
            minimumWordLength);

        if (TokenClassifier.TryClassifyLayoutKeyCandidate(
                token,
                minimumWordLength,
                out var layoutKeyClassification))
        {
            var layoutDecision = EvaluateCandidate(
                layoutKeyClassification,
                DetectedLanguage.Unknown);
            var originalScore = classification.IsExcluded
                ? layoutDecision.OriginalScore
                : EvaluateCandidate(
                    classification,
                    DetectedLanguage.Unknown).OriginalScore;
            var contextThresholds = _recognitionPolicy.ContextualCandidate;

            if (layoutDecision.ReplacementScore >= originalScore &&
                layoutDecision.ReplacementHeuristicScore >=
                    contextThresholds.MinimumHeuristicScore)
            {
                return layoutKeyClassification.CoreWord;
            }
        }

        return string.IsNullOrEmpty(classification.CoreWord)
            ? token
            : classification.CoreWord;
    }

    private CorrectionDecision EvaluateCandidate(
        TokenClassification classification,
        DetectedLanguage preferredLanguage,
        bool allowContextualCandidate = true)
    {
        var original = classification.CoreWord;
        var direction = _layoutMapper.DetectDirection(original);

        if (direction == LayoutConversionDirection.None)
        {
            return new CorrectionDecision(
                RecognitionAction.Keep,
                original,
                original,
                DetectedLanguage.Unknown,
                OriginalScore: 0,
                ReplacementScore: 0,
                Confidence: 0,
                "UnknownAlphabet",
                classification,
                OriginalHeuristicScore: 0,
                ReplacementHeuristicScore: 0,
                OriginalNGramScore: 0,
                ReplacementNGramScore: 0,
                OriginalFrequencyScore: 0,
                ReplacementFrequencyScore: 0);
        }

        var replacement = _layoutMapper.ConvertLayout(original, direction);
        var targetLanguage = direction == LayoutConversionDirection.EnglishToRussian
            ? DetectedLanguage.Russian
            : DetectedLanguage.English;
        var originalLanguage =
            direction == LayoutConversionDirection.EnglishToRussian
                ? DetectedLanguage.English
                : DetectedLanguage.Russian;
        var originalAnalysis = _languageDetector.AnalyzeForLanguage(
            original,
            originalLanguage);
        var replacementAnalysis = _languageDetector.AnalyzeForLanguage(
            replacement,
            targetLanguage);

        var originalScore = originalAnalysis.Combined;
        var replacementScore = replacementAnalysis.Combined;
        var originalHeuristicScore = originalAnalysis.Heuristic;
        var replacementHeuristicScore = replacementAnalysis.Heuristic;
        var originalNGramScore = originalAnalysis.NGram;
        var replacementNGramScore = replacementAnalysis.NGram;
        var originalFrequencyScore = originalAnalysis.Frequency;
        var replacementFrequencyScore = replacementAnalysis.Frequency;

        var difference = replacementScore - originalScore;
        var dataThresholds =
            _recognitionPolicy.GetThresholds(
                direction,
                Math.Max(
                    original.Length,
                    _recognitionPolicy.MinimumWordLength));
        var minimumReplacementScore =
            _settings.MinimumReplacementScore ??
            dataThresholds.MinimumReplacementScore;
        var minimumScoreDifference =
            _settings.MinimumScoreDifference ??
            dataThresholds.MinimumScoreDifference;
        var meetsReplacementThreshold =
            replacementScore >= minimumReplacementScore;
        var meetsDifferenceThreshold =
            difference >= minimumScoreDifference;
        var knownWordCollision =
            original.Length > _recognitionPolicy.MinimumWordLength &&
            originalFrequencyScore > 0 && replacementFrequencyScore > 0;
        var knownOriginalWord =
            originalAnalysis.IsKnownWord && !replacementAnalysis.IsKnownWord;
        var conflictingStructuralEvidence =
            !originalAnalysis.IsKnownWord && replacementAnalysis.IsKnownWord &&
            originalHeuristicScore > replacementHeuristicScore &&
            originalNGramScore > replacementNGramScore;
        var shouldCorrect =
            !knownWordCollision && !knownOriginalWord &&
            !conflictingStructuralEvidence &&
            meetsReplacementThreshold &&
            meetsDifferenceThreshold;
        var confidentlyKeep =
            knownWordCollision || knownOriginalWord ||
            originalScore >= minimumReplacementScore &&
            originalScore >= replacementScore;
        var lexicalThresholds = _recognitionPolicy.KnownWordCandidate;
        var nearThresholdLexicalEvidence =
            lexicalThresholds is { MaximumReplacementScoreDeficit: > 0 } &&
            replacementScore < minimumReplacementScore &&
            minimumReplacementScore - replacementScore <= lexicalThresholds.MaximumReplacementScoreDeficit &&
            meetsDifferenceThreshold &&
            replacementHeuristicScore > originalHeuristicScore &&
            replacementNGramScore > originalNGramScore;
        var knownWordCandidate =
            lexicalThresholds is not null &&
            !conflictingStructuralEvidence &&
            !shouldCorrect && !confidentlyKeep &&
            !originalAnalysis.IsKnownWord && replacementAnalysis.IsKnownWord &&
            targetLanguage == DetectedLanguage.Russian &&
            classification.Kind == TokenKind.NormalWord &&
            _settings.MinimumReplacementScore is null &&
            _settings.MinimumScoreDifference is null &&
            replacementScore >= lexicalThresholds.MinimumReplacementScore &&
            difference >= lexicalThresholds.MinimumScoreDifference &&
            replacementHeuristicScore >= lexicalThresholds.MinimumHeuristicScore &&
            (originalNGramScore <= lexicalThresholds.MaximumOriginalNGramScore || nearThresholdLexicalEvidence);
        var contextThresholds = _recognitionPolicy.ContextualCandidate;
        var contextualCandidate =
            allowContextualCandidate &&
            !conflictingStructuralEvidence &&
            replacementAnalysis.IsKnownWord &&
            !knownWordCollision &&
            !shouldCorrect &&
            !confidentlyKeep &&
            _settings.MinimumReplacementScore is null &&
            _settings.MinimumScoreDifference is null &&
            targetLanguage == preferredLanguage &&
            classification.Kind == TokenKind.NormalWord &&
            replacementScore >= contextThresholds.MinimumReplacementScore &&
            difference >= contextThresholds.MinimumScoreDifference &&
            replacementHeuristicScore >=
                contextThresholds.MinimumHeuristicScore;
        // Only reviewed lowercase targets can resolve conflicting short-word evidence.
        // Ordinal lookup leaves acronyms and names to the ordinary policy.
        var shortWordCandidate =
            original.Length is 3 or 4 && !shouldCorrect && !confidentlyKeep &&
            !knownWordCandidate && !contextualCandidate &&
            classification.Kind == TokenKind.NormalWord &&
            !originalAnalysis.IsKnownWord && replacementAnalysis.IsKnownWord &&
            _settings.MinimumReplacementScore is null && _settings.MinimumScoreDifference is null &&
            lexicalThresholds is not null &&
            replacementScore >= lexicalThresholds.MinimumReplacementScore &&
            difference >= lexicalThresholds.MinimumScoreDifference &&
            replacementHeuristicScore >= lexicalThresholds.MinimumHeuristicScore &&
            _recognitionPolicy.ShortConversationalWords?.Contains(replacement) == true;
        var englishWordCandidate =
            targetLanguage == DetectedLanguage.English &&
            !shouldCorrect && !contextualCandidate && !shortWordCandidate &&
            !conflictingStructuralEvidence && !originalAnalysis.IsKnownWord && replacementAnalysis.IsKnownWord &&
            classification.Kind == TokenKind.NormalWord &&
            _settings.MinimumReplacementScore is null && _settings.MinimumScoreDifference is null &&
            _recognitionPolicy.KnownEnglishWordCandidate is { } english &&
            english.Contains(original.Length) &&
            replacementScore >= english.Thresholds.MinimumReplacementScore &&
            difference >= english.Thresholds.MinimumScoreDifference;
        var action = conflictingStructuralEvidence && !shortWordCandidate
            ? RecognitionAction.Ambiguous
            : shouldCorrect || contextualCandidate || knownWordCandidate || shortWordCandidate || englishWordCandidate
                ? RecognitionAction.Convert
                : confidentlyKeep
                    ? RecognitionAction.Keep
                    : RecognitionAction.Ambiguous;
        var reason = action switch
        {
            RecognitionAction.Convert when englishWordCandidate =>
                "KnownEnglishWordCandidate",
            RecognitionAction.Convert when shortWordCandidate =>
                "ShortWordCandidate",
            RecognitionAction.Convert when knownWordCandidate =>
                "KnownWordCandidate",
            RecognitionAction.Convert when contextualCandidate =>
                "ContextualCandidate",
            RecognitionAction.Convert => "HeuristicCandidate",
            RecognitionAction.Keep when knownWordCollision =>
                "KnownWordCollision",
            RecognitionAction.Keep when knownOriginalWord =>
                "KnownOriginalWord",
            RecognitionAction.Keep => "OriginalCandidate",
            _ when conflictingStructuralEvidence =>
                "ConflictingStructuralEvidence",
            _ when !meetsReplacementThreshold =>
                "ReplacementScoreBelowThreshold",
            _ => "ScoreDifferenceBelowThreshold"
        };
        var confidence = action switch
        {
            RecognitionAction.Convert => replacementScore,
            RecognitionAction.Keep => originalScore,
            _ => Math.Max(originalScore, replacementScore)
        };

        return new CorrectionDecision(
            action,
            original,
            replacement,
            targetLanguage,
            OriginalScore: originalScore,
            ReplacementScore: replacementScore,
            Confidence: confidence,
            reason,
            classification,
            OriginalHeuristicScore: originalHeuristicScore,
            ReplacementHeuristicScore: replacementHeuristicScore,
            OriginalNGramScore: originalNGramScore,
            ReplacementNGramScore: replacementNGramScore,
            OriginalFrequencyScore: originalFrequencyScore,
            ReplacementFrequencyScore: replacementFrequencyScore)
        {
            OriginalIsKnownWord = originalAnalysis.IsKnownWord,
            ReplacementIsKnownWord = replacementAnalysis.IsKnownWord,
            DiagnosticEvidence =
#if BETA_DIAGNOSTICS
                new RecognitionDecisionEvidence(
                originalAnalysis.IsKnownWord, replacementAnalysis.IsKnownWord,
                minimumReplacementScore, minimumScoreDifference,
                _recognitionPolicy.ContextualCandidate,
                _recognitionPolicy.KnownWordCandidate,
                _recognitionPolicy.StandaloneLayoutKeyCandidate,
                _settings.MinimumReplacementScore is not null ||
                _settings.MinimumScoreDifference is not null)
#else
                null
#endif
        };
    }

    private static CorrectionDecision CreateExcludedDecision(
        TokenClassification classification,
        string reason) =>
        new(
            RecognitionAction.Keep,
            classification.CoreWord,
            classification.CoreWord,
            DetectedLanguage.Unknown,
            OriginalScore: 0,
            ReplacementScore: 0,
            Confidence: 0,
            reason,
            classification,
            OriginalHeuristicScore: 0,
            ReplacementHeuristicScore: 0,
            OriginalNGramScore: 0,
            ReplacementNGramScore: 0,
            OriginalFrequencyScore: 0,
            ReplacementFrequencyScore: 0);

    private static DetectedLanguage DetectLanguage(string value)
    {
        var hasEnglish = value.Any(character =>
            character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        var hasRussian = value.Any(character =>
            character is 'Ё' or 'ё'
            or >= 'А' and <= 'Я'
            or >= 'а' and <= 'я');

        return (hasEnglish, hasRussian) switch
        {
            (true, false) => DetectedLanguage.English,
            (false, true) => DetectedLanguage.Russian,
            _ => DetectedLanguage.Unknown
        };
    }
}
