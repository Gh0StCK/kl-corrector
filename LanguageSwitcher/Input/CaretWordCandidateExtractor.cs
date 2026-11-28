using LanguageSwitcher.Core.Input;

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
