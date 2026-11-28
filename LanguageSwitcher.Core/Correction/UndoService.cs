namespace LanguageSwitcher.Core.Correction;

/// <summary>
/// Хранит только последнее автоматическое исправление. Запись действует
/// ограниченное время и только в том же поле ввода.
/// </summary>
public sealed class UndoService
{
    private readonly TimeSpan _maximumAge;
    private CorrectionRecord? _lastCorrection;

    public UndoService(TimeSpan? maximumAge = null)
    {
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(30);
    }

    public bool HasCorrection => _lastCorrection is not null;

    public void Store(CorrectionRecord correction)
    {
        ArgumentNullException.ThrowIfNull(correction);
        _lastCorrection = correction;
    }

    public bool TryGet(
        nint foregroundWindow,
        nint inputTargetWindow,
        DateTimeOffset now,
        out CorrectionRecord? correction)
    {
        correction = _lastCorrection;

        if (correction is null)
        {
            return false;
        }

        if (now - correction.CreatedAt > _maximumAge ||
            correction.ForegroundWindow != foregroundWindow ||
            correction.InputTargetWindow != inputTargetWindow)
        {
            _lastCorrection = null;
            correction = null;
            return false;
        }

        return true;
    }

    public void Clear() => _lastCorrection = null;
}
