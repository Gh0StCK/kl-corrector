using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;
using LanguageSwitcher.Settings;

namespace LanguageSwitcher.Input;

public sealed partial class GlobalInputController
{
    internal const long AutomaticAccessNotificationDelayMilliseconds =
        15_000;

    private readonly Dictionary<uint, long>
        _lastAutomaticAccessNotificationByProcess = [];
    private string? _blockedContextKey;

    private async ValueTask<InputPrivacyResult?> CheckInputContextAsync(
        KeyboardEvent keyboardEvent)
    {
        var processName = GetProcessName(
            keyboardEvent.ForegroundProcessId);
        _diagnosticLog.RecognitionJournal.SetApplication(processName);
        var applicationMode = _settingsStore.Current.GetApplicationMode(
            processName);

        if (applicationMode == ApplicationCorrectionMode.Disabled)
        {
            BlockInputContext(
                "ApplicationDisabled",
                "ApplicationProfile",
                processName);
            return null;
        }

        var privacyResult = await _privacyGuard.CheckAsync(
            keyboardEvent,
            _cancellation.Token);

        if (privacyResult.State == InputPrivacyState.Password)
        {
            BlockInputContext(
                "PasswordField",
                privacyResult.Evidence,
                processName);
            return null;
        }

        var application =
            _foregroundApplicationService.GetApplicationIdentity(
                keyboardEvent.ForegroundProcessId);
        var decision = application is null
            ? null
            : _settingsStore.Current.GetUnverifiedInputDecision(
                application.ProcessName,
                application.ExecutablePath);

        if (CanUseExplicitlyAllowedInput(privacyResult, decision))
        {
            privacyResult = CreateExplicitlyAllowedPrivacyResult(
                keyboardEvent,
                privacyResult.Evidence);
            ClearBlockedContext();
            return privacyResult;
        }

        if (!CanProcessPrivacyResult(privacyResult))
        {
            if (privacyResult.State == InputPrivacyState.NotEditable)
            {
                if (decision is null &&
                    application is not null &&
                    ShouldRequestApplicationAccess(
                        privacyResult,
                        keyboardEvent.HotkeyCommand != HotkeyCommand.None))
                {
                    NotifyUnverifiedInputContext(
                        application,
                        privacyResult.Evidence,
                        isExplicitCommand: true);
                }

                BlockInputContext(
                    "NotEditableControl",
                    privacyResult.Evidence,
                    processName);
                return null;
            }

            if (decision is null &&
                application is not null &&
                ShouldRequestApplicationAccess(
                    privacyResult,
                    keyboardEvent.HotkeyCommand != HotkeyCommand.None))
            {
                NotifyUnverifiedInputContext(
                    application,
                    privacyResult.Evidence,
                    keyboardEvent.HotkeyCommand != HotkeyCommand.None);
            }

            BlockInputContext(
                "PrivacyUnknown",
                privacyResult.Evidence,
                processName);
            return null;
        }

        ClearBlockedContext();

        return privacyResult;
    }

    internal static bool CanProcessPrivacyResult(
        InputPrivacyResult privacyResult)
    {
        ArgumentNullException.ThrowIfNull(privacyResult);
        return privacyResult.State == InputPrivacyState.Safe &&
               privacyResult.FocusIdentity is not null;
    }

    internal static bool CanUseExplicitlyAllowedInput(
        InputPrivacyResult privacyResult,
        UnverifiedInputDecision? decision)
    {
        ArgumentNullException.ThrowIfNull(privacyResult);
        return privacyResult.State is
                   InputPrivacyState.Safe or
                   InputPrivacyState.Unknown or
                   InputPrivacyState.NotEditable &&
               decision == UnverifiedInputDecision.Allowed;
    }

    internal static bool ShouldRequestApplicationAccess(
        InputPrivacyResult privacyResult,
        bool isExplicitCommand)
    {
        ArgumentNullException.ThrowIfNull(privacyResult);
        if (privacyResult.State == InputPrivacyState.NotEditable)
        {
            return isExplicitCommand;
        }

        return privacyResult.State == InputPrivacyState.Unknown &&
               !IsTransientPrivacyFailure(privacyResult.Evidence);
    }

    private static bool IsTransientPrivacyFailure(string evidence) =>
        evidence is
            "UiAutomationBusy" or
            "UiAutomationTimeout" or
            "ForegroundChangedBeforeUiAutomation" or
            "ForegroundChangedAfterUiAutomation" or
            "UiAutomationElementUnavailable" or
            "UiAutomationInvalidOperation" or
            "UiAutomationComFailure" or
            "UiAutomationUnexpectedFailure";

