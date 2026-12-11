using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Input;

#if SPACE_TRACE && BETA_DIAGNOSTICS
#error Space-boundary diagnostics must not be built with the beta text journal.
#endif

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
#if SPACE_TRACE
    private long _spaceTraceSequence;
    private readonly SpaceTraceStage[] _spaceStages = Enum.GetValues<SpaceTraceStage>();
    private readonly int[] _earlySpaceCounts = new int[Enum.GetValues<SpaceTraceStage>().Length];
#endif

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

#if !SPACE_TRACE
        if (!BetaDiagnostics.Enabled) return;
#endif

        try
        {
            if (BetaDiagnostics.Enabled) Directory.CreateDirectory(LogDirectory);
            IsAvailable = BetaDiagnostics.Enabled;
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

    [Conditional("SPACE_TRACE")]
    internal void TraceSpace(KeyboardEvent keyboardEvent,
        SpaceTraceStage stage, int? tokenLength = null, RecognitionAction? action = null,
        TokenKind? classification = null, bool? packetAccepted = null,
        string? transactionPath = null, string? failureStage = null)
    {
#if SPACE_TRACE
        if (keyboardEvent.SpaceTraceSequence == 0 || _writerTask is null || _disposed) return;

        // The serialized shape is an allowlist, not the keyboard event or decision.
        Enqueue("Information", "SpaceBoundary", new
        {
            Sequence = keyboardEvent.SpaceTraceSequence,
            Stage = stage.ToString(),
            HasBoundaryGate = keyboardEvent.BoundaryDecisionGateId != 0,
            TokenLength = tokenLength,
            Action = action?.ToString(),
            Classification = classification?.ToString(),
            PacketAccepted = packetAccepted,
            TransactionPath = transactionPath switch
            {
                "ContinuedBoundaryGate" or "Fresh" or "FreshAfterExpiredBoundaryGate" or
                "Busy" or "BoundaryPredicateRejected" or "StrictPredicateRejected" or
                "FailedBeforeDispatch" or "DirectWithoutHook" or "DirectStrictPredicateRejected" => transactionPath,
                _ => null
            },
            FailureStage = failureStage == "Injection" ? failureStage : null
        });
#endif
    }

#if SPACE_TRACE
    internal KeyboardEvent StartVerifiedSpaceTrace(KeyboardEvent keyboardEvent)
    {
        if (keyboardEvent.VirtualKeyCode != 0x20 || _writerTask is null || _disposed) return keyboardEvent;
        var traced = keyboardEvent with { SpaceTraceSequence = Interlocked.Increment(ref _spaceTraceSequence) };
        TraceSpace(traced, SpaceTraceStage.Received);
        TraceSpace(traced, SpaceTraceStage.Processing);
        return traced;
    }
#endif

    [Conditional("SPACE_TRACE")]
    internal void CountUnverifiedSpace(KeyboardEvent? keyboardEvent, SpaceTraceStage stage)
    {
#if SPACE_TRACE
        if (keyboardEvent?.VirtualKeyCode == 0x20 && _writerTask is not null && !_disposed)
            Interlocked.Increment(ref _earlySpaceCounts[(int)stage]);
#endif
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

#if SPACE_TRACE
        var earlyCounts = new Dictionary<string, int>();
        foreach (var stage in _spaceStages)
        {
            var count = Volatile.Read(ref _earlySpaceCounts[(int)stage]);
            if (count != 0) earlyCounts[stage.ToString()] = count;
        }
        if (earlyCounts.Count > 0) Enqueue("Information", "UnverifiedSpaceSummary", new { Counts = earlyCounts });
#endif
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

        Enqueue(level, eventName, details);
    }

    private void Enqueue(string level, string eventName, object? details)
    {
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
#if SPACE_TRACE
                    var path = Path.Combine(LogDirectory, $"space-boundaries-{entry.Timestamp:yyyy-MM-dd}.jsonl");
#else
                    var path = Path.Combine(
                        LogDirectory,
                        IncludesUserText
                            ? $"language-switcher-development-{entry.Timestamp:yyyy-MM-dd}.jsonl"
                            : $"language-switcher-{entry.Timestamp:yyyy-MM-dd}.jsonl");
#endif

                    if (!string.Equals(path, currentPath, StringComparison.Ordinal))
                    {
                        await CloseWriterAsync();
#if SPACE_TRACE
                        Directory.CreateDirectory(LogDirectory);
#endif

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
#if !SPACE_TRACE
                    if (entriesSinceFlush >= FlushBatchSize || entry.Level is "Warning" or "Error" || _pendingWriteFailures > 0)
#endif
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
