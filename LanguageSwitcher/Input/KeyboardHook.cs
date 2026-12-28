using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Input;

internal enum DeferredInputTransactionPath
{
    ContinuedBoundaryGate,
    Fresh,
    FreshAfterExpiredBoundaryGate,
    Busy,
    BoundaryPredicateRejected,
    StrictPredicateRejected
}

internal readonly record struct DeferredInputTransactionResult(
    bool Dispatched,
    DeferredInputTransactionPath Path,
    int DeferredEventCount,
    string? FailureStage = null);

/// <summary>
/// Устанавливает низкоуровневый Windows keyboard hook. Callback только
/// создаёт компактное событие; обработка выполняется вне callback.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int HcAction = 0;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint LlkhfExtended = 0x01;
    private const uint LlkhfInjected = 0x10;
    private const uint LlkhfUp = 0x80;
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint WmQuit = 0x0012;
    private const uint PmNoRemove = 0x0000;

    internal const int BoundaryDecisionGateTimeoutMilliseconds = 20;
    private static readonly TimeSpan SpaceRolloverReplayCheckTimeout = TimeSpan.FromMilliseconds(100);

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkCapital = 0x14;
    private const uint VkSpace = 0x20;
    private const int VkLeftWindows = 0x5B;
    private const int VkRightWindows = 0x5C;

    private readonly HookProcedure _hookProcedure;
    private readonly object _lifecycleLock = new();
    private readonly object _deferredPhysicalInputLock = new();
    private readonly List<DeferredKeyEvent> _deferredPhysicalInput = [];
    private readonly HashSet<uint> _suppressedKeyUps = [];
    private readonly Dictionary<uint, KeyboardEvent>
        _deferredBoundaryKeyDowns = [];
    private readonly HotkeyModifierLatch _modifierLatch = new();
    private readonly System.Threading.Timer _boundaryDecisionGateTimer;
    private nint _hookHandle;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private Exception? _hookThreadFailure;
    private bool _deferPhysicalInput;
    private bool _observeDeferredSpaceRollover;
    private SpaceRolloverReplayCheck? _spaceRolloverReplayCheck;
    private volatile bool _spaceObservedWhileHeld;
    private KeyboardLayoutService.ActiveKeyboardContext _deferredInputContext;
    private long _deferredInputGeneration;
    private bool _deferredInputCancelled;
    private long _nextBoundaryDecisionGateId;
    private long _activeBoundaryDecisionGateId;
    private bool _disposed;

    public KeyboardHook()
    {
        _hookProcedure = HookCallback;
        _boundaryDecisionGateTimer = new System.Threading.Timer(
            _ => ExpireBoundaryDecisionGate(),
            null,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public event Action<KeyboardEvent>? KeyPressed;

    internal event Action<bool, Exception?>? BoundaryDecisionGateFinished;
    internal event Action<int>? DeferredInputDiscarded;
    internal Func<long>? ReadInputContextGeneration { get; set; }
    internal Func<KeyboardEvent, SpaceRolloverReplayCheck?>? CaptureSpaceRolloverReplayCheck { get; set; }

    internal bool DeferredInputContextIsCurrent
    {
        get
        {
            lock (_deferredPhysicalInputLock)
                return !_deferPhysicalInput || CheckDeferredInputContext();
        }
    }

    public HotkeyResolver? ResolveHotkey { get; set; }

    internal Func<KeyboardEvent, bool>? ShouldStartBoundaryDecisionGate
    {
        get;
        set;
    }

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _hookThread?.IsAlive == true &&
                       _hookHandle != nint.Zero;
            }
        }
    }

    internal DeferredInputTransactionResult TryRunWithDeferredPhysicalInput(
        long boundaryDecisionGateId,
        Func<bool> canDispatchWithBoundaryGate,
        Func<bool> canDispatchWithoutBoundaryGate,
        Action operation)
    {
        return TryRunWithDeferredPhysicalInput(
            boundaryDecisionGateId,
            canDispatchWithBoundaryGate,
            canDispatchWithoutBoundaryGate,
            operation,
            out _);
    }

    internal DeferredInputTransactionResult TryRunWithDeferredPhysicalInput(
        long boundaryDecisionGateId,
        Func<bool> canDispatchWithBoundaryGate,
        Func<bool> canDispatchWithoutBoundaryGate,
        Action operation,
        out DeferredInputTransactionResult observation)
    {
        ArgumentNullException.ThrowIfNull(canDispatchWithBoundaryGate);
        ArgumentNullException.ThrowIfNull(canDispatchWithoutBoundaryGate);
        ArgumentNullException.ThrowIfNull(operation);
        observation = default;

        bool continuedBoundaryGate;
        lock (_deferredPhysicalInputLock)
        {
            if (boundaryDecisionGateId != 0 &&
                _activeBoundaryDecisionGateId == boundaryDecisionGateId &&
                _deferPhysicalInput)
            {
                _activeBoundaryDecisionGateId = 0;
                _boundaryDecisionGateTimer.Change(
                    Timeout.Infinite,
                    Timeout.Infinite);
                continuedBoundaryGate = true;
            }
            else
            {
                if (_deferPhysicalInput)
                {
                    observation = new DeferredInputTransactionResult(
                        false,
                        DeferredInputTransactionPath.Busy,
                        0);
                    return observation;
                }

                BeginDeferredInput();
                continuedBoundaryGate = false;
            }
        }

        var path = continuedBoundaryGate
            ? DeferredInputTransactionPath.ContinuedBoundaryGate
            : boundaryDecisionGateId != 0
                ? DeferredInputTransactionPath.FreshAfterExpiredBoundaryGate
                : DeferredInputTransactionPath.Fresh;
        var dispatched = false;
        var deferredEventCount = 0;
        string? failureStage = "DispatchCheck";
        try
        {
            var canDispatch = continuedBoundaryGate
                ? canDispatchWithBoundaryGate
                : canDispatchWithoutBoundaryGate;
            if (!canDispatch())
            {
                path = continuedBoundaryGate
                    ? DeferredInputTransactionPath.BoundaryPredicateRejected
                    : DeferredInputTransactionPath.StrictPredicateRejected;
            }
            else
            {
                failureStage = "Injection";
                operation();
                dispatched = true;
            }
            failureStage = null;
        }
        finally
        {
            try
            {
#if BREAK_SELECTION
                if (continuedBoundaryGate && _spaceRolloverReplayCheck is { } check &&
                    _wordSelectionGateId == boundaryDecisionGateId)
                    _ = CompleteBoundaryDecisionGateAsync(boundaryDecisionGateId, check, expired: false);
                else
#endif
                    FlushDeferredPhysicalInput(out deferredEventCount);
            }
            catch
            {
                failureStage = "DeferredReplay";
                throw;
            }
            finally
            {
                observation = new DeferredInputTransactionResult(
                    dispatched,
                    path,
                    deferredEventCount,
                    failureStage);
            }
        }

        return observation;
    }

    public void Start()
    {
        ManualResetEventSlim started;
        Thread hookThread;
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_hookThread?.IsAlive == true)
            {
                return;
            }

            _suppressedKeyUps.Clear();
            _deferredBoundaryKeyDowns.Clear();
            _spaceObservedWhileHeld = false;
            _modifierLatch.Clear();
            lock (_deferredPhysicalInputLock)
            {
                _deferredPhysicalInput.Clear();
                _deferPhysicalInput = false;
                _observeDeferredSpaceRollover = false;
                _spaceRolloverReplayCheck = null;
                _activeBoundaryDecisionGateId = 0;
                _boundaryDecisionGateTimer.Change(
                    Timeout.Infinite,
                    Timeout.Infinite);
            }
            _hookThreadFailure = null;
            started = new ManualResetEventSlim();
            hookThread = new Thread(() => RunHookLoop(started))
            {
                IsBackground = true,
                Name = "LanguageSwitcher.KeyboardHook"
            };
            _hookThread = hookThread;
            hookThread.Start();
        }

        if (!started.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException(
                "Поток глобального перехвата клавиатуры не запустился.");
        }

        var failure = _hookThreadFailure;
        if (failure is not null)
        {
            hookThread.Join();
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_hookThread, hookThread))
                {
                    _hookThread = null;
                }
            }

            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Stop()
    {
        Exception? deferredReplayFailure = null;
        try
        {
            lock (_deferredPhysicalInputLock)
            {
                if (_observeDeferredSpaceRollover) _deferredInputCancelled = true;
            }
            FlushDeferredPhysicalInput();
        }
        catch (Exception exception)
        {
            deferredReplayFailure = exception;
        }

        Thread? hookThread;
        uint hookThreadId;
        lock (_lifecycleLock)
        {
            hookThread = _hookThread;
            hookThreadId = _hookThreadId;
        }

        if (hookThread is null)
        {
            if (deferredReplayFailure is not null)
            {
                ExceptionDispatchInfo.Capture(
                    deferredReplayFailure).Throw();
            }

            return;
        }

        if (hookThread.IsAlive &&
            hookThreadId != 0 &&
            !PostThreadMessage(hookThreadId, WmQuit, 0, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (!hookThread.Join(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException(
                "Поток глобального перехвата клавиатуры не остановился.");
        }

        var failure = _hookThreadFailure ?? deferredReplayFailure;
        lock (_lifecycleLock)
        {
            if (ReferenceEquals(_hookThread, hookThread))
            {
                _hookThread = null;
            }

            _suppressedKeyUps.Clear();
            _deferredBoundaryKeyDowns.Clear();
            _spaceObservedWhileHeld = false;
            _modifierLatch.Clear();
            lock (_deferredPhysicalInputLock)
            {
                _deferredPhysicalInput.Clear();
                _deferPhysicalInput = false;
                _observeDeferredSpaceRollover = false;
                _spaceRolloverReplayCheck = null;
                _activeBoundaryDecisionGateId = 0;
                _boundaryDecisionGateTimer.Change(
                    Timeout.Infinite,
                    Timeout.Infinite);
            }
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private void RunHookLoop(ManualResetEventSlim started)
    {
        try
        {
            _hookThreadId = GetCurrentThreadId();
            _ = PeekMessage(out _, nint.Zero, 0, 0, PmNoRemove);
            _hookHandle = SetWindowsHookEx(
                WhKeyboardLl,
                _hookProcedure,
                GetModuleHandle(null),
                0);
            if (_hookHandle == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            started.Set();
            int result;
            while ((result = GetMessage(
                       out var message,
                       nint.Zero,
                       0,
                       0)) > 0)
            {
                _ = TranslateMessage(message);
                _ = DispatchMessage(message);
            }

            if (result < 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        catch (Exception exception)
        {
            _hookThreadFailure = exception;
        }
        finally
        {
            if (_hookHandle != nint.Zero)
            {
                if (!UnhookWindowsHookEx(_hookHandle) &&
                    _hookThreadFailure is null)
                {
                    _hookThreadFailure = new Win32Exception(
                        Marshal.GetLastWin32Error());
                }

                _hookHandle = nint.Zero;
            }

            _hookThreadId = 0;
            started.Set();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Stop();
        }
        finally
        {
            _disposed = true;
            _boundaryDecisionGateTimer.DisposeAsync()
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
    }

    private nint HookCallback(int code, nuint message, nint dataPointer)
    {
        if (code < HcAction)
        {
            return CallNextHookEx(_hookHandle, code, message, dataPointer);
        }

        var messageCode = unchecked((int)message);
        var isKeyDown = messageCode is WmKeyDown or WmSysKeyDown;
        var isKeyUp = messageCode is WmKeyUp or WmSysKeyUp;

        if (!isKeyDown && !isKeyUp)
        {
            return CallNextHookEx(_hookHandle, code, message, dataPointer);
        }

        var nativeEvent = Marshal.PtrToStructure<KbdLlHookStruct>(dataPointer);
        var isOwnSyntheticInput =
            nativeEvent.ExtraInfo == InputConstants.SyntheticInputMarker;
        var isRolloverReplay = nativeEvent.ExtraInfo == InputConstants.SpaceRolloverReplayMarker;
        if (!isOwnSyntheticInput && !isRolloverReplay &&
            TryDeferPhysicalInput(nativeEvent, onlySpaceRollover: true))
        {
            return 1;
        }
        if (isKeyUp && !isOwnSyntheticInput)
        {
            _modifierLatch.Release(nativeEvent.VirtualKeyCode);
            if (nativeEvent.VirtualKeyCode == VkSpace) _spaceObservedWhileHeld = false;
        }

        var modifiers = _modifierLatch.Merge(GetModifiers());
        var hotkeyCommand = HotkeyCommand.None;

        if (isKeyDown && !isOwnSyntheticInput)
        {
            try
            {
                var activeContext = KeyboardLayoutService.GetActiveContext();
                hotkeyCommand = ResolveHotkey?.Invoke(
                    nativeEvent.VirtualKeyCode,
                    modifiers,
                    activeContext.ForegroundProcessId)
                    ?? HotkeyCommand.None;
                if (hotkeyCommand != HotkeyCommand.None)
                {
                    _modifierLatch.Preserve(modifiers);
                }

                var isHotkeyRepeat =
                    hotkeyCommand != HotkeyCommand.None &&
                    _suppressedKeyUps.Contains(nativeEvent.VirtualKeyCode);

                if (!isHotkeyRepeat)
                {
                    var keyboardEvent = new KeyboardEvent(
                        nativeEvent.VirtualKeyCode,
                        nativeEvent.ScanCode,
                        modifiers,
                        (GetKeyState(VkCapital) & 1) != 0,
                        (nativeEvent.Flags & LlkhfExtended) != 0,
                        (nativeEvent.Flags & LlkhfInjected) != 0,
                        nativeEvent.ExtraInfo,
                        activeContext.ForegroundWindow,
                        activeContext.InputTargetWindow,
                        activeContext.KeyboardLayout,
                        activeContext.ForegroundProcessId,
                        hotkeyCommand);

                    if (PublishOverlappedSpace(nativeEvent, keyboardEvent, isRolloverReplay))
                    {
                        return 1;
                    }

                    if (ShouldDeferUntilKeyUp(
                            nativeEvent.VirtualKeyCode,
                            hotkeyCommand))
                    {
                        if (nativeEvent.VirtualKeyCode == VkSpace && _spaceObservedWhileHeld)
                            keyboardEvent = keyboardEvent with { IsRepeatedBoundary = true };
                        if (!_deferredBoundaryKeyDowns.TryAdd(
                            nativeEvent.VirtualKeyCode,
                            keyboardEvent))
                        {
                            _deferredBoundaryKeyDowns[nativeEvent.VirtualKeyCode] =
                                _deferredBoundaryKeyDowns[nativeEvent.VirtualKeyCode] with
                                { IsRepeatedBoundary = true };
                        }
                    }
                    else
                    {
                        KeyPressed?.Invoke(keyboardEvent);
                    }
                }
            }
            catch
            {
                // Ошибка наблюдателя не должна блокировать клавиатуру.
            }
        }

        if (hotkeyCommand != HotkeyCommand.None)
        {
            _suppressedKeyUps.Add(nativeEvent.VirtualKeyCode);
            return 1;
        }

        if (isKeyUp &&
            _suppressedKeyUps.Remove(nativeEvent.VirtualKeyCode))
        {
            return 1;
        }

        var boundaryDecisionGateStartedHere = false;
        if (isKeyUp &&
            !isOwnSyntheticInput &&
            _deferredBoundaryKeyDowns.Remove(
                nativeEvent.VirtualKeyCode,
                out var deferredEvent))
        {
            long boundaryDecisionGateId = 0;
            try
            {
                if (!deferredEvent.IsRepeatedBoundary &&
                    ShouldStartBoundaryDecisionGate?.Invoke(
                        deferredEvent) == true)
                {
                    boundaryDecisionGateId =
                        TryBeginBoundaryDecisionGate();
                    boundaryDecisionGateStartedHere =
                        boundaryDecisionGateId != 0;
                }

                KeyPressed?.Invoke(deferredEvent with
                {
                    BoundaryDecisionGateId = boundaryDecisionGateId
                });
            }
            catch
            {
                ReleaseBoundaryDecisionGate(boundaryDecisionGateId);
                // Ошибка наблюдателя не должна блокировать клавиатуру.
            }
        }

        if (!isOwnSyntheticInput && !isRolloverReplay &&
            !boundaryDecisionGateStartedHere &&
            TryDeferPhysicalInput(nativeEvent))
        {
            return 1;
        }

        return CallNextHookEx(_hookHandle, code, message, dataPointer);
    }

    private bool PublishOverlappedSpace(KbdLlHookStruct nativeEvent, KeyboardEvent following, bool isRolloverReplay)
    {
        if (following.VirtualKeyCode == VkSpace || following.HotkeyCommand != HotkeyCommand.None ||
            (following.Modifiers & (KeyboardModifiers.Control | KeyboardModifiers.Alt | KeyboardModifiers.Windows)) != 0 ||
            !KeyboardCharacterTranslator.IsTextKey(following.VirtualKeyCode) ||
            !_deferredBoundaryKeyDowns.Remove(VkSpace, out var space))
            return false;

        _spaceObservedWhileHeld = true;
        long gate = 0;
        try
        {
            if (!isRolloverReplay && !space.IsRepeatedBoundary &&
                space.Modifiers == KeyboardModifiers.None && following.Modifiers == KeyboardModifiers.None &&
                space.CapsLock == following.CapsLock &&
                space.ForegroundWindow == following.ForegroundWindow &&
                space.InputTargetWindow == following.InputTargetWindow &&
                space.ForegroundProcessId == following.ForegroundProcessId &&
                space.KeyboardLayout == following.KeyboardLayout &&
                CaptureSpaceRolloverReplayCheck?.Invoke(space) is { } verifyReplay)
            {
                gate = TryBeginBoundaryDecisionGate(space, CreateDeferredKeyEvent(nativeEvent), verifyReplay);
            }

            KeyPressed?.Invoke(space with
            {
                BoundaryDecisionGateId = gate,
                IsSpaceRollover = true
            });
        }
        catch
        {
            // If stored, let the gate replay the physical letter even when
            // the observer failed; it must not also pass this callback.
            if (gate != 0)
            {
                try { ReleaseBoundaryDecisionGate(gate); }
                catch { /* The replay path releases its gate on failure. */ }
            }
        }
        return gate != 0;
    }

    internal long TryBeginBoundaryDecisionGate() => TryBeginBoundaryDecisionGate(null, default, null);

#if BREAK_SELECTION
    private long _wordSelectionGateId;
    // Break starts the hold before selection, not on the first overlapping letter.
    internal long TryBeginWordSelectionGate(KeyboardEvent key, SpaceRolloverReplayCheck verifyReplay)
    {
        lock (_deferredPhysicalInputLock)
        {
            // Keep the original probe/commit budget separate from the editor's Ctrl+C response.
            var id = TryBeginBoundaryDecisionGate(key, null, verifyReplay,
                timeoutMilliseconds: 200 + InputInjector.WordCopyTimeoutMilliseconds);
            if (id != 0) _wordSelectionGateId = id;
            return id;
        }
    }

    internal bool IsWordSelectionGateActive(long id)
    {
        lock (_deferredPhysicalInputLock)
            return id != 0 && _activeBoundaryDecisionGateId == id && CheckDeferredInputContext();
    }
#endif

    private long TryBeginBoundaryDecisionGate(KeyboardEvent? rolloverBoundary, DeferredKeyEvent? firstRolloverKey,
        SpaceRolloverReplayCheck? verifyReplay, int timeoutMilliseconds = BoundaryDecisionGateTimeoutMilliseconds)
    {
        lock (_deferredPhysicalInputLock)
        {
            if (_deferPhysicalInput)
            {
                return 0;
            }

            var gateId = unchecked(++_nextBoundaryDecisionGateId);
            if (gateId == 0)
            {
                gateId = unchecked(++_nextBoundaryDecisionGateId);
            }

            BeginDeferredInput(observeSpaceRollover: rolloverBoundary is not null);
            if (rolloverBoundary is not null)
            {
                if (!_deferredInputContext.FocusKnown ||
                    _deferredInputContext.ForegroundWindow != rolloverBoundary.ForegroundWindow ||
                    _deferredInputContext.InputTargetWindow != rolloverBoundary.InputTargetWindow ||
                    _deferredInputContext.ForegroundProcessId != rolloverBoundary.ForegroundProcessId ||
                    _deferredInputContext.KeyboardLayout != rolloverBoundary.KeyboardLayout)
                {
                    _deferPhysicalInput = false;
                    _observeDeferredSpaceRollover = false;
                    return 0;
                }
                if (firstRolloverKey is { } first) _deferredPhysicalInput.Add(first);
                _spaceRolloverReplayCheck = verifyReplay;
            }
            _activeBoundaryDecisionGateId = gateId;
            _boundaryDecisionGateTimer.Change(
                timeoutMilliseconds,
                Timeout.Infinite);
            return gateId;
        }
    }

    internal bool ReleaseBoundaryDecisionGate(long gateId)
    {
        if (gateId == 0)
        {
            return false;
        }

        SpaceRolloverReplayCheck? verifyReplay;
        lock (_deferredPhysicalInputLock)
        {
            if (_activeBoundaryDecisionGateId != gateId)
            {
                return false;
            }

            _activeBoundaryDecisionGateId = 0;
            verifyReplay = _spaceRolloverReplayCheck;
            _boundaryDecisionGateTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (verifyReplay is null)
        {
            FlushDeferredPhysicalInput();
        }
        else
        {
            // A release may be requested by the hook callback itself. Do not
            // wait for a logical focus probe on the low-level hook thread.
            _ = Task.Run(() => CompleteBoundaryDecisionGateAsync(gateId, verifyReplay, expired: false));
        }
        return true;
    }

    internal void DiscardSpaceRollover(long gateId)
    {
        if (gateId == 0) return;
        lock (_deferredPhysicalInputLock)
        {
            if (_observeDeferredSpaceRollover && _nextBoundaryDecisionGateId == gateId)
                _deferredInputCancelled = true;
        }
    }

    internal void UpdateSpaceRolloverAfterConfirmedPromotion(
        long gateId, InputFocusIdentity previous, InputFocusIdentity current)
    {
        if (gateId == 0) return;
        lock (_deferredPhysicalInputLock)
        {
            if (_observeDeferredSpaceRollover && _nextBoundaryDecisionGateId == gateId && !_deferredInputCancelled)
                _spaceRolloverReplayCheck?.UpdateAfterConfirmedPromotion(previous, current);
        }
    }

    private void ExpireBoundaryDecisionGate()
    {
        long expiredGateId;
        SpaceRolloverReplayCheck? verifyReplay;
        lock (_deferredPhysicalInputLock)
        {
            if (_activeBoundaryDecisionGateId == 0 ||
                !_deferPhysicalInput)
            {
                return;
            }

            expiredGateId = _activeBoundaryDecisionGateId;
            verifyReplay = _spaceRolloverReplayCheck;
            _activeBoundaryDecisionGateId = 0;
            _boundaryDecisionGateTimer.Change(
                Timeout.Infinite,
                Timeout.Infinite);
        }

        _ = CompleteBoundaryDecisionGateAsync(expiredGateId, verifyReplay, expired: true);
    }

    private async Task CompleteBoundaryDecisionGateAsync(
        long gateId, SpaceRolloverReplayCheck? verifyReplay, bool expired)
    {
        Exception? flushFailure = null;
        try
        {
            if (verifyReplay is not null)
            {
                // Native focus alone cannot distinguish virtual fields.
                using var timeout = new CancellationTokenSource(SpaceRolloverReplayCheckTimeout);
                var accepted = false;
                try
                {
                    accepted = await verifyReplay.VerifyAsync(timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch { /* No confirmation must not authorize replay. */ }
                if (!accepted) DiscardSpaceRollover(gateId);
            }
            FlushDeferredPhysicalInput(out _, verifyReplay is null ? 0 : gateId);
        }
        catch (Exception exception)
        {
            flushFailure = exception;
        }

        try
        {
            BoundaryDecisionGateFinished?.Invoke(expired, flushFailure);
        }
        catch
        {
            // Диагностика не должна прерывать завершение обработки.
        }
    }

    private void BeginDeferredInput(bool observeSpaceRollover = false)
    {
        _deferPhysicalInput = true;
        _observeDeferredSpaceRollover = observeSpaceRollover;
        _spaceRolloverReplayCheck = null;
        _deferredInputContext = KeyboardLayoutService.GetActiveContext();
        _deferredInputGeneration = ReadInputContextGeneration?.Invoke() ?? 0;
        _deferredInputCancelled = false;
    }

    private bool CheckDeferredInputContext()
    {
        if (_deferredInputCancelled) return false;
        var current = KeyboardLayoutService.GetActiveContext();
        if (!_deferredInputContext.FocusKnown || !current.FocusKnown ||
            current.ForegroundWindow != _deferredInputContext.ForegroundWindow ||
            current.InputTargetWindow != _deferredInputContext.InputTargetWindow ||
            current.ForegroundProcessId != _deferredInputContext.ForegroundProcessId ||
            (ReadInputContextGeneration?.Invoke() ?? 0) != _deferredInputGeneration)
            _deferredInputCancelled = true;
        return !_deferredInputCancelled;
    }

    private bool TryDeferPhysicalInput(KbdLlHookStruct nativeEvent, bool onlySpaceRollover = false)
    {
        lock (_deferredPhysicalInputLock)
        {
            if (!_deferPhysicalInput || (onlySpaceRollover && !_observeDeferredSpaceRollover))
            {
                return false;
            }

            if (!CheckDeferredInputContext()) return false;

            _deferredPhysicalInput.Add(CreateDeferredKeyEvent(nativeEvent));
            return true;
        }
    }

    private static DeferredKeyEvent CreateDeferredKeyEvent(KbdLlHookStruct nativeEvent) => new(
        nativeEvent.VirtualKeyCode, nativeEvent.ScanCode,
        (nativeEvent.Flags & LlkhfExtended) != 0, (nativeEvent.Flags & LlkhfUp) != 0);

    private void FlushDeferredPhysicalInput() =>
        FlushDeferredPhysicalInput(out _);

    private void FlushDeferredPhysicalInput(out int deferredEventCount, long expectedRolloverGateId = 0)
    {
        deferredEventCount = 0;
        try
        {
            while (true)
            {
                DeferredKeyEvent[] deferred;
                var discard = false;
                bool observeSpaceRollover;
                lock (_deferredPhysicalInputLock)
                {
                    if (expectedRolloverGateId != 0 && (!_observeDeferredSpaceRollover ||
                        _nextBoundaryDecisionGateId != expectedRolloverGateId)) return;
                    if (_deferredPhysicalInput.Count == 0)
                    {
                        _deferPhysicalInput = false;
                        _observeDeferredSpaceRollover = false;
                        _spaceRolloverReplayCheck = null;
                        _activeBoundaryDecisionGateId = 0;
                        _boundaryDecisionGateTimer.Change(
                            Timeout.Infinite,
                            Timeout.Infinite);
                        return;
                    }

                    deferred = [.. _deferredPhysicalInput];
                    _deferredPhysicalInput.Clear();
                    discard = !CheckDeferredInputContext();
                    observeSpaceRollover = _observeDeferredSpaceRollover;
                }

                deferredEventCount += deferred.Length;
                if (discard)
                {
                    // A down may be an autorepeat of a press delivered before
                    // this transaction. Always preserve releases, never text/down.
                    var releases = deferred.Where(item => item.IsKeyUp).ToArray();
                    if (observeSpaceRollover && releases.Any(item => item.VirtualKeyCode == VkSpace))
                        _spaceObservedWhileHeld = false;
                    SendDeferredPhysicalInput(releases);
                    try { DeferredInputDiscarded?.Invoke(deferred.Length); }
                    catch { /* Diagnostics must not retain physical input. */ }
                }
                else SendDeferredPhysicalInput(deferred, observeSpaceRollover);
            }
        }
        catch
        {
            lock (_deferredPhysicalInputLock)
            {
                _deferPhysicalInput = false;
                _observeDeferredSpaceRollover = false;
                _spaceRolloverReplayCheck = null;
                _activeBoundaryDecisionGateId = 0;
                deferredEventCount += _deferredPhysicalInput.Count;
                _deferredPhysicalInput.Clear();
                _boundaryDecisionGateTimer.Change(
                    Timeout.Infinite,
                    Timeout.Infinite);
            }

            throw;
        }
    }

    private static void SendDeferredPhysicalInput(
        IReadOnlyList<DeferredKeyEvent> deferred,
        bool observeSpaceRollover = false)
    {
        if (deferred.Count == 0)
        {
            return;
        }

        var inputs = deferred.Select(item => new NativeInput
        {
            Type = 1,
            Data = new NativeInputUnion
            {
                Keyboard = new NativeKeyboardInput
                {
                    VirtualKey = checked((ushort)item.VirtualKeyCode),
                    ScanCode = checked((ushort)item.ScanCode),
                    Flags =
                        (item.IsExtended ? KeyEventExtendedKey : 0) |
                        (item.IsKeyUp ? KeyEventKeyUp : 0),
                    ExtraInfo = observeSpaceRollover
                        ? InputConstants.SpaceRolloverReplayMarker : InputConstants.SyntheticInputMarker
                }
            }
        }).ToArray();
        var sent = SendInput(
            (uint)inputs.Length,
            inputs,
            Marshal.SizeOf<NativeInput>());
        if (sent != inputs.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    internal static bool ShouldDeferUntilKeyUp(
        uint virtualKeyCode,
        HotkeyCommand hotkeyCommand) =>
        hotkeyCommand == HotkeyCommand.None &&
        virtualKeyCode is 0x09 or 0x0D or 0x20;

    private static KeyboardModifiers GetModifiers()
    {
        var modifiers = KeyboardModifiers.None;

        if (IsPressed(VkShift))
        {
            modifiers |= KeyboardModifiers.Shift;
        }

        if (IsPressed(VkControl))
        {
            modifiers |= KeyboardModifiers.Control;
        }

        if (IsPressed(VkMenu))
        {
            modifiers |= KeyboardModifiers.Alt;
        }

        if (IsPressed(VkLeftWindows) || IsPressed(VkRightWindows))
        {
            modifiers |= KeyboardModifiers.Windows;
        }

        return modifiers;
    }

    private static bool IsPressed(int virtualKey) =>
        (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private delegate nint HookProcedure(int code, nuint message, nint dataPointer);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint
    {
        public readonly int X;
        public readonly int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeMessage
    {
        public readonly nint Window;
        public readonly uint Message;
        public readonly nuint WParam;
        public readonly nint LParam;
        public readonly uint Time;
        public readonly NativePoint Point;
        public readonly uint Private;
    }

    public delegate HotkeyCommand HotkeyResolver(
        uint virtualKeyCode,
        KeyboardModifiers modifiers,
        uint foregroundProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct KbdLlHookStruct
    {
        public readonly uint VirtualKeyCode;
        public readonly uint ScanCode;
        public readonly uint Flags;
        public readonly uint Time;
        public readonly nuint ExtraInfo;
    }

    private readonly record struct DeferredKeyEvent(
        uint VirtualKeyCode,
        uint ScanCode,
        bool IsExtended,
        bool IsKeyUp);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        public uint Type;
        public NativeInputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct NativeInputUnion
    {
        [FieldOffset(0)] public NativeKeyboardInput Keyboard;
        [FieldOffset(0)] public NativeMouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeKeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hookId,
        HookProcedure hookProcedure,
        nint moduleHandle,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hookHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(
        out NativeMessage message,
        nint window,
        uint minimumMessage,
        uint maximumMessage);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out NativeMessage message,
        nint window,
        uint minimumMessage,
        uint maximumMessage,
        uint removeMessage);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(
        in NativeMessage message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(
        in NativeMessage message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(
        uint threadId,
        uint message,
        nuint wParam,
        nint lParam);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hookHandle,
        int code,
        nuint message,
        nint dataPointer);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(
        uint count,
        [In] NativeInput[] inputs,
        int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}

internal sealed class HotkeyModifierLatch
{
    private KeyboardModifiers _modifiers;

    public KeyboardModifiers Merge(KeyboardModifiers observed) =>
        observed | _modifiers;

    public void Preserve(KeyboardModifiers modifiers) =>
        _modifiers |= modifiers;

    public void Release(uint virtualKeyCode) =>
        _modifiers &= ~ToModifier(virtualKeyCode);

    public void Clear() => _modifiers = KeyboardModifiers.None;

    private static KeyboardModifiers ToModifier(uint virtualKeyCode) =>
        virtualKeyCode switch
        {
            0x10 or 0xA0 or 0xA1 => KeyboardModifiers.Shift,
            0x11 or 0xA2 or 0xA3 => KeyboardModifiers.Control,
            0x12 or 0xA4 or 0xA5 => KeyboardModifiers.Alt,
            0x5B or 0x5C => KeyboardModifiers.Windows,
            _ => KeyboardModifiers.None
        };
}
