using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Core.LanguageData;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Keeps only the languages of the two most recent confidently understood
/// tokens in the current input field. Alternating languages make the hint
/// neutral, so context cannot force intentionally mixed text into one layout.
/// </summary>
public sealed class RecentLanguageContext
{
    private readonly FrequencyLexicon _russianShortWords;
    private DetectedLanguage _previous;
    private DetectedLanguage _latest;

    public RecentLanguageContext(IRecognitionDataProvider? dataProvider = null)
    {
        using var reader = (dataProvider ?? EmbeddedRecognitionDataProvider.Instance)
            .OpenShortWordLexicon(DetectedLanguage.Russian);
        _russianShortWords = FrequencyLexicon.Load(reader);
    }

    public DetectedLanguage PreferredLanguage => _latest switch
    {
        DetectedLanguage.Unknown => DetectedLanguage.Unknown,
        _ when _previous == DetectedLanguage.Unknown => _latest,
        _ when _previous == _latest => _latest,
        _ => DetectedLanguage.Unknown
    };

    public void Observe(CorrectionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var language = decision.Action == RecognitionAction.Convert
            ? decision.TargetLanguage
            : decision.Action == RecognitionAction.Keep &&
              (decision.Classification.Kind == TokenKind.NormalWord ||
               decision.Classification.Kind == TokenKind.TooShort &&
               _russianShortWords.Contains(decision.Original))
                ? DetectExclusiveAlphabet(decision.Original)
                : DetectedLanguage.Unknown;

        if (language == DetectedLanguage.Unknown)
        {
            return;
        }

        _previous = _latest;
        _latest = language;
    }

    public void Reset()
    {
        _previous = DetectedLanguage.Unknown;
        _latest = DetectedLanguage.Unknown;
    }

    private static DetectedLanguage DetectExclusiveAlphabet(string value)
    {
        var hasEnglish = false;
        var hasRussian = false;

        foreach (var character in value)
        {
            hasEnglish |= character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z';
            hasRussian |= character is 'Ё' or 'ё'
                or >= 'А' and <= 'Я'
                or >= 'а' and <= 'я';

            if (hasEnglish && hasRussian)
            {
                return DetectedLanguage.Unknown;
            }
        }

        return (hasEnglish, hasRussian) switch
        {
            (true, false) => DetectedLanguage.English,
            (false, true) => DetectedLanguage.Russian,
            _ => DetectedLanguage.Unknown
        };
    }
}
