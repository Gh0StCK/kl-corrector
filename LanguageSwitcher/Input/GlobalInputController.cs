using System.Diagnostics;
using System.Threading.Channels;
using LanguageSwitcher.Core.Correction;
using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;

namespace LanguageSwitcher.Input;

/// <summary>
/// Обрабатывает события hook на отдельном рабочем потоке и хранит не более
/// одного слова, необходимого для ручного исправления.
/// </summary>
public sealed partial class GlobalInputController : IDisposable
{
    private readonly KeyboardHook _keyboardHook = new();
    private readonly PointerHook _pointerHook = new();
    private readonly InputInjector _inputInjector = new();
    private readonly KeyboardLayoutService _layoutService = new();
    private readonly LayoutMapper _layoutMapper = new();
    private readonly WordBuffer _wordBuffer = new();
    private readonly AnalysisTokenBuffer _analysisTokenBuffer = new();
    private readonly ShortPhraseBuffer _shortPhraseBuffer = new();
    private readonly DecisionEngine _decisionEngine = new();
    private readonly ShortPhraseRecognizer _shortPhraseRecognizer = new();
    private readonly RecentLanguageContext _recognitionContext = new();
    private readonly UndoService _undoService = new();
    private readonly ForegroundApplicationService
        _foregroundApplicationService;
    private readonly InputContextTracker _inputContextTracker = new();
    private readonly DiagnosticLog _diagnosticLog;
    private readonly UserSettingsStore _settingsStore;
    private readonly LearningSignalStore _learningSignalStore;
    private readonly LearnedCorrectionResolver _learnedCorrectionResolver;
    private readonly ForegroundApplicationTracker _applicationTracker;
    private readonly IInputPrivacyGuard _privacyGuard;
    private readonly UiAutomationSelectionProbe _selectionProbe = new();
    private readonly Channel<InputStreamEvent> _events =
        Channel.CreateUnbounded<InputStreamEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _inputFence = new();

    private const int InputBacklogWarningThreshold = 64;
    private const int InputBacklogRecoveryThreshold = 16;

    private Task? _worker;
    private int _settingsGeneration;
    private int _processedSettingsGeneration;
    private int _automaticCorrectionsEnabled = 1;
    private long _runGeneration;
    private long _processedRunGeneration;
    private long _latestInputSequence;
    private long _inputBoundaryGeneration;
    private long _queuedInputEventCount;
    private long _nextCorrectionOperationId;
    private int _inputBacklogWarningActive;
    private ManualCorrectionCycle? _manualCorrectionCycle;
    private volatile InputFocusIdentity? _automaticDecisionGateContext;
    private bool _incompleteTokenSuppressed;
    private volatile bool _acceptInput;
    private bool _disposed;

    private readonly record struct InputTransactionObservation(
        bool InputPacketAccepted,
        string Path,
        int DeferredEventCount,
        long ElapsedMicroseconds,
        string? FailureStage = null);

    public GlobalInputController(
        DiagnosticLog diagnosticLog,
        UserSettingsStore settingsStore,
        ForegroundApplicationTracker applicationTracker)
        : this(
            diagnosticLog,
            settingsStore,
            applicationTracker,
            new WindowsInputPrivacyGuard())
    {
    }

    internal GlobalInputController(
        DiagnosticLog diagnosticLog,
        UserSettingsStore settingsStore,
        ForegroundApplicationTracker applicationTracker,
        IInputPrivacyGuard privacyGuard,
        LearningSignalStore? learningSignalStore = null,
        ForegroundApplicationService? foregroundApplicationService = null)
    {
        _diagnosticLog = diagnosticLog
            ?? throw new ArgumentNullException(nameof(diagnosticLog));
        _settingsStore = settingsStore
            ?? throw new ArgumentNullException(nameof(settingsStore));
        _learningSignalStore = learningSignalStore ??
            new LearningSignalStore(
                _diagnosticLog,
                _settingsStore.SettingsDirectory);
        _learnedCorrectionResolver =
            new LearnedCorrectionResolver(_learningSignalStore);
        _applicationTracker = applicationTracker
            ?? throw new ArgumentNullException(nameof(applicationTracker));
        _foregroundApplicationService = foregroundApplicationService ?? new();
        _privacyGuard = privacyGuard
            ?? throw new ArgumentNullException(nameof(privacyGuard));
        _keyboardHook.KeyPressed += OnKeyPressed;
        _keyboardHook.ShouldStartBoundaryDecisionGate =
            ShouldStartBoundaryDecisionGate;
        _keyboardHook.CaptureSpaceRolloverReplayCheck = CaptureSpaceRolloverReplayCheck;
        _keyboardHook.BoundaryDecisionGateFinished +=
            OnBoundaryDecisionGateFinished;
        _keyboardHook.ReadInputContextGeneration =
            () => Volatile.Read(ref _inputBoundaryGeneration);
        _keyboardHook.DeferredInputDiscarded += count =>
        {
            _diagnosticLog.Info("InputDeferredInputDiscarded", new
            {
                Count = count,
                Reason = "InputContextChanged"
            });
            QueueBoundary("DeferredInputContextChanged");
        };
        _pointerHook.PointerPressed += OnPointerPressed;
        _inputInjector.ClipboardRestoreFailed +=
            OnClipboardRestoreFailed;
        _keyboardHook.ResolveHotkey = ResolveHotkey;
        _settingsStore.SettingsChanged += OnSettingsChanged;
    }

    public event Action<string>? StatusChanged;

    public event Action<CorrectionDecision>? AnalysisCompleted;

    public event Action<string>? LastCorrectionChanged;

    public event Action<UnverifiedInputContext>?
        UnverifiedInputContextBlocked;

    internal event Action? ClipboardPublished
    {
        add => _inputInjector.ClipboardPublished += value;
        remove => _inputInjector.ClipboardPublished -= value;
    }

    internal LearningSignalStore LearningSignals => _learningSignalStore;

    internal string CurrentBufferedWord => _wordBuffer.CurrentWord;

    internal string CurrentAnalysisToken => _analysisTokenBuffer.CurrentToken;

    internal CorrectionCandidate? CurrentCorrectionCandidate =>
        _wordBuffer.GetCorrectionCandidate();

    internal bool IncompleteTokenSuppressed =>
        _incompleteTokenSuppressed;

    public bool IsRunning =>
        _acceptInput && _keyboardHook.IsRunning;

