using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Input;

/// <summary>
/// Заменяет текст одним способом: удаляет известное число введённых знаков
/// обычными клавишными событиями. Обычная сборка вводит текст проверенным
/// пакетом клавиш; старый clipboard-путь доступен только для диагностики.
/// </summary>
public sealed class InputInjector
{
    private const ushort VkBack = 0x08;
    private const ushort VkEnter = 0x0D;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkAlt = 0x12;
    private const ushort VkLeft = 0x25;
    private const ushort VkRight = 0x27;
#if BREAK_SELECTION
    internal static void CollapsePreviousWordSelection(Func<bool> canCommit) =>
        SendEventSequence([new(InputSequenceAction.VirtualKeyDown, VkRight),
            new(InputSequenceAction.VirtualKeyUp, VkRight)], canCommit);
#endif
    private const ushort VkC = 0x43;
    private const ushort VkV = 0x56;
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint MapVkToScanCode = 0;
    private static readonly TimeSpan ClipboardSelectionDelay =
        TimeSpan.FromMilliseconds(80);
    internal const int WordCopyTimeoutMilliseconds = 300;
    private static readonly TimeSpan ClipboardReplacementLeaseDuration =
        TimeSpan.FromMilliseconds(750);
    internal event Action<Exception>? ClipboardRestoreFailed;
    internal event Action? ClipboardPublished;

    private readonly object _clipboardLeaseLock = new();
    private ClipboardDataSnapshot? _clipboardLeaseOriginal;
    private uint _clipboardLeaseSequence;
    private long _clipboardLeaseGeneration;
    private bool _clipboardLeaseRestoreFailureReported;

#if EXPERIMENTAL_DIRECT_INPUT
    internal Func<nint>? ResolveKeyboardLayout { get; set; }
    internal Action<nint>? ActivateKeyboardLayout { get; set; }
    internal Func<nint>? ReadCurrentKeyboardLayout { get; set; }
    internal bool ReplacementCapsLock { get; set; }
#endif
    internal static string MethodName =>
#if EXPERIMENTAL_DIRECT_INPUT
        "DirectKeyboardBatch";
#else
        "ClipboardKeyEvents";
#endif

    internal Func<bool>? CanCommitReplacement { get; set; }
    internal Action? ReplacementPacketAccepted { get; set; }
    internal Action? ReplacementDispatched { get; set; }
    internal Action? ReplacementCompleted { get; set; }

    public void ReplaceText(
        int charactersToDelete,
        string replacement,
        char? trailingCharacter,
        KeyboardModifiers modifiersToNeutralize =
            KeyboardModifiers.None,
        bool selectReplacement = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(
            charactersToDelete);
        ArgumentNullException.ThrowIfNull(replacement);

        var replacementCaretUnits = selectReplacement
            ? StringInfo.ParseCombiningCharacters(replacement).Length
            : 0;
#if EXPERIMENTAL_DIRECT_INPUT
        ReplaceUsingKeyboard(replacement, trailingCharacter, charactersToDelete,
            modifiersToNeutralize, replacementCaretUnits, restoreSoftLineBreak: false);
#else
        var textToPaste = trailingCharacter.HasValue
            ? string.Concat(replacement, trailingCharacter.Value)
            : replacement;
        var sequence = CreateClipboardPasteSequence(
            charactersToDelete,
            modifiersToNeutralize,
            replacementCaretUnits,
            restoreSoftLineBreak: false);
        ReplaceUsingClipboard(textToPaste, sequence);
#endif
    }

