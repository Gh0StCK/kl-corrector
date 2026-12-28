using System.IO;
using System.Diagnostics;
using System.Text.Json;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Storage;
using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher.Statistics;

internal sealed class UsageStatisticsStore : IDisposable
{
    private const int CurrentSchemaVersion = 2;
    private static readonly TimeSpan FlushInterval =
        TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RuntimeCheckpointInterval =
        TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions SerializerOptions =
        new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

    private readonly object _sync = new();
    private readonly object _writeSync = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<UsageRuntimeSample> _runtimeSampler;
    private readonly System.Threading.Timer? _flushTimer;
    private readonly UsageStatisticsDocument _document;
    private DateOnly? _cachedDate;
    private UsageStatisticsDayDocument? _cachedDay;
    private long _changeVersion;
    private long _savedVersion;
    private DateTimeOffset _lastRuntimeCheckpointAt;
    private DateTimeOffset _nextRuntimeCheckpointAt;
    private long _lastDiagnosticDroppedEntries;
    private bool _diagnosticWriteErrorRecorded;
    private bool _disposed;

    public UsageStatisticsStore(
        string? dataDirectory = null,
        Func<DateTimeOffset>? now = null,
        bool startFlushTimer = true,
        Func<UsageRuntimeSample>? runtimeSampler = null)
    {
        var directory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "LanguageSwitcher");
        StatisticsPath = Path.Combine(
            directory,
            "usage-statistics.json");
        _now = now ?? (() => DateTimeOffset.Now);
        _runtimeSampler = runtimeSampler ?? CaptureRuntimeSample;
        _document = BetaDiagnostics.Enabled ? Load() :
            new UsageStatisticsDocument { CollectionEnabled = false };
        _lastRuntimeCheckpointAt = _now();
        _nextRuntimeCheckpointAt =
            _lastRuntimeCheckpointAt + RuntimeCheckpointInterval;

