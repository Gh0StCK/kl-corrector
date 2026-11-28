namespace LanguageSwitcher.Core.Rules;

public sealed record TokenClassification(
    TokenKind Kind,
    bool IsExcluded,
    string CoreWord,
    string Reason);
