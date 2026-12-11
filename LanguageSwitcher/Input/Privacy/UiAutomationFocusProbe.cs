using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace LanguageSwitcher.Input.Privacy;

internal sealed class UiAutomationFocusProbe : IDisposable
{
    private static readonly TimeSpan ProbeTimeout =
        TimeSpan.FromMilliseconds(150);

    private readonly BlockingCollection<ProbeRequest> _requests = new(1);
    private readonly Thread _worker;
    private RuntimeFallback? _previousFallback;
    private bool _disposed;

    public UiAutomationFocusProbe()
    {
        _worker = new Thread(ProcessRequests)
        {
            IsBackground = true,
            Name = "LanguageSwitcher.UIAutomation"
        };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    public async ValueTask<InputPrivacyResult> CheckAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var completion = new TaskCompletionSource<InputPrivacyResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new ProbeRequest(keyboardEvent, completion);

        if (!_requests.TryAdd(request))
        {
            return InputPrivacyResult.Unknown("UiAutomationBusy");
        }

        try
        {
            return await completion.Task.WaitAsync(
                ProbeTimeout,
                cancellationToken);
        }
        catch (TimeoutException)
        {
            return InputPrivacyResult.Unknown("UiAutomationTimeout");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return InputPrivacyResult.Unknown("UiAutomationTimeout");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _requests.CompleteAdding();
        if (_worker.Join(TimeSpan.FromMilliseconds(100)))
        {
            _requests.Dispose();
        }
    }

    private void ProcessRequests()
    {
        foreach (var request in _requests.GetConsumingEnumerable())
        {
            InputPrivacyResult result;

            try
            {
                result = Probe(request.KeyboardEvent);
            }
            catch (ElementNotAvailableException)
            {
                result = InputPrivacyResult.Unknown(
                    "UiAutomationElementUnavailable");
            }
            catch (InvalidOperationException)
            {
                result = InputPrivacyResult.Unknown(
                    "UiAutomationInvalidOperation");
            }
            catch (COMException)
            {
                result = InputPrivacyResult.Unknown(
                    "UiAutomationComFailure");
            }
            catch (UnauthorizedAccessException)
            {
                result = InputPrivacyResult.Unknown(
                    "UiAutomationAccessDenied");
            }
            catch (Exception)
            {
                result = InputPrivacyResult.Unknown(
                    "UiAutomationUnexpectedFailure");
            }

            request.Completion.TrySetResult(result);
        }
    }

    private InputPrivacyResult Probe(KeyboardEvent keyboardEvent)
    {
        // AutomationElement stays on this worker. Only the exact prior safe
        // observation may be revalidated; a failed check must not leave it cached.
        var previous = _previousFallback;
        _previousFallback = null;
        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return InputPrivacyResult.Unknown(
                "ForegroundChangedBeforeUiAutomation");
        }

        var element = AutomationElement.FocusedElement;
        if (element is null)
        {
            return InputPrivacyResult.Unknown("NoUiAutomationFocus");
        }

        var controlTypeId = element.Current.ControlType?.Id ?? 0;
        if (IsDefinitelyNotEditableControlType(controlTypeId))
        {
            return InputPrivacyResult.NotEditable(
                $"UiAutomationNotEditable:{controlTypeId}");
        }

        var passwordValue = element.GetCurrentPropertyValue(
            AutomationElement.IsPasswordProperty,
            ignoreDefaultValue: true);

        if (passwordValue == AutomationElement.NotSupported)
        {
            return InputPrivacyResult.Unknown(
                "UiAutomationPasswordPropertyUnavailable");
        }

        var isPassword = passwordValue is true;
        var runtimeId = element.GetRuntimeId();
        var nativeWindowHandle = element.Current.NativeWindowHandle;
        var automationId = element.Current.AutomationId;

        var focusId = UiAutomationFocusIdentity.Create(
            nativeWindowHandle,
            controlTypeId,
            automationId,
            runtimeId,
            out var runtimeKey);
        if (focusId is null)
        {
            return InputPrivacyResult.Unknown(
                "UiAutomationFocusIdentityUnavailable");
        }

        var identity = new InputFocusIdentity(
            keyboardEvent.ForegroundWindow,
            keyboardEvent.InputTargetWindow,
            keyboardEvent.ForegroundProcessId,
            focusId);

        InputFocusIdentity? continuedFrom = null;
        if (!isPassword && previous is not null && !string.IsNullOrWhiteSpace(automationId))
        {
            continuedFrom = ConfirmPromotion(
                keyboardEvent, previous.Identity, previous.RuntimeKey, runtimeKey,
                automationId.Trim(), id => StillFocusedWithId(previous.Element, id));
        }

        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return InputPrivacyResult.Unknown(
                "ForegroundChangedAfterUiAutomation");
        }

