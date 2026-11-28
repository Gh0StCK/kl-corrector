namespace LanguageSwitcher.Input;

internal readonly record struct InputStreamEvent(
    KeyboardEvent? KeyboardEvent,
    string? BoundaryReason,
    long RunGeneration,
    long Sequence,
    long BoundaryGeneration)
{
    public static InputStreamEvent FromKeyboard(
        KeyboardEvent keyboardEvent,
        long runGeneration = 0,
        long sequence = 0,
        long boundaryGeneration = 0) =>
        new(
            keyboardEvent ??
            throw new ArgumentNullException(nameof(keyboardEvent)),
            BoundaryReason: null,
            runGeneration,
            sequence,
            boundaryGeneration);

    public static InputStreamEvent Boundary(
        string reason,
        long runGeneration = 0,
        long sequence = 0,
        long boundaryGeneration = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new InputStreamEvent(
            KeyboardEvent: null,
            reason,
            runGeneration,
            sequence,
            boundaryGeneration);
    }
}
