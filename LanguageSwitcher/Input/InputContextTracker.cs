using LanguageSwitcher.Input.Privacy;

namespace LanguageSwitcher.Input;

internal enum InputContextObservation
{
    Same,
    Promoted,
    Changed,
    Invalid
}

internal sealed class InputContextTracker
{
    public InputFocusIdentity? Current { get; private set; }

    public InputContextObservation Observe(
        KeyboardEvent keyboardEvent,
        InputFocusIdentity focusIdentity,
        InputFocusIdentity? continuedFrom = null)
    {
        ArgumentNullException.ThrowIfNull(keyboardEvent);
        ArgumentNullException.ThrowIfNull(focusIdentity);

        if (!MatchesNativeContext(keyboardEvent, focusIdentity))
        {
            Reset();
            return InputContextObservation.Invalid;
        }

        var observation = Current == focusIdentity
            ? InputContextObservation.Same
            : InputContextObservation.Changed;
        // A newly available AutomationId may identify the same element. Only
        // promote from the fallback, never bridge two distinct AutomationIds.
        if (observation == InputContextObservation.Changed && Current is { } previous &&
            ReferenceEquals(continuedFrom, previous) &&
            MatchesNativeContext(keyboardEvent, previous) &&
            previous.FocusId.StartsWith("uia:runtime:", StringComparison.Ordinal) &&
            focusIdentity.FocusId.StartsWith("uia:auto:", StringComparison.Ordinal))
            observation = InputContextObservation.Promoted;

        Current = focusIdentity;
        return observation;
    }

    public void Reset() => Current = null;

    public static bool MatchesNativeContext(
        KeyboardEvent keyboardEvent,
        InputFocusIdentity focusIdentity) =>
        focusIdentity.ForegroundWindow == keyboardEvent.ForegroundWindow &&
        focusIdentity.InputTargetWindow == keyboardEvent.InputTargetWindow &&
        focusIdentity.ForegroundProcessId ==
        keyboardEvent.ForegroundProcessId;
}
