using LanguageSwitcher.Core.Layout;

namespace LanguageSwitcher.Core.Input;

/// <summary>
/// Remembers at most three adjacent short tokens from the current input field.
/// It never reads text back from the target application.
/// </summary>
public sealed class ShortPhraseBuffer
{
    public const int MaximumShortWordCount = 3;

    private readonly List<string> _shortWords =
        new(MaximumShortWordCount);
    private bool _blockedUntilAnchor;

    public bool HasPendingWords => _shortWords.Count > 0;

    public ShortPhrasePrefix? CompleteToken(
        string token,
        char? trailingCharacter,
        bool suppressPhrase = false)
    {
        ArgumentNullException.ThrowIfNull(token);

        if (trailingCharacter != ' ' || token.Length == 0)
        {
            Reset();
            return null;
        }

        var isShortToken = IsShortEnglishLayoutToken(token);
        if (suppressPhrase)
        {
            _shortWords.Clear();
            // Do not reuse a partial suffix after an excluded short word.
            _blockedUntilAnchor = isShortToken;
            return null;
        }

        if (isShortToken)
        {
            if (_blockedUntilAnchor)
            {
                return null;
            }

            if (_shortWords.Count == MaximumShortWordCount)
            {
                _shortWords.Clear();
                _blockedUntilAnchor = true;
                return null;
            }

            _shortWords.Add(token);
            return null;
        }

        if (_blockedUntilAnchor || _shortWords.Count == 0)
        {
            Reset();
            return null;
        }

        var prefix = new ShortPhrasePrefix(_shortWords.ToArray());
        Reset();
        return prefix;
    }

    public void Reset()
    {
        _shortWords.Clear();
        _blockedUntilAnchor = false;
    }

    private static bool IsShortEnglishLayoutToken(string token) =>
        token.Length is >= 1 and <= 2 &&
        token.All(LayoutMap.IsEnglishKeyForRussianLetter);
}

public sealed record ShortPhrasePrefix(IReadOnlyList<string> ShortWords)
{
    public int CharacterCount =>
        ShortWords.Sum(word => word.Length) + ShortWords.Count - 1;

    public string Text => string.Join(' ', ShortWords);
}
