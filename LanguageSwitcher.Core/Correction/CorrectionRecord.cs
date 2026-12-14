using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Core.Correction;

public sealed record CorrectionRecord(
    string OriginalToken,
    string ReplacementToken,
    char TrailingCharacter,
    DetectedLanguage SourceLanguage,
    DetectedLanguage TargetLanguage,
    nint ForegroundWindow,
    nint InputTargetWindow,
    DateTimeOffset CreatedAt,
    bool IsSoftLineBreak = false,
    bool IsUserRule = false,
    bool IsPhraseCorrection = false)
{
    public int OriginalLiteralPunctuationIndex { get; init; } = -1;
    public int ReplacementLiteralPunctuationIndex { get; init; } = -1;
}
