#if !BETA_DIAGNOSTICS
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Diagnostics;

// Build-time disabled contract, not another writer. No consent/files/tasks.
internal sealed class RecognitionJournal : IDisposable
{
    public RecognitionJournal(string directory, Func<DateTimeOffset>? now = null,
        RecognitionJournalLimits? limits = null, string? optionsPath = null) =>
        DirectoryPath = directory;
    public string DirectoryPath { get; }
    public bool Enabled => false;
    public string? LastError => null;
    public long DroppedEntries => 0;
    public long SampledOutCandidates => 0;
    public long WriteErrors => 0;
    public long PrunedFiles => 0;
    public bool SetEnabled(bool enabled) => false;
    public bool Clear() => false;
    public long GetStoredBytes() => 0;
    public void Dispose() { }
    internal Task FlushAsync() => Task.CompletedTask;
    internal bool CanReportLastAutomaticIncident => false;
    internal bool ReportLastAutomaticIncident() => false;
    internal bool ReportAutomaticIncident(long inputId, AutomaticIncidentKind kind) => false;
    internal IReadOnlyList<ReportableAutomaticCorrection> GetRecentAutomaticCorrections() => [];
    internal IDisposable? BeginInput() => null;
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void SetInputContext(object context) { }
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void SetApplication(string? application) { }
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordAnalysis(string token, CorrectionDecision decision,
        DetectedLanguage preferredLanguage, string delimiterType,
        int shortPrefixWordCount = 0, long analysisMicroseconds = 0) { }
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordReplacement(string kind, string original, string replacement,
        int charactersToReplace, string? source = null, bool isManualCycle = false) { }
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordBufferReset(string reason, int wordLength, int tokenLength) { }
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordRuntimeEvent(string eventName, object? details) { }
    internal void ExpireTransientEvidence() { }
}

internal sealed record RecognitionJournalLimits(int RetentionDays = 45,
    long MaximumBytes = 128L * 1024 * 1024, long SegmentBytes = 4L * 1024 * 1024,
    int QueueCapacity = 4096);
internal enum AutomaticIncidentKind { WrongReplacement, WordDisappeared, OriginalRemained }
internal sealed record ReportableAutomaticCorrection(long InputId, DateTimeOffset CompletedAt, string Word);
#endif
