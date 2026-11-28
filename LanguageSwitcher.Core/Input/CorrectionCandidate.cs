namespace LanguageSwitcher.Core.Input;

/// <summary>
/// Слово непосредственно перед курсором и необязательный завершающий символ.
/// </summary>
public sealed record CorrectionCandidate(
    string Text,
    char? TrailingCharacter,
    string? PhysicalAlternative = null,
    Layout.LayoutConversionDirection PhysicalAlternativeDirection =
        Layout.LayoutConversionDirection.None)
{
    public int CharactersToDelete => Text.Length + (TrailingCharacter.HasValue ? 1 : 0);
}