    public void ReplaceTextBeforeSoftLineBreak(
        int tokenCharactersToDelete,
        string replacement,
        KeyboardModifiers modifiersToNeutralize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(
            tokenCharactersToDelete);
        ArgumentNullException.ThrowIfNull(replacement);

#if EXPERIMENTAL_DIRECT_INPUT
        ReplaceUsingKeyboard(replacement, null, tokenCharactersToDelete + 1,
            modifiersToNeutralize, 0, restoreSoftLineBreak: true);
#else
        var sequence = CreateClipboardPasteSequence(
            tokenCharactersToDelete + 1,
            modifiersToNeutralize,
            replacementCaretUnits: 0,
            restoreSoftLineBreak: true);
        ReplaceUsingClipboard(replacement, sequence);
#endif
    }

#if EXPERIMENTAL_DIRECT_INPUT
    private void ReplaceUsingKeyboard(string replacement, char? trailingCharacter,
        int charactersToDelete, KeyboardModifiers modifiers, int caretUnits, bool restoreSoftLineBreak)
    {
        if (CanCommitReplacement?.Invoke() == false) throw new InputSupersededException();
        var layout = ResolveKeyboardLayout?.Invoke() ??
            throw new InvalidOperationException("Replacement layout was not prepared.");
        var sequence = KeyboardReplacementBuilder.Create(replacement, trailingCharacter,
            charactersToDelete, layout, ReplacementCapsLock, modifiers, caretUnits, restoreSoftLineBreak);
        if (CanCommitReplacement?.Invoke() == false) throw new InputSupersededException();
        (ActivateKeyboardLayout ?? throw new InvalidOperationException("Layout activation was not prepared."))(layout);
        bool CanCommitPreparedLayout() =>
            ReadCurrentKeyboardLayout?.Invoke() == layout && CanCommitReplacement?.Invoke() != false;
        SendEventSequence(sequence, CanCommitPreparedLayout);
        ReplacementPacketAccepted?.Invoke();
        ReplacementDispatched?.Invoke();
        ReplacementCompleted?.Invoke();
    }
#endif

    internal SelectedTextResult ReadSelectedTextUsingClipboard(
        KeyboardEvent keyboardEvent,
        KeyboardModifiers modifiersToNeutralize,
        bool selectPreviousWord = false)
    {
        ArgumentNullException.ThrowIfNull(keyboardEvent);

        return ExecuteOnStaThread(
            "LanguageSwitcher.ClipboardSelection",
            () => CaptureSelectedTextOnStaThread(
                keyboardEvent,
                modifiersToNeutralize, selectPreviousWord));
    }

    private SelectedTextResult CaptureSelectedTextOnStaThread(
        KeyboardEvent keyboardEvent,
        KeyboardModifiers modifiersToNeutralize, bool selectPreviousWord)
    {
        bool CanCopy() => CanCommitReplacement?.Invoke() != false &&
            MatchesInputContext(keyboardEvent);
        if (!CanCopy())
        {
            return SelectedTextResult.Failure(
                SelectedTextState.Unavailable,
                "InputContextChangedBeforeClipboardSelection");
        }

        ClipboardDataSnapshot? previousClipboard = null;
        var clipboardCaptured = false;
        uint ownedClipboardSequence = 0;
        try
        {
            previousClipboard = ClipboardDataSnapshot.Capture(
                ReadClipboardWithRetry());
            clipboardCaptured = true;
            if (!CanCopy()) throw new InputSupersededException();

            var marker =
                $"LanguageSwitcher.Selection.{Guid.NewGuid():N}";
            WriteClipboardWithRetry(
                new DataObject(DataFormats.UnicodeText, marker));
            ownedClipboardSequence = GetClipboardSequenceNumber();
            SendEventSequence(
                CreateClipboardCopySequence(
                    modifiersToNeutralize, selectPreviousWord), CanCopy);
            // The clipboard owner must service synchronous ownership messages
            // while the target handles Ctrl+C. A sleeping STA can deadlock it.
            var copyWait = System.Diagnostics.Stopwatch.StartNew();
            // A late Ctrl+C can overwrite the restored clipboard. Break can
            // finish early as soon as the target's copy is stable.
            var copyTimeout = selectPreviousWord
                ? TimeSpan.FromMilliseconds(WordCopyTimeoutMilliseconds)
                : ClipboardSelectionDelay;
            var lastSequence = ownedClipboardSequence;
            while (copyWait.Elapsed < copyTimeout)
            {
                Application.DoEvents();
                if (selectPreviousWord)
                {
                    if (!CanCopy()) throw new InputSupersededException();
                    // Wait for two matching samples, not the editor's initial EmptyClipboard.
                    var sequence = GetClipboardSequenceNumber();
                    if (sequence != ownedClipboardSequence && ShouldRestoreClipboard(lastSequence, sequence) &&
                        IsCopyFromTarget(sequence) && Clipboard.ContainsText())
                        break;
                    lastSequence = sequence;
                }
                Thread.Sleep(5);
            }

            if (!CanCopy())
            {
                return SelectedTextResult.Failure(
                    SelectedTextState.Unavailable,
                    "InputContextChangedAfterClipboardSelection");
            }

            var copiedSequence = GetClipboardSequenceNumber();
            if (ShouldRestoreClipboard(ownedClipboardSequence, copiedSequence))
                return ClassifyClipboardSelection(null, marker);

            bool IsCopyFromTarget(uint sequence)
            {
                var owner = GetClipboardOwner();
                return owner != nint.Zero &&
                    GetWindowThreadProcessId(owner, out var ownerProcessId) != 0 &&
                    ownerProcessId == keyboardEvent.ForegroundProcessId &&
                    ShouldRestoreClipboard(sequence, GetClipboardSequenceNumber());
            }

            if (!IsCopyFromTarget(copiedSequence))
                return SelectedTextResult.Failure(SelectedTextState.Unavailable, "ClipboardSelectionSourceUnverified");

            // Only a copy from this editor can extend the version we may restore.
            ownedClipboardSequence = copiedSequence;
            bool CanReadCopy() => CanCopy() && IsCopyFromTarget(copiedSequence);
            var text = ReadSelectionTextWithRetry(CanReadCopy);
            if (!CanReadCopy()) throw new InputSupersededException();
            return ClassifyClipboardSelection(text, marker);
        }
        catch (InputSupersededException)
        {
            return SelectedTextResult.Failure(SelectedTextState.Unavailable,
                "InputContextChangedDuringClipboardSelection");
        }
        finally
        {
            try
            {
                if (clipboardCaptured)
                {
                    RestoreClipboardIfOwned(
                        previousClipboard,
                        ownedClipboardSequence);
                }
            }
            finally
            {
                previousClipboard?.Dispose();
            }
        }
    }

