using System.Text;

namespace LanguageSwitcher.Core.Input;

/// <summary>
/// Накапливает один токен до пробельного разделителя для распознавания
/// URL, email, путей и идентификаторов. История фразы не хранится.
/// </summary>
public sealed class AnalysisTokenBuffer
{
    private readonly StringBuilder _currentToken = new();
    private int _firstLiteralPunctuation = -1;
    private int _completedLiteralPunctuation = -1;
    private int _completedLength;

    public string CurrentToken => _currentToken.ToString();

    public bool HasContent => _currentToken.Length > 0;

    private readonly Stack<(int Offset, char Alternative)> _sentenceKeys = new();

    public char? LastKeyAlternative =>
        _sentenceKeys.TryPeek(out var key) && key.Offset == _currentToken.Length - 1
            ? key.Alternative : null;

    public void Append(char character) => Append(character, literalPunctuation: false);

    public void Append(char character, bool literalPunctuation, char? physicalAlternative = null)
    {
        if (!char.IsWhiteSpace(character))
        {
            if (!literalPunctuation && physicalAlternative is { } alternative &&
                (character is '.' or ',' or '?' or '!' || alternative is '.' or ',' or '?' or '!'))
                _sentenceKeys.Push((_currentToken.Length, alternative));
            _completedLiteralPunctuation = -1;
            if (literalPunctuation && _firstLiteralPunctuation < 0)
            {
                _firstLiteralPunctuation = _currentToken.Length;
            }
            _currentToken.Append(character);
        }
    }

    public void Backspace()
    {
        if (_currentToken.Length > 0)
        {
            if (LastKeyAlternative.HasValue) _sentenceKeys.Pop();
            _currentToken.Length--;
            if (_firstLiteralPunctuation >= _currentToken.Length)
            {
                _firstLiteralPunctuation = -1;
            }
        }
    }

    public string? Complete() => Complete(out _);

    public string? Complete(out int literalPunctuationIndex)
    {
        _sentenceKeys.Clear();
        literalPunctuationIndex = _firstLiteralPunctuation;
        _completedLiteralPunctuation = _firstLiteralPunctuation;
        _completedLength = _currentToken.Length;
        _firstLiteralPunctuation = -1;
        if (_currentToken.Length == 0)
        {
            return null;
        }

        var token = _currentToken.ToString();
        _currentToken.Clear();
        return token;
    }

    public void ReopenAfterSpace(string word)
    {
        RestoreWord(word, GetLiteralPunctuationIndex(word.Length, afterSpace: true), afterSpace: false);
    }

    public int GetLiteralPunctuationIndex(int wordLength, bool afterSpace)
    {
        var index = afterSpace ? _completedLiteralPunctuation : _firstLiteralPunctuation;
        var length = afterSpace ? _completedLength : _currentToken.Length;
        // The manual word buffer can keep only a suffix of the analysis token.
        // If they differ, retain the guard without asserting a precise position.
        return index < 0 || length == wordLength ? index : 0;
    }

    public void RestoreWord(string word, int literalPunctuationIndex, bool afterSpace)
    {
        Reset();
        var index = (uint)literalPunctuationIndex < (uint)word.Length
            ? literalPunctuationIndex : -1;
        if (afterSpace)
        {
            _completedLength = word.Length;
            _completedLiteralPunctuation = index;
        }
        else
        {
            for (var offset = 0; offset < word.Length; offset++)
            {
                Append(word[offset], literalPunctuation: offset == index);
            }
        }
    }

    public void Reset()
    {
        _sentenceKeys.Clear();
        _currentToken.Clear();
        _firstLiteralPunctuation = -1;
        _completedLiteralPunctuation = -1;
    }
}
