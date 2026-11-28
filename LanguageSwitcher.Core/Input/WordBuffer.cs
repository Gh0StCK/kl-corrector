using System.Text;

namespace LanguageSwitcher.Core.Input;

/// <summary>
/// Хранит только текущее слово и последнее слово перед одним разделителем.
/// Полная история пользовательского ввода не накапливается.
/// </summary>
public sealed class WordBuffer
{
    private readonly StringBuilder _currentWord = new();
    private readonly StringBuilder _currentPhysicalAlternative = new();
    private CorrectionCandidate? _lastCompletedWord;
    private bool _physicalAlternativeValid;
    private Layout.LayoutConversionDirection _physicalAlternativeDirection;

    public string CurrentWord => _currentWord.ToString();

    public int CurrentWordLength => _currentWord.Length;

    public bool HasContent =>
        _currentWord.Length > 0 || _lastCompletedWord is not null;

    public void Append(char character) =>
        Append(
            character,
            physicalAlternative: null,
            Layout.LayoutConversionDirection.None);

    public void Append(
        char character,
        char? physicalAlternative,
        Layout.LayoutConversionDirection physicalDirection)
    {
        if (_currentWord.Length == 0)
        {
            _lastCompletedWord = null;
            _currentPhysicalAlternative.Clear();
            _physicalAlternativeValid = physicalAlternative.HasValue;
            _physicalAlternativeDirection =
                Layout.LayoutConversionDirection.None;
        }

        _currentWord.Append(character);
        if (!_physicalAlternativeValid || !physicalAlternative.HasValue)
        {
            _currentPhysicalAlternative.Clear();
            _physicalAlternativeValid = false;
            _physicalAlternativeDirection =
                Layout.LayoutConversionDirection.None;
            return;
        }

        if (physicalDirection != Layout.LayoutConversionDirection.None)
        {
            if (_physicalAlternativeDirection ==
                Layout.LayoutConversionDirection.None)
            {
                _physicalAlternativeDirection = physicalDirection;
            }
            else if (_physicalAlternativeDirection != physicalDirection)
            {
                _currentPhysicalAlternative.Clear();
                _physicalAlternativeValid = false;
                _physicalAlternativeDirection =
                    Layout.LayoutConversionDirection.None;
                return;
            }
        }

        _currentPhysicalAlternative.Append(physicalAlternative.Value);
    }

    public void Backspace()
    {
        if (_currentWord.Length > 0)
        {
            _currentWord.Length--;
            if (_physicalAlternativeValid &&
                _currentPhysicalAlternative.Length > 0)
            {
                _currentPhysicalAlternative.Length--;
            }

            if (_currentWord.Length == 0)
            {
                ResetCurrentAlternative();
            }
            return;
        }

        // Если пользователь удалил единственный разделитель, курсор снова
        // находится сразу после последнего завершённого слова.
        if (_lastCompletedWord is not null)
        {
            _currentWord.Append(_lastCompletedWord.Text);
            if (_lastCompletedWord.PhysicalAlternative is { } alternative)
            {
                _currentPhysicalAlternative.Append(alternative);
                _physicalAlternativeValid = true;
                _physicalAlternativeDirection =
                    _lastCompletedWord.PhysicalAlternativeDirection;
            }
            else
            {
                ResetCurrentAlternative();
            }
            _lastCompletedWord = null;
        }
    }

    public CorrectionCandidate? Complete(char trailingCharacter)
    {
        if (_currentWord.Length == 0)
        {
            _lastCompletedWord = null;
            return null;
        }

        _lastCompletedWord = new CorrectionCandidate(
            _currentWord.ToString(),
            trailingCharacter,
            GetCurrentPhysicalAlternative(),
            _physicalAlternativeDirection);

        _currentWord.Clear();
        ResetCurrentAlternative();
        return _lastCompletedWord;
    }

    public CorrectionCandidate? GetCorrectionCandidate()
    {
        if (_currentWord.Length > 0)
        {
            return new CorrectionCandidate(
                _currentWord.ToString(),
                null,
                GetCurrentPhysicalAlternative(),
                _physicalAlternativeDirection);
        }

        return _lastCompletedWord;
    }

    public void ApplyCorrection(
        CorrectionCandidate previousCandidate,
        string replacement)
    {
        ArgumentNullException.ThrowIfNull(previousCandidate);
        ArgumentNullException.ThrowIfNull(replacement);

        _currentWord.Clear();
        ResetCurrentAlternative();
        var reversePhysicalAlternative = string.Equals(
            previousCandidate.PhysicalAlternative,
            replacement,
            StringComparison.Ordinal)
            ? previousCandidate.Text
            : null;
        var reversePhysicalDirection =
            previousCandidate.PhysicalAlternativeDirection switch
            {
                Layout.LayoutConversionDirection.EnglishToRussian =>
                    Layout.LayoutConversionDirection.RussianToEnglish,
                Layout.LayoutConversionDirection.RussianToEnglish =>
                    Layout.LayoutConversionDirection.EnglishToRussian,
                _ => Layout.LayoutConversionDirection.None
            };
        if (previousCandidate.TrailingCharacter.HasValue)
        {
            _lastCompletedWord = new CorrectionCandidate(
                replacement,
                previousCandidate.TrailingCharacter,
                reversePhysicalAlternative,
                reversePhysicalDirection);
            return;
        }

        _lastCompletedWord = null;
        _currentWord.Append(replacement);
        if (reversePhysicalAlternative is not null)
        {
            _currentPhysicalAlternative.Append(reversePhysicalAlternative);
            _physicalAlternativeValid = true;
            _physicalAlternativeDirection = reversePhysicalDirection;
        }
    }

    public void Reset()
    {
        _currentWord.Clear();
        _lastCompletedWord = null;
        ResetCurrentAlternative();
    }

    private string? GetCurrentPhysicalAlternative() =>
        _physicalAlternativeValid &&
        _currentPhysicalAlternative.Length == _currentWord.Length
            ? _currentPhysicalAlternative.ToString()
            : null;

    private void ResetCurrentAlternative()
    {
        _currentPhysicalAlternative.Clear();
        _physicalAlternativeValid = false;
        _physicalAlternativeDirection =
            Layout.LayoutConversionDirection.None;
    }
}
