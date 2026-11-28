using LanguageSwitcher.Input;
using LanguageSwitcher.Settings;

namespace LanguageSwitcher.Notifications;

internal sealed class DeferredAccessNotificationQueue
{
    private readonly List<UnverifiedInputContext> _pending = [];
    private readonly HashSet<string> _shownApplications =
        new(StringComparer.OrdinalIgnoreCase);

    public bool HasPending => _pending.Count > 0;

    public bool Schedule(UnverifiedInputContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var key = GetApplicationKey(context.Application);
        if (!context.IsExplicitCommand &&
            _shownApplications.Contains(key))
        {
            return false;
        }

        _pending.RemoveAll(existing =>
            IsSameApplication(
                existing.Application,
                context.Application));
        _pending.Add(context);
        return true;
    }

    public UnverifiedInputContext? TakeAfterFocusLoss(
        ForegroundApplicationIdentity? foregroundApplication)
    {
        if (foregroundApplication is null)
        {
            return null;
        }

        var index = _pending.FindIndex(context =>
            !IsSameApplication(
                context.Application,
                foregroundApplication));
        if (index < 0)
        {
            return null;
        }

        var context = _pending[index];
        _pending.RemoveAt(index);
        _shownApplications.Add(GetApplicationKey(context.Application));
        return context;
    }

    public void RemoveResolved(LanguageSwitcherSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _pending.RemoveAll(context =>
            settings.GetUnverifiedInputDecision(
                context.Application.ProcessName,
                context.Application.ExecutablePath) is not null);
    }

    public void Remove(ForegroundApplicationIdentity application)
    {
        ArgumentNullException.ThrowIfNull(application);
        _pending.RemoveAll(context =>
            IsSameApplication(context.Application, application));
    }

    public void Clear() => _pending.Clear();

    internal static bool IsSameApplication(
        ForegroundApplicationIdentity first,
        ForegroundApplicationIdentity second)
    {
        if (first.ProcessId != 0 &&
            first.ProcessId == second.ProcessId)
        {
            return true;
        }

        var firstPath =
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                first.ExecutablePath);
        var secondPath =
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                second.ExecutablePath);
        if (firstPath is not null && secondPath is not null)
        {
            return string.Equals(
                firstPath,
                secondPath,
                StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                first.ProcessName),
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                second.ProcessName),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string GetApplicationKey(
        ForegroundApplicationIdentity application) =>
        LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
            application.ExecutablePath) ??
        LanguageSwitcherSettingsSnapshot.NormalizeApplication(
            application.ProcessName);
}
