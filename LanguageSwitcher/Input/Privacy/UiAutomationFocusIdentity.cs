namespace LanguageSwitcher.Input.Privacy;

internal static class UiAutomationFocusIdentity
{
    public static string? Create(
        nint nativeWindowHandle,
        int controlTypeId,
        string? automationId,
        IReadOnlyList<int>? runtimeId)
    {
        if (!string.IsNullOrWhiteSpace(automationId))
        {
            // Modern web editors can recreate their accessibility element
            // while the user is typing. AutomationId represents the logical
            // field and is normally stable across those runtime-id changes.
            return $"uia:auto:{nativeWindowHandle:X}:" +
                   $"{controlTypeId:X}:{automationId.Trim()}";
        }

        if (runtimeId is null || runtimeId.Count == 0)
        {
            return null;
        }

        return $"uia:runtime:{nativeWindowHandle:X}:" +
               string.Join('.', runtimeId);
    }
}