    private void ReplaceUsingClipboard(
        string textToPaste,
        List<InputSequenceStep> sequence)
    {
        ExecuteOnStaThread(
            "LanguageSwitcher.ClipboardPaste",
            () =>
        {
            if (CanCommitReplacement?.Invoke() == false)
            {
                throw new InputSupersededException();
            }

            var pausedLeaseSequence = PauseClipboardLease();
            ClipboardDataSnapshot? previousClipboard = null;
            var clipboardCaptured = false;
            var replacementDispatchStarted = false;
            var clipboardLeaseAdopted = false;
            uint previousClipboardSequence = 0;
            uint replacementClipboardSequence = 0;

            void AdoptReplacementClipboardLease()
            {
                AdoptClipboardLease(
                    previousClipboard!,
                    previousClipboardSequence,
                    replacementClipboardSequence);
                previousClipboard = null;
                clipboardLeaseAdopted = true;
            }

            try
            {
                previousClipboard = ClipboardDataSnapshot.Capture(
                    ReadReplacementClipboardWithRetry());
                clipboardCaptured = true;
                previousClipboardSequence =
                    GetClipboardSequenceNumber();
                if (CanCommitReplacement?.Invoke() == false)
                {
                    throw new InputSupersededException();
                }

                WriteReplacementClipboard(textToPaste);
                replacementClipboardSequence =
                    GetClipboardSequenceNumber();
                ClipboardPublished?.Invoke();

                var dispatch = () =>
                {
                    if (!ShouldRestoreClipboard(
                            replacementClipboardSequence,
                            GetClipboardSequenceNumber()))
                    {
                        throw new InputSupersededException();
                    }

                    replacementDispatchStarted = true;
                    SendEventSequence(sequence);
                    ReplacementPacketAccepted?.Invoke();
                    AdoptReplacementClipboardLease();
                };
                DispatchIfCurrent(CanCommitReplacement, dispatch);

                ReplacementDispatched?.Invoke();
                ReplacementCompleted?.Invoke();
            }
            catch
            {
                if (replacementDispatchStarted &&
                    !clipboardLeaseAdopted &&
                    clipboardCaptured &&
                    ShouldRestoreClipboard(
                        replacementClipboardSequence,
                        GetClipboardSequenceNumber()))
                {
                    try
                    {
                        AdoptReplacementClipboardLease();
                    }
                    catch (Exception leaseFailure)
                    {
                        try
                        {
                            ClipboardRestoreFailed?.Invoke(leaseFailure);
                        }
                        catch
                        {
                            // Диагностика не должна скрывать исходный сбой.
                        }
                    }
                }

                throw;
            }
            finally
            {
                try
                {
                    if (clipboardCaptured &&
                        !replacementDispatchStarted)
                    {
                        RestoreClipboardIfOwned(
                            previousClipboard,
                            replacementClipboardSequence);
                    }
                }
                finally
                {
                    previousClipboard?.Dispose();
                    if (pausedLeaseSequence.HasValue &&
                        !clipboardLeaseAdopted)
                    {
                        ResumePausedClipboardLease(
                            pausedLeaseSequence.Value,
                            previousClipboardSequence);
                    }
                }
            }
        });
    }

