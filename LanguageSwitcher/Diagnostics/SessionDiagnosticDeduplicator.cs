namespace LanguageSwitcher.Diagnostics;

/// <summary>
/// Prevents an identical diagnostic state from flooding a session log.
/// This affects logging only and never suppresses application behavior.
/// </summary>
public sealed class SessionDiagnosticDeduplicator
{
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly object _sync = new();

    public SessionDiagnosticDeduplicator(int capacity = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public bool TryRegister(string eventName, string stableState)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentException.ThrowIfNullOrWhiteSpace(stableState);

        var key = string.Concat(eventName, "\n", stableState);
        lock (_sync)
        {
            if (_keys.Contains(key))
            {
                return false;
            }

            if (_keys.Count >= _capacity)
            {
                _keys.Clear();
            }

            return _keys.Add(key);
        }
    }
}
