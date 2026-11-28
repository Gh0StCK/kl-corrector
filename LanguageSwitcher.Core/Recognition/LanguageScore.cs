namespace LanguageSwitcher.Core.Recognition;

public sealed record LanguageScore(
    double Russian,
    double English,
    double Unknown);