    private uint? PauseClipboardLease()
    {
        lock (_clipboardLeaseLock)
        {
            if (_clipboardLeaseOriginal is null)
            {
                return null;
            }

            _clipboardLeaseGeneration++;
            return _clipboardLeaseSequence;
        }
    }

    private void AdoptClipboardLease(
        ClipboardDataSnapshot previousClipboard,
        uint previousSequence,
        uint replacementSequence)
    {
        ClipboardDataSnapshot? snapshotToDispose;
        long generation;
        lock (_clipboardLeaseLock)
        {
            if (_clipboardLeaseOriginal is null)
            {
                _clipboardLeaseOriginal = previousClipboard;
                snapshotToDispose = null;
            }
            else if (ShouldContinueClipboardLease(
                         previousSequence,
                         _clipboardLeaseSequence))
            {
                snapshotToDispose = previousClipboard;
            }
            else
            {
                snapshotToDispose = _clipboardLeaseOriginal;
                _clipboardLeaseOriginal = previousClipboard;
            }

            _clipboardLeaseSequence = replacementSequence;
            generation = ++_clipboardLeaseGeneration;
            _clipboardLeaseRestoreFailureReported = false;
        }

        snapshotToDispose?.Dispose();
        ScheduleClipboardLeaseRestore(generation);
    }

    private void ResumePausedClipboardLease(
        uint pausedSequence,
        uint observedPreviousSequence)
    {
        ClipboardDataSnapshot? snapshotToDispose = null;
        long? generation = null;
        lock (_clipboardLeaseLock)
        {
            if (_clipboardLeaseOriginal is null)
            {
                return;
            }

            if (observedPreviousSequence != 0 &&
                !ShouldContinueClipboardLease(
                    observedPreviousSequence,
                    pausedSequence))
            {
                snapshotToDispose = _clipboardLeaseOriginal;
                _clipboardLeaseOriginal = null;
                _clipboardLeaseSequence = 0;
                _clipboardLeaseGeneration++;
            }
            else
            {
                _clipboardLeaseSequence =
                    GetClipboardSequenceNumber();
                generation = ++_clipboardLeaseGeneration;
                _clipboardLeaseRestoreFailureReported = false;
            }
        }

        snapshotToDispose?.Dispose();
        if (generation.HasValue)
        {
            ScheduleClipboardLeaseRestore(generation.Value);
        }
    }

