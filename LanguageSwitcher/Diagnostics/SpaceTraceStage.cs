namespace LanguageSwitcher.Diagnostics;

internal enum SpaceTraceStage
{
    Received,
    QueueRejected,
    StaleRun,
    Processing,
    OwnApplication,
    NoWindow,
    RepeatedBoundary,
    RolloverNotProtected,
    Shortcut,
    ConsumedAsControl,
    PrivacyRejected,
    UnverifiedField,
    FocusMismatch,
    FocusChanged,
    FocusPromoted,
    IncompleteWord,
    UnsupportedKey,
    ManualMode,
    EmptyWord,
    Analyzed,
    AutomaticPaused,
    LearningSuppression,
    NotCorrectionBoundary,
    BeforeInjection,
    InjectionPrivacyRejected,
    InjectionRejected,
    InjectionCompleted,
    InjectionFailed
}
