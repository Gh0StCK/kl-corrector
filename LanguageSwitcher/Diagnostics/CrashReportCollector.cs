using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LanguageSwitcher.Storage;

namespace LanguageSwitcher.Diagnostics;

internal enum CrashReportKind
{
    UiThreadException,
    UnhandledException,
    UnobservedTaskException,
    PreviousSessionEndedUnexpectedly
}

internal sealed class CrashReportCollector : IDisposable
{
    private const int CurrentSchemaVersion = 1;
    private const int MaximumBreadcrumbs = 40;
    private const int MaximumReports = 30;
    private const int MaximumStackFrames = 64;

    private static readonly JsonSerializerOptions SerializerOptions =
        new()
        {
            WriteIndented = true
        };

    private readonly object _sync = new();
    private readonly Queue<CrashBreadcrumb> _breadcrumbs = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<bool> _isDebuggerAttached;
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly DateTimeOffset _startedAt;

    private bool _started;
    private bool _completed;
    private bool _fatalFailureCaptured;
    private bool _disposed;

    public CrashReportCollector(
        string? dataDirectory = null,
        Func<DateTimeOffset>? now = null,
        Func<bool>? isDebuggerAttached = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "LanguageSwitcher");
        ReportDirectory = Path.Combine(DataDirectory, "crashes");
        SessionMarkerPath = Path.Combine(
            DataDirectory,
            "active-session.json");
        _now = now ?? (() => DateTimeOffset.Now);
        _isDebuggerAttached =
            isDebuggerAttached ?? (() => Debugger.IsAttached);
        _startedAt = _now();
    }

    public string DataDirectory { get; }

    public string ReportDirectory { get; }

    internal string SessionMarkerPath { get; }

    internal string? LastError { get; private set; }

    public void Start(
        bool configureApplicationExceptionMode = true)
    {
        lock (_sync)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
            try
            {
                Directory.CreateDirectory(DataDirectory);
                Directory.CreateDirectory(ReportDirectory);
                CapturePreviousIncompleteSession();
                WriteSessionMarker();
            }
            catch (Exception exception)
            {
                SetLastError(exception);
            }

            try
            {
                if (configureApplicationExceptionMode)
                {
                    Application.SetUnhandledExceptionMode(
                        UnhandledExceptionMode.CatchException);
                }

                Application.ThreadException += OnThreadException;
                AppDomain.CurrentDomain.UnhandledException +=
                    OnUnhandledException;
                TaskScheduler.UnobservedTaskException +=
                    OnUnobservedTaskException;
            }
            catch (Exception exception)
            {
                SetLastError(exception);
            }
        }
    }

    public void ObserveDiagnosticEvent(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return;
        }

        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return;
            }

            _breadcrumbs.Enqueue(new CrashBreadcrumb(
                _now(),
                eventName));
            while (_breadcrumbs.Count > MaximumBreadcrumbs)
            {
                _breadcrumbs.Dequeue();
            }
        }
    }

    public void CompleteSession()
    {
        lock (_sync)
        {
            if (!_started || _completed || _disposed)
            {
                return;
            }

            _completed = true;
            if (!_fatalFailureCaptured)
            {
                DeleteCurrentSessionMarker();
            }
        }
    }

    internal bool CaptureException(
        CrashReportKind kind,
        Exception exception,
        bool fatal)
    {
        ArgumentNullException.ThrowIfNull(exception);

        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return false;
            }

            var written = WriteReport(new CrashReportDocument(
                CurrentSchemaVersion,
                kind.ToString(),
                fatal,
                _sessionId,
                _startedAt,
                _now(),
                AppVersionInfo.Current,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                RuntimeInformation.ProcessArchitecture.ToString(),
                CreateExceptionSnapshot(exception, depth: 0),
                PreviousSession: null,
                [.. _breadcrumbs]));

            if (fatal)
            {
                _fatalFailureCaptured = true;
                if (written)
                {
                    DeleteCurrentSessionMarker();
                }
            }

            return written;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_started)
            {
                Application.ThreadException -= OnThreadException;
                AppDomain.CurrentDomain.UnhandledException -=
                    OnUnhandledException;
                TaskScheduler.UnobservedTaskException -=
                    OnUnobservedTaskException;
            }
        }
    }

    private void OnThreadException(
        object sender,
        ThreadExceptionEventArgs eventArgs)
    {
        CaptureException(
            CrashReportKind.UiThreadException,
            eventArgs.Exception,
            fatal: true);

        try
        {
            MessageBox.Show(
                "Произошла непредвиденная ошибка. Локальный технический " +
                "отчёт сохранён в папке диагностики. " +
                "KL Corrector будет закрыт.",
                "KL Corrector — ошибка",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Повторная ошибка не должна зациклить аварийный обработчик.
        }
        finally
        {
            Application.Exit();
        }
    }

    private void OnUnhandledException(
        object? sender,
        UnhandledExceptionEventArgs eventArgs)
    {
        var exception = eventArgs.ExceptionObject as Exception
            ?? new InvalidOperationException(
                "Получен необработанный объект, не являющийся исключением.");
        CaptureException(
            CrashReportKind.UnhandledException,
            exception,
            fatal: eventArgs.IsTerminating);
    }

    private void OnUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs eventArgs)
    {
        CaptureException(
            CrashReportKind.UnobservedTaskException,
            eventArgs.Exception,
            fatal: false);
        eventArgs.SetObserved();
    }

    private void CapturePreviousIncompleteSession()
    {
        if (!File.Exists(SessionMarkerPath))
        {
            return;
        }

        SessionMarker? previousSession = null;
        try
        {
            previousSession = JsonSerializer.Deserialize<SessionMarker>(
                File.ReadAllText(SessionMarkerPath, Encoding.UTF8),
                SerializerOptions);
        }
        catch (Exception exception)
        {
            PreserveInvalidSessionMarker(exception);
            return;
        }

        if (previousSession is null ||
            previousSession.SessionId == Guid.Empty ||
            previousSession.StartedAt == default ||
            string.IsNullOrWhiteSpace(previousSession.ApplicationVersion))
        {
            PreserveInvalidSessionMarker(new InvalidDataException(
                "Маркер прошлого сеанса не содержит обязательных данных."));
            return;
        }

        if (previousSession?.DebuggerAttached == true)
        {
            DeletePreviousSessionMarker();
            return;
        }

        WriteReport(new CrashReportDocument(
            CurrentSchemaVersion,
            CrashReportKind.PreviousSessionEndedUnexpectedly.ToString(),
            Fatal: true,
            _sessionId,
            _startedAt,
            _now(),
            AppVersionInfo.Current,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            Exception: null,
            PreviousSession: previousSession,
            RecentEvents: []));
    }

    private void PreserveInvalidSessionMarker(Exception exception)
    {
        SetLastError(exception);
        var backup = LocalDataRecovery.PreserveInvalidFile(
            SessionMarkerPath);
        if (backup.ErrorType is not null)
        {
            LastError = $"{LastError}; backup: {backup.ErrorType}";
        }
    }

    private void WriteSessionMarker()
    {
        var marker = new SessionMarker(
            _sessionId,
            _startedAt,
            AppVersionInfo.Current,
            _isDebuggerAttached());
        WriteJsonAtomically(SessionMarkerPath, marker);
    }

    private void DeletePreviousSessionMarker()
    {
        try
        {
            File.Delete(SessionMarkerPath);
        }
        catch (Exception exception)
        {
            SetLastError(exception);
        }
    }

    private void DeleteCurrentSessionMarker()
    {
        try
        {
            if (!File.Exists(SessionMarkerPath))
            {
                return;
            }

            var marker = JsonSerializer.Deserialize<SessionMarker>(
                File.ReadAllText(SessionMarkerPath, Encoding.UTF8),
                SerializerOptions);
            if (marker?.SessionId == _sessionId)
            {
                File.Delete(SessionMarkerPath);
            }
        }
        catch (Exception exception)
        {
            SetLastError(exception);
        }
    }

    private bool WriteReport(CrashReportDocument report)
    {
        try
        {
            Directory.CreateDirectory(ReportDirectory);
            var path = Path.Combine(
                ReportDirectory,
                $"stability-{report.OccurredAt:yyyyMMdd-HHmmss-fff}-" +
                $"{Guid.NewGuid():N}.json");
            WriteJsonAtomically(path, report);
            TrimOldReports();
            return true;
        }
        catch (Exception exception)
        {
            SetLastError(exception);
            return false;
        }
    }

    private void TrimOldReports()
    {
        try
        {
            foreach (var report in Directory
                         .EnumerateFiles(
                             ReportDirectory,
                             "stability-*.json",
                             SearchOption.TopDirectoryOnly)
                         .Select(path => new FileInfo(path))
                         .OrderByDescending(file => file.CreationTimeUtc)
                         .Skip(MaximumReports))
            {
                report.Delete();
            }
        }
        catch (Exception exception)
        {
            SetLastError(exception);
        }
    }

    private static void WriteJsonAtomically<T>(
        string destinationPath,
        T value)
    {
        var directory = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidDataException(
                "Не удалось определить папку диагностики.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            $"stability-{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.Serialize(value, SerializerOptions);

        try
        {
            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false));
            File.Move(
                temporaryPath,
                destinationPath,
                overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static CrashExceptionSnapshot CreateExceptionSnapshot(
        Exception exception,
        int depth)
    {
        var frames = new StackTrace(exception, fNeedFileInfo: true)
            .GetFrames()?
            .Take(MaximumStackFrames)
            .Select(frame =>
            {
                var method = frame.GetMethod();
                return new CrashStackFrame(
                    method?.DeclaringType?.FullName,
                    method?.Name,
                    Path.GetFileName(frame.GetFileName()),
                    frame.GetFileLineNumber());
            })
            .ToArray() ?? [];

        return new CrashExceptionSnapshot(
            exception.GetType().FullName ??
            exception.GetType().Name,
            exception.HResult,
            frames,
            depth < 3 && exception.InnerException is not null
                ? CreateExceptionSnapshot(
                    exception.InnerException,
                    depth + 1)
                : null);
    }

    private void SetLastError(Exception exception)
    {
        LastError =
            $"{exception.GetType().Name}: {exception.Message}";
    }

    private sealed record SessionMarker(
        [property: JsonPropertyName("sessionId")] Guid SessionId,
        [property: JsonPropertyName("startedAt")]
        DateTimeOffset StartedAt,
        [property: JsonPropertyName("applicationVersion")]
        string ApplicationVersion,
        [property: JsonPropertyName("debuggerAttached")]
        bool DebuggerAttached);

    private sealed record CrashReportDocument(
        [property: JsonPropertyName("schemaVersion")]
        int SchemaVersion,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("fatal")] bool Fatal,
        [property: JsonPropertyName("sessionId")] Guid SessionId,
        [property: JsonPropertyName("sessionStartedAt")]
        DateTimeOffset SessionStartedAt,
        [property: JsonPropertyName("occurredAt")]
        DateTimeOffset OccurredAt,
        [property: JsonPropertyName("applicationVersion")]
        string ApplicationVersion,
        [property: JsonPropertyName("framework")] string Framework,
        [property: JsonPropertyName("operatingSystem")]
        string OperatingSystem,
        [property: JsonPropertyName("processArchitecture")]
        string ProcessArchitecture,
        [property: JsonPropertyName("exception")]
        CrashExceptionSnapshot? Exception,
        [property: JsonPropertyName("previousSession")]
        SessionMarker? PreviousSession,
        [property: JsonPropertyName("recentEvents")]
        IReadOnlyList<CrashBreadcrumb> RecentEvents);

    private sealed record CrashExceptionSnapshot(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("hResult")] int HResult,
        [property: JsonPropertyName("stackFrames")]
        IReadOnlyList<CrashStackFrame> StackFrames,
        [property: JsonPropertyName("innerException")]
        CrashExceptionSnapshot? InnerException);

    private sealed record CrashStackFrame(
        [property: JsonPropertyName("declaringType")]
        string? DeclaringType,
        [property: JsonPropertyName("method")] string? Method,
        [property: JsonPropertyName("sourceFile")] string? SourceFile,
        [property: JsonPropertyName("sourceLine")] int SourceLine);

    private sealed record CrashBreadcrumb(
        [property: JsonPropertyName("timestamp")]
        DateTimeOffset Timestamp,
        [property: JsonPropertyName("event")] string Event);
}
