using LanguageSwitcher.Input.Privacy;

namespace LanguageSwitcher.Input;

internal enum InputContextObservation
{
    Same,
    Changed,
    Invalid
}

internal sealed class InputContextTracker
{
    public InputFocusIdentity? Current { get; private set; }

    public InputContextObservation Observe(
        KeyboardEvent keyboardEvent,
        InputFocusIdentity focusIdentity)
    {
        ArgumentNullException.ThrowIfNull(keyboardEvent);
        ArgumentNullException.ThrowIfNull(focusIdentity);

        if (!MatchesNativeContext(keyboardEvent, focusIdentity))
        {
            Current = null;
            return InputContextObservation.Invalid;
        }

        if (Current == focusIdentity)
        {
            return InputContextObservation.Same;
        }

        Current = focusIdentity;
        return InputContextObservation.Changed;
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
