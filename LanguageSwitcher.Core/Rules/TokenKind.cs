namespace LanguageSwitcher.Core.Rules;

public enum TokenKind
{
    NormalWord,
    UserRule,
    UserExcludedWord,
    TooShort,
    ContainsDigits,
    Url,
    Email,
    FilePath,
    CodeOrCommand,
    MixedIdentifier,
    MixedAlphabet,
    NonWord
}
