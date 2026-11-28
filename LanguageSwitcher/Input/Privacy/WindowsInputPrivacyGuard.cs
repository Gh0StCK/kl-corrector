namespace LanguageSwitcher.Input.Privacy;

public sealed class WindowsInputPrivacyGuard : IInputPrivacyGuard
{
    private readonly ClassicPasswordProbe _classicProbe = new();
    private readonly UiAutomationFocusProbe _uiAutomationProbe = new();
    private bool _disposed;

    public async ValueTask<InputPrivacyResult> CheckAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var classicResult = _classicProbe.Check(keyboardEvent);
        if (classicResult is not null)
        {
            return classicResult;
        }

        return await CheckUiAutomationWithRetryAsync(() =>
            _uiAutomationProbe.CheckAsync(
                keyboardEvent,
                cancellationToken));
    }

    internal static async ValueTask<InputPrivacyResult>
        CheckUiAutomationWithRetryAsync(
            Func<ValueTask<InputPrivacyResult>> check)
    {
        ArgumentNullException.ThrowIfNull(check);

        var result = await check();
        if (result.State == InputPrivacyState.Unknown &&
            string.Equals(
                result.Evidence,
                "UiAutomationTimeout",
                StringComparison.Ordinal))
        {
            result = await check();
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _uiAutomationProbe.Dispose();
    }
}