        if (isPassword)
        {
            return new InputPrivacyResult(
                InputPrivacyState.Password,
                identity,
                "UiAutomationIsPassword");
        }

        if (runtimeKey is not null && string.IsNullOrWhiteSpace(automationId))
            _previousFallback = new RuntimeFallback(identity, runtimeKey, element);

        return new InputPrivacyResult(InputPrivacyState.Safe, identity, "UiAutomationSafe")
        {
            ContinuedFromUiAutomationFocus = continuedFrom
        };
    }

    internal static InputFocusIdentity? ConfirmPromotion(
        KeyboardEvent keyboardEvent,
        InputFocusIdentity previous,
        string? previousRuntimeKey,
        string? currentRuntimeKey,
        string automationId,
        Func<string, bool> revalidatePreviousElement)
    {
        if (currentRuntimeKey is null ||
            !string.Equals(previousRuntimeKey, currentRuntimeKey, StringComparison.Ordinal) ||
            !InputContextTracker.MatchesNativeContext(keyboardEvent, previous))
            return null;

        // Runtime IDs can be reused. Ask the previous element itself whether
        // it still owns focus and now reports the new AutomationId.
        try { return revalidatePreviousElement(automationId) ? previous : null; }
        catch (Exception exception) when (exception is ElementNotAvailableException or
            InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool StillFocusedWithId(AutomationElement element, string automationId) =>
        element.GetCurrentPropertyValue(AutomationElement.HasKeyboardFocusProperty, true) is true &&
        element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false &&
        string.Equals(element.Current.AutomationId?.Trim(), automationId, StringComparison.Ordinal) &&
        element.GetCurrentPropertyValue(AutomationElement.HasKeyboardFocusProperty, true) is true;

    private sealed record RuntimeFallback(
        InputFocusIdentity Identity, string RuntimeKey, AutomationElement Element);

    internal static bool IsDefinitelyNotEditableControlType(
        int controlTypeId) =>
        controlTypeId == ControlType.Button.Id ||
        controlTypeId == ControlType.CheckBox.Id ||
        controlTypeId == ControlType.DataItem.Id ||
        controlTypeId == ControlType.Header.Id ||
        controlTypeId == ControlType.HeaderItem.Id ||
        controlTypeId == ControlType.Hyperlink.Id ||
        controlTypeId == ControlType.Image.Id ||
        controlTypeId == ControlType.List.Id ||
        controlTypeId == ControlType.ListItem.Id ||
        controlTypeId == ControlType.Menu.Id ||
        controlTypeId == ControlType.MenuBar.Id ||
        controlTypeId == ControlType.MenuItem.Id ||
        controlTypeId == ControlType.ProgressBar.Id ||
        controlTypeId == ControlType.RadioButton.Id ||
        controlTypeId == ControlType.ScrollBar.Id ||
        controlTypeId == ControlType.Separator.Id ||
        controlTypeId == ControlType.Slider.Id ||
        controlTypeId == ControlType.StatusBar.Id ||
        controlTypeId == ControlType.Tab.Id ||
        controlTypeId == ControlType.TabItem.Id ||
        controlTypeId == ControlType.Text.Id ||
        controlTypeId == ControlType.Thumb.Id ||
        controlTypeId == ControlType.TitleBar.Id ||
        controlTypeId == ControlType.ToolBar.Id ||
        controlTypeId == ControlType.ToolTip.Id ||
        controlTypeId == ControlType.Tree.Id ||
        controlTypeId == ControlType.TreeItem.Id ||
        controlTypeId == ControlType.Window.Id;

    private sealed record ProbeRequest(
        KeyboardEvent KeyboardEvent,
        TaskCompletionSource<InputPrivacyResult> Completion);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
