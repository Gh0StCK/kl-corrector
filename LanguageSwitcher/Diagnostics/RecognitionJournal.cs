using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace LanguageSwitcher.Diagnostics;

// A separate, opt-in text journal. Aggregate statistics and ordinary Release
// logs remain text-free. Only the recording methods in the other partial file
// may supply content to this bounded writer.
internal sealed partial class RecognitionJournal : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly object _fileSync = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly RecognitionJournalLimits _limits;
    private readonly Channel<QueuedEntry> _entries;
    private readonly Task _writerTask;
    private readonly System.Threading.Timer _memoryExpiryTimer;
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly string _applicationVersion = AppVersionInfo.Current;
    private FileStream? _stream;
    private DateOnly _fileDate;
    private long _retainedBytes;
    private long _generation;
    private long _droppedEntries;
    private long _sampledOutCandidates;
    private long _writeErrors;
    private long _prunedFiles;
    private bool _enabled;
    private bool _disposed;
    private readonly string _optionsPath;

    public RecognitionJournal(
        string directory,
        Func<DateTimeOffset>? now = null,
        RecognitionJournalLimits? limits = null,
        string? optionsPath = null)
    {
        DirectoryPath = directory;
        _optionsPath = optionsPath ?? Path.Combine(directory, "options.json");
        _now = now ?? (() => DateTimeOffset.Now);
        _limits = limits ?? new RecognitionJournalLimits();
        ArgumentOutOfRangeException.ThrowIfLessThan(_limits.QueueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(_limits.RetentionDays, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(_limits.SegmentBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            _limits.MaximumBytes, _limits.SegmentBytes);
        _entries = Channel.CreateBounded<QueuedEntry>(
            new BoundedChannelOptions(_limits.QueueCapacity)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });
        try
        {
            var loadPath = File.Exists(OptionsPath) ? OptionsPath :
                Path.Combine(DirectoryPath, "options.json");
            if (File.Exists(loadPath))
            {
                _enabled = JsonSerializer.Deserialize<JournalOptions>(
                    File.ReadAllText(loadPath), JsonOptions)?.Enabled == true;
            }
        }
        catch (Exception exception)
        {
            LastError = exception.GetType().Name;
        }

        _writerTask = Task.Run(WriteEntriesAsync);
        _memoryExpiryTimer = new System.Threading.Timer(
            _ => ExpireTransientEvidence(), null,
            _enabled ? TimeSpan.FromSeconds(15) : Timeout.InfiniteTimeSpan,
            TimeSpan.FromSeconds(15));
    }

    public string DirectoryPath { get; }
    public bool Enabled => Volatile.Read(ref _enabled) &&
                           !Volatile.Read(ref _disposed);
    public string? LastError { get; private set; }
    public long DroppedEntries => Interlocked.Read(ref _droppedEntries);
    public long SampledOutCandidates =>
        Interlocked.Read(ref _sampledOutCandidates);
    public long WriteErrors => Interlocked.Read(ref _writeErrors);
    public long PrunedFiles => Interlocked.Read(ref _prunedFiles);
    private string OptionsPath => _optionsPath;

    public bool SetEnabled(bool enabled)
    {
        lock (_fileSync)
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(DirectoryPath);
                Directory.CreateDirectory(Path.GetDirectoryName(OptionsPath)!);
                var temporaryPath = OptionsPath + ".tmp";
                File.WriteAllText(temporaryPath,
                    JsonSerializer.Serialize(new JournalOptions(enabled), JsonOptions));
                File.Move(temporaryPath, OptionsPath, overwrite: true);
                Volatile.Write(ref _enabled, enabled);
                _lastAutomaticScope = null;
                ClearReportableAutomaticScope();
                ResetCandidateSampling();
                _memoryExpiryTimer.Change(enabled ? TimeSpan.FromSeconds(15) :
                    Timeout.InfiniteTimeSpan, TimeSpan.FromSeconds(15));
                CloseStream();
                LastError = null;
                return true;
            }
            catch (Exception exception)
            {
                ReportWriteError(exception);
                return false;
            }
        }
    }

    public bool Clear()
    {
        lock (_fileSync)
        {
            Interlocked.Increment(ref _generation);
            _lastAutomaticScope = null;
            ClearReportableAutomaticScope();
            ResetCandidateSampling();
            try
            {
                CloseStream();
                foreach (var file in GetJournalFiles())
                {
                    file.Delete();
                }

                _retainedBytes = 0;
                LastError = null;
                return true;
            }
            catch (Exception exception)
            {
                ReportWriteError(exception);
                return false;
            }
        }
    }

    public long GetStoredBytes()
    {
        try
        {
            return GetJournalFiles().Sum(file => file.Length);
        }
        catch (Exception exception)
        {
            LastError = exception.GetType().Name;
            return 0;
        }
    }

    internal async Task FlushAsync()
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await _entries.Writer.WriteAsync(new QueuedEntry(0, null, completion));
        await completion.Task;
    }

    public void Dispose()
    {
        lock (_fileSync)
        {
            if (_disposed)
            {
                return;
            }

            Volatile.Write(ref _disposed, true);
            _memoryExpiryTimer.Dispose();
            ClearReportableAutomaticScope();
            ResetCandidateSampling();
            _lastAutomaticScope = null;
            _entries.Writer.TryComplete();
        }

        try
        {
            _writerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception exception)
        {
            ReportWriteError(exception);
        }
    }

    private void Enqueue(string eventName, object details, InputScope? sourceScope = null)
    {
        if (!Enabled)
        {
            return;
        }

        var scope = sourceScope ?? _currentScope.Value;
        var entry = new JournalEntry(
            SchemaVersion: 1,
            _now(),
            _sessionId,
            _applicationVersion,
            eventName,
            scope?.Id,
            scope?.Application,
            details, 0, 0, 0, 0);
        if (!_entries.Writer.TryWrite(new QueuedEntry(
                Interlocked.Read(ref _generation), entry, null)))
        {
            Interlocked.Increment(ref _droppedEntries);
        }
    }

    private async Task WriteEntriesAsync()
    {
        try
        {
            await foreach (var queued in _entries.Reader.ReadAllAsync())
            {
                if (queued.Completion is not null)
                {
                    queued.Completion.TrySetResult();
                    continue;
                }

                try
                {
                    lock (_fileSync)
                    {
                        // Disabling stops new captures, but does not discard
                        // already accepted examples. Clear invalidates the queue.
                        if (queued.Generation != _generation)
                        {
                            continue;
                        }

                        var entry = queued.Entry! with
                        {
                            DroppedEntries = DroppedEntries,
                            SampledOutCandidates = SampledOutCandidates,
                            WriteErrors = WriteErrors,
                            PrunedFiles = PrunedFiles
                        };
                        var bytes = Encoding.UTF8.GetBytes(
                            JsonSerializer.Serialize(entry, JsonOptions) + "\n");
                        if (bytes.Length > _limits.SegmentBytes)
                        {
                            Interlocked.Increment(ref _droppedEntries);
                            continue;
                        }

                        EnsureStream(entry.Timestamp, bytes.Length);
                        _stream!.Write(bytes);
                        _stream.Flush(); // No entries waiting for the next word.
                        _retainedBytes += bytes.Length;
                    }
                }
                catch (Exception exception)
                {
                    ReportWriteError(exception);
                    lock (_fileSync)
                    {
                        CloseStream();
                    }
                }
            }
        }
        finally
        {
            lock (_fileSync)
            {
                CloseStream();
            }
        }
    }

    private void EnsureStream(DateTimeOffset timestamp, int incomingBytes)
    {
        var date = DateOnly.FromDateTime(timestamp.LocalDateTime);
        if (_stream is not null && _fileDate == date &&
            _stream.Length + incomingBytes <= _limits.SegmentBytes &&
            _retainedBytes + incomingBytes <= _limits.MaximumBytes)
        {
            return;
        }

        CloseStream();
        Directory.CreateDirectory(DirectoryPath);
        var files = GetJournalFiles()
            .OrderBy(file => file.Name[..22], StringComparer.Ordinal)
            .ThenBy(file => file.LastWriteTimeUtc).ToList();
        _retainedBytes = files.Sum(file => file.Length);
        var oldestDate = date.AddDays(-(_limits.RetentionDays - 1));
        foreach (var file in files)
        {
            var fileDate = DateOnly.ParseExact(file.Name.Substring(12, 10),
                "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (fileDate >= oldestDate &&
                _retainedBytes + incomingBytes <= _limits.MaximumBytes)
            {
                continue;
            }

            var length = file.Length;
            file.Delete();
            _retainedBytes -= length;
            Interlocked.Increment(ref _prunedFiles);
        }

        var path = Path.Combine(DirectoryPath,
            $"recognition-{date:yyyy-MM-dd}-{Guid.NewGuid():N}.jsonl");
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096);
        _fileDate = date;
    }

    private IEnumerable<FileInfo> GetJournalFiles() =>
        Directory.Exists(DirectoryPath)
            ? new DirectoryInfo(DirectoryPath).EnumerateFiles("recognition-*.jsonl")
                .Where(file => file.Name.Length == 61 &&
                    DateOnly.TryParseExact(file.Name.Substring(12, 10),
                        "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out _) &&
                    Guid.TryParseExact(file.Name.Substring(23, 32), "N", out _))
            : [];

    private void CloseStream()
    {
        var stream = _stream;
        _stream = null;
        try
        {
            stream?.Dispose();
        }
        catch (Exception exception)
        {
            ReportWriteError(exception);
        }
    }

    private void ReportWriteError(Exception exception)
    {
        Interlocked.Increment(ref _writeErrors);
        LastError = exception.GetType().Name;
    }

    private sealed record JournalOptions(bool Enabled);
    private sealed record QueuedEntry(
        long Generation, JournalEntry? Entry, TaskCompletionSource? Completion);
    private sealed record JournalEntry(
        int SchemaVersion, DateTimeOffset Timestamp, Guid SessionId,
        string ApplicationVersion, string Event, long? InputId,
        string? Application, object Details, long DroppedEntries,
        long SampledOutCandidates, long WriteErrors, long PrunedFiles);
}

internal sealed record RecognitionJournalLimits(
    int RetentionDays = 45,
    long MaximumBytes = 128L * 1024 * 1024,
    long SegmentBytes = 4L * 1024 * 1024,
    int QueueCapacity = 4096);
