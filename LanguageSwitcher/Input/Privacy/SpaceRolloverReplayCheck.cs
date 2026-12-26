namespace LanguageSwitcher.Input.Privacy;

internal sealed class SpaceRolloverReplayCheck(
    InputFocusIdentity initialFocus,
    Func<CancellationToken, ValueTask<InputPrivacyResult>> readFocus)
{
    private InputFocusIdentity _expectedFocus = initialFocus;
#if BREAK_SELECTION
    internal volatile Func<CancellationToken, ValueTask<bool>>? BeforeWordReplay;
#endif

    internal static bool CanHoldInput(InputFocusIdentity focus) =>
        !focus.FocusId.StartsWith("allowed-native:", StringComparison.Ordinal);

    internal void UpdateAfterConfirmedPromotion(InputFocusIdentity previous, InputFocusIdentity current)
    {
        var expected = Volatile.Read(ref _expectedFocus);
        if (expected == previous)
            Interlocked.CompareExchange(ref _expectedFocus, current, expected);
    }

    internal async ValueTask<bool> VerifyAsync(CancellationToken cancellationToken)
    {
        var actual = await readFocus(cancellationToken).ConfigureAwait(false);
        var expected = Volatile.Read(ref _expectedFocus);
        var sameField = actual.State == InputPrivacyState.Safe && actual.FocusIdentity is not null &&
            (actual.FocusIdentity == expected ||
             ReferenceEquals(actual.ContinuedFromUiAutomationFocus, expected));
#if BREAK_SELECTION
        if (sameField && BeforeWordReplay is { } recover)
            return await recover(cancellationToken).ConfigureAwait(false);
#endif
        return sameField;
    }
}
