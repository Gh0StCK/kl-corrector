namespace LanguageSwitcher.Core.Layout;

/// <summary>
/// Преобразует текст между физически соответствующими клавишами
/// English QWERTY и Russian ЙЦУКЕН.
/// </summary>
public sealed class LayoutMapper
{
    /// <summary>
    /// Автоматически определяет направление по буквам исходного текста
    /// и преобразует поддерживаемые символы.
    /// </summary>
    public string ConvertLayout(string text) =>
        ConvertLayout(text, DetectDirection(text));

    /// <summary>
    /// Обрабатывает явное исправление выделения, включая десятичный разделитель
    /// без запроса смены раскладки, если выделено только число.
    /// </summary>
    public string ConvertSelection(string text, out LayoutConversionDirection direction)
    {
        direction = DetectDirection(text);
        return direction == LayoutConversionDirection.None
            ? ToggleDecimalSeparator(text)
            : ConvertLayout(text, direction);
    }

    internal string ConvertLayout(string text, LayoutConversionDirection direction) =>
        direction switch
        {
            LayoutConversionDirection.EnglishToRussian => ConvertToRussian(text),
            LayoutConversionDirection.RussianToEnglish => ConvertToEnglish(text),
            _ => text
        };

    private static string ToggleDecimalSeparator(string text)
    {
        var digits = text.AsSpan();
        if (!digits.IsEmpty && digits[0] is '+' or '-')
        {
            digits = digits[1..];
        }

        var separator = digits.IndexOfAny('.', ',');
        if (separator <= 0 || separator == digits.Length - 1)
        {
            return text;
        }

        var integer = digits[..separator];
        var fraction = digits[(separator + 1)..];
        // A single group such as 1,000 or 12.345 may be a thousands group.
        if ((integer.Length <= 3 && fraction.Length == 3) ||
            integer.IndexOfAnyExceptInRange('0', '9') >= 0 ||
            fraction.IndexOfAnyExceptInRange('0', '9') >= 0)
        {
            return text;
        }

        var original = digits[separator];
        return text.Replace(original, original == '.' ? ',' : '.');
    }

    public string ConvertToRussian(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert(text, LayoutMap.EnglishToRussian);
    }

    public string ConvertToEnglish(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert(text, LayoutMap.RussianToEnglish);
    }

    public LayoutConversionDirection DetectDirection(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var englishLetters = 0;
        var russianLetters = 0;
        LayoutConversionDirection firstDetected = LayoutConversionDirection.None;

        foreach (var character in text)
        {
            if (IsEnglishLetter(character))
            {
                englishLetters++;
                firstDetected = firstDetected == LayoutConversionDirection.None
                    ? LayoutConversionDirection.EnglishToRussian
                    : firstDetected;
            }
            else if (IsRussianLetter(character))
            {
                russianLetters++;
                firstDetected = firstDetected == LayoutConversionDirection.None
                    ? LayoutConversionDirection.RussianToEnglish
                    : firstDetected;
            }
        }

        if (englishLetters == 0 && russianLetters == 0)
        {
            return LayoutConversionDirection.None;
        }

        if (englishLetters == russianLetters)
        {
            return firstDetected;
        }

        return englishLetters > russianLetters
            ? LayoutConversionDirection.EnglishToRussian
            : LayoutConversionDirection.RussianToEnglish;
    }

    private static string Convert(string text, IReadOnlyDictionary<char, char> map)
    {
        if (text.Length == 0)
        {
            return text;
        }

        return string.Create(text.Length, (text, map), static (result, state) =>
        {
            for (var index = 0; index < result.Length; index++)
            {
                var character = state.text[index];
                result[index] = state.map.TryGetValue(character, out var replacement)
                    ? replacement
                    : character;
            }
        });
    }

    private static bool IsEnglishLetter(char character) =>
        character is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsRussianLetter(char character) =>
        character is 'Ё' or 'ё'
        or >= 'А' and <= 'Я'
        or >= 'а' and <= 'я';
}
