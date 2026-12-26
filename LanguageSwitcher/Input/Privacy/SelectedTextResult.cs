namespace LanguageSwitcher.Input.Privacy;

internal static class SelectedTextLimits
{
    public const int MaximumLength = 16_384;
}

internal enum SelectedTextState
{
    Success,
    NoSelection,
    Unsupported,
    TooLong,
    MultiLine,
    Unavailable,
    Protected
}

internal sealed record SelectedTextResult(
    SelectedTextState State,
    string Text,
    string Evidence)
{
    public static SelectedTextResult Failure(
        SelectedTextState state,
        string evidence) =>
        new(state, string.Empty, evidence);
}
