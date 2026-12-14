namespace LanguageSwitcher.Input.Privacy;

public enum InputPrivacyState
{
    Safe,
    Password,
    NotEditable,
    Unknown
}

public sealed record InputFocusIdentity(
    nint ForegroundWindow,
    nint InputTargetWindow,
    uint ForegroundProcessId,
    string FocusId);

public sealed record InputPrivacyResult(
    InputPrivacyState State,
    InputFocusIdentity? FocusIdentity,
    string Evidence)
{
    // The exact earlier observation that the UIA worker revalidated, not just its ID.
    internal InputFocusIdentity? ContinuedFromUiAutomationFocus { get; init; }

    public static InputPrivacyResult Unknown(string evidence) =>
        new(InputPrivacyState.Unknown, null, evidence);

    public static InputPrivacyResult NotEditable(string evidence) =>
        new(InputPrivacyState.NotEditable, null, evidence);
}