    public bool AutomaticCorrectionsEnabled
    {
        get => Volatile.Read(ref _automaticCorrectionsEnabled) == 1;
        set
        {
            lock (_inputFence)
            {
                Interlocked.Exchange(
                    ref _automaticCorrectionsEnabled,
                    value ? 1 : 0);
            }

            QueueBoundary("AutomaticCorrectionModeChanged");
            _diagnosticLog.Info("AutomaticCorrectionModeChanged", new
            {
                Enabled = value
            });
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
        {
            return;
        }

        if (_worker is null || _worker.IsCompleted)
        {
            _worker = Task.Run(ProcessEventsAsync);
        }

        BeginInputRun();

        try
        {
            _pointerHook.Start();
            _keyboardHook.Start();
        }
        catch
        {
            EndInputRun();

            if (_keyboardHook.IsRunning)
            {
                _keyboardHook.Stop();
            }

            if (_pointerHook.IsRunning)
            {
                _pointerHook.Stop();
            }

            throw;
        }

        _diagnosticLog.Info("KeyboardHookStarted");
        StatusChanged?.Invoke(
            $"Глобальный ввод активен. Исправление: " +
            $"{FormatHotkey(_settingsStore.Current.ManualCorrectionHotkey)}.");
    }

    public void Stop()
    {
        if (!IsRunning && !_pointerHook.IsRunning)
        {
            return;
        }

        EndInputRun();
        Exception? stopException = null;

        try
        {
            if (_keyboardHook.IsRunning)
            {
                _keyboardHook.Stop();
            }
        }
        catch (Exception exception)
        {
            stopException = exception;
        }

        try
        {
            if (_pointerHook.IsRunning)
            {
                _pointerHook.Stop();
            }
        }
        catch (Exception exception)
        {
            stopException ??= exception;
        }

        _diagnosticLog.Info("KeyboardHookStopped");
        StatusChanged?.Invoke("Глобальный ввод остановлен.");

        if (stopException is not null)
        {
            throw stopException;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _keyboardHook.KeyPressed -= OnKeyPressed;
        _keyboardHook.ShouldStartBoundaryDecisionGate = null;
        _keyboardHook.CaptureSpaceRolloverReplayCheck = null;
        _keyboardHook.BoundaryDecisionGateFinished -=
            OnBoundaryDecisionGateFinished;
        _pointerHook.PointerPressed -= OnPointerPressed;
        _inputInjector.ClipboardRestoreFailed -=
            OnClipboardRestoreFailed;
        _settingsStore.SettingsChanged -= OnSettingsChanged;
        _diagnosticLog.Info("GlobalInputControllerDisposing");
        EndInputRun();

        try
        {
            if (_keyboardHook.IsRunning)
            {
                _keyboardHook.Stop();
            }
        }
        finally
        {
            _cancellation.Cancel();
            _events.Writer.TryComplete();
            var workerStopped = WaitForWorkerShutdown();
            _keyboardHook.ResolveHotkey = null;
            _keyboardHook.Dispose();
            _pointerHook.Dispose();
            if (workerStopped)
            {
                DisposeWorkerResources();
            }
            else
            {
                _diagnosticLog.Warning("InputWorkerShutdownTimedOut");
                _ = _worker!.ContinueWith(
                    _ => DisposeWorkerResources(),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private bool WaitForWorkerShutdown()
    {
        if (_worker is null)
        {
            return true;
        }

        try
        {
            return _worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException exception)
            when (exception.InnerExceptions.All(inner =>
                inner is OperationCanceledException))
        {
            // Обычное завершение фоновой обработки.
            return true;
        }
    }

    private void DisposeWorkerResources()
    {
        _selectionProbe.Dispose();
        _privacyGuard.Dispose();
        _cancellation.Dispose();
    }

    private void OnKeyPressed(KeyboardEvent keyboardEvent)
    {
        lock (_inputFence)
        {
            if (!_acceptInput)
            {
                return;
            }

            TryQueueInputEvent(InputStreamEvent.FromKeyboard(
                keyboardEvent,
                _runGeneration,
                ++_latestInputSequence,
                _inputBoundaryGeneration));
        }
    }

    private bool ShouldStartBoundaryDecisionGate(
        KeyboardEvent keyboardEvent)
    {
        if (!_acceptInput ||
            !AutomaticCorrectionsEnabled ||
            keyboardEvent.ForegroundProcessId ==
                (uint)Environment.ProcessId)
        {
            return false;
        }

        if (!IsBoundaryDecisionGateTrigger(
                keyboardEvent.VirtualKeyCode,
                keyboardEvent.Modifiers))
        {
            return false;
        }

        var verifiedContext = _automaticDecisionGateContext;
        return verifiedContext is not null &&
               InputContextTracker.MatchesNativeContext(
                   keyboardEvent,
                   verifiedContext);
    }

    internal static bool IsBoundaryDecisionGateTrigger(
        uint virtualKeyCode,
        KeyboardModifiers modifiers) =>
        virtualKeyCode == 0x20 ||
        IsSoftLineBreak(virtualKeyCode, modifiers);

    private SpaceRolloverReplayCheck? CaptureSpaceRolloverReplayCheck(KeyboardEvent keyboardEvent)
    {
        var expectedFocus = _automaticDecisionGateContext;
        if (!_acceptInput || !AutomaticCorrectionsEnabled || expectedFocus is null ||
            !SpaceRolloverReplayCheck.CanHoldInput(expectedFocus) ||
            keyboardEvent.ForegroundProcessId == (uint)Environment.ProcessId ||
            !InputContextTracker.MatchesNativeContext(keyboardEvent, expectedFocus))
            return null;

        return new SpaceRolloverReplayCheck(expectedFocus,
            cancellationToken => _privacyGuard.CheckAsync(keyboardEvent, cancellationToken));
    }

    private void OnBoundaryDecisionGateFinished(bool expired, Exception? failure)
    {
        if (failure is not null)
        {
            _diagnosticLog.Error(
                "BoundaryDecisionGateReleaseFailed",
                failure);
            return;
        }

        if (!expired) return;
        _diagnosticLog.Verbose("BoundaryDecisionGateExpired", new
        {
            TimeoutMilliseconds =
                KeyboardHook.BoundaryDecisionGateTimeoutMilliseconds
        });
    }

    private void OnPointerPressed()
    {
        QueueBoundary("PointerPressed");
    }

    private void OnClipboardRestoreFailed(Exception exception)
    {
        _diagnosticLog.Error("ClipboardRestoreFailed", exception);
        StatusChanged?.Invoke(
            "Текст исправлен, но прежний буфер обмена восстановить не удалось.");
    }

    private async Task ProcessEventsAsync()
    {
        try
        {
            await foreach (var inputEvent in
                _events.Reader.ReadAllAsync(_cancellation.Token))
            {
                try
                {
                    ObserveInputBacklogAfterDequeue();

                    if (_processedRunGeneration != inputEvent.RunGeneration)
                    {
                        ResetInputState("InputRunChanged");
                        _processedRunGeneration = inputEvent.RunGeneration;
                    }

                    if (!IsInputEventFromCurrentRun(inputEvent))
                    {
                        TraceEarlySpace(inputEvent.KeyboardEvent, SpaceTraceStage.StaleRun);
                        if (inputEvent.KeyboardEvent is { IsSpaceRollover: true } staleSpace)
                            _keyboardHook.DiscardSpaceRollover(staleSpace.BoundaryDecisionGateId);
                        continue;
                    }

                    if (inputEvent.BoundaryReason is not null)
                    {
                        ResetInputState(inputEvent.BoundaryReason);
                        continue;
                    }

                    if (inputEvent.KeyboardEvent is not null)
                    {
                        await ProcessEventAsync(
                            inputEvent.KeyboardEvent,
                            inputEvent);
                    }
                }
                finally
                {
                    _keyboardHook.ReleaseBoundaryDecisionGate(
                        inputEvent.KeyboardEvent?
                            .BoundaryDecisionGateId ?? 0);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Обычное завершение рабочего потока.
        }
        catch (Exception exception)
        {
            EndInputRun();
            _diagnosticLog.Error("InputWorkerFailed", exception);
            StatusChanged?.Invoke($"Глобальный ввод остановлен: {exception.Message}");
        }
    }

    internal Task ProcessEventAsync(KeyboardEvent keyboardEvent) =>
        ProcessEventAsync(keyboardEvent, inputEvent: null);

    private async Task ProcessEventAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent)
    {
        using var journalScope = _diagnosticLog.RecognitionJournal.BeginInput();
        var settingsGeneration = Volatile.Read(ref _settingsGeneration);
        if (_processedSettingsGeneration != settingsGeneration)
        {
            ResetInputState("SettingsChanged");
            _processedSettingsGeneration = settingsGeneration;
        }

        if (keyboardEvent.ForegroundProcessId ==
            (uint)Environment.ProcessId)
        {
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.OwnApplication);
            ResetInputState("OwnApplication");
            return;
        }

        if (keyboardEvent.ForegroundWindow == nint.Zero)
        {
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.NoWindow);
            ResetInputState("NoForegroundWindow");
            return;
        }

        if (keyboardEvent.IsRepeatedBoundary ||
            keyboardEvent.IsSpaceRollover && keyboardEvent.BoundaryDecisionGateId == 0)
        {
            var reason = keyboardEvent.IsRepeatedBoundary ? "RepeatedBoundaryKey" : "SpaceRolloverNotProtected";
            TraceEarlySpace(keyboardEvent, keyboardEvent.IsRepeatedBoundary
                ? SpaceTraceStage.RepeatedBoundary : SpaceTraceStage.RolloverNotProtected);
            ResetInputState(reason);
            _diagnosticLog.Info("AutomaticCorrectionSkipped", new
            {
                Reason = reason,
                keyboardEvent.VirtualKeyCode
            });
            return;
        }

        _layoutService.GetLanguage(keyboardEvent.KeyboardLayout);

        if (IsModifierKey(keyboardEvent.VirtualKeyCode))
        {
            return;
        }

        const KeyboardModifiers shortcutModifiers =
            KeyboardModifiers.Control |
            KeyboardModifiers.Alt |
            KeyboardModifiers.Windows;

        if (keyboardEvent.HotkeyCommand == HotkeyCommand.None &&
            (keyboardEvent.Modifiers & shortcutModifiers) != 0)
        {
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.Shortcut);
            InvalidateTransientCorrectionsForUserInput(
                keyboardEvent.VirtualKeyCode);
            LogBufferReset("KeyboardShortcut");
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _shortPhraseBuffer.Reset();
            return;
        }

#if SPACE_TRACE
        var spaceWithoutContext = _incompleteTokenSuppressed ? SpaceTraceStage.IncompleteWord : SpaceTraceStage.EmptyWord;
#endif
        if (TryHandleContextFreeKey(keyboardEvent))
        {
#if SPACE_TRACE
            TraceEarlySpace(keyboardEvent, spaceWithoutContext);
#endif
            return;
        }

        var privacyResult = await CheckInputContextAsync(keyboardEvent);
        if (privacyResult is null)
        {
            if (keyboardEvent.IsSpaceRollover) _keyboardHook.DiscardSpaceRollover(keyboardEvent.BoundaryDecisionGateId);
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.PrivacyRejected);
            ObserveUnprocessedInput(keyboardEvent);
            return;
        }

        if (!IsInputEventFromCurrentRun(inputEvent))
        {
            if (keyboardEvent.IsSpaceRollover) _keyboardHook.DiscardSpaceRollover(keyboardEvent.BoundaryDecisionGateId);
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.StaleRun);
            ResetInputState("StaleInputEvent");
            return;
        }

#if SPACE_TRACE
        if (privacyResult.FocusIdentity!.FocusId.StartsWith("allowed-native:", StringComparison.Ordinal))
            TraceEarlySpace(keyboardEvent, SpaceTraceStage.UnverifiedField);
        else
            keyboardEvent = _diagnosticLog.StartVerifiedSpaceTrace(keyboardEvent);
#endif
        var previousFocusIdentity = _inputContextTracker.Current;
        var contextObservation = _inputContextTracker.Observe(
            keyboardEvent,
            privacyResult.FocusIdentity!,
            privacyResult.ContinuedFromUiAutomationFocus);
        if (contextObservation == InputContextObservation.Invalid)
        {
            if (keyboardEvent.IsSpaceRollover) _keyboardHook.DiscardSpaceRollover(keyboardEvent.BoundaryDecisionGateId);
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.FocusMismatch);
            ResetInputState("PrivacyContextMismatch");
            _diagnosticLog.Warning("InputContextRejected", new
            {
                Reason = "PrivacyContextMismatch",
                ForegroundWindow =
                    $"0x{keyboardEvent.ForegroundWindow:X}",
                InputTargetWindow =
                    $"0x{keyboardEvent.InputTargetWindow:X}"
            });
            return;
        }

        if (contextObservation == InputContextObservation.Promoted &&
            keyboardEvent.IsSpaceRollover && previousFocusIdentity is not null)
        {
            _keyboardHook.UpdateSpaceRolloverAfterConfirmedPromotion(
                keyboardEvent.BoundaryDecisionGateId, previousFocusIdentity, privacyResult.FocusIdentity!);
        }

        if (contextObservation == InputContextObservation.Promoted &&
            (_wordBuffer.HasContent || _analysisTokenBuffer.CurrentToken.Length > 0))
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.FocusPromoted);
            _diagnosticLog.Info("InputFocusIdentityPromoted");
        }

        if (contextObservation == InputContextObservation.Changed)
        {
            if (keyboardEvent.IsSpaceRollover && previousFocusIdentity is not null)
                _keyboardHook.DiscardSpaceRollover(keyboardEvent.BoundaryDecisionGateId);
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.FocusChanged,
                tokenLength: _analysisTokenBuffer.CurrentToken.Length);
            var bufferedLength = _wordBuffer.CurrentWordLength;
            var analysisLength = _analysisTokenBuffer.CurrentToken.Length;
            ResetBufferedInput("InputFocusChanged");
            if (bufferedLength > 0 || analysisLength > 0)
            {
                // A suffix after an unobserved field transition is not a whole word.
                _incompleteTokenSuppressed = true;
                _automaticDecisionGateContext = null;
                _diagnosticLog.Info("InputTokenContinuityLost", new
                {
                    Reason = "InputFocusChangedDuringToken",
                    VirtualKeyCode = keyboardEvent.VirtualKeyCode,
                    BufferedLength = bufferedLength,
                    AnalysisLength = analysisLength,
                    SameNativeContext = previousFocusIdentity is null ? (bool?)null :
                        InputContextTracker.MatchesNativeContext(keyboardEvent, previousFocusIdentity),
                    PreviousIdentityKind = DescribeFocusIdentityKind(previousFocusIdentity),
                    CurrentIdentityKind = DescribeFocusIdentityKind(privacyResult.FocusIdentity)
                });
            }
        }
        _diagnosticLog.RecognitionJournal.SetInputContext(
            privacyResult.FocusIdentity!);

        if (keyboardEvent.HotkeyCommand ==
            HotkeyCommand.ManualCorrection)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.ConsumedAsControl);
            _shortPhraseBuffer.Reset();
            if (ShouldTryAutomaticUndoBeforeManualCorrection(
                    keyboardEvent.HotkeyCommand,
                    _undoService.HasCorrection) &&
                await TryUndoLastAutomaticCorrectionAsync(
                    keyboardEvent,
                    inputEvent))
            {
                return;
            }

#if BREAK_SELECTION
            var focus = _inputContextTracker.Current;
            if (keyboardEvent.Modifiers == KeyboardModifiers.None &&
                focus is not null && SpaceRolloverReplayCheck.CanHoldInput(focus) &&
                InputContextTracker.MatchesNativeContext(keyboardEvent, focus))
            {
                var check = new SpaceRolloverReplayCheck(focus,
                    token => _privacyGuard.CheckAsync(keyboardEvent, token));
                var gate = _keyboardHook.TryBeginWordSelectionGate(keyboardEvent, check);
                if (gate != 0)
                {
                    try
                    {
                        await CorrectLastWordAsync(keyboardEvent with { BoundaryDecisionGateId = gate }, inputEvent, check);
                    }
                    finally { _keyboardHook.ReleaseBoundaryDecisionGate(gate); }
                    return;
                }
            }