    private static InputPrivacyResult CreateExplicitlyAllowedPrivacyResult(
        KeyboardEvent keyboardEvent,
        string evidence) =>
        new(
            InputPrivacyState.Unknown,
            new InputFocusIdentity(
                keyboardEvent.ForegroundWindow,
                keyboardEvent.InputTargetWindow,
                keyboardEvent.ForegroundProcessId,
                $"allowed-native:{keyboardEvent.ForegroundWindow:X}:" +
                $"{keyboardEvent.InputTargetWindow:X}:" +
                $"{keyboardEvent.ForegroundProcessId}"),
            $"UserAllowed:{evidence}");

    private void ClearBlockedContext()
    {
        if (_blockedContextKey is null)
        {
            return;
        }

        _blockedContextKey = null;
        _diagnosticLog.Info("InputContextAllowed");
    }

    private void NotifyUnverifiedInputContext(
        ForegroundApplicationIdentity application,
        string evidence,
        bool isExplicitCommand)
    {
        var now = Environment.TickCount64;
        _lastAutomaticAccessNotificationByProcess.TryGetValue(
            application.ProcessId,
            out var lastAutomaticNotification);
        if (!ShouldNotifyUnverifiedInput(
                isExplicitCommand,
                now,
                lastAutomaticNotification == 0
                    ? null
                    : lastAutomaticNotification))
        {
            return;
        }

        if (!isExplicitCommand)
        {
            if (_lastAutomaticAccessNotificationByProcess.Count >= 256)
            {
                _lastAutomaticAccessNotificationByProcess.Clear();
            }

            _lastAutomaticAccessNotificationByProcess[
                application.ProcessId] = now;
        }

        try
        {
            UnverifiedInputContextBlocked?.Invoke(
                new UnverifiedInputContext(
                    application,
                    evidence,
                    isExplicitCommand));
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error(
                "UnverifiedInputNotificationFailed",
                exception);
        }
    }

    internal static bool ShouldNotifyUnverifiedInput(
        bool isExplicitCommand,
        long now,
        long? lastAutomaticHint) =>
        isExplicitCommand ||
        lastAutomaticHint is null ||
        now - lastAutomaticHint.Value >=
        AutomaticAccessNotificationDelayMilliseconds;

    private async ValueTask<bool> CanInjectAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        InputFocusIdentity? expectedFocus,
        string operation)
    {
        var privacyResult = await CheckInputContextAsync(keyboardEvent);
        if (!IsInputEventFromCurrentRun(inputEvent))
        {
            ResetInputState("InputRunChangedBeforeInjection");
            _diagnosticLog.Warning("InputInjectionCancelled", new
            {
                Operation = operation,
                Reason = "InputRunChanged"
            });
            return false;
        }

        if (privacyResult?.FocusIdentity is null ||
            expectedFocus is null)
        {
            return false;
        }

        if (privacyResult.FocusIdentity != expectedFocus)
        {
            ResetInputState("FocusChangedBeforeInjection");
            _diagnosticLog.Warning("InputInjectionCancelled", new
            {
                Operation = operation,
                Reason = "FocusIdentityChanged"
            });
            return false;
        }

        if (!InputContextTracker.MatchesNativeContext(
                keyboardEvent,
                privacyResult.FocusIdentity))
        {
            ResetInputState("PrivacyContextChangedBeforeInjection");
            _diagnosticLog.Warning("InputInjectionCancelled", new
            {
                Operation = operation,
                Reason = "PrivacyNativeContextChanged"
            });
            return false;
        }

        var activeContext = KeyboardLayoutService.GetActiveContext();
        if (activeContext.ForegroundWindow != keyboardEvent.ForegroundWindow ||
            activeContext.InputTargetWindow != keyboardEvent.InputTargetWindow ||
            activeContext.ForegroundProcessId != keyboardEvent.ForegroundProcessId)
        {
            ResetInputState("InputContextChangedBeforeInjection");
            _diagnosticLog.Warning("InputInjectionCancelled", new
            {
                Operation = operation,
                Reason = "NativeInputContextChanged"
            });
            return false;
        }

        return true;
    }

    private void BlockInputContext(
        string reason,
        string evidence,
        string? processName)
    {
        ResetInputState(
            reason,
            preserveIncompleteTokenSuppression: true);

        var contextKey = string.Concat(
            reason,
            ":",
            processName ?? string.Empty);
        if (string.Equals(
                _blockedContextKey,
                contextKey,
                StringComparison.Ordinal))
        {
            return;
        }

        _blockedContextKey = contextKey;
        _diagnosticLog.Info("InputContextBlocked", new
        {
            Reason = reason,
            Evidence = evidence,
            Application = processName
        });
    }
}
