using System.IO;
using System.Text;
using System.Text.Json;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Storage;

namespace LanguageSwitcher.Settings;

internal sealed record PendingAccessRequest(
    string ProcessName,
    string? ExecutablePath,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset? LastNotificationUtc = null,
    DateTimeOffset? SnoozedUntilUtc = null)
{
    public ForegroundApplicationIdentity ToApplicationIdentity() =>
        new(0, ProcessName, ExecutablePath);
}

internal sealed class PendingAccessRequestStore
{
    internal static readonly TimeSpan ReminderInterval = TimeSpan.FromDays(1);
    internal static readonly TimeSpan SnoozeInterval = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly DiagnosticLog _diagnosticLog;
    private readonly string _path;
    private List<PendingAccessRequest> _requests;

    public PendingAccessRequestStore(
        DiagnosticLog diagnosticLog,
        string settingsDirectory)
    {
        _diagnosticLog = diagnosticLog ??
            throw new ArgumentNullException(nameof(diagnosticLog));
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        _path = Path.Combine(settingsDirectory, "pending-access.json");
        _requests = Load();
    }

    public IReadOnlyList<PendingAccessRequest> Current
    {
        get
        {
            lock (_sync)
            {
                return _requests.ToArray();
            }
        }
    }

    public PendingAccessRequest Register(
        ForegroundApplicationIdentity application,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(application);
        var normalized = Normalize(application, now);
        PendingAccessRequest result;
        var shouldWrite = false;

        lock (_sync)
        {
            var index = FindIndex(_requests, normalized);
            if (index < 0)
            {
                _requests.Add(normalized);
                result = normalized;
                shouldWrite = true;
            }
            else
            {
                var existing = _requests[index];
                result = existing with
                {
                    ExecutablePath = normalized.ExecutablePath ??
                        existing.ExecutablePath,
                    LastSeenUtc = now
                };
                _requests[index] = result;
                shouldWrite = now - existing.LastSeenUtc >=
                    TimeSpan.FromMinutes(15);
            }

            if (shouldWrite)
            {
                TryWriteLocked();
            }
        }

        return result;
    }

    public void MarkNotified(
        PendingAccessRequest request,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            var index = FindIndex(_requests, request);
            if (index < 0)
            {
                return;
            }

            var existing = _requests[index];
            _requests[index] = existing with
            {
                LastNotificationUtc = now,
                SnoozedUntilUtc = null
            };
            if (existing.LastNotificationUtc is null ||
                now - existing.LastNotificationUtc.Value >=
                TimeSpan.FromMinutes(5))
            {
                TryWriteLocked();
            }
        }
    }

    public void Snooze(
        ForegroundApplicationIdentity application,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(application);
        lock (_sync)
        {
            var probe = Normalize(application, now);
            var index = FindIndex(_requests, probe);
            if (index < 0)
            {
                return;
            }

            _requests[index] = _requests[index] with
            {
                SnoozedUntilUtc = now + SnoozeInterval
            };
            TryWriteLocked();
        }
    }

    public void Remove(ForegroundApplicationIdentity application)
    {
        ArgumentNullException.ThrowIfNull(application);
        lock (_sync)
        {
            var probe = Normalize(application, DateTimeOffset.UtcNow);
            if (_requests.RemoveAll(request =>
                    SameApplication(request, probe)) == 0)
            {
                return;
            }

            TryWriteLocked();
        }
    }

    public void RemoveResolved(LanguageSwitcherSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_sync)
        {
            if (_requests.RemoveAll(request =>
                    settings.GetUnverifiedInputDecision(
                        request.ProcessName,
                        request.ExecutablePath) is not null) == 0)
            {
                return;
            }

            TryWriteLocked();
        }
    }

    internal static bool ShouldNotify(
        PendingAccessRequest request,
        bool isExplicitCommand,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (isExplicitCommand)
        {
            return true;
        }

        if (request.SnoozedUntilUtc is { } snoozedUntil &&
            snoozedUntil > now)
        {
            return false;
        }

        return request.LastNotificationUtc is null ||
               now - request.LastNotificationUtc.Value >= ReminderInterval;
    }

    private List<PendingAccessRequest> Load()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(_path, Encoding.UTF8);
            var file = JsonSerializer.Deserialize<PendingAccessFile>(
                json,
                SerializerOptions) ??
                throw new InvalidDataException(
                    "Файл нерешённых запросов не содержит данные.");
            if (file.SchemaVersion != 1)
            {
                throw new InvalidDataException(
                    $"Версия нерешённых запросов {file.SchemaVersion} не поддерживается.");
            }

            var normalized = new List<PendingAccessRequest>();
            foreach (var request in file.Requests)
            {
                ArgumentNullException.ThrowIfNull(request);
                var item = Normalize(
                    request.ToApplicationIdentity(),
                    request.FirstSeenUtc) with
                {
                    LastSeenUtc = request.LastSeenUtc,
                    LastNotificationUtc = request.LastNotificationUtc,
                    SnoozedUntilUtc = request.SnoozedUntilUtc
                };
                var index = FindIndex(normalized, item);
                if (index < 0)
                {
                    normalized.Add(item);
                }
                else
                {
                    normalized[index] = item;
                }
            }

            _diagnosticLog.Info("PendingAccessRequestsLoaded", new
            {
                Count = normalized.Count
            });
            return normalized;
        }
        catch (Exception exception)
        {
            var backup = LocalDataRecovery.PreserveInvalidFile(_path);
            _diagnosticLog.Error(
                "PendingAccessRequestsLoadFailed",
                exception,
                new
                {
                    InvalidFileBackup = backup.FileName,
                    BackupErrorType = backup.ErrorType
                });
            return [];
        }
    }

    private void TryWriteLocked()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path) ??
                throw new InvalidDataException(
                    "Не удалось определить папку нерешённых запросов.");
            Directory.CreateDirectory(directory);
            var temporaryPath = Path.Combine(
                directory,
                $"pending-access-{Guid.NewGuid():N}.tmp");
            try
            {
                var json = JsonSerializer.Serialize(
                    new PendingAccessFile(1, _requests),
                    SerializerOptions);
                File.WriteAllText(
                    temporaryPath,
                    json,
                    new UTF8Encoding(false));
                File.Move(temporaryPath, _path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error(
                "PendingAccessRequestsSaveFailed",
                exception);
        }
    }

    private static PendingAccessRequest Normalize(
        ForegroundApplicationIdentity application,
        DateTimeOffset now)
    {
        var processName =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                application.ProcessName);
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        return new PendingAccessRequest(
            processName,
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                application.ExecutablePath),
            now,
            now);
    }

    private static int FindIndex(
        IReadOnlyList<PendingAccessRequest> requests,
        PendingAccessRequest probe)
    {
        for (var index = 0; index < requests.Count; index++)
        {
            if (SameApplication(requests[index], probe))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool SameApplication(
        PendingAccessRequest left,
        PendingAccessRequest right)
    {
        if (left.ExecutablePath is not null && right.ExecutablePath is not null)
        {
            return string.Equals(
                left.ExecutablePath,
                right.ExecutablePath,
                StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
            left.ProcessName,
            right.ProcessName,
            StringComparison.OrdinalIgnoreCase);
    }

    private sealed record PendingAccessFile(
        int SchemaVersion,
        List<PendingAccessRequest> Requests);
}
