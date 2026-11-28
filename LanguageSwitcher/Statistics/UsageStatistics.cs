using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Statistics;

internal enum UsageMetric
{
    SessionsStarted,
    RuntimeSeconds,
    PeakWorkingSetMiB,
    PeakPrivateMemoryMiB,
    PeakThreadCount,
    PeakHandleCount,
    DiagnosticDroppedEntries,
    DiagnosticWriteErrors,
    AnalyzedTokens,
    KeepDecisions,
    ConvertDecisions,
    AmbiguousDecisions,
    ExcludedTokens,
    AutomaticCorrections,
    AutomaticUndos,
    ManualCorrections,
    ManualCorrectionMisses,
    SelectionCorrections,
    SelectionCorrectionMisses,
    BlockedContexts,
    OperationErrors
}

internal sealed record UsageStatisticsDay(
    DateOnly Date,
    IReadOnlyDictionary<string, long> Counters);

internal sealed record UsageStatisticsSnapshot(
    bool CollectionEnabled,
    DateTimeOffset? FirstRecordedAt,
    DateTimeOffset? LastUpdatedAt,
    IReadOnlyList<UsageStatisticsDay> Days)
{
    public UsageStatisticsSummary Summarize(DateOnly? firstDay)
    {
        var counters = new Dictionary<UsageMetric, long>();
        foreach (var day in Days)
        {
            if (firstDay.HasValue && day.Date < firstDay.Value)
            {
                continue;
            }

            foreach (var (storageName, value) in day.Counters)
            {
                var metric =
                    UsageStatisticsEventMapper.TryGetMetric(storageName);
                if (metric.HasValue)
                {
                    counters[metric.Value] =
                        UsageStatisticsEventMapper.IsPeak(metric.Value)
                            ? Math.Max(
                                counters.GetValueOrDefault(metric.Value),
                                value)
                            : counters.GetValueOrDefault(metric.Value) + value;
                }
            }
        }

        return new UsageStatisticsSummary(counters);
    }
}

internal sealed class UsageStatisticsSummary
{
    private readonly IReadOnlyDictionary<UsageMetric, long> _counters;

    public UsageStatisticsSummary(
        IReadOnlyDictionary<UsageMetric, long> counters)
    {
        _counters = counters;
    }

    public long this[UsageMetric metric] =>
        _counters.GetValueOrDefault(metric);

    public double UndoRate =>
        this[UsageMetric.AutomaticCorrections] == 0
            ? 0D
            : (double)this[UsageMetric.AutomaticUndos] /
              this[UsageMetric.AutomaticCorrections];
}

internal static class UsageStatisticsEventMapper
{
    private static readonly IReadOnlyDictionary<string, UsageMetric>
        MetricsByStorageName = Enum.GetValues<UsageMetric>()
            .ToDictionary(
                GetStorageName,
                metric => metric,
                StringComparer.Ordinal);

    public static string GetStorageName(UsageMetric metric) =>
        metric switch
        {
            UsageMetric.SessionsStarted => "SessionsStarted",
            UsageMetric.RuntimeSeconds => "RuntimeSeconds",
            UsageMetric.PeakWorkingSetMiB => "PeakWorkingSetMiB",
            UsageMetric.PeakPrivateMemoryMiB =>
                "PeakPrivateMemoryMiB",
            UsageMetric.PeakThreadCount => "PeakThreadCount",
            UsageMetric.PeakHandleCount => "PeakHandleCount",
            UsageMetric.DiagnosticDroppedEntries =>
                "DiagnosticDroppedEntries",
            UsageMetric.DiagnosticWriteErrors =>
                "DiagnosticWriteErrors",
            UsageMetric.AnalyzedTokens => "AnalyzedTokens",
            UsageMetric.KeepDecisions => "KeepDecisions",
            UsageMetric.ConvertDecisions => "ConvertDecisions",
            UsageMetric.AmbiguousDecisions => "AmbiguousDecisions",
            UsageMetric.ExcludedTokens => "ExcludedTokens",
            UsageMetric.AutomaticCorrections =>
                "AutomaticCorrections",
            UsageMetric.AutomaticUndos => "AutomaticUndos",
            UsageMetric.ManualCorrections => "ManualCorrections",
            UsageMetric.ManualCorrectionMisses =>
                "ManualCorrectionMisses",
            UsageMetric.SelectionCorrections =>
                "SelectionCorrections",
            UsageMetric.SelectionCorrectionMisses =>
                "SelectionCorrectionMisses",
            UsageMetric.BlockedContexts => "BlockedContexts",
            UsageMetric.OperationErrors => "OperationErrors",
            _ => throw new ArgumentOutOfRangeException(
                nameof(metric),
                metric,
                "Неизвестный счётчик статистики.")
        };

    public static bool IsPeak(UsageMetric metric) =>
        metric is
            UsageMetric.PeakWorkingSetMiB or
            UsageMetric.PeakPrivateMemoryMiB or
            UsageMetric.PeakThreadCount or
            UsageMetric.PeakHandleCount;

    public static UsageMetric? TryGetMetric(string storageName) =>
        MetricsByStorageName.TryGetValue(storageName, out var metric)
            ? metric
            : null;

    public static UsageMetric? FromDiagnosticEvent(string eventName) =>
        eventName switch
        {
            "ApplicationStarted" =>
                UsageMetric.SessionsStarted,
            "AutomaticCorrectionCompleted" =>
                UsageMetric.AutomaticCorrections,
            "AutomaticCorrectionUndoCompleted" =>
                UsageMetric.AutomaticUndos,
            "ManualCorrectionCompleted" =>
                UsageMetric.ManualCorrections,
            "ManualCorrectionSkipped" =>
                UsageMetric.ManualCorrectionMisses,
            "SelectionCorrectionCompleted" =>
                UsageMetric.SelectionCorrections,
            "SelectionCorrectionSkipped" =>
                UsageMetric.SelectionCorrectionMisses,
            "InputContextBlocked" =>
                UsageMetric.BlockedContexts,
            "AutomaticCorrectionFailed" or
            "AutomaticCorrectionUndoFailed" or
            "ManualCorrectionFailed" or
            "SelectionCorrectionFailed" or
            "InputWorkerFailed" or
            "KeyboardHookStartFailed" =>
                UsageMetric.OperationErrors,
            _ => null
        };

    public static UsageMetric FromAction(RecognitionAction action) =>
        action switch
        {
            RecognitionAction.Keep => UsageMetric.KeepDecisions,
            RecognitionAction.Convert => UsageMetric.ConvertDecisions,
            RecognitionAction.Ambiguous =>
                UsageMetric.AmbiguousDecisions,
            _ => throw new ArgumentOutOfRangeException(
                nameof(action),
                action,
                "Неизвестный результат распознавания.")
        };
}

internal sealed record UsageRuntimeSample(
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    int ThreadCount,
    int HandleCount,
    long DiagnosticDroppedEntries = 0,
    bool DiagnosticWriteError = false);
