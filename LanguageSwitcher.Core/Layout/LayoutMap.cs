using System.Collections.ObjectModel;

namespace LanguageSwitcher.Core.Layout;

/// <summary>
/// Соответствие символов стандартных раскладок English QWERTY и Russian ЙЦУКЕН.
/// </summary>
public static class LayoutMap
{
    private const string EnglishUnshifted =
        "`1234567890-=qwertyuiop[]\\asdfghjkl;'zxcvbnm,./";

    private const string RussianUnshifted =
        "ё1234567890-=йцукенгшщзхъ\\фывапролджэячсмитьбю.";

    private const string EnglishShifted =
        "~!@#$%^&*()_+QWERTYUIOP{}|ASDFGHJKL:\"ZXCVBNM<>?";

    private const string RussianShifted =
        "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪ/ФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";

    public static IReadOnlyDictionary<char, char> EnglishToRussian { get; } =
        CreateMap(EnglishUnshifted + EnglishShifted, RussianUnshifted + RussianShifted);

    public static IReadOnlyDictionary<char, char> RussianToEnglish { get; } =
        CreateMap(RussianUnshifted + RussianShifted, EnglishUnshifted + EnglishShifted);

    internal static bool AreEnglishKeysForRussianLetters(string text)
    {
        foreach (var character in text)
            if (!IsEnglishKeyForRussianLetter(character)) return false;
        return true;
    }

    public static bool IsEnglishKeyForRussianLetter(char character) =>
        EnglishToRussian.TryGetValue(character, out var mappedCharacter) &&
        IsRussianLetter(mappedCharacter);

    private static IReadOnlyDictionary<char, char> CreateMap(string source, string target)
    {
        if (source.Length != target.Length)
        {
            throw new InvalidOperationException("Строки раскладок должны иметь одинаковую длину.");
        }

        var map = new Dictionary<char, char>(source.Length);

        for (var index = 0; index < source.Length; index++)
        {
            map[source[index]] = target[index];
        }

        return new ReadOnlyDictionary<char, char>(map);
    }

    private static bool IsRussianLetter(char character) =>
        character is 'Ё' or 'ё'
        or >= 'А' and <= 'Я'
        or >= 'а' and <= 'я';
}