#endif
            await CorrectLastWordAsync(keyboardEvent, inputEvent);
            return;
        }

        if (keyboardEvent.HotkeyCommand ==
            HotkeyCommand.SelectionCorrection)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.ConsumedAsControl);
            _shortPhraseBuffer.Reset();
            await CorrectSelectedTextAsync(
                keyboardEvent,
                inputEvent);
            return;
        }

        if (ShouldSuppressIncompleteToken(keyboardEvent))
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.IncompleteWord);
            return;
        }

        var processName = GetProcessName(
            keyboardEvent.ForegroundProcessId);
        var applicationMode = _settingsStore.Current.GetApplicationMode(
            processName);
        var automaticMode =
            applicationMode == ApplicationCorrectionMode.Automatic;
        _automaticDecisionGateContext = automaticMode
            ? privacyResult.FocusIdentity
            : null;

        InvalidateTransientCorrectionsForUserInput(
            keyboardEvent.VirtualKeyCode);

        switch (keyboardEvent.VirtualKeyCode)
        {
            case 0x08: // Backspace
                _shortPhraseBuffer.Reset();
                var reopenCompletedToken =
                    _wordBuffer.CurrentWordLength == 0 &&
                    !_analysisTokenBuffer.HasContent &&
                    _wordBuffer.GetCorrectionCandidate()?.TrailingCharacter == ' ';
                _wordBuffer.Backspace();
                if (automaticMode)
                {
                    if (reopenCompletedToken)
                    {
                        // Both buffers must describe the same on-screen word
                        // after its only trailing space has been removed.
                        _analysisTokenBuffer.ReopenAfterSpace(_wordBuffer.CurrentWord);
                    }
                    else
                    {
                        _analysisTokenBuffer.Backspace();
                    }
                }
                else
                {
                    _analysisTokenBuffer.Reset();
                    _shortPhraseBuffer.Reset();
                }
                return;

            case 0x09: // Tab
            case 0x0D: // Enter
                if (automaticMode)
                {
                    var preserveSoftLineBreak =
                        IsSoftLineBreak(
                            keyboardEvent.VirtualKeyCode,
                            keyboardEvent.Modifiers);
                    await AnalyzeCompletedTokenAsync(
                        keyboardEvent,
                        inputEvent,
                        keyboardEvent.VirtualKeyCode == 0x09 ? "Tab" : "Enter",
                        trailingCharacter: null,
                        allowAutomaticCorrection: false,
                        preserveSoftLineBreak: preserveSoftLineBreak);
                }
                else
                {
                    _analysisTokenBuffer.Reset();
                }
                _wordBuffer.Reset();
                return;

            case 0x1B: // Escape
            case 0x21: // Page Up
            case 0x22: // Page Down
            case 0x23: // End
            case 0x24: // Home
            case 0x25: // Left
            case 0x26: // Up
            case 0x27: // Right
            case 0x28: // Down
            case 0x2D: // Insert
            case 0x2E: // Delete
                LogBufferReset($"NavigationKey:{keyboardEvent.VirtualKeyCode}");
                _wordBuffer.Reset();
                _analysisTokenBuffer.Reset();
                _shortPhraseBuffer.Reset();
                return;
        }

        if (!KeyboardCharacterTranslator.TryTranslateWithAlternative(
                keyboardEvent,
                out var character,
                out var physicalAlternative,
                out var physicalDirection))
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.UnsupportedKey);
            LogBufferReset($"UnsupportedKey:{keyboardEvent.VirtualKeyCode}");
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _shortPhraseBuffer.Reset();
            return;
        }

        if (char.IsWhiteSpace(character))
        {
            LogAndCompleteWord(character, keyboardEvent);
            if (automaticMode)
            {
                await AnalyzeCompletedTokenAsync(
                    keyboardEvent,
                    inputEvent,
                    "Whitespace",
                    character,
                    allowAutomaticCorrection: character == ' ');
            }
            else
            {
                _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.ManualMode);
                _analysisTokenBuffer.Reset();
                _shortPhraseBuffer.Reset();
            }
            return;
        }

        if (automaticMode)
        {
            _analysisTokenBuffer.Append(character,
                literalPunctuation: KeyboardCharacterTranslator.IsNumpadOperator(
                    keyboardEvent.VirtualKeyCode),
                physicalAlternative: physicalAlternative);
        }

        var isNumericDecimal =
            KeyboardCharacterTranslator.IsNumpadDecimal(
                keyboardEvent.VirtualKeyCode) &&
            (_wordBuffer.CurrentWordLength == 0 ||
             _wordBuffer.CurrentWord.All(char.IsDigit));
        var isStandalonePhysicalSymbol =
            _wordBuffer.CurrentWordLength == 0 &&
            !char.IsLetterOrDigit(character) &&
            physicalAlternative.HasValue &&
            physicalAlternative.Value != character;

        if (char.IsLetterOrDigit(character) ||
            LayoutMap.IsEnglishKeyForRussianLetter(character) ||
            isNumericDecimal ||
            isStandalonePhysicalSymbol)
        {
            _wordBuffer.Append(
                character,
                physicalAlternative,
                physicalAlternative.HasValue
                    ? physicalDirection
                    : LayoutConversionDirection.None);
        }
        else
        {
            LogAndCompleteWord(character, keyboardEvent);
        }
    }

    private async Task CorrectLastWordAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        SpaceRolloverReplayCheck? replay = null)
    {
        var candidateIsCurrentWord = _wordBuffer.CurrentWordLength > 0;
        var candidate = _wordBuffer.GetCorrectionCandidate();
#if BREAK_SELECTION
        var bufferedWord = candidate;
#endif
        var candidateSource = candidate is null
            ? "None"
            : candidateIsCurrentWord
                ? "CurrentWord"
                : "CompletedWord";
        string? caretProbeEvidence = null;

        if (candidate is null || candidate.TrailingCharacter is null or ' ')
        {
            var caretText = await _selectionProbe.ReadTextBeforeCaretAsync(
                keyboardEvent,
                _cancellation.Token);
            caretProbeEvidence = caretText.Evidence;
            var resolved = CaretWordCandidateExtractor.Resolve(candidate, caretText);
            if (resolved is null) candidateSource = "None";
            else if (!ReferenceEquals(resolved, candidate)) candidateSource = "CaretWord";
            candidate = resolved;
        }

        var replaceSelection = false;
#if BREAK_SELECTION
        if (replay is not null &&
            candidate is { TrailingCharacter: null or ' ' } &&
            candidate.Text.Length is > 0 and <= CaretWordCandidateExtractor.MaximumTokenLength &&
            (candidate.Text.All(char.IsAsciiLetter) || candidate.Text.All(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё')) &&
            keyboardEvent.Modifiers == KeyboardModifiers.None)
        {
            var boundary = Volatile.Read(ref _inputBoundaryGeneration);
            if (!await CanInjectAsync(keyboardEvent, inputEvent, _inputContextTracker.Current, "SelectPreviousWord"))
                return;
            try
            {
                _inputInjector.CanCommitReplacement = () =>
                {
                    if (!_keyboardHook.IsWordSelectionGateActive(keyboardEvent.BoundaryDecisionGateId)) return false;
                    lock (_inputFence)
                        return CanCommitInjectionLocked(keyboardEvent, inputEvent, false, boundary, true);
                };
                var focusAtSelection = _inputContextTracker.Current;
                var original = bufferedWord ?? candidate;
                replay.BeforeWordReplay = async token =>
                {
                    if (!_keyboardHook.DeferredInputContextIsCurrent) return false;
                    var remaining = await _selectionProbe.ReadAsync(keyboardEvent, token);
                    if (remaining.State == SelectedTextState.NoSelection) return true;
                    if (CaretWordCandidateExtractor.MatchSelection(original, remaining) is null) return false;
                    var current = await _privacyGuard.CheckAsync(keyboardEvent, token);
                    if (current.State != InputPrivacyState.Safe || current.FocusIdentity != focusAtSelection)
                        return false;
                    InputInjector.CollapsePreviousWordSelection(() =>
                        !token.IsCancellationRequested && _keyboardHook.DeferredInputContextIsCurrent);
                    return true;
                };
                var selection = _inputInjector.ReadSelectedTextUsingClipboard(
                    keyboardEvent, keyboardEvent.Modifiers, selectPreviousWord: true);
                if (selection.State == SelectedTextState.NoSelection &&
                    await CanInjectAsync(keyboardEvent, inputEvent, _inputContextTracker.Current, "VerifyWordSelection"))
                    selection = await _selectionProbe.ReadAsync(keyboardEvent, _cancellation.Token);
                var matched = CaretWordCandidateExtractor.MatchSelection(bufferedWord ?? candidate, selection);
                if (matched is null || candidateSource == "CaretWord" && matched.Text != candidate.Text)
                {
                    ResetInputState("UnconfirmedWordSelection");
                    _diagnosticLog.Warning("ManualCorrectionSkipped", new
                    {
                        Reason = "UnconfirmedWordSelection",
                        selection.Evidence,
                        GateActive = _keyboardHook.IsWordSelectionGateActive(keyboardEvent.BoundaryDecisionGateId)
                    });
                    StatusChanged?.Invoke("Проверьте выделение: слово не изменено.");
                    return;
                }
                candidate = matched;
                candidateSource = "SelectedWord";
                replaceSelection = true;
            }
            catch (Exception exception)
            {
                ResetInputState("WordSelectionFailed");
                _diagnosticLog.Error("WordSelectionFailed", exception);
                return;
            }
            finally { _inputInjector.CanCommitReplacement = null; }
        }
#endif
        _diagnosticLog.Info("ManualCorrectionRequested", new
        {
            CandidateAvailable = candidate is not null,
            CandidateSource = candidateSource,
            CandidateLength = candidate?.Text.Length ?? 0,
            HasTrailingCharacter = candidate?.TrailingCharacter.HasValue ?? false,
            CaretProbeEvidence = candidateSource == "CaretWord"
                ? null
                : caretProbeEvidence,
            Word = _diagnosticLog.IncludesUserText ? candidate?.Text : null,
            ForegroundWindow = $"0x{keyboardEvent.ForegroundWindow:X}"
        });

        if (candidate is null)
        {
            _diagnosticLog.Warning("ManualCorrectionSkipped", new
            {
                Reason = "NoCandidate",
                CaretProbeEvidence = caretProbeEvidence
            });
            StatusChanged?.Invoke(
                "Не удалось определить слово перед курсором.");
            return;
        }

        var manualCore = _decisionEngine.ResolveManualConversionCore(
            candidate.Text);
        var direction = _layoutMapper.DetectDirection(manualCore);
        var targetLanguage = KeyboardLanguage.Unknown;
        var sourceKeyboardLanguage = _layoutService.GetLanguage(
            keyboardEvent.KeyboardLayout);
        var correctionSource = direction.ToString();
        var recordManualLearning = false;
        var conversionAvailable = false;
        var learningReplacement = string.Empty;
        var originalLiteralPunctuationIndex = candidateSource is "CaretWord" or "SelectedWord"
            ? -1
            : _analysisTokenBuffer.GetLiteralPunctuationIndex(
                candidate.Text.Length, candidate.TrailingCharacter == ' ');
        var replacementLiteralPunctuationIndex = -1;
        string replacement;

        if (_manualCorrectionCycle is { } manualCycle && manualCycle.TryGetAlternate(
                _inputContextTracker.Current,
                candidate,
                out var alternate,
                out var alternateLayout))
        {
            replacement = alternate;
            targetLanguage = alternateLayout != KeyboardLanguage.Unknown
                ? alternateLayout
                : ToKeyboardLanguage(DetectLanguage(replacement));
            correctionSource = "ManualCycle";
            replacementLiteralPunctuationIndex =
                manualCycle.AlternateLiteralPunctuationIndex;
        }
        else if (_settingsStore.Current.UserPolicy.TryGetReplacement(
                candidate.Text,
                out var userReplacement))
        {
            _manualCorrectionCycle = null;
            replacement = userReplacement;
            targetLanguage = ToKeyboardLanguage(
                DetectLanguage(userReplacement));
            correctionSource = "UserRule";
        }
        else if (!string.Equals(
                     manualCore,
                     candidate.Text,
                     StringComparison.Ordinal) &&
                 _settingsStore.Current.UserPolicy.TryGetReplacement(
                     manualCore,
                     out var coreUserReplacement))
        {
            _manualCorrectionCycle = null;
            replacement = CorrectionTextComposer.ReplaceCore(
                candidate.Text,
                manualCore,
                coreUserReplacement);
            replacementLiteralPunctuationIndex = CorrectionTextComposer.PreservePunctuationIndex(
                candidate.Text, manualCore, coreUserReplacement.Length, originalLiteralPunctuationIndex);
            targetLanguage = ToKeyboardLanguage(
                DetectLanguage(coreUserReplacement));
            correctionSource = "UserRule";
        }
        else if (TryResolvePhysicalManualCorrection(
                     candidate,
                     direction,
                     out var physicalReplacement,
                     out var physicalTargetLanguage))
        {
            _manualCorrectionCycle = null;
            replacement = physicalReplacement;
            replacementLiteralPunctuationIndex = originalLiteralPunctuationIndex;
            targetLanguage = physicalTargetLanguage;
            correctionSource = "PhysicalKey";
            conversionAvailable = true;
        }
        else
        {
            _manualCorrectionCycle = null;
            var replacementCore = _layoutMapper.ConvertLayout(manualCore);
            replacementLiteralPunctuationIndex = CorrectionTextComposer.PreservePunctuationIndex(
                candidate.Text, manualCore, replacementCore.Length, originalLiteralPunctuationIndex);
            replacement = string.Equals(
                manualCore,
                candidate.Text,
                StringComparison.Ordinal)
                ? replacementCore
                : CorrectionTextComposer.ReplaceCore(
                    candidate.Text,
                    manualCore,
                    replacementCore);
            targetLanguage = direction switch
            {
                LayoutConversionDirection.EnglishToRussian =>
                    KeyboardLanguage.Russian,
                LayoutConversionDirection.RussianToEnglish =>
                    KeyboardLanguage.Latin,
                _ => KeyboardLanguage.Unknown
            };
            recordManualLearning =
                direction != LayoutConversionDirection.None;
            conversionAvailable = recordManualLearning;
            learningReplacement = replacementCore;
        }

        _diagnosticLog.RecognitionJournal.RecordReplacement(
            "Manual", candidate.Text, replacement,
            candidate.CharactersToDelete, candidateSource,
            isManualCycle: correctionSource == "ManualCycle");

        if (string.Equals(
                candidate.Text,
                replacement,
                StringComparison.Ordinal) ||
            correctionSource is not ("UserRule" or "ManualCycle") &&
            !conversionAvailable)
        {
            _diagnosticLog.Warning("ManualCorrectionSkipped", new
            {
                Reason = "NoConversionDirection",
                CandidateLength = candidate.Text.Length
            });
            StatusChanged?.Invoke("Последнее слово нельзя преобразовать.");
            return;
        }

        if (!await CanInjectAsync(
                keyboardEvent,
                inputEvent,
                _inputContextTracker.Current,
                "ManualCorrection"))
        {
            _diagnosticLog.Warning("ManualCorrectionSkipped", new
            {
                Reason = "InputContextNotSafe"
            });
            return;
        }

        try
        {
            _diagnosticLog.Info("InputInjectionStarted", new
            {
                candidate.CharactersToDelete,
                ReplacementLength = replacement.Length,
                HasTrailingCharacter = candidate.TrailingCharacter.HasValue,
                Direction = correctionSource,
                Method = InputInjector.MethodName,
                Original = _diagnosticLog.IncludesUserText ? candidate.Text : null,
                Replacement = _diagnosticLog.IncludesUserText ? replacement : null
            });

            var injected = TryInjectCurrentInput(
                keyboardEvent,
                inputEvent,
                requireAutomaticCorrection: false,
                () =>
                {
                    _inputInjector.ReplaceText(
                        replaceSelection ? 0 : candidate.CharactersToDelete,
                        replacement,
                        candidate.TrailingCharacter,
                        keyboardEvent.Modifiers);
#if BREAK_SELECTION
                    if (replay is not null) replay.BeforeWordReplay = null;
#endif
                }, targetLanguage, switchLayoutSoonAfterInput: true);

            if (!injected)
            {
                ResetInputState("InputChangedBeforeManualCorrection");
                _diagnosticLog.Warning("ManualCorrectionSkipped", new
                {
                    Reason = "InputEventNoLongerCurrent"
                });
                return;
            }

            _diagnosticLog.Info("InputInjectionCompleted", new
            {
                candidate.CharactersToDelete,
                ReplacementLength = replacement.Length
            });

            if (targetLanguage != KeyboardLanguage.Unknown)
            {
                _diagnosticLog.Info("LayoutSwitchRequested", new
                {
                    TargetLanguage = targetLanguage.ToString()
                });
            }

            _wordBuffer.ApplyCorrection(candidate, replacement);
            if (candidate.TrailingCharacter is null or ' ')
            {
                _analysisTokenBuffer.RestoreWord(
                    replacement,
                    replacementLiteralPunctuationIndex,
                    afterSpace: candidate.TrailingCharacter == ' ');
            }
            else
            {
                _analysisTokenBuffer.Reset();
            }
            if (recordManualLearning)
            {
                RecordManualCorrectionLearning(
                    manualCore,
                    learningReplacement,
                    direction,
                    keyboardEvent.ForegroundProcessId);
            }
            RememberManualCorrectionCycle(
                candidate,
                replacement,
                targetLanguage,
                sourceKeyboardLanguage,
                originalLiteralPunctuationIndex);
            InvalidateUndo("ManualCorrection");
            LastCorrectionChanged?.Invoke(
                $"{candidate.Text} → {replacement}");
            _diagnosticLog.Info("ManualCorrectionCompleted");
            StatusChanged?.Invoke("Последнее слово исправлено.");
        }
        catch (Exception exception)
        {
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _diagnosticLog.Error("ManualCorrectionFailed", exception, new
            {
                CandidateLength = candidate.Text.Length,
                candidate.CharactersToDelete,
                Direction = correctionSource
            });
            StatusChanged?.Invoke($"Не удалось исправить слово: {exception.Message}");
        }
    }

    private async Task CorrectSelectedTextAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent)
    {
        var selectionBoundaryGeneration = Volatile.Read(ref _inputBoundaryGeneration);
        var primarySelection = await _selectionProbe.ReadAsync(
            keyboardEvent,
            _cancellation.Token);
        var selection = primarySelection;
        var clipboardFallbackUsed = false;

        if (selection.State != SelectedTextState.Success &&
            _inputContextTracker.Current is not null)
        {
            if (!await CanInjectAsync(
                    keyboardEvent,
                    inputEvent,
                    _inputContextTracker.Current,
                    "SelectionClipboardRead"))
            {
                _diagnosticLog.Warning(
                    "SelectionCorrectionSkipped",
                    new { Reason = "InputContextNotSafeBeforeClipboardRead" });
                return;
            }

            try
            {
                _inputInjector.CanCommitReplacement = () =>
                {
                    lock (_inputFence)
                        return CanCommitInjectionLocked(keyboardEvent, inputEvent,
                            requireAutomaticCorrection: false, selectionBoundaryGeneration,
                            requireLatestSequence: true);
                };
                selection =
                    _inputInjector.ReadSelectedTextUsingClipboard(
                        keyboardEvent,
                        keyboardEvent.Modifiers);
                clipboardFallbackUsed = true;
            }
            catch (Exception exception)
            {
                _diagnosticLog.Error(
                    "SelectionClipboardReadFailed",
                    exception);
                StatusChanged?.Invoke(
                    "Не удалось прочитать выделенный текст через буфер обмена.");
                return;
            }
            finally { _inputInjector.CanCommitReplacement = null; }
        }

        _diagnosticLog.Info("SelectionCorrectionRequested", new
        {
            State = selection.State.ToString(),
            SelectionLength = selection.Text.Length,
            selection.Evidence,
            ClipboardFallbackUsed = clipboardFallbackUsed,
            PrimaryEvidence = clipboardFallbackUsed
                ? primarySelection.Evidence
                : null,
            ForegroundWindow =
                $"0x{keyboardEvent.ForegroundWindow:X}",
            Selection = _diagnosticLog.IncludesUserText
                ? selection.Text
                : null
        });

        if (selection.State != SelectedTextState.Success)
        {
            StatusChanged?.Invoke(selection.State switch
            {
                SelectedTextState.NoSelection =>
                    "Нет выделенного текста.",
                SelectedTextState.Unsupported =>
                    "Это поле не поддерживает исправление выделения.",
                SelectedTextState.TooLong =>
                    "Выделено слишком много текста.",
                SelectedTextState.MultiLine =>
                    "Поддерживается только однострочное выделение.",
                _ =>
                    "Не удалось безопасно прочитать выделенный текст."
            });
            return;
        }

        var replacement = _layoutMapper.ConvertSelection(selection.Text, out var direction);
        var changed = !string.Equals(selection.Text, replacement, StringComparison.Ordinal);
        if (changed || direction != LayoutConversionDirection.None)
        {
            _diagnosticLog.RecognitionJournal.RecordReplacement(
                "Selection", selection.Text, replacement, 0, selection.Evidence);
        }

        if (!changed)
        {
            StatusChanged?.Invoke(direction == LayoutConversionDirection.None
                ? "В выделении нет текста или числа, которое можно исправить."
                : "Выделенный текст нельзя преобразовать.");
            return;
        }

        var targetLanguage = direction switch
        {
            LayoutConversionDirection.EnglishToRussian =>
                KeyboardLanguage.Russian,
            LayoutConversionDirection.RussianToEnglish =>
                KeyboardLanguage.Latin,
            _ => KeyboardLanguage.Unknown
        };

        if (!await CanInjectAsync(
                keyboardEvent,
                inputEvent,
                _inputContextTracker.Current,
                "SelectionCorrection"))
        {
            _diagnosticLog.Warning(
                "SelectionCorrectionSkipped",
                new { Reason = "InputContextNotSafe" });
            return;
        }

        try
        {
            var injected = TryInjectCurrentInput(
                keyboardEvent,
                inputEvent,
                requireAutomaticCorrection: false,
                () =>
                {
                    _inputInjector.ReplaceText(
                        charactersToDelete: 0,
                        replacement,
                        trailingCharacter: null,
                        modifiersToNeutralize:
                            keyboardEvent.Modifiers,
                        selectReplacement: true);
                }, targetLanguage, switchLayoutSoonAfterInput: true);
            if (!injected)
            {
                ResetInputState(
                    "InputChangedBeforeSelectionCorrection");
                _diagnosticLog.Warning(
                    "SelectionCorrectionSkipped",
                    new { Reason = "InputEventNoLongerCurrent" });
                return;
            }

            InvalidateUndo("SelectionCorrection");
            InvalidateManualCorrectionCycle("SelectionCorrection");
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            LastCorrectionChanged?.Invoke(
                "Исправлен выделенный текст");
            _diagnosticLog.Info(
                "SelectionCorrectionCompleted",
                new
                {
                    OriginalLength = selection.Text.Length,
                    ReplacementLength = replacement.Length,
                    Direction = direction.ToString(),
                    Original = _diagnosticLog.IncludesUserText
                        ? selection.Text
                        : null,
                    Replacement = _diagnosticLog.IncludesUserText
                        ? replacement
                        : null
                });
            StatusChanged?.Invoke(
                "Выделенный текст исправлен.");
        }
        catch (Exception exception)
        {
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _diagnosticLog.Error(
                "SelectionCorrectionFailed",
                exception,
                new
                {
                    SelectionLength = selection.Text.Length,
                    Direction = direction.ToString()
                });
            StatusChanged?.Invoke(
                $"Не удалось исправить выделенный текст: " +
                exception.Message);
        }
    }

    private void LogBufferReset(string reason)
    {
        var bufferedLength = _wordBuffer.CurrentWordLength;
        if (_diagnosticLog.RecognitionJournal.Enabled)
        {
            _diagnosticLog.RecognitionJournal.RecordBufferReset(
                reason, bufferedLength, _analysisTokenBuffer.CurrentToken.Length);
        }

        if (bufferedLength > 0)
        {
            _diagnosticLog.Verbose("WordBufferReset", new
            {
                Reason = reason,
                BufferedLength = bufferedLength
            });
        }
    }

    private void LogAndCompleteWord(
        char delimiter,
        KeyboardEvent keyboardEvent)
    {
        var completedWord = _wordBuffer.Complete(delimiter);
        if (completedWord is null)
        {
            return;
        }

        _diagnosticLog.Verbose("WordCompleted", new
        {
            WordLength = completedWord.Text.Length,
            DelimiterType = char.IsWhiteSpace(delimiter)
                ? "Whitespace"
                : "Punctuation",
            Layout = _layoutService.GetLanguage(keyboardEvent.KeyboardLayout).ToString(),
            Word = completedWord.Text
        });
    }

    private async Task AnalyzeCompletedTokenAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        string delimiterType,
        char? trailingCharacter,
        bool allowAutomaticCorrection,
        bool preserveSoftLineBreak = false)
    {
        var lastKeyAlternative = _analysisTokenBuffer.LastKeyAlternative;
        var token = _analysisTokenBuffer.Complete(out var literalPunctuationIndex);
        if (token is null)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.EmptyWord);
            _shortPhraseBuffer.Reset();
            return;
        }

        var hasLiteralPunctuation = literalPunctuationIndex >= 0;
        var settings = _settingsStore.Current;
        var preferredLanguage = _recognitionContext.PreferredLanguage;
        var analysisStartedAt = _diagnosticLog.RecognitionJournal.Enabled
            ? Stopwatch.GetTimestamp() : 0;
        var baseDecision = _decisionEngine.Evaluate(
            token,
            settings.UserPolicy,
            preferredLanguage,
            hasLiteralPunctuation,
            lastKeyAlternative);
        var shortPhrasePrefix = settings.EnableShortPhraseCorrection
            ? _shortPhraseBuffer.CompleteToken(
                token,
                trailingCharacter,
                suppressPhrase: hasLiteralPunctuation ||
                    baseDecision.Classification.Kind == TokenKind.UserExcludedWord)
            : null;
        if (!settings.EnableShortPhraseCorrection)
        {
            _shortPhraseBuffer.Reset();
        }

        string? processName = null;
        var decision = baseDecision;
        if ((!hasLiteralPunctuation || baseDecision.Original.All(char.IsLetter)) &&
            _learnedCorrectionResolver.HasCandidate(baseDecision))
        {
            processName = GetProcessName(
                keyboardEvent.ForegroundProcessId);
            decision = _learnedCorrectionResolver.Resolve(
                baseDecision,
                processName);
        }

        var phraseCorrection = ReferenceEquals(decision, baseDecision)
            ? _shortPhraseRecognizer.Evaluate(
                shortPhrasePrefix,
                token,
                baseDecision)
            : null;

        _diagnosticLog.RecognitionJournal.RecordAnalysis(
            token, decision, preferredLanguage, delimiterType,
            shortPhrasePrefix?.ShortWords.Count ?? 0,
            analysisMicroseconds: analysisStartedAt == 0 ? 0 :
                ElapsedMicroseconds(analysisStartedAt));

        _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.Analyzed,
            token.Length, decision.Action, decision.Classification.Kind);

        _diagnosticLog.Verbose("RecognitionAnalysisCompleted", new
        {
            Token = _diagnosticLog.IncludesUserText ? token : null,
            TokenLength = token.Length,
            DelimiterType = delimiterType,
            ActiveLayout = _layoutService.GetLanguage(
                keyboardEvent.KeyboardLayout).ToString(),
            Classification = decision.Classification.Kind.ToString(),
            decision.Classification.IsExcluded,
            Action = decision.Action.ToString(),
            decision.ShouldCorrect,
            decision.OriginalScore,
            decision.ReplacementScore,
            decision.ScoreDifference,
            decision.OriginalHeuristicScore,
            decision.ReplacementHeuristicScore,
            decision.OriginalNGramScore,
            decision.ReplacementNGramScore,
            decision.OriginalFrequencyScore,
            decision.ReplacementFrequencyScore,
            decision.Confidence,
            decision.Reason,
            Original = _diagnosticLog.IncludesUserText ? decision.Original : null,
            Replacement = _diagnosticLog.IncludesUserText
                ? decision.Replacement
                : null
        });

        AnalysisCompleted?.Invoke(decision);
        _recognitionContext.Observe(decision);

        if (decision.Action != RecognitionAction.Convert)
        {
            return;
        }

        if (!AutomaticCorrectionsEnabled)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.AutomaticPaused);
            _shortPhraseBuffer.Reset();
            _diagnosticLog.Info("AutomaticCorrectionSkipped", new
            {
                Reason = "Disabled",
                Token = _diagnosticLog.IncludesUserText ? token : null
            });
            return;
        }

        processName ??= GetProcessName(
            keyboardEvent.ForegroundProcessId);
        var suppressionToken = phraseCorrection?.OriginalText ?? token;
        if (!IsUserRule(decision) &&
            _learningSignalStore.ShouldSuppressAutomaticCorrection(
                suppressionToken,
                decision.TargetLanguage,
                processName))
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.LearningSuppression);
            _shortPhraseBuffer.Reset();
            _diagnosticLog.Info("AutomaticCorrectionSkipped", new
            {
                Reason = "SessionLearningSuppression",
                Application = processName,
                Token = _diagnosticLog.IncludesUserText ? token : null
            });
            return;
        }

        if (_settingsStore.Current.GetApplicationMode(processName) ==
            ApplicationCorrectionMode.ManualOnly)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.ManualMode);
            _shortPhraseBuffer.Reset();
            _diagnosticLog.Info("AutomaticCorrectionSkipped", new
            {
                Reason = "ApplicationManualOnly",
                Application = processName
            });
            return;
        }

        if (preserveSoftLineBreak)
        {
            await ApplyAutomaticSoftLineBreakCorrectionAsync(
                token,
                decision,
                keyboardEvent,
                inputEvent);
            return;
        }

        if (!allowAutomaticCorrection || !trailingCharacter.HasValue)
        {
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.NotCorrectionBoundary);
            _shortPhraseBuffer.Reset();
            _diagnosticLog.Info("AutomaticCorrectionSkipped", new
            {
                Reason = "UnsupportedDelimiter",
                DelimiterType = delimiterType,
                Token = _diagnosticLog.IncludesUserText ? token : null
            });
            return;
        }

        await ApplyAutomaticCorrectionAsync(
            token,
            trailingCharacter.Value,
            decision,
            keyboardEvent,
            inputEvent,
            phraseCorrection,
            literalPunctuationIndex);
    }

    private async Task ApplyAutomaticCorrectionAsync(
        string token,
        char trailingCharacter,
        CorrectionDecision decision,
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        ShortPhraseCorrection? phraseCorrection,
        int literalPunctuationIndex)
    {
        _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.BeforeInjection);
        if (!await CanInjectAsync(
                keyboardEvent,
                inputEvent,
                _inputContextTracker.Current,
                "AutomaticCorrection"))
        {
            if (keyboardEvent.IsSpaceRollover) _keyboardHook.DiscardSpaceRollover(keyboardEvent.BoundaryDecisionGateId);
            _diagnosticLog.TraceSpace(keyboardEvent, SpaceTraceStage.InjectionPrivacyRejected);
            _diagnosticLog.Warning("AutomaticCorrectionSkipped", new
            {
                Reason = "InputContextNotSafe"
            });
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _shortPhraseBuffer.Reset();
            return;
        }

        var replacementToken = CorrectionTextComposer.ReplaceCore(
            token,
            decision.Original,
            decision.Replacement);
        var replacementLiteralPunctuationIndex = CorrectionTextComposer.PreservePunctuationIndex(
            token, decision.Original, decision.Replacement.Length, literalPunctuationIndex);
        var originalCorrectionText =
            phraseCorrection?.OriginalText ?? token;
        var replacementCorrectionText =
            phraseCorrection?.ReplacementText ?? replacementToken;
        var charactersToDelete =
            phraseCorrection?.CharactersToReplace ?? token.Length + 1;
        var sourceLanguage = ToDetectedLanguage(
            _layoutService.GetLanguage(keyboardEvent.KeyboardLayout));
        var operationId = Interlocked.Increment(
            ref _nextCorrectionOperationId);
        var boundaryDecisionGateId =
            keyboardEvent.BoundaryDecisionGateId;

        _diagnosticLog.RecognitionJournal.RecordReplacement(
            "Automatic", originalCorrectionText, replacementCorrectionText,
            charactersToDelete, phraseCorrection is null ? "Word" : "ShortPhrase");
        _diagnosticLog.Info("AutomaticCorrectionStarted", new
        {
            OperationId = operationId,
            BoundaryDecisionGateId = boundaryDecisionGateId,
            OriginalToken = _diagnosticLog.IncludesUserText
                ? originalCorrectionText
                : null,
            ReplacementToken = _diagnosticLog.IncludesUserText
                ? replacementCorrectionText
                : null,
            CharactersToDelete = charactersToDelete,
            IsPhraseCorrection = phraseCorrection is not null,
            decision.OriginalScore,
            decision.ReplacementScore,
            decision.ScoreDifference,
            TargetLanguage = decision.TargetLanguage.ToString()
        });

        var transaction = default(InputTransactionObservation);
        try
        {
            var targetKeyboardLanguage = ToKeyboardLanguage(
                decision.TargetLanguage);
            var injected = TryInjectCurrentInput(
                keyboardEvent,
                inputEvent,
                requireAutomaticCorrection: true,
                () =>
                {
                    _inputInjector.ReplaceText(
                        charactersToDelete,
                        replacementCorrectionText,
                        trailingCharacter,
                        keyboardEvent.Modifiers);
                }, out transaction, targetKeyboardLanguage);

            if (!injected)
            {
                TraceSpaceTransaction(keyboardEvent, SpaceTraceStage.InjectionRejected, transaction);
                _wordBuffer.Reset();
                _analysisTokenBuffer.Reset();
                _shortPhraseBuffer.Reset();
                _diagnosticLog.Info("AutomaticCorrectionSkipped", new
                {
                    OperationId = operationId,
                    BoundaryDecisionGateId = boundaryDecisionGateId,
                    Reason = "InputEventNoLongerCurrent",
                    Token = _diagnosticLog.IncludesUserText ? token : null,
                    TransactionPath = transaction.Path,
                    transaction.DeferredEventCount,
                    transaction.ElapsedMicroseconds,
                    transaction.InputPacketAccepted,
                    transaction.FailureStage
                });
                return;
            }

            _undoService.Store(new CorrectionRecord(
                originalCorrectionText,
                replacementCorrectionText,
                trailingCharacter,
                sourceLanguage,
                decision.TargetLanguage,
                keyboardEvent.ForegroundWindow,
                keyboardEvent.InputTargetWindow,
                DateTimeOffset.Now,
                IsUserRule: IsUserRule(decision),
                IsPhraseCorrection: phraseCorrection is not null)
            {
                OriginalLiteralPunctuationIndex = literalPunctuationIndex,
                ReplacementLiteralPunctuationIndex = replacementLiteralPunctuationIndex
            });

            var originalCandidate = new CorrectionCandidate(
                token,
                trailingCharacter);
            _wordBuffer.ApplyCorrection(
                originalCandidate,
                replacementToken);
            _analysisTokenBuffer.RestoreWord(replacementToken, replacementLiteralPunctuationIndex,
                afterSpace: true);
            _shortPhraseBuffer.Reset();
            RememberManualCorrectionCycle(
                originalCandidate,
                replacementToken,
                alternateLiteralPunctuationIndex: literalPunctuationIndex);

            TraceSpaceTransaction(keyboardEvent, SpaceTraceStage.InjectionCompleted, transaction);
            _diagnosticLog.Info("AutomaticCorrectionCompleted", new
            {
                OperationId = operationId,
                BoundaryDecisionGateId = boundaryDecisionGateId,
                OriginalToken = _diagnosticLog.IncludesUserText
                    ? originalCorrectionText
                    : null,
                ReplacementToken = _diagnosticLog.IncludesUserText
                    ? replacementCorrectionText
                    : null,
                IsPhraseCorrection = phraseCorrection is not null,
                UndoAvailable = true,
                TransactionPath = transaction.Path,
                transaction.DeferredEventCount,
                transaction.ElapsedMicroseconds,
                transaction.InputPacketAccepted,
                transaction.FailureStage
            });

            LastCorrectionChanged?.Invoke(
                $"{originalCorrectionText} → {replacementCorrectionText}");
            StatusChanged?.Invoke(
                (phraseCorrection is null
                    ? "Слово исправлено автоматически. "
                    : "Фраза исправлена автоматически. ") +
                $"{FormatHotkey(_settingsStore.Current.ManualCorrectionHotkey)} — вернуть.");
        }
        catch (Exception exception)
        {
            TraceSpaceTransaction(keyboardEvent, SpaceTraceStage.InjectionFailed, transaction);
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _shortPhraseBuffer.Reset();
            _undoService.Clear();

            _diagnosticLog.Error("AutomaticCorrectionFailed", exception, new
            {
                OperationId = operationId,
                BoundaryDecisionGateId = boundaryDecisionGateId,
                TokenLength = originalCorrectionText.Length,
                ReplacementLength = replacementCorrectionText.Length,
                IsPhraseCorrection = phraseCorrection is not null,
                TargetLanguage = decision.TargetLanguage.ToString(),
                TransactionPath = transaction.Path,
                transaction.DeferredEventCount,
                transaction.ElapsedMicroseconds,
                transaction.InputPacketAccepted,
                transaction.FailureStage
            });

            StatusChanged?.Invoke(
                $"Автоматическое исправление не выполнено: {exception.Message}");
        }
    }

    private async Task ApplyAutomaticSoftLineBreakCorrectionAsync(
        string token,
        CorrectionDecision decision,
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent)
    {
        if (!await CanInjectAsync(
                keyboardEvent,
                inputEvent,
                _inputContextTracker.Current,
                "AutomaticSoftLineBreakCorrection"))
        {
            _diagnosticLog.Warning("AutomaticCorrectionSkipped", new
            {
                Reason = "InputContextNotSafe",
                DelimiterType = "ShiftEnter"
            });
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            return;
        }

        var replacementToken = CorrectionTextComposer.ReplaceCore(
            token,
            decision.Original,
            decision.Replacement);
        var sourceLanguage = ToDetectedLanguage(
            _layoutService.GetLanguage(keyboardEvent.KeyboardLayout));
        var operationId = Interlocked.Increment(
            ref _nextCorrectionOperationId);
        var boundaryDecisionGateId =
            keyboardEvent.BoundaryDecisionGateId;

        _diagnosticLog.RecognitionJournal.RecordReplacement(
            "Automatic", token, replacementToken, token.Length + 1, "ShiftEnter");
        _diagnosticLog.Info("AutomaticCorrectionStarted", new
        {
            OperationId = operationId,
            BoundaryDecisionGateId = boundaryDecisionGateId,
            OriginalToken = _diagnosticLog.IncludesUserText ? token : null,
            ReplacementToken = _diagnosticLog.IncludesUserText
                ? replacementToken
                : null,
            CharactersToDelete = token.Length + 1,
            DelimiterType = "ShiftEnter",
            decision.OriginalScore,
            decision.ReplacementScore,
            decision.ScoreDifference,
            TargetLanguage = decision.TargetLanguage.ToString()
        });

        var transaction = default(InputTransactionObservation);
        try
        {
            var targetKeyboardLanguage = ToKeyboardLanguage(
                decision.TargetLanguage);
            var injected = TryInjectCurrentInput(
                keyboardEvent,
                inputEvent,
                requireAutomaticCorrection: true,
                () =>
                {
                    _inputInjector.ReplaceTextBeforeSoftLineBreak(
                        token.Length,
                        replacementToken,
                        keyboardEvent.Modifiers);
                }, out transaction, targetKeyboardLanguage);

            if (!injected)
            {
                _wordBuffer.Reset();
                _analysisTokenBuffer.Reset();
                _diagnosticLog.Info("AutomaticCorrectionSkipped", new
                {
                    OperationId = operationId,
                    BoundaryDecisionGateId = boundaryDecisionGateId,
                    Reason = "InputEventNoLongerCurrent",
                    DelimiterType = "ShiftEnter",
                    Token = _diagnosticLog.IncludesUserText ? token : null,
                    TransactionPath = transaction.Path,
                    transaction.DeferredEventCount,
                    transaction.ElapsedMicroseconds,
                    transaction.InputPacketAccepted,
                    transaction.FailureStage
                });
                return;
            }

            _undoService.Store(new CorrectionRecord(
                token,
                replacementToken,
                '\n',
                sourceLanguage,
                decision.TargetLanguage,
                keyboardEvent.ForegroundWindow,
                keyboardEvent.InputTargetWindow,
                DateTimeOffset.Now,
                IsSoftLineBreak: true,
                IsUserRule: IsUserRule(decision)));

            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            InvalidateManualCorrectionCycle(
                "AutomaticSoftLineBreakCorrection");

            _diagnosticLog.Info("AutomaticCorrectionCompleted", new
            {
                OperationId = operationId,
                BoundaryDecisionGateId = boundaryDecisionGateId,
                OriginalToken = _diagnosticLog.IncludesUserText ? token : null,
                ReplacementToken = _diagnosticLog.IncludesUserText
                    ? replacementToken
                    : null,
                DelimiterType = "ShiftEnter",
                UndoAvailable = true,
                TransactionPath = transaction.Path,
                transaction.DeferredEventCount,
                transaction.ElapsedMicroseconds,
                transaction.InputPacketAccepted,
                transaction.FailureStage
            });

            LastCorrectionChanged?.Invoke(
                $"{token} → {replacementToken}");
            StatusChanged?.Invoke(
                $"Слово исправлено автоматически. " +
                $"{FormatHotkey(_settingsStore.Current.ManualCorrectionHotkey)} — вернуть.");
        }
        catch (Exception exception)
        {
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            _undoService.Clear();

            _diagnosticLog.Error("AutomaticCorrectionFailed", exception, new
            {
                OperationId = operationId,
                BoundaryDecisionGateId = boundaryDecisionGateId,
                TokenLength = token.Length,
                ReplacementLength = replacementToken.Length,
                DelimiterType = "ShiftEnter",
                TargetLanguage = decision.TargetLanguage.ToString(),
                TransactionPath = transaction.Path,
                transaction.DeferredEventCount,
                transaction.ElapsedMicroseconds,
                transaction.InputPacketAccepted,
                transaction.FailureStage
            });

            StatusChanged?.Invoke(
                $"Автоматическое исправление не выполнено: {exception.Message}");
        }
    }

    private async Task<bool> TryUndoLastAutomaticCorrectionAsync(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent)
    {
        if (!_undoService.TryGet(
                keyboardEvent.ForegroundWindow,
                keyboardEvent.InputTargetWindow,
                DateTimeOffset.Now,
                out var correction) ||
            correction is null)
        {
            return false;
        }

        _diagnosticLog.Info("AutomaticCorrectionUndoRequested", new
        {
            Trigger = "ManualCorrectionHotkey",
            ForegroundWindow = $"0x{keyboardEvent.ForegroundWindow:X}",
            InputTargetWindow = $"0x{keyboardEvent.InputTargetWindow:X}"
        });

        if (!await CanInjectAsync(
                keyboardEvent,
                inputEvent,
                _inputContextTracker.Current,
                "AutomaticCorrectionUndo"))
        {
            _diagnosticLog.Warning("AutomaticCorrectionUndoSkipped", new
            {
                Reason = "InputContextNotSafe"
            });
            return true;
        }

        _diagnosticLog.RecognitionJournal.RecordReplacement(
            "Undo", correction.ReplacementToken, correction.OriginalToken,
            correction.ReplacementToken.Length + 1, "Break");
        try
        {
            var injected = TryInjectCurrentInput(
                keyboardEvent,
                inputEvent,
                requireAutomaticCorrection: false,
                () =>
                {
                    if (correction.IsSoftLineBreak)
                    {
                        _inputInjector.ReplaceTextBeforeSoftLineBreak(
                            correction.ReplacementToken.Length,
                            correction.OriginalToken,
                            keyboardEvent.Modifiers);
                    }
                    else
                    {
                        _inputInjector.ReplaceText(
                            correction.ReplacementToken.Length + 1,
                            correction.OriginalToken,
                            correction.TrailingCharacter,
                            keyboardEvent.Modifiers);
                    }

                },
                ToKeyboardLanguage(correction.SourceLanguage),
                switchLayoutSoonAfterInput: true);

            if (!injected)
            {
                ResetInputState("InputChangedBeforeUndo");
                _diagnosticLog.Warning("AutomaticCorrectionUndoSkipped", new
                {
                    Reason = "InputEventNoLongerCurrent"
                });
                return true;
            }

            _undoService.Clear();
            _analysisTokenBuffer.Reset();
            _shortPhraseBuffer.Reset();
            var learningSignalRecorded = false;
            var sessionSuppressionRecorded = false;
            if (!correction.IsUserRule)
            {
                var processName = GetProcessName(
                    keyboardEvent.ForegroundProcessId);
                if (correction.IsPhraseCorrection)
                {
                    _learningSignalStore.SuppressForSession(
                        correction.OriginalToken,
                        correction.TargetLanguage,
                        processName);
                    sessionSuppressionRecorded = true;
                }
                else
                {
                    _learningSignalStore.RecordUndo(
                        correction,
                        processName,
                        DateTimeOffset.Now);
                    learningSignalRecorded = true;
                }
            }

            if (correction.IsSoftLineBreak || correction.IsPhraseCorrection)
            {
                _wordBuffer.Reset();
                InvalidateManualCorrectionCycle(
                    correction.IsPhraseCorrection
                        ? "UndoAutomaticPhraseCorrection"
                        : "UndoAutomaticSoftLineBreakCorrection");
            }
            else
            {
                var replacementCandidate = new CorrectionCandidate(
                    correction.ReplacementToken,
                    correction.TrailingCharacter);
                _wordBuffer.ApplyCorrection(
                    replacementCandidate,
                    correction.OriginalToken);
                _analysisTokenBuffer.RestoreWord(correction.OriginalToken,
                    correction.OriginalLiteralPunctuationIndex, afterSpace: true);
                RememberManualCorrectionCycle(
                    replacementCandidate,
                    correction.OriginalToken,
                    alternateLiteralPunctuationIndex: correction.ReplacementLiteralPunctuationIndex);
            }

            _diagnosticLog.Info("AutomaticCorrectionUndoCompleted", new
            {
                OriginalToken = _diagnosticLog.IncludesUserText
                    ? correction.OriginalToken
                    : null,
                ReplacedToken = _diagnosticLog.IncludesUserText
                    ? correction.ReplacementToken
                    : null,
                RestoredLanguage = correction.SourceLanguage.ToString()
            });

            LastCorrectionChanged?.Invoke(
                $"Отменено: {correction.ReplacementToken} → {correction.OriginalToken}");
            StatusChanged?.Invoke(
                learningSignalRecorded || sessionSuppressionRecorded
                    ? "Автоматическое исправление отменено. " +
                      "До перезапуска этот вариант повторно исправляться не будет."
                    : "Автоматическое исправление отменено.");
            return true;
        }
        catch (Exception exception)
        {
            _undoService.Clear();
            _wordBuffer.Reset();
            _analysisTokenBuffer.Reset();
            InvalidateManualCorrectionCycle(
                "AutomaticCorrectionUndoFailed");

            _diagnosticLog.Error("AutomaticCorrectionUndoFailed", exception);
            StatusChanged?.Invoke(
                $"Не удалось отменить исправление: {exception.Message}");
            return true;
        }
    }

    private static bool IsUserRule(CorrectionDecision decision) =>
        decision.Classification.Kind == TokenKind.UserRule;

    private void BeginInputRun()
    {
        lock (_inputFence)
        {
            _runGeneration++;
            _inputBoundaryGeneration++;
            _automaticDecisionGateContext = null;
            _acceptInput = true;
        }
    }

    private void EndInputRun()
    {
        lock (_inputFence)
        {
            _acceptInput = false;
            _automaticDecisionGateContext = null;
            _runGeneration++;
            _latestInputSequence++;
            _inputBoundaryGeneration++;
        }
    }

    private void QueueBoundary(string reason)
    {
        lock (_inputFence)
        {
            if (!_acceptInput)
            {
                return;
            }

            _inputBoundaryGeneration++;
            TryQueueInputEvent(InputStreamEvent.Boundary(
                reason,
                _runGeneration,
                ++_latestInputSequence,
                _inputBoundaryGeneration));
        }
    }

    private void TryQueueInputEvent(InputStreamEvent inputEvent)
    {
        Interlocked.Increment(ref _queuedInputEventCount);
        if (!_events.Writer.TryWrite(inputEvent))
        {
            Interlocked.Decrement(ref _queuedInputEventCount);
            TraceEarlySpace(inputEvent.KeyboardEvent, SpaceTraceStage.QueueRejected);
        }
    }

    [Conditional("SPACE_TRACE")]
    private void TraceEarlySpace(KeyboardEvent? keyboardEvent, SpaceTraceStage stage)
    {
        if (_blockedContextKey?.StartsWith("PasswordField:", StringComparison.Ordinal) != true)
            _diagnosticLog.CountUnverifiedSpace(keyboardEvent, stage);
    }

    [Conditional("SPACE_TRACE")]
    private void TraceSpaceTransaction(KeyboardEvent keyboardEvent, SpaceTraceStage stage,
        InputTransactionObservation transaction) =>
        _diagnosticLog.TraceSpace(keyboardEvent, stage, packetAccepted: transaction.InputPacketAccepted,
            transactionPath: transaction.Path, failureStage: transaction.FailureStage);

    private void ObserveInputBacklogAfterDequeue()
    {
        var pending = Math.Max(
            0,
            Interlocked.Decrement(ref _queuedInputEventCount));
        if (pending >= InputBacklogWarningThreshold)
        {
            if (Interlocked.Exchange(
                    ref _inputBacklogWarningActive,
                    1) == 0)
            {
                _diagnosticLog.Warning("InputQueueBacklog", new
                {
                    PendingEvents = pending
                });
            }

            return;
        }

        if (pending <= InputBacklogRecoveryThreshold &&
            Interlocked.Exchange(
                ref _inputBacklogWarningActive,
                0) == 1)
        {
            _diagnosticLog.Info("InputQueueRecovered", new
            {
                PendingEvents = pending
            });
        }
    }

    private bool IsInputEventFromCurrentRun(
        InputStreamEvent? inputEvent)
    {
        if (inputEvent is null)
        {
            return true;
        }

        lock (_inputFence)
        {
            return IsCurrentInputEvent(
                inputEvent.Value,
                _runGeneration,
                _latestInputSequence,
                _acceptInput,
                requireLatestSequence: false);
        }
    }

    private bool TryInjectCurrentInput(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        bool requireAutomaticCorrection,
        Action injection,
        KeyboardLanguage targetLanguage = KeyboardLanguage.Unknown,
        bool switchLayoutSoonAfterInput = false)
    {
        return TryInjectCurrentInput(
            keyboardEvent,
            inputEvent,
            requireAutomaticCorrection,
            injection,
            out _,
            targetLanguage,
            switchLayoutSoonAfterInput);
    }

    private bool TryInjectCurrentInput(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        bool requireAutomaticCorrection,
        Action injection,
        out InputTransactionObservation observation,
        KeyboardLanguage targetLanguage = KeyboardLanguage.Unknown,
        bool switchLayoutSoonAfterInput = false)
    {
        ArgumentNullException.ThrowIfNull(injection);

        const int maximumTransactionMilliseconds = 50;
        var transactionStartedAt = Stopwatch.GetTimestamp();
        var boundaryGeneration = inputEvent?.BoundaryGeneration ?? 0;
        var boundaryDecisionGateId =
            keyboardEvent.BoundaryDecisionGateId;
        observation = new InputTransactionObservation(
            false,
            "FailedBeforeDispatch",
            0,
            0);

        bool CanStartWithBoundaryGate()
        {
            lock (_inputFence)
            {
                return CanCommitInjectionLocked(
                    keyboardEvent,
                    inputEvent,
                    requireAutomaticCorrection,
                    boundaryGeneration,
                    requireLatestSequence: keyboardEvent.HotkeyCommand == HotkeyCommand.ManualCorrection);
            }
        }

        bool CanStartWithoutBoundaryGate()
        {
            // A rollover letter may have reached the editor once its gate
            // ended, even if its replay has not yet been observed here.
            if (keyboardEvent.IsSpaceRollover || boundaryDecisionGateId != 0 &&
                keyboardEvent.HotkeyCommand == HotkeyCommand.ManualCorrection) return false;

            lock (_inputFence)
            {
                if (inputEvent is null)
                {
                    boundaryGeneration = _inputBoundaryGeneration;
                }

                return CanCommitInjectionLocked(
                    keyboardEvent,
                    inputEvent,
                    requireAutomaticCorrection,
                    boundaryGeneration,
                    requireLatestSequence: true);
            }
        }

        bool CanContinueTransaction()
        {
            if (!_keyboardHook.DeferredInputContextIsCurrent) return false;
            if ((long)Stopwatch.GetElapsedTime(
                    transactionStartedAt).TotalMilliseconds >
                maximumTransactionMilliseconds)
            {
                return false;
            }

            lock (_inputFence)
            {
                return CanCommitInjectionLocked(
                    keyboardEvent,
                    inputEvent,
                    requireAutomaticCorrection,
                    boundaryGeneration,
                    requireLatestSequence: false);
            }
        }

        // Only an accepted replacement owns this short transaction. Physical
        // keys arriving during clipboard preparation are observed by the
        // controller, held away from the target, then replayed in order.
        _inputInjector.CanCommitReplacement =
            CanContinueTransaction;
        var inputPacketAccepted = false;
        _inputInjector.ReplacementPacketAccepted =
            () => inputPacketAccepted = true;
#if EXPERIMENTAL_DIRECT_INPUT
        _inputInjector.ReplacementCapsLock = keyboardEvent.CapsLock;
        _inputInjector.ResolveKeyboardLayout = () => targetLanguage == KeyboardLanguage.Unknown
            ? keyboardEvent.KeyboardLayout
            : _layoutService.ResolveLoadedLayout(targetLanguage);
        _inputInjector.ActivateKeyboardLayout = layout =>
            _layoutService.RequestLoadedLayout(keyboardEvent.InputTargetWindow, layout, CanContinueTransaction);
        _inputInjector.ReadCurrentKeyboardLayout = () => KeyboardLayoutService.GetActiveContext().KeyboardLayout;
#else
        void TryRequestTargetLayout()
        {
            try
            {
                _layoutService.RequestLayout(
                    keyboardEvent.InputTargetWindow,
                    targetLanguage);
            }
            catch (Exception exception)
            {
                _diagnosticLog.Warning(
                    "KeyboardLayoutChangeFailed",
                    new
                    {
                        TargetLanguage = targetLanguage.ToString(),
                        Error = exception.Message
                    });
            }
        }

        _inputInjector.ReplacementDispatched =
            switchLayoutSoonAfterInput &&
            targetLanguage != KeyboardLanguage.Unknown
                ? TryRequestTargetLayout
                : null;
        _inputInjector.ReplacementCompleted =
            !switchLayoutSoonAfterInput &&
            targetLanguage != KeyboardLanguage.Unknown
                ? TryRequestTargetLayout
                : null;
#endif
        var usedHook = false;
        var hookObservation = default(DeferredInputTransactionResult);
        InputTransactionObservation Observe(string directPath, string? failureStage = null) =>
            new(
                inputPacketAccepted,
                usedHook ? hookObservation.Path.ToString() : directPath,
                usedHook ? hookObservation.DeferredEventCount : 0,
                ElapsedMicroseconds(transactionStartedAt),
                usedHook ? hookObservation.FailureStage : failureStage);
        try
        {
            if (_keyboardHook.IsRunning)
            {
                usedHook = true;
                var result = _keyboardHook.TryRunWithDeferredPhysicalInput(
                    boundaryDecisionGateId,
                    CanStartWithBoundaryGate,
                    CanStartWithoutBoundaryGate,
                    injection,
                    out hookObservation);
                observation = Observe("DirectWithoutHook");
                return result.Dispatched;
            }

            if (!CanStartWithoutBoundaryGate())
            {
                observation = Observe("DirectStrictPredicateRejected");
                return false;
            }

            injection();
            observation = Observe("DirectWithoutHook");
            return true;
        }
        catch (InputSupersededException)
        {
            observation = Observe("DirectWithoutHook", "Injection");
            return false;
        }
        catch
        {
            observation = Observe("DirectWithoutHook", "Injection");
            throw;
        }
        finally
        {
            _inputInjector.CanCommitReplacement = null;
            _inputInjector.ReplacementPacketAccepted = null;
            _inputInjector.ReplacementDispatched = null;
            _inputInjector.ReplacementCompleted = null;
#if EXPERIMENTAL_DIRECT_INPUT
            _inputInjector.ResolveKeyboardLayout = null;
            _inputInjector.ActivateKeyboardLayout = null;
            _inputInjector.ReadCurrentKeyboardLayout = null;
            _inputInjector.ReplacementCapsLock = false;
#endif
        }
    }

    private static long ElapsedMicroseconds(long startedAt) =>
        Math.Max(
            0,
            (long)Stopwatch.GetElapsedTime(startedAt).TotalMicroseconds);

    private bool CanCommitInjectionLocked(
        KeyboardEvent keyboardEvent,
        InputStreamEvent? inputEvent,
        bool requireAutomaticCorrection,
        long expectedBoundaryGeneration,
        bool requireLatestSequence)
    {
        if (expectedBoundaryGeneration !=
            _inputBoundaryGeneration)
        {
            return false;
        }

        if (inputEvent is not null &&
            !IsCurrentReplacementTransaction(
                inputEvent.Value,
                _runGeneration,
                _latestInputSequence,
                _acceptInput,
                expectedBoundaryGeneration,
                _inputBoundaryGeneration,
                requireLatestSequence))
        {
            return false;
        }

        if (requireAutomaticCorrection &&
            !AutomaticCorrectionsEnabled)
        {
            return false;
        }

        var activeContext = KeyboardLayoutService.GetActiveContext();
        return activeContext.ForegroundWindow ==
                   keyboardEvent.ForegroundWindow &&
               activeContext.InputTargetWindow ==
                   keyboardEvent.InputTargetWindow &&
               activeContext.ForegroundProcessId ==
                   keyboardEvent.ForegroundProcessId;
    }

    internal static bool IsCurrentReplacementTransaction(
        InputStreamEvent inputEvent,
        long runGeneration,
        long latestInputSequence,
        bool acceptInput,
        long expectedBoundaryGeneration,
        long currentBoundaryGeneration,
        bool requireLatestSequence) =>
        expectedBoundaryGeneration == currentBoundaryGeneration &&
        IsCurrentInputEvent(
            inputEvent,
            runGeneration,
            latestInputSequence,
            acceptInput,
            requireLatestSequence);

    internal static bool IsCurrentInputEvent(
        InputStreamEvent inputEvent,
        long runGeneration,
        long latestInputSequence,
        bool acceptInput,
        bool requireLatestSequence)
    {
        return acceptInput &&
               inputEvent.RunGeneration == runGeneration &&
               (!requireLatestSequence ||
                inputEvent.Sequence == latestInputSequence);
    }

    private static string DescribeFocusIdentityKind(InputFocusIdentity? identity)
    {
        if (identity is null) return "None";
        var id = identity.FocusId;
        if (id.StartsWith("uia:runtime:", StringComparison.Ordinal)) return "UiAutomationRuntimeId";
        if (id.StartsWith("uia:auto:", StringComparison.Ordinal)) return "UiAutomationAutomationId";
        if (id.StartsWith("hwnd:", StringComparison.Ordinal)) return "NativeEdit";
        if (id.StartsWith("allowed-native:", StringComparison.Ordinal)) return "ExplicitlyAllowedNative";
        return "Other";
    }

    private void ObserveUnprocessedInput(KeyboardEvent keyboardEvent)
    {
        if (IsReliableTokenBoundary(keyboardEvent.VirtualKeyCode))
        {
            _incompleteTokenSuppressed = false;
            return;
        }

        if (!KeyboardCharacterTranslator.IsTextKey(
                keyboardEvent.VirtualKeyCode) ||
            _incompleteTokenSuppressed)
        {
            return;
        }

        _incompleteTokenSuppressed = true;
        _diagnosticLog.Info("InputTokenContinuityLost", new
        {
            VirtualKeyCode = keyboardEvent.VirtualKeyCode
        });
    }

    private bool ShouldSuppressIncompleteToken(
        KeyboardEvent keyboardEvent)
    {
        if (!_incompleteTokenSuppressed)
        {
            return false;
        }

        if (IsReliableTokenBoundary(keyboardEvent.VirtualKeyCode))
        {
            _incompleteTokenSuppressed = false;
            ResetBufferedInput("IncompleteTokenBoundary");
            _diagnosticLog.Info("InputTokenContinuityRecovered");
        }

        return true;
    }

    private static bool IsReliableTokenBoundary(uint virtualKeyCode) =>
        virtualKeyCode is 0x09 or 0x0D or 0x20;

    private void ResetInputState(
        string reason,
        bool preserveIncompleteTokenSuppression = false)
    {
        if (!preserveIncompleteTokenSuppression)
        {
            _incompleteTokenSuppressed = false;
        }

        ResetBufferedInput(reason);
        _inputContextTracker.Reset();
        _automaticDecisionGateContext = null;
    }

    private void ResetBufferedInput(string reason)
    {
        LogBufferReset(reason);
        _wordBuffer.Reset();
        _analysisTokenBuffer.Reset();
        _shortPhraseBuffer.Reset();
        _recognitionContext.Reset();
        InvalidateManualCorrectionCycle(reason);
        InvalidateUndo(reason);
    }

    private void InvalidateManualCorrectionCycle(string reason)
    {
        if (_manualCorrectionCycle is null)
        {
            return;
        }

        _manualCorrectionCycle = null;
        _diagnosticLog.Info(
            "ManualCorrectionCycleInvalidated",
            new { Reason = reason });
    }

    private void InvalidateTransientCorrectionsForUserInput(
        uint virtualKeyCode)
    {
        if (_manualCorrectionCycle is null &&
            !_undoService.HasCorrection)
        {
            return;
        }

        var reason = $"UserInput:{virtualKeyCode}";
        InvalidateManualCorrectionCycle(reason);
        InvalidateUndo(reason);
    }

    private void RememberManualCorrectionCycle(
        CorrectionCandidate previousCandidate,
        string replacement,
        KeyboardLanguage replacementLayout = KeyboardLanguage.Unknown,
        KeyboardLanguage originalLayout = KeyboardLanguage.Unknown,
        int alternateLiteralPunctuationIndex = -1)
    {
        _manualCorrectionCycle = _inputContextTracker.Current is
        { } focusIdentity
            ? ManualCorrectionCycle.AfterCorrection(
                focusIdentity,
                previousCandidate,
                replacement,
                replacementLayout,
                originalLayout,
                alternateLiteralPunctuationIndex)
            : null;
    }

    private void InvalidateUndo(string reason)
    {
        if (!_undoService.HasCorrection)
        {
            return;
        }

        _undoService.Clear();
        _diagnosticLog.Info("AutomaticCorrectionUndoInvalidated", new
        {
            Reason = reason
        });
    }

    private HotkeyCommand ResolveHotkey(
        uint virtualKeyCode,
        KeyboardModifiers modifiers,
        uint foregroundProcessId)
    {
        if (!_acceptInput)
        {
            return HotkeyCommand.None;
        }

        var settings = _settingsStore.Current;
        var command = ResolveConfiguredHotkey(
            settings,
            virtualKeyCode,
            modifiers);
        if (command == HotkeyCommand.None ||
            foregroundProcessId == (uint)Environment.ProcessId)
        {
            return HotkeyCommand.None;
        }

        var processName = GetProcessName(foregroundProcessId);
        return settings.GetApplicationMode(processName) ==
               ApplicationCorrectionMode.Disabled
            ? HotkeyCommand.None
            : command;
    }

    internal static HotkeyCommand ResolveConfiguredHotkey(
        LanguageSwitcherSettingsSnapshot settings,
        uint virtualKeyCode,
        KeyboardModifiers modifiers)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.SelectionCorrectionHotkey.Matches(
                virtualKeyCode,
                modifiers)
            ? HotkeyCommand.SelectionCorrection
            : settings.ManualCorrectionHotkey.Matches(
                virtualKeyCode,
                modifiers)
                ? HotkeyCommand.ManualCorrection
                : HotkeyCommand.None;
    }

    internal static bool ShouldTryAutomaticUndoBeforeManualCorrection(
        HotkeyCommand command,
        bool hasAutomaticCorrection) =>
        command == HotkeyCommand.ManualCorrection &&
        hasAutomaticCorrection;

    private void OnSettingsChanged(
        LanguageSwitcherSettingsSnapshot settings) =>
        Interlocked.Increment(ref _settingsGeneration);

    private string? GetProcessName(uint processId) =>
        _applicationTracker.TryGetCachedProcessName(processId)
        ?? _foregroundApplicationService.GetProcessName(processId);

    private void RecordManualCorrectionLearning(
        string inputToken,
        string replacementToken,
        LayoutConversionDirection direction,
        uint foregroundProcessId)
    {
        var (sourceLanguage, targetLanguage) = direction switch
        {
            LayoutConversionDirection.EnglishToRussian =>
                (DetectedLanguage.English, DetectedLanguage.Russian),
            LayoutConversionDirection.RussianToEnglish =>
                (DetectedLanguage.Russian, DetectedLanguage.English),
            _ => (DetectedLanguage.Unknown, DetectedLanguage.Unknown)
        };

        if (sourceLanguage == DetectedLanguage.Unknown)
        {
            return;
        }

        try
        {
            _learningSignalStore.RecordManualCorrection(
                inputToken,
                replacementToken,
                sourceLanguage,
                targetLanguage,
                GetProcessName(foregroundProcessId),
                DateTimeOffset.Now);
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error(
                "LearningManualCorrectionSignalFailed",
                exception);
        }
    }

    private static KeyboardLanguage ToKeyboardLanguage(
        DetectedLanguage language) =>
        language switch
        {
            DetectedLanguage.English => KeyboardLanguage.Latin,
            DetectedLanguage.Russian => KeyboardLanguage.Russian,
            _ => KeyboardLanguage.Unknown
        };

    internal static bool TryResolvePhysicalManualCorrection(
        CorrectionCandidate candidate,
        LayoutConversionDirection detectedDirection,
        out string replacement,
        out KeyboardLanguage targetLanguage)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (detectedDirection != LayoutConversionDirection.None ||
            candidate.PhysicalAlternative is not { } physicalAlternative ||
            string.Equals(
                candidate.Text,
                physicalAlternative,
                StringComparison.Ordinal))
        {
            replacement = string.Empty;
            targetLanguage = KeyboardLanguage.Unknown;
            return false;
        }

        replacement = physicalAlternative;
        targetLanguage = candidate.PhysicalAlternativeDirection switch
        {
            LayoutConversionDirection.EnglishToRussian =>
                KeyboardLanguage.Russian,
            LayoutConversionDirection.RussianToEnglish =>
                KeyboardLanguage.Latin,
            _ => KeyboardLanguage.Unknown
        };
        return true;
    }

    private static DetectedLanguage ToDetectedLanguage(
        KeyboardLanguage language) =>
        language switch
        {
            KeyboardLanguage.Latin => DetectedLanguage.English,
            KeyboardLanguage.Russian => DetectedLanguage.Russian,
            _ => DetectedLanguage.Unknown
        };

    private static DetectedLanguage DetectLanguage(string value)
    {
        var hasEnglish = value.Any(character =>
            character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        var hasRussian = value.Any(character =>
            character is 'Ё' or 'ё'
            or >= 'А' and <= 'Я'
            or >= 'а' and <= 'я');

        return (hasEnglish, hasRussian) switch
        {
            (true, false) => DetectedLanguage.English,
            (false, true) => DetectedLanguage.Russian,
            _ => DetectedLanguage.Unknown
        };
    }

    private static bool IsModifierKey(uint virtualKey) =>
        virtualKey is
            0x10 or // Shift
            0x11 or // Ctrl
            0x12 or // Alt
            0x14 or // Caps Lock
            0x5B or // Left Windows
            0x5C or // Right Windows
            0xA0 or // Left Shift
            0xA1 or // Right Shift
            0xA2 or // Left Ctrl
            0xA3 or // Right Ctrl
            0xA4 or // Left Alt
            0xA5;   // Right Alt

    private bool TryHandleContextFreeKey(KeyboardEvent keyboardEvent)
    {
        if (keyboardEvent.HotkeyCommand != HotkeyCommand.None)
        {
            return false;
        }

        var virtualKey = keyboardEvent.VirtualKeyCode;
        switch (virtualKey)
        {
            case 0x08 when
                !_wordBuffer.HasContent &&
                !_analysisTokenBuffer.HasContent: // Backspace
                ResetForContextFreeKey("EmptyBackspace", virtualKey);
                return true;

            case 0x08: // Non-empty Backspace is handled with the token below.
                return false;

            case 0x09 when
                !_analysisTokenBuffer.HasContent: // Tab
            case 0x0D when
                !_analysisTokenBuffer.HasContent: // Enter
                ResetForContextFreeKey("EmptyDelimiter", virtualKey);
                return true;

            case 0x09: // Non-empty delimiters need token analysis below.
            case 0x0D:
                return false;

            case 0x1B: // Escape
            case 0x21: // Page Up
            case 0x22: // Page Down
            case 0x23: // End
            case 0x24: // Home
            case 0x25: // Left
            case 0x26: // Up
            case 0x27: // Right
            case 0x28: // Down
            case 0x2D: // Insert
            case 0x2E: // Delete
                ResetForContextFreeKey("NavigationKey", virtualKey);
                return true;

            case 0x20 when
                _wordBuffer.CurrentWordLength == 0 &&
                !_analysisTokenBuffer.HasContent: // Space
                ResetForContextFreeKey("EmptyWhitespace", virtualKey);
                return true;
        }

        if (KeyboardCharacterTranslator.IsTextKey(virtualKey))
        {
            return false;
        }

        ResetForContextFreeKey("UnsupportedKey", virtualKey);
        return true;
    }

    private void ResetForContextFreeKey(
        string reason,
        uint virtualKey)
    {
        InvalidateTransientCorrectionsForUserInput(virtualKey);
        LogBufferReset($"{reason}:{virtualKey}");
        _wordBuffer.Reset();
        _analysisTokenBuffer.Reset();
        _shortPhraseBuffer.Reset();
        if (_incompleteTokenSuppressed &&
            IsReliableTokenBoundary(virtualKey))
        {
            _incompleteTokenSuppressed = false;
            _diagnosticLog.Info("InputTokenContinuityRecovered");
        }
    }

    internal static bool IsSoftLineBreak(
        uint virtualKeyCode,
        KeyboardModifiers modifiers) =>
        virtualKeyCode == 0x0D &&
        modifiers == KeyboardModifiers.Shift;

    private static string FormatHotkey(HotkeyGesture hotkey)
    {
        var parts = new List<string>();
        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Shift))
        {
            parts.Add("Shift");
        }

        parts.Add(hotkey.VirtualKeyCode switch
        {
            0x03 or 0x13 => "Break",
            >= 0x70 and <= 0x7B =>
                $"F{hotkey.VirtualKeyCode - 0x6F}",
            _ => $"VK_{hotkey.VirtualKeyCode:X2}"
        });
        return string.Join("+", parts);
    }
}