        if (startFlushTimer && BetaDiagnostics.Enabled)
        {
            _flushTimer = new System.Threading.Timer(
                _ => OnFlushTimer(),
                null,
                FlushInterval,
                FlushInterval);
        }
    }

    public string StatisticsPath { get; }

    public string? LastError { get; private set; }

    public bool CollectionEnabled
    {
        get
        {
            lock (_sync)
            {
                return _document.CollectionEnabled;
            }
        }
    }

    public UsageStatisticsSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return CreateSnapshot(_document);
            }
        }
    }

    public void RecordDiagnosticEvent(string eventName)
    {
        var metric =
            UsageStatisticsEventMapper.FromDiagnosticEvent(eventName);
        if (metric.HasValue)
        {
            Record(metric.Value);
        }
    }

    public void RecordAnalysis(CorrectionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        lock (_sync)
        {
            if (_disposed || !_document.CollectionEnabled)
            {
                return;
            }

            var now = _now();
            Increment(now, UsageMetric.AnalyzedTokens);
            Increment(
                now,
                UsageStatisticsEventMapper.FromAction(decision.Action));
            if (decision.Classification.IsExcluded)
            {
                Increment(now, UsageMetric.ExcludedTokens);
            }

            MarkChanged(now);
        }
    }

    public void SetCollectionEnabled(bool enabled)
    {
        if (!BetaDiagnostics.Enabled) return;
        if (!enabled)
        {
            RecordRuntimeCheckpoint();
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_document.CollectionEnabled == enabled)
            {
                return;
            }

            _document.CollectionEnabled = enabled;
            var now = _now();
            ResetRuntimeCheckpoint(now);
            MarkChanged(now);
        }

        Flush();
    }

    public void Clear()
    {
        if (!BetaDiagnostics.Enabled) return;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _document.Days.Clear();
            _document.FirstRecordedAt = null;
            _document.LastUpdatedAt = null;
            _cachedDate = null;
            _cachedDay = null;
            var now = _now();
            ResetRuntimeCheckpoint(now);
            _changeVersion++;
        }

        Flush();
    }

    public void Flush()
    {
        if (!BetaDiagnostics.Enabled) return;
        lock (_writeSync)
        {
            UsageStatisticsDocument document;
            long version;
            lock (_sync)
            {
                if (_savedVersion == _changeVersion)
                {
                    return;
                }

                document = Clone(_document);
                version = _changeVersion;
            }

            try
            {
                Write(document);
                lock (_sync)
                {
                    _savedVersion = Math.Max(_savedVersion, version);
                    LastError = null;
                }
            }
            catch (Exception exception)
            {
                lock (_sync)
                {
                    LastError =
                        $"{exception.GetType().Name}: {exception.Message}";
                }
            }
        }
    }

    public void Dispose()
    {
        _flushTimer?.Dispose();
        RecordRuntimeCheckpoint();

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Flush();
    }

    internal void RecordRuntimeCheckpoint()
    {
        var now = _now();
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (!_document.CollectionEnabled)
            {
                ResetRuntimeCheckpoint(now);
                return;
            }
        }

        UsageRuntimeSample? sample;
        try
        {
            sample = _runtimeSampler();
        }
        catch
        {
            sample = null;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (!_document.CollectionEnabled)
            {
                ResetRuntimeCheckpoint(now);
                return;
            }

            var changed = AccumulateRuntime(now);
            if (sample is not null)
            {
                changed |= RecordRuntimeSample(now, sample);
            }

            _nextRuntimeCheckpointAt =
                now + RuntimeCheckpointInterval;
            if (changed)
            {
                MarkChanged(now);
            }
        }
    }

    private void OnFlushTimer()
    {
        try
        {
            var checkpointDue = false;
            lock (_sync)
            {
                checkpointDue =
                    !_disposed && _now() >= _nextRuntimeCheckpointAt;
            }

            if (checkpointDue)
            {
                RecordRuntimeCheckpoint();
            }

            Flush();
        }
        catch
        {
            // Накопительная диагностика не должна влиять на приложение.
        }
    }

    private void Record(UsageMetric metric)
    {
        lock (_sync)
        {
            if (_disposed || !_document.CollectionEnabled)
            {
                return;
            }

            var now = _now();
            Increment(now, metric);
            MarkChanged(now);
        }
    }

    private void Increment(DateTimeOffset now, UsageMetric metric)
    {
        var day = GetOrCreateDay(
            DateOnly.FromDateTime(now.LocalDateTime));
        var key =
            UsageStatisticsEventMapper.GetStorageName(metric);
        day.Counters[key] =
            day.Counters.GetValueOrDefault(key) + 1;
    }

    private bool AccumulateRuntime(DateTimeOffset now)
    {
        if (now <= _lastRuntimeCheckpointAt)
        {
            _lastRuntimeCheckpointAt = now;
            return false;
        }

        var elapsedSeconds = (long)Math.Floor(
            (now - _lastRuntimeCheckpointAt).TotalSeconds);
        if (elapsedSeconds <= 0)
        {
            return false;
        }

        var end = _lastRuntimeCheckpointAt.AddSeconds(elapsedSeconds);
        var cursor = _lastRuntimeCheckpointAt;
        while (cursor < end)
        {
            var date = DateOnly.FromDateTime(cursor.LocalDateTime);
            var nextMidnightLocal = date
                .AddDays(1)
                .ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            var nextMidnight = new DateTimeOffset(
                nextMidnightLocal,
                cursor.Offset);
            var segmentEnd = end < nextMidnight
                ? end
                : nextMidnight;
            var segmentSeconds = (long)(segmentEnd - cursor).TotalSeconds;
            if (segmentSeconds > 0)
            {
                AddValue(date, UsageMetric.RuntimeSeconds, segmentSeconds);
            }

            cursor = segmentEnd;
        }

        _lastRuntimeCheckpointAt = end;
        return true;
    }

    private bool RecordRuntimeSample(
        DateTimeOffset now,
        UsageRuntimeSample sample)
    {
        var date = DateOnly.FromDateTime(now.LocalDateTime);
        var changed = false;
        changed |= SetPeak(
            date,
            UsageMetric.PeakWorkingSetMiB,
            ToMiB(sample.WorkingSetBytes));
        changed |= SetPeak(
            date,
            UsageMetric.PeakPrivateMemoryMiB,
            ToMiB(sample.PrivateMemoryBytes));
        changed |= SetPeak(
            date,
            UsageMetric.PeakThreadCount,
            Math.Max(0, sample.ThreadCount));
        changed |= SetPeak(
            date,
            UsageMetric.PeakHandleCount,
            Math.Max(0, sample.HandleCount));

        var droppedEntries = Math.Max(
            0,
            sample.DiagnosticDroppedEntries);
        if (droppedEntries > _lastDiagnosticDroppedEntries)
        {
            AddValue(
                date,
                UsageMetric.DiagnosticDroppedEntries,
                droppedEntries - _lastDiagnosticDroppedEntries);
            changed = true;
        }

        _lastDiagnosticDroppedEntries = droppedEntries;
        if (sample.DiagnosticWriteError &&
            !_diagnosticWriteErrorRecorded)
        {
            AddValue(date, UsageMetric.DiagnosticWriteErrors, 1);
            _diagnosticWriteErrorRecorded = true;
            changed = true;
        }

        return changed;
    }

    private void AddValue(
        DateOnly date,
        UsageMetric metric,
        long value)
    {
        if (value <= 0)
        {
            return;
        }

        var day = GetOrCreateDay(date);
        var key = UsageStatisticsEventMapper.GetStorageName(metric);
        day.Counters[key] =
            day.Counters.GetValueOrDefault(key) + value;
    }

    private bool SetPeak(
        DateOnly date,
        UsageMetric metric,
        long value)
    {
        if (value < 0)
        {
            return false;
        }

        var day = GetOrCreateDay(date);
        var key = UsageStatisticsEventMapper.GetStorageName(metric);
        if (day.Counters.GetValueOrDefault(key) >= value)
        {
            return false;
        }

        day.Counters[key] = value;
        return true;
    }

    private UsageStatisticsDayDocument GetOrCreateDay(DateOnly date)
    {
        var day = _cachedDate == date
            ? _cachedDay
            : _document.Days.FirstOrDefault(
                candidate => candidate.Date == date);
        if (day is null)
        {
            day = new UsageStatisticsDayDocument
            {
                Date = date
            };
            _document.Days.Add(day);
            _document.Days.Sort((left, right) =>
                left.Date.CompareTo(right.Date));
        }

        _cachedDate = date;
        _cachedDay = day;
        return day;
    }

    private static long ToMiB(long bytes) =>
        bytes <= 0
            ? 0
            : checked((bytes + 1_048_575L) / 1_048_576L);

    private static UsageRuntimeSample CaptureRuntimeSample()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new UsageRuntimeSample(
            process.WorkingSet64,
            process.PrivateMemorySize64,
            process.Threads.Count,
            process.HandleCount);
    }

    private void MarkChanged(DateTimeOffset now)
    {
        _document.FirstRecordedAt ??= now;
        _document.LastUpdatedAt = now;
        _changeVersion++;
    }

    private void ResetRuntimeCheckpoint(DateTimeOffset now)
    {
        _lastRuntimeCheckpointAt = now;
        _nextRuntimeCheckpointAt =
            now + RuntimeCheckpointInterval;
    }

    private string RecoveryPath => StatisticsPath + ".bak";
    private string StaleRecoveryPath => RecoveryPath + ".stale";

    private UsageStatisticsDocument Load()
    {
        if (!File.Exists(StatisticsPath) && !File.Exists(RecoveryPath))
        {
            return CreateEmptyDocument();
        }

        try
        {
            return ReadDocument(StatisticsPath);
        }
        catch (Exception exception)
        {
            var backup = LocalDataRecovery.PreserveInvalidFile(StatisticsPath);
            LastError =
                $"{exception.GetType().Name}: {exception.Message}" +
                (backup.FileName is not null
                    ? $" Повреждённый файл сохранён как {backup.FileName}."
                    : backup.ErrorType is not null
                        ? $" Не удалось создать резервную копию ({backup.ErrorType})."
                        : string.Empty);
            if (backup.FileName is not null || exception is FileNotFoundException)
                _changeVersion++;
            if (File.Exists(RecoveryPath) && !File.Exists(StaleRecoveryPath))
            {
                try
                {
                    var recovered = ReadDocument(RecoveryPath);
                    LastError += " Статистика восстановлена из резервной копии.";
                    return recovered;
                }
                catch (Exception recoveryError)
                {
                    LastError += $" Ошибка восстановления: {recoveryError.GetType().Name}.";
                }
            }
            return new UsageStatisticsDocument { CollectionEnabled = false };
        }
    }

    private static UsageStatisticsDocument ReadDocument(string path)
    {
        var json = File.ReadAllText(path);
        var loaded =
            JsonSerializer.Deserialize<UsageStatisticsDocument>(
                json,
                SerializerOptions)
            ?? throw new InvalidDataException(
                "Файл локальной статистики пуст.");
        if (loaded.SchemaVersion is not (1 or CurrentSchemaVersion))
        {
            throw new InvalidDataException(
                "Версия файла локальной статистики не поддерживается.");
        }

        loaded.Days ??= [];
        foreach (var day in loaded.Days)
        {
            day.Counters ??= new Dictionary<string, long>(
                StringComparer.Ordinal);
            day.Counters = day.Counters
                .Where(pair => pair.Value >= 0)
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value,
                    StringComparer.Ordinal);
        }

        loaded.Days = loaded.Days
            .GroupBy(day => day.Date)
            .Select(group =>
            {
                var merged = new UsageStatisticsDayDocument
                {
                    Date = group.Key
                };
                foreach (var day in group)
                {
                    foreach (var pair in day.Counters)
                    {
                        var metric =
                            UsageStatisticsEventMapper.TryGetMetric(
                                pair.Key);
                        merged.Counters[pair.Key] =
                            metric.HasValue &&
                            UsageStatisticsEventMapper.IsPeak(
                                metric.Value)
                                ? Math.Max(
                                    merged.Counters.GetValueOrDefault(
                                        pair.Key),
                                    pair.Value)
                                : merged.Counters.GetValueOrDefault(
                                    pair.Key) + pair.Value;
                    }
                }

                return merged;
            })
            .OrderBy(day => day.Date)
            .ToList();
        loaded.SchemaVersion = CurrentSchemaVersion;
        return loaded;
    }

    private void Write(UsageStatisticsDocument document)
    {
        // Never restore a previous collection preference or cleared counters
        // from a locked mirror. Retry the failed save on the next flush.
        try
        {
            AtomicJsonFile.Write(RecoveryPath, document, SerializerOptions, flushToDisk: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            File.WriteAllText(StaleRecoveryPath, string.Empty);
            AtomicJsonFile.Write(StatisticsPath, document, SerializerOptions, flushToDisk: true);
            throw;
        }
        AtomicJsonFile.Write(StatisticsPath, document, SerializerOptions, flushToDisk: true);
        if (File.Exists(StaleRecoveryPath))
            File.Delete(StaleRecoveryPath);
    }

    private static UsageStatisticsSnapshot CreateSnapshot(
        UsageStatisticsDocument document) =>
        new(
            document.CollectionEnabled,
            document.FirstRecordedAt,
            document.LastUpdatedAt,
            document.Days
                .Select(day => new UsageStatisticsDay(
                    day.Date,
                    new Dictionary<string, long>(
                        day.Counters,
                        StringComparer.Ordinal)))
                .ToArray());

    private static UsageStatisticsDocument Clone(
        UsageStatisticsDocument source) =>
        new()
        {
            SchemaVersion = CurrentSchemaVersion,
            CollectionEnabled = source.CollectionEnabled,
            FirstRecordedAt = source.FirstRecordedAt,
            LastUpdatedAt = source.LastUpdatedAt,
            Days = source.Days
                .Select(day => new UsageStatisticsDayDocument
                {
                    Date = day.Date,
                    Counters = new Dictionary<string, long>(
                        day.Counters,
                        StringComparer.Ordinal)
                })
                .ToList()
        };

    private static UsageStatisticsDocument CreateEmptyDocument() =>
        new()
        {
            SchemaVersion = CurrentSchemaVersion,
            CollectionEnabled = true
        };

    private sealed class UsageStatisticsDocument
    {
        public int SchemaVersion { get; set; } =
            CurrentSchemaVersion;

        public bool CollectionEnabled { get; set; } = true;

        public DateTimeOffset? FirstRecordedAt { get; set; }

        public DateTimeOffset? LastUpdatedAt { get; set; }

        public List<UsageStatisticsDayDocument> Days { get; set; } = [];
    }

    private sealed class UsageStatisticsDayDocument
    {
        public DateOnly Date { get; set; }

        public Dictionary<string, long> Counters { get; set; } =
            new(StringComparer.Ordinal);
    }
}