    private void ScheduleClipboardLeaseRestore(long generation)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(ClipboardReplacementLeaseDuration)
                .ConfigureAwait(false);
            try
            {
                ExecuteOnStaThread(
                    "LanguageSwitcher.ClipboardRestore",
                    () => RestoreClipboardLease(generation));
            }
            catch (Exception exception)
            {
                TryReportClipboardRestoreFailure(exception);
            }
        });
    }

    private void RestoreClipboardLease(long generation)
    {
        ClipboardDataSnapshot? snapshotToDispose = null;
        Exception? failure = null;
        var retry = false;
        lock (_clipboardLeaseLock)
        {
            if (_clipboardLeaseOriginal is null ||
                generation != _clipboardLeaseGeneration)
            {
                return;
            }

            try
            {
                var currentSequence = GetClipboardSequenceNumber();
                if (currentSequence == 0)
                    throw new ExternalException("Не удалось проверить владельца буфера обмена.");
                if (ShouldRestoreClipboard(
                        _clipboardLeaseSequence,
                        currentSequence))
                {
                    RestoreClipboard(_clipboardLeaseOriginal.DataObject);
                }
            }
            catch (Exception exception)
            {
                retry = true;
                if (!_clipboardLeaseRestoreFailureReported)
                {
                    _clipboardLeaseRestoreFailureReported = true;
                    failure = exception;
                }
            }
            if (!retry)
            {
                snapshotToDispose = _clipboardLeaseOriginal;
                _clipboardLeaseOriginal = null;
                _clipboardLeaseSequence = 0;
                _clipboardLeaseRestoreFailureReported = false;
            }
        }

        snapshotToDispose?.Dispose();
        if (failure is not null)
        {
            TryReportClipboardRestoreFailure(failure);
        }
        if (retry)
            ScheduleClipboardLeaseRestore(generation);
    }

    private void TryReportClipboardRestoreFailure(Exception exception)
    {
        try
        {
            ClipboardRestoreFailed?.Invoke(exception);
        }
        catch
        {
            // Диагностика не должна нарушать ввод.
        }
    }

    internal static bool ShouldContinueClipboardLease(
        uint previousSequence,
        uint activeSequence) =>
        previousSequence != 0 &&
        previousSequence == activeSequence;

    internal static void DispatchIfCurrent(
        Func<bool>? canCommit,
        Action dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);

        if (canCommit?.Invoke() == false)
        {
            throw new InputSupersededException();
        }

        dispatch();
    }

    private static void ExecuteOnStaThread(
        string threadName,
        Action operation) =>
        ExecuteOnStaThread(
            threadName,
            () =>
            {
                operation();
                return true;
            });

    private static TResult ExecuteOnStaThread<TResult>(
        string threadName,
        Func<TResult> operation)
    {
        Exception? failure = null;
        TResult? result = default;

        var thread = new Thread(() =>
        {
            try
            {
                result = operation();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true,
            Name = threadName
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result!;
    }

    private static void SendEventSequence(
        IReadOnlyList<InputSequenceStep> sequence, Func<bool>? canCommit = null)
    {
        var inputs = CreateNativeInputBatch(sequence);
        if (canCommit?.Invoke() == false) throw new InputSupersededException();
        var sent = SendInput(
            (uint)inputs.Length,
            inputs,
            Marshal.SizeOf<NativeInput>());
        if (sent != inputs.Length)
        {
            var error = Marshal.GetLastWin32Error();
            var releases = CreateInterruptedBatchReleases(
                sequence,
                (int)sent);
            if (releases.Length > 0)
            {
                SendInput(
                    (uint)releases.Length,
                    releases,
                    Marshal.SizeOf<NativeInput>());
            }

            throw new System.ComponentModel.Win32Exception(error,
                "Windows не приняла полный пакет клавиш для замены.");
        }
    }

    internal static NativeInput[] CreateInterruptedBatchReleases(
        IReadOnlyList<InputSequenceStep> sequence, int sent)
    {
        var pressed = new HashSet<ushort>();
        for (var index = 0; index < Math.Min(sent, sequence.Count); index++)
        {
            if (sequence[index].Action ==
                InputSequenceAction.VirtualKeyDown)
            {
                pressed.Add(sequence[index].Value);
            }
            else
            {
                pressed.Remove(sequence[index].Value);
            }
        }
        return CreateNativeInputBatch(pressed.Select(key =>
            new InputSequenceStep(InputSequenceAction.VirtualKeyUp, key)).ToArray());
    }

    internal static NativeInput[] CreateNativeInputBatch(IReadOnlyList<InputSequenceStep> sequence)
    {
        var inputs = new NativeInput[sequence.Count];
        for (var index = 0; index < sequence.Count; index++)
        {
            var step = sequence[index];
            var flags = step.Action ==
                InputSequenceAction.VirtualKeyUp
                    ? KeyEventKeyUp
                    : 0U;
            if (step.Value is VkLeft or VkRight)
            {
                flags |= KeyEventExtendedKey;
            }

            var scanCode = (ushort)MapVirtualKey(
                step.Value,
                MapVkToScanCode);
            inputs[index] = new NativeInput
            {
                Type = 1,
                Data = new NativeInputUnion
                {
                    Keyboard = new NativeKeyboardInput
                    {
                        VirtualKey = step.Value,
                        ScanCode = scanCode,
                        Flags = flags,
                        ExtraInfo = InputConstants.SyntheticInputMarker
                    }
                }
            };
        }
        return inputs;
    }

    internal static List<InputSequenceStep>
        CreateClipboardPasteSequence(
            int charactersToReplace,
            KeyboardModifiers modifiersToNeutralize,
            int replacementCaretUnits = 0,
            bool restoreSoftLineBreak = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(
            charactersToReplace);
        ArgumentOutOfRangeException.ThrowIfNegative(
            replacementCaretUnits);

        const KeyboardModifiers supportedModifiers =
            KeyboardModifiers.Control |
            KeyboardModifiers.Alt |
            KeyboardModifiers.Shift;
        if ((modifiersToNeutralize & ~supportedModifiers) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(modifiersToNeutralize),
                modifiersToNeutralize,
                "Unsupported modifier.");
        }

        var modifierKeys = GetModifierKeys(modifiersToNeutralize);
        var sequence = new List<InputSequenceStep>(
            modifierKeys.Count +
            charactersToReplace * 2 +
            replacementCaretUnits * 2 +
            (restoreSoftLineBreak ? 4 : 0) +
            10);

        for (var index = modifierKeys.Count - 1; index >= 0; index--)
        {
            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyUp,
                modifierKeys[index]));
        }

        for (var index = 0;
             index < charactersToReplace;
             index++)
        {
            AddVirtualKey(sequence, VkBack);
        }

        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyDown,
            VkControl));
        AddVirtualKey(sequence, VkV);
        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyUp,
            VkControl));

        if (restoreSoftLineBreak)
        {
            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyDown,
                VkShift));
            AddVirtualKey(sequence, VkEnter);
            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyUp,
                VkShift));
        }

        if (replacementCaretUnits > 0)
        {
            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyDown,
                VkShift));
            for (var index = 0;
                 index < replacementCaretUnits;
                 index++)
            {
                AddVirtualKey(sequence, VkLeft);
            }

            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyUp,
                VkShift));
        }

        return sequence;
    }

    internal static List<InputSequenceStep>
        CreateClipboardCopySequence(
            KeyboardModifiers modifiersToNeutralize =
                KeyboardModifiers.None, bool selectPreviousWord = false)
    {
        const KeyboardModifiers supportedModifiers =
            KeyboardModifiers.Control |
            KeyboardModifiers.Alt |
            KeyboardModifiers.Shift;
        if ((modifiersToNeutralize & ~supportedModifiers) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(modifiersToNeutralize),
                modifiersToNeutralize,
                "Unsupported modifier.");
        }

        var modifierKeys = GetModifierKeys(modifiersToNeutralize);
        var sequence = new List<InputSequenceStep>(
            modifierKeys.Count + 4);
        for (var index = modifierKeys.Count - 1; index >= 0; index--)
        {
            sequence.Add(new InputSequenceStep(
                InputSequenceAction.VirtualKeyUp,
                modifierKeys[index]));
        }

        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyDown,
            VkControl));
        if (selectPreviousWord)
        {
            sequence.Add(new(InputSequenceAction.VirtualKeyDown, VkShift));
            AddVirtualKey(sequence, VkLeft);
            sequence.Add(new(InputSequenceAction.VirtualKeyUp, VkShift));
        }
        AddVirtualKey(sequence, VkC);
        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyUp,
            VkControl));
        return sequence;
    }

    internal static SelectedTextResult ClassifyClipboardSelection(
        string? text,
        string marker)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(marker);

        if (string.IsNullOrEmpty(text) ||
            string.Equals(text, marker, StringComparison.Ordinal))
        {
            return SelectedTextResult.Failure(
                SelectedTextState.NoSelection,
                "ClipboardSelectionEmpty");
        }

        if (text.Length > SelectedTextLimits.MaximumLength)
        {
            return SelectedTextResult.Failure(
                SelectedTextState.TooLong,
                "ClipboardSelectionTooLong");
        }

        if (text.Contains('\r') || text.Contains('\n'))
        {
            return SelectedTextResult.Failure(
                SelectedTextState.MultiLine,
                "ClipboardSelectionIsMultiLine");
        }

        return new SelectedTextResult(
            SelectedTextState.Success,
            text,
            "ClipboardSelection");
    }

    internal static List<ushort> GetModifierKeys(
        KeyboardModifiers modifiers)
    {
        var keys = new List<ushort>(3);

        if (modifiers.HasFlag(KeyboardModifiers.Control))
        {
            keys.Add(VkControl);
        }

        if (modifiers.HasFlag(KeyboardModifiers.Alt))
        {
            keys.Add(VkAlt);
        }

        if (modifiers.HasFlag(KeyboardModifiers.Shift))
        {
            keys.Add(VkShift);
        }

        return keys;
    }

    private static void AddVirtualKey(
        List<InputSequenceStep> sequence,
        ushort virtualKey)
    {
        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyDown,
            virtualKey));
        sequence.Add(new InputSequenceStep(
            InputSequenceAction.VirtualKeyUp,
            virtualKey));
    }

    private static IDataObject? ReadClipboardWithRetry()
    {
        const int attempts = 10;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                return Clipboard.GetDataObject();
            }
            catch (ExternalException) when (attempt < attempts)
            {
                Thread.Sleep(20);
            }
        }

        return Clipboard.GetDataObject();
    }

    private static string? ReadSelectionTextWithRetry(Func<bool> canRead)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (!canRead()) throw new InputSupersededException();
            if (!OpenClipboard(nint.Zero))
            {
                if (attempt == 9) throw new ExternalException("Буфер обмена занят.");
                Thread.Sleep(20);
                continue;
            }
            try
            {
                if (!canRead()) throw new InputSupersededException();
                // Only bounded Unicode text is needed here, not an OLE proxy
                // back into the clipboard owner after Ctrl+C.
                var handle = GetClipboardData(13); // CF_UNICODETEXT
                if (handle == 0) return null;
                var units = (int)Math.Min((ulong)GlobalSize(handle) / 2,
                    (ulong)SelectedTextLimits.MaximumLength + 1);
                if (units == 0) return null;
                var data = GlobalLock(handle);
                if (data == 0) throw new ExternalException("Не удалось прочитать текст буфера.");
                try
                {
                    var text = Marshal.PtrToStringUni(data, units) ?? string.Empty;
                    var end = text.IndexOf('\0');
                    return end < 0 ? text : text[..end];
                }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }
        return null;
    }

    private static IDataObject? ReadReplacementClipboardWithRetry()
    {
        const int attempts = 3;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                return Clipboard.GetDataObject();
            }
            catch (ExternalException) when (attempt < attempts)
            {
                Thread.Sleep(5);
            }
        }

        return Clipboard.GetDataObject();
    }

    private static void WriteClipboardWithRetry(
        IDataObject dataObject,
        bool copy = true) =>
        Clipboard.SetDataObject(
            dataObject,
            copy,
            retryTimes: 10,
            retryDelay: 20);

    private static void WriteReplacementClipboard(string text) =>
        Clipboard.SetDataObject(
            CreateReplacementClipboardData(text),
            copy: true,
            retryTimes: 3,
            retryDelay: 5);

    internal static IDataObject CreateReplacementClipboardData(
        string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new DataObject(DataFormats.UnicodeText, text);
    }

    internal static bool ShouldRestoreClipboard(
        uint ownedSequence,
        uint currentSequence) =>
        ownedSequence != 0 && ownedSequence == currentSequence;

    private void RestoreClipboardIfOwned(
        ClipboardDataSnapshot? previousClipboard,
        uint ownedSequence)
    {
        if (!ShouldRestoreClipboard(
                ownedSequence,
                GetClipboardSequenceNumber()))
        {
            return;
        }

        try
        {
            RestoreClipboard(previousClipboard?.DataObject);
        }
        catch (Exception exception)
        {
            try
            {
                ClipboardRestoreFailed?.Invoke(exception);
            }
            catch
            {
                // Диагностика не должна менять результат уже выполненной вставки.
            }
        }
    }

    private static void RestoreClipboard(
        IDataObject? previousClipboard)
    {
        try
        {
            if (previousClipboard is null)
            {
                Clipboard.Clear();
            }
            else
            {
                WriteClipboardWithRetry(previousClipboard);
            }
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "Не удалось восстановить содержимое буфера обмена.",
                exception);
        }
    }

    private static bool MatchesInputContext(
        KeyboardEvent keyboardEvent)
    {
        var activeContext = KeyboardLayoutService.GetActiveContext();
        return activeContext.FocusKnown && activeContext.ForegroundWindow ==
               keyboardEvent.ForegroundWindow &&
               activeContext.InputTargetWindow ==
               keyboardEvent.InputTargetWindow &&
               activeContext.ForegroundProcessId ==
               keyboardEvent.ForegroundProcessId;
    }

    // INPUT includes a union sized for mouse input even for keyboard batches.
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeInput { public uint Type; public NativeInputUnion Data; }
    [StructLayout(LayoutKind.Explicit)]
    internal struct NativeInputUnion
    {
        [FieldOffset(0)] public NativeKeyboardInput Keyboard;
        [FieldOffset(0)] public NativeMouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeKeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, NativeInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(
        uint code,
        uint mapType);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(nint memory);

}

internal sealed class InputSupersededException : Exception;

internal enum InputSequenceAction
{
    VirtualKeyDown,
    VirtualKeyUp
}

internal readonly record struct InputSequenceStep(
    InputSequenceAction Action,
    ushort Value);
