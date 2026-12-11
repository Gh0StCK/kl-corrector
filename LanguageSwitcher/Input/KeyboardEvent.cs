namespace LanguageSwitcher.Input;

public sealed record KeyboardEvent(
    uint VirtualKeyCode,
    uint ScanCode,
    KeyboardModifiers Modifiers,
    bool CapsLock,
    bool IsExtended,
    bool IsInjected,
    nuint ExtraInfo,
    nint ForegroundWindow,
    nint InputTargetWindow,
    nint KeyboardLayout,
    uint ForegroundProcessId,
    HotkeyCommand HotkeyCommand,
    long BoundaryDecisionGateId = 0,
    bool IsRepeatedBoundary = false)
{
    internal bool IsSpaceRollover { get; init; }

#if SPACE_TRACE
    internal long SpaceTraceSequence { get; init; }
#endif
}
