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
    public string ConvertLayout(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return DetectDirection(text) switch
        {
            LayoutConversionDirection.EnglishToRussian => ConvertToRussian(text),
            LayoutConversionDirection.RussianToEnglish => ConvertToEnglish(text),
            _ => text
        };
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
