namespace LanguageSwitcher.Core.Recognition;

public sealed record LanguageAnalysis(
    LanguageScore Combined,
    LanguageScore Heuristic,
    LanguageScore NGram,
    LanguageScore Frequency);
