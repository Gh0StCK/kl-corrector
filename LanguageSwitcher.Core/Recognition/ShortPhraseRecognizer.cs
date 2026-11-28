using LanguageSwitcher.Core.Correction;
using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Extends an already confident English-key-to-Russian correction with one or
/// three preceding short words. It cannot create an anchor decision itself.
/// </summary>
public sealed class ShortPhraseRecognizer
{
    private readonly LayoutMapper _layoutMapper = new();
    private readonly FrequencyLexicon _russianShortWords;

    public ShortPhraseRecognizer(
        IRecognitionDataProvider? dataProvider = null)
    {
        var provider =
            dataProvider ?? EmbeddedRecognitionDataProvider.Instance;
        using var reader = provider.OpenShortWordLexicon(
            DetectedLanguage.Russian);
        _russianShortWords = FrequencyLexicon.Load(reader);
    }

    public int ShortWordCount => _russianShortWords.EntryCount;

    public ShortPhraseCorrection? Evaluate(
        ShortPhrasePrefix? prefix,
        string anchorToken,
        CorrectionDecision anchorDecision)
    {
        ArgumentNullException.ThrowIfNull(anchorToken);
        ArgumentNullException.ThrowIfNull(anchorDecision);

        if (prefix is null ||
            prefix.ShortWords.Count is < 1 or >
                ShortPhraseBuffer.MaximumShortWordCount ||
            anchorToken.Length < 3 ||
            !anchorDecision.ShouldCorrect ||
            anchorDecision.TargetLanguage != DetectedLanguage.Russian ||
            anchorDecision.Classification.Kind != TokenKind.NormalWord ||
            anchorDecision.Original.Length == 0 ||
            anchorDecision.Original.Any(character =>
                !LayoutMap.IsEnglishKeyForRussianLetter(character)))
        {
            return null;
        }

        var convertedShortWords = new string[prefix.ShortWords.Count];
        for (var index = 0; index < prefix.ShortWords.Count; index++)
        {
            var source = prefix.ShortWords[index];
            if (source.Length is < 1 or > 2 ||
                source.Any(character =>
                    !LayoutMap.IsEnglishKeyForRussianLetter(character)))
            {
                return null;
            }

            var converted = _layoutMapper.ConvertToRussian(source);
            if (!_russianShortWords.Contains(converted))
            {
                return null;
            }

            convertedShortWords[index] = converted;
        }

        var replacementAnchor = CorrectionTextComposer.ReplaceCore(
            anchorToken,
            anchorDecision.Original,
            anchorDecision.Replacement);
        var originalText = string.Concat(
            prefix.Text,
            " ",
            anchorToken);
        var replacementText = string.Concat(
            string.Join(' ', convertedShortWords),
            " ",
            replacementAnchor);

        return new ShortPhraseCorrection(
            originalText,
            replacementText,
            originalText.Length + 1);
    }
}

public sealed record ShortPhraseCorrection(
    string OriginalText,
    string ReplacementText,
    int CharactersToReplace);
