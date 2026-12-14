using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Input;

internal static class KeyboardCharacterTranslator
{
    private const uint VkSpace = 0x20;
    private const uint Vk0 = 0x30;
    private const uint Vk9 = 0x39;
    private const uint VkA = 0x41;
    private const uint VkZ = 0x5A;
    private const uint VkNumpad0 = 0x60;
    private const uint VkNumpad9 = 0x69;
    private const uint VkMultiply = 0x6A;
    private const uint VkAdd = 0x6B;
    private const uint VkSeparator = 0x6C;
    private const uint VkSubtract = 0x6D;
    private const uint VkDecimal = 0x6E;
    private const uint VkDivide = 0x6F;

    public static bool IsTextKey(uint virtualKey) =>
        virtualKey == VkSpace ||
        virtualKey is >= Vk0 and <= Vk9 ||
        virtualKey is >= VkA and <= VkZ ||
        virtualKey is >= VkNumpad0 and <= VkDivide ||
        virtualKey is 0xC0 or 0xBD or 0xBB or 0xDB or 0xDD or
            0xDC or 0xBA or 0xDE or 0xBC or 0xBE or 0xBF;

    public static bool IsNumpadDecimal(uint virtualKey) =>
        virtualKey == VkDecimal;

    public static bool IsNumpadOperator(uint virtualKey) =>
        virtualKey is >= VkMultiply and <= VkDivide;

    public static bool TryTranslate(KeyboardEvent keyboardEvent, out char character)
    {
        var language = KeyboardLayoutService.GetLanguageFromLayout(
            keyboardEvent.KeyboardLayout);
        return TryTranslate(
            keyboardEvent,
            language,
            KeyboardLayoutService.IsPolishLayout(
                keyboardEvent.KeyboardLayout),
            out character);
    }

    public static bool TryTranslateWithAlternative(
        KeyboardEvent keyboardEvent,
        out char character,
        out char? physicalAlternative,
        out LayoutConversionDirection direction)
    {
        var sourceLanguage = KeyboardLayoutService.GetLanguageFromLayout(
            keyboardEvent.KeyboardLayout);
        if (!TryTranslate(
                keyboardEvent,
                sourceLanguage,
                KeyboardLayoutService.IsPolishLayout(
                    keyboardEvent.KeyboardLayout),
                out character))
        {
            physicalAlternative = null;
            direction = LayoutConversionDirection.None;
            return false;
        }

        direction = LayoutConversionDirection.None;
        if (IsNumpadDecimal(keyboardEvent.VirtualKeyCode))
        {
            physicalAlternative = character == ',' ? '.' : ',';
            return true;
        }

        var targetLanguage = sourceLanguage switch
        {
            KeyboardLanguage.Latin => KeyboardLanguage.Russian,
            KeyboardLanguage.Russian => KeyboardLanguage.Latin,
            _ => KeyboardLanguage.Unknown
        };
        if (targetLanguage == KeyboardLanguage.Unknown ||
            !TryTranslate(
                keyboardEvent,
                targetLanguage,
                isPolishLayout: false,
                out var alternative))
        {
            physicalAlternative = null;
            return true;
        }

        physicalAlternative = alternative;
        if (alternative != character)
        {
            direction = sourceLanguage == KeyboardLanguage.Latin
                ? LayoutConversionDirection.EnglishToRussian
                : LayoutConversionDirection.RussianToEnglish;
        }

        return true;
    }

    public static bool TryTranslateAlternative(
        KeyboardEvent keyboardEvent,
        out char character,
        out LayoutConversionDirection direction)
    {
        if (!TryTranslateWithAlternative(
                keyboardEvent,
                out _,
                out var physicalAlternative,
                out direction) ||
            !physicalAlternative.HasValue)
        {
            character = default;
            return false;
        }

        character = physicalAlternative.Value;
        return true;
    }

    private static bool TryTranslate(
        KeyboardEvent keyboardEvent,
        KeyboardLanguage language,
        bool isPolishLayout,
        out char character)
    {
        var virtualKey = keyboardEvent.VirtualKeyCode;
        var shifted = keyboardEvent.Modifiers.HasFlag(KeyboardModifiers.Shift);

        if (virtualKey == VkSpace)
        {
            character = ' ';
            return true;
        }

        if (virtualKey is >= VkA and <= VkZ &&
            language is KeyboardLanguage.Latin or KeyboardLanguage.Russian)
        {
            var englishCharacter = (char)('a' + (int)(virtualKey - VkA));
            character = language == KeyboardLanguage.Russian
                ? LayoutMap.EnglishToRussian[englishCharacter]
                : englishCharacter;

            if (shifted ^ keyboardEvent.CapsLock)
            {
                character = char.ToUpperInvariant(character);
            }

            return true;
        }

        if (virtualKey is >= Vk0 and <= Vk9)
        {
            var index = (int)(virtualKey - Vk0);

            if (!shifted)
            {
                character = "0123456789"[index];
                return true;
            }

            character = language switch
            {
                KeyboardLanguage.Russian => ")!\"№;%:?*("[index],
                _ => ")!@#$%^&*("[index]
            };
            return true;
        }

        if (virtualKey is >= VkNumpad0 and <= VkNumpad9)
        {
            character = (char)('0' + (int)(virtualKey - VkNumpad0));
            return true;
        }

        character = virtualKey switch
        {
            VkMultiply => '*',
            VkAdd => '+',
            VkSeparator => ',',
            VkSubtract => '-',
            VkDecimal => isPolishLayout ? ',' : '.',
            VkDivide => '/',
            _ => default
        };
        if (character != default)
        {
            return true;
        }

        return TryTranslateOemKey(
            virtualKey,
            shifted,
            keyboardEvent.CapsLock,
            language,
            out character);
    }

    private static bool TryTranslateOemKey(
        uint virtualKey,
        bool shifted,
        bool capsLock,
        KeyboardLanguage language,
        out char character)
    {
        var pair = (virtualKey, language) switch
        {
            (0xC0, KeyboardLanguage.Russian) => "ёЁ",
            (0xC0, _) => "`~",
            (0xBD, _) => "-_",
            (0xBB, _) => "=+",
            (0xDB, KeyboardLanguage.Russian) => "хХ",
            (0xDB, _) => "[{",
            (0xDD, KeyboardLanguage.Russian) => "ъЪ",
            (0xDD, _) => "]}",
            (0xDC, KeyboardLanguage.Russian) => "\\/",
            (0xDC, _) => "\\|",
            (0xBA, KeyboardLanguage.Russian) => "жЖ",
            (0xBA, _) => ";:",
            (0xDE, KeyboardLanguage.Russian) => "эЭ",
            (0xDE, _) => "'\"",
            (0xBC, KeyboardLanguage.Russian) => "бБ",
            (0xBC, _) => ",<",
            (0xBE, KeyboardLanguage.Russian) => "юЮ",
            (0xBE, _) => ".>",
            (0xBF, KeyboardLanguage.Russian) => ".,",
            (0xBF, _) => "/?",
            _ => null
        };

        if (pair is null)
        {
            character = default;
            return false;
        }

        var unshifted = pair[0];
        character = char.IsLetter(unshifted)
            ? shifted ^ capsLock
                ? char.ToUpperInvariant(unshifted)
                : char.ToLowerInvariant(unshifted)
            : pair[shifted ? 1 : 0];
        return true;
    }
}
