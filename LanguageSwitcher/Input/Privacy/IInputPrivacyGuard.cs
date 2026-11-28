namespace LanguageSwitcher.Input.Privacy;

public interface IInputPrivacyGuard : IDisposable
{
    ValueTask<InputPrivacyResult> CheckAsync(
        KeyboardEvent keyboardEvent,
        CancellationToken cancellationToken);
}
