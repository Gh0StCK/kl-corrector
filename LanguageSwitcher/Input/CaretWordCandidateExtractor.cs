using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Input.Privacy;

namespace LanguageSwitcher.Input;

/// <summary>
/// Извлекает только одно слово непосредственно слева от каретки. Полученный
/// фрагмент существует лишь во время ручного исправления и не накапливает
/// содержимое поля.
/// </summary>
internal static class CaretWordCandidateExtractor
{
    internal const int MaximumLookbehindLength = 256;
    internal const int MaximumTokenLength = 128;

    internal static CorrectionCandidate? MatchSelection(CorrectionCandidate buffered, SelectedTextResult selection)
    {
        if (selection.State != SelectedTextState.Success) return null;
        var resolved = Resolve(buffered, selection.Text);
        return resolved?.CharactersToDelete == selection.Text.Length ? resolved : null;
    }

    internal static CorrectionCandidate? Resolve(CorrectionCandidate? buffered, SelectedTextResult probe) =>
        probe.State switch
        {
            SelectedTextState.Success => Resolve(buffered, probe.Text),
            SelectedTextState.Unsupported or SelectedTextState.Unavailable => buffered,
            _ => null
        };

    internal static CorrectionCandidate? Resolve(CorrectionCandidate? buffered, string textBeforeCaret)
    {
        var actual = Extract(textBeforeCaret);
        if (buffered is null) return actual;
        if (actual is null || actual.TrailingCharacter != buffered.TrailingCharacter ||
            !actual.Text.EndsWith(buffered.Text, StringComparison.Ordinal)) return null;
        if (actual.Text.Length == buffered.Text.Length) return buffered;

        var preceding = actual.Text[actual.Text.Length - buffered.Text.Length - 1];
        if (char.IsPunctuation(preceding) || char.IsSymbol(preceding)) return buffered;

        // Never expand a suffix across punctuation, a script change or a numeric prefix.
        return actual.Text.All(char.IsAsciiLetter) ||
               actual.Text.All(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') ? actual : null;
    }

    public static CorrectionCandidate? Extract(string textBeforeCaret)
    {
        if (string.IsNullOrEmpty(textBeforeCaret))
        {
            return null;
        }

        var lineStart = Math.Max(
            textBeforeCaret.LastIndexOf('\r'),
            textBeforeCaret.LastIndexOf('\n')) + 1;
        var tokenEnd = textBeforeCaret.Length;
        char? trailingCharacter = null;

        if (textBeforeCaret[^1] == ' ')
        {
            trailingCharacter = ' ';
            tokenEnd--;
            if (tokenEnd <= lineStart ||
                char.IsWhiteSpace(textBeforeCaret[tokenEnd - 1]))
            {
                return null;
            }
        }
        else if (char.IsWhiteSpace(textBeforeCaret[^1]))
        {
            return null;
        }

        var tokenStart = tokenEnd;
        while (tokenStart > lineStart &&
               !char.IsWhiteSpace(textBeforeCaret[tokenStart - 1]))
        {
            tokenStart--;
        }

        var tokenLength = tokenEnd - tokenStart;
        if (tokenLength is <= 0 or > MaximumTokenLength)
        {
            return null;
        }

        return new CorrectionCandidate(
            textBeforeCaret.Substring(tokenStart, tokenLength),
            trailingCharacter);
    }
}
