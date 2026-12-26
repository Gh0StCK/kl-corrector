using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace LanguageSwitcher.Input.Privacy;

/// <summary>
/// Reads the current UI Automation text selection without copying user text
/// through the Windows clipboard or clipboard history.
/// </summary>
internal sealed class UiAutomationSelectionProbe : IDisposable
{
    private static readonly TimeSpan ProbeTimeout =
        TimeSpan.FromMilliseconds(150);

    private readonly BlockingCollection<ProbeRequest> _requests = new(1);
    private readonly Thread _worker;
    private bool _disposed;

    public UiAutomationSelectionProbe()
    {
        _worker = new Thread(ProcessRequests)
        {
            IsBackground = true,
            Name = "LanguageSwitcher.UIAutomationSelection"
        };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    public ValueTask<SelectedTextResult> ReadAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken)
        => QueueProbeAsync(
            keyboardEvent,
            ProbeKind.Selection,
            cancellationToken);

    public ValueTask<SelectedTextResult> ReadTextBeforeCaretAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken)
        => QueueProbeAsync(
            keyboardEvent,
            ProbeKind.TextBeforeCaret,
            cancellationToken);

    private async ValueTask<SelectedTextResult> QueueProbeAsync(
        KeyboardEvent keyboardEvent,
        ProbeKind kind,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var completion = new TaskCompletionSource<SelectedTextResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new ProbeRequest(
            keyboardEvent,
            kind,
            completion);
        if (!_requests.TryAdd(request))
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "UiAutomationSelectionBusy");
        }

        try
        {
            return await completion.Task.WaitAsync(
                ProbeTimeout,
                cancellationToken);
        }
        catch (TimeoutException)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "UiAutomationSelectionTimeout");
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "UiAutomationSelectionTimeout");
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
        if (_worker.Join(TimeSpan.FromMilliseconds(200)))
        {
            _requests.Dispose();
        }
    }

    private void ProcessRequests()
    {
        foreach (var request in _requests.GetConsumingEnumerable())
        {
            SelectedTextResult result;
            try
            {
                result = request.Kind switch
                {
                    ProbeKind.Selection =>
                        ProbeSelection(request.KeyboardEvent),
                    ProbeKind.TextBeforeCaret =>
                        ProbeTextBeforeCaret(request.KeyboardEvent),
                    _ => SelectedTextResult.Failure(
                        SelectedTextState.Unavailable,
                        "UiAutomationTextProbeKindUnavailable")
                };
            }
            catch (ElementNotAvailableException)
            {
                result = SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "UiAutomationSelectionElementUnavailable");
            }
            catch (InvalidOperationException)
            {
                result = SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "UiAutomationSelectionInvalidOperation");
            }
            catch (COMException)
            {
                result = SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "UiAutomationSelectionComFailure");
            }
            catch (UnauthorizedAccessException)
            {
                result = SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "UiAutomationSelectionAccessDenied");
            }
            catch (Exception)
            {
                result = SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "UiAutomationSelectionUnexpectedFailure");
            }

            request.Completion.TrySetResult(result);
        }
    }

    private static SelectedTextResult ProbeSelection(
        KeyboardEvent keyboardEvent)
    {
        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "ForegroundChangedBeforeSelectionProbe");
        }

        var element = AutomationElement.FocusedElement;
        if (element is null)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "NoUiAutomationSelectionFocus");
        }

        var passwordValue = element.GetCurrentPropertyValue(
            AutomationElement.IsPasswordProperty,
            ignoreDefaultValue: true);
        if (passwordValue == AutomationElement.NotSupported ||
            passwordValue is true)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "SelectionFieldNotSafe");
        }

        if (!element.TryGetCurrentPattern(
                TextPattern.Pattern,
                out var patternObject) ||
            patternObject is not TextPattern textPattern)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unsupported,
                "UiAutomationTextPatternUnavailable");
        }

        var ranges = textPattern.GetSelection();
        if (ranges.Length != 1)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "UiAutomationSelectionRangeCount");
        }

        var text = ranges[0].GetText(
            SelectedTextLimits.MaximumLength + 1);
        if (text.Length == 0)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "UiAutomationSelectionEmpty");
        }

        if (text.Length > SelectedTextLimits.MaximumLength)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.TooLong,
                "UiAutomationSelectionTooLong");
        }

        if (text.Contains('\r') || text.Contains('\n'))
        {
            return SelectedTextResult.Failure(
                SelectedTextState.MultiLine,
                "UiAutomationSelectionIsMultiLine");
        }

        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "ForegroundChangedAfterSelectionProbe");
        }

        return new SelectedTextResult(
            SelectedTextState.Success,
            text,
            "UiAutomationSelection");
    }

    private static SelectedTextResult ProbeTextBeforeCaret(
        KeyboardEvent keyboardEvent)
    {
        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "ForegroundChangedBeforeCaretProbe");
        }

        var element = AutomationElement.FocusedElement;
        if (element is null)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "NoUiAutomationCaretFocus");
        }

        var passwordValue = element.GetCurrentPropertyValue(
            AutomationElement.IsPasswordProperty,
            ignoreDefaultValue: true);
        if (passwordValue is not false)
        {
            return SelectedTextResult.Failure(
                passwordValue is true ? SelectedTextState.Protected : SelectedTextState.Unsupported,
                "CaretFieldNotSafe");
        }

        if (!element.TryGetCurrentPattern(
                TextPattern.Pattern,
                out var patternObject) ||
            patternObject is not TextPattern textPattern)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unsupported,
                "UiAutomationCaretTextPatternUnavailable");
        }

        var ranges = textPattern.GetSelection();
        if (ranges.Length != 1)
        {
            return SelectedTextResult.Failure(
                ranges.Length == 0 ? SelectedTextState.Unsupported : SelectedTextState.NoSelection,
                "UiAutomationCaretRangeCount");
        }

        var caret = ranges[0];
        if (caret.GetText(1).Length != 0)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "UiAutomationCaretHasSelection");
        }

        var lookbehind = caret.Clone();
        if (lookbehind.MoveEndpointByUnit(
                TextPatternRangeEndpoint.Start,
                TextUnit.Character,
                -CaretWordCandidateExtractor.MaximumLookbehindLength) == 0)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "UiAutomationCaretAtStart");
        }

        var text = lookbehind.GetText(
            CaretWordCandidateExtractor.MaximumLookbehindLength + 1);
        if (text.Length > CaretWordCandidateExtractor.MaximumLookbehindLength)
        {
            return SelectedTextResult.Failure(SelectedTextState.TooLong, "CaretRangeTruncated");
        }
        if (text.Length == 0)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "UiAutomationCaretTextEmpty");
        }

        if (GetForegroundWindow() != keyboardEvent.ForegroundWindow)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "ForegroundChangedAfterCaretProbe");
        }

        return new SelectedTextResult(
            SelectedTextState.Success,
            text,
            "UiAutomationCaretText");
    }

    private sealed record ProbeRequest(
        KeyboardEvent KeyboardEvent,
        ProbeKind Kind,
        TaskCompletionSource<SelectedTextResult> Completion);

    private enum ProbeKind
    {
        Selection,
        TextBeforeCaret
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
