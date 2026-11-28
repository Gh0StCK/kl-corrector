using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace LanguageSwitcher.Diagnostics;

/// <summary>
/// Асинхронный JSONL-журнал технических событий. Пользовательский текст
/// и содержимое буфера слова в журнал не передаются.
/// </summary>
public sealed class DiagnosticLog : IDisposable
{
    private const int QueueCapacity = 8_192;
    private const int FlushBatchSize = 8;

    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Channel<LogEntry> _entries =
        Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(
            QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    private readonly Task? _writerTask;
    private long _droppedEntryCount;
    private long _pendingWriteFailures;
    private long _pendingBufferedRecords;
    private string? _pendingWriteFailureType;
    private bool _disposed;

    public DiagnosticLog(string? logDirectory = null)
    {
        LogDirectory = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LanguageSwitcher",
            "logs");
        RecognitionJournal = new RecognitionJournal(
            Path.Combine(LogDirectory, "recognition"),
            optionsPath: logDirectory is null
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LanguageSwitcher", "recognition-options.json")
                : Path.Combine(LogDirectory, "recognition-options.json"));

        if (!BetaDiagnostics.Enabled) return;

        try
        {
            Directory.CreateDirectory(LogDirectory);
            IsAvailable = true;
            _writerTask = Task.Run(WriteEntriesAsync);
        }
        catch (Exception exception)
        {
            // Диагностика не должна мешать запуску основной программы.
            IsAvailable = false;
            LastWriteError = $"{exception.GetType().Name}: {exception.Message}";
        }
    }

    public string LogDirectory { get; }

    public bool IsAvailable { get; }

    internal RecognitionJournal RecognitionJournal { get; }

    internal event Action<string>? EventWritten;

    internal string? LastWriteError { get; private set; }

    internal long DroppedEntryCount =>
        Interlocked.Read(ref _droppedEntryCount);

#if DEBUG && BETA_DIAGNOSTICS
    public bool IncludesUserText => true;
#else
    public bool IncludesUserText => false;
#endif

    [Conditional("BETA_DIAGNOSTICS")]
    public void Info(string eventName, object? details = null) =>
        Write("Information", eventName, details);

#if BETA_DIAGNOSTICS
    [Conditional("DEBUG")]
#else
    [Conditional("BETA_DIAGNOSTICS")]
#endif
    public void Verbose(string eventName, object? details = null) =>
        Write("Information", eventName, details);

    [Conditional("BETA_DIAGNOSTICS")]
    public void Warning(string eventName, object? details = null) =>
        Write("Warning", eventName, details);

    [Conditional("BETA_DIAGNOSTICS")]
    public void Error(string eventName, Exception exception, object? details = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Write("Error", eventName, new
        {
            ExceptionType = exception.GetType().FullName,
            Message = IncludesUserText ? exception.Message : null,
            Details = details
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _entries.Writer.TryComplete();
        RecognitionJournal.Dispose();

        if (_writerTask is null)
        {
            return;
        }

        try
        {
            _writerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ошибка завершения журнала не должна мешать закрытию приложения.
        }
    }

    private void Write(string level, string eventName, object? details)
    {
        if (!BetaDiagnostics.Enabled || _disposed || string.IsNullOrWhiteSpace(eventName))
        {
            return;
        }

        RecognitionJournal.RecordRuntimeEvent(eventName, details);

        try
        {
            EventWritten?.Invoke(eventName);
        }
        catch
        {
            // Сбор локальной статистики не должен влиять на ввод и журнал.
        }

        if (!IsAvailable)
        {
            return;
        }

        if (!_entries.Writer.TryWrite(new LogEntry(
                DateTimeOffset.Now,
                level,
                eventName,
                _sessionId,
                details)))
        {
            Interlocked.Increment(ref _droppedEntryCount);
        }
    }

    private async Task WriteEntriesAsync()
    {
        StreamWriter? writer = null;
        string? currentPath = null;
        var entriesSinceFlush = 0;

        try
        {
            await foreach (var entry in _entries.Reader.ReadAllAsync())
            {
                try
                {
                    var json = JsonSerializer.Serialize(entry);
                    var path = Path.Combine(
                        LogDirectory,
                        IncludesUserText
                            ? $"language-switcher-development-{entry.Timestamp:yyyy-MM-dd}.jsonl"
                            : $"language-switcher-{entry.Timestamp:yyyy-MM-dd}.jsonl");

                    if (!string.Equals(path, currentPath, StringComparison.Ordinal))
                    {
                        await CloseWriterAsync();

                        writer = new StreamWriter(
                            path,
                            append: true,
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        currentPath = path;
                    }

                    var activeWriter = writer
                        ?? throw new InvalidOperationException("Файл диагностики не открыт.");
                    await activeWriter.WriteLineAsync(json);
                    entriesSinceFlush++;
                    if (_pendingWriteFailures > 0)
                    {
                        await activeWriter.WriteLineAsync(JsonSerializer.Serialize(new LogEntry(
                            DateTimeOffset.Now, "Warning", "DiagnosticLogWriteRecovered", _sessionId,
                            new
                            {
                                ExceptionType = _pendingWriteFailureType,
                                WriteFailures = _pendingWriteFailures,
                                BufferedRecordsAtRisk = _pendingBufferedRecords
                            })));
                    }
                    if (entriesSinceFlush >= FlushBatchSize || entry.Level is "Warning" or "Error" || _pendingWriteFailures > 0)
                    {
                        await activeWriter.FlushAsync();
                        entriesSinceFlush = 0;
                    }
                    _pendingWriteFailures = 0;
                    _pendingBufferedRecords = 0;
                    _pendingWriteFailureType = null;
                }
                catch (Exception exception)
                {
                    // Drop only this record. A transient file/serialization error
                    // must not terminate the only reader of the bounded queue.
                    RecordWriteFailure(exception);
                    Interlocked.Increment(ref _droppedEntryCount);
                    await CloseWriterAsync();
                }
            }
        }
        catch (Exception exception)
        {
            // Запись диагностики никогда не должна останавливать приложение.
            LastWriteError =
                $"{exception.GetType().Name}: {exception.Message}";
        }
        finally
        {
            await CloseWriterAsync();
        }

        async ValueTask CloseWriterAsync()
        {
            var closingWriter = writer;
            var bufferedRecords = entriesSinceFlush;
            writer = null;
            currentPath = null;
            entriesSinceFlush = 0;
            await CloseWriterSafelyAsync(closingWriter, bufferedRecords);
        }
    }

    private async ValueTask CloseWriterSafelyAsync(StreamWriter? writer, int bufferedRecords)
    {
        if (writer is null) return;
        try
        {
            await writer.DisposeAsync();
        }
        catch (Exception exception)
        {
            RecordWriteFailure(exception);
            // A failing final flush cannot prove which buffered records reached
            // the disk. Keep that risk separate from definitely dropped entries.
            _pendingBufferedRecords += bufferedRecords;
        }
    }

    private void RecordWriteFailure(Exception exception)
    {
        LastWriteError = $"{exception.GetType().Name}: {exception.Message}";
        _pendingWriteFailureType = exception.GetType().FullName;
        _pendingWriteFailures++;
    }

    private sealed record LogEntry(
        [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("event")] string Event,
        [property: JsonPropertyName("sessionId")] Guid SessionId,
        [property: JsonPropertyName("details")] object? Details);
}
