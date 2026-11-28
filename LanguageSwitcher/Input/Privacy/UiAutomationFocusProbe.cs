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

    private static InputPrivacyResult Probe(KeyboardEvent keyboardEvent)
    {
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

        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return InputPrivacyResult.Unknown(
                "ForegroundChangedAfterUiAutomation");
        }

        var focusId = UiAutomationFocusIdentity.Create(
            nativeWindowHandle,
            controlTypeId,
            automationId,
            runtimeId);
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

        return isPassword
            ? new InputPrivacyResult(
                InputPrivacyState.Password,
                identity,
                "UiAutomationIsPassword")
            : new InputPrivacyResult(
                InputPrivacyState.Safe,
                identity,
                "UiAutomationSafe");
    }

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
