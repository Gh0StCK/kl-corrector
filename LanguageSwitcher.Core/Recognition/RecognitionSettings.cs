namespace LanguageSwitcher.Core.Recognition;

public sealed record RecognitionSettings(
    int? MinimumWordLength = null,
    double? MinimumReplacementScore = null,
    double? MinimumScoreDifference = null);
