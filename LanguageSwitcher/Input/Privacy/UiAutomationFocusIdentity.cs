namespace LanguageSwitcher.Input.Privacy;

internal static class UiAutomationFocusIdentity
{
    public static string? Create(
        nint nativeWindowHandle,
        int controlTypeId,
        string? automationId,
        IReadOnlyList<int>? runtimeId) =>
        Create(nativeWindowHandle, controlTypeId, automationId, runtimeId, out _);

    public static string? Create(
        nint nativeWindowHandle,
        int controlTypeId,
        string? automationId,
        IReadOnlyList<int>? runtimeId,
        out string? runtimeKey)
    {
        var runtimeIdText = runtimeId is { Count: > 0 }
            ? string.Join('.', runtimeId)
            : null;
        runtimeKey = runtimeIdText is null
            ? null
            : $"{nativeWindowHandle:X}:{controlTypeId:X}:{runtimeIdText}";

        if (!string.IsNullOrWhiteSpace(automationId))
        {
            // Modern web editors can recreate their accessibility element
            // while the user is typing. AutomationId represents the logical
            // field and is normally stable across those runtime-id changes.
            return $"uia:auto:{nativeWindowHandle:X}:" +
                   $"{controlTypeId:X}:{automationId.Trim()}";
        }

        return runtimeIdText is null
            ? null
            : $"uia:runtime:{nativeWindowHandle:X}:{runtimeIdText}";
    }
}
