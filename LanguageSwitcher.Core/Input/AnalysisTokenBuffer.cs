using System.Text;

namespace LanguageSwitcher.Core.Input;

/// <summary>
/// Накапливает один токен до пробельного разделителя для распознавания
/// URL, email, путей и идентификаторов. История фразы не хранится.
/// </summary>
public sealed class AnalysisTokenBuffer
{
    private readonly StringBuilder _currentToken = new();

    public string CurrentToken => _currentToken.ToString();

    public bool HasContent => _currentToken.Length > 0;

    public void Append(char character)
    {
        if (!char.IsWhiteSpace(character))
        {
            _currentToken.Append(character);
        }
    }

    public void Backspace()
    {
        if (_currentToken.Length > 0)
        {
            _currentToken.Length--;
        }
    }

    public string? Complete()
    {
        if (_currentToken.Length == 0)
        {
            return null;
        }

        var token = _currentToken.ToString();
        _currentToken.Clear();
        return token;
    }

    public void Reset() => _currentToken.Clear();
}
