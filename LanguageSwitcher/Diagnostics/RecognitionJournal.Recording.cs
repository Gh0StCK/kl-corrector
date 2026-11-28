using System.Text.Json;
using LanguageSwitcher.Core.LanguageData;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Diagnostics;

internal sealed partial class RecognitionJournal
{
    private const int UnconfirmedSamplesPerApplicationHour = 8;
    private const int MaximumSamplingApplications = 256;

    private readonly AsyncLocal<InputScope?> _currentScope = new();
    private readonly object _samplingSync = new();
    private readonly object _reportableAutomaticSync = new();
    private readonly Dictionary<string, CandidateSamplingWindow>
        _candidateSamplingWindows = new(StringComparer.OrdinalIgnoreCase);
    private long _nextInputId;
    private InputScope? _lastAutomaticScope;
    private readonly List<InputScope> _reportableAutomaticScopes = [];
    private readonly List<InputScope> _recentDecisions = [];
    private object? _decisionContext;
    private static readonly TimeSpan DecisionLifetime = TimeSpan.FromMinutes(2);
    private const int MaximumRecentDecisions = 16;
    private static readonly TimeSpan ReportableAutomaticLifetime =
        TimeSpan.FromMinutes(5);
    private static readonly Lazy<TokenClassifier> Classifier = new(() => new());
    private static readonly Lazy<FrequencyLexicon> RussianShortWords = new(() =>
    {
        using var reader = EmbeddedRecognitionDataProvider.Instance
            .OpenShortWordLexicon(DetectedLanguage.Russian);
        return FrequencyLexicon.Load(reader);
    });
    private static readonly LayoutMapper Mapper = new();
    private static readonly HashSet<string> MetadataFields = new(StringComparer.Ordinal)
    {
        "Reason", "Evidence", "State", "Method", "Trigger", "Direction",
        "CandidateAvailable", "CandidateSource", "CandidateLength",
        "HasTrailingCharacter", "CaretProbeEvidence", "CharactersToDelete",
        "ReplacementLength", "OriginalLength", "SelectionLength", "TokenLength",
        "BufferedWordLength", "BufferedTokenLength", "IsPhraseCorrection",
        "DelimiterType", "TargetLanguage", "ExceptionType", "PendingEvents",
        "OperationId", "BoundaryDecisionGateId", "TransactionPath",
        "DeferredEventCount", "ElapsedMicroseconds", "InputPacketAccepted",
        "FailureStage", "AnalysisMicroseconds"
    };

    internal bool CanReportLastAutomaticIncident =>
        GetReportableAutomaticScope() is not null;

    internal bool ReportLastAutomaticIncident() =>
        ReportAutomaticIncident(GetReportableAutomaticScope()?.Id ?? 0,
            AutomaticIncidentKind.WrongReplacement);

    internal IReadOnlyList<ReportableAutomaticCorrection> GetRecentAutomaticCorrections()
    {
        lock (_reportableAutomaticSync)
        {
            PruneReportableScopes();
            return _reportableAutomaticScopes.AsEnumerable().Reverse()
                .Select(scope => new ReportableAutomaticCorrection(
                    scope.Id, scope.AutomaticCompletedAt!.Value,
                    scope.DisplayWord ?? "Слово скрыто")).ToArray();
        }
    }

    internal bool ReportAutomaticIncident(long inputId, AutomaticIncidentKind kind)
    {
        if (!Enum.IsDefined(kind)) return false;
        InputScope? scope;
        lock (_reportableAutomaticSync)
        {
            PruneReportableScopes();
            scope = _reportableAutomaticScopes.Find(item => item.Id == inputId);
            if (scope is null) return false;
            _reportableAutomaticScopes.Remove(scope);
        }
        FlushEvidence(scope);
        Enqueue("AutomaticCorrectionReported", new
        {
            ObservedAt = _now(),
            Reason = "UserReportedVisualMismatch",
            IncidentKind = kind.ToString(),
            VisualMismatchConfirmed = true,
            ActualResultVerified = false
        }, scope);
        return true;
    }

    // Called only after privacy and native-context validation. Never serialized.
    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void SetInputContext(object context)
    {
        if (!Enabled || _currentScope.Value is not { } scope) return;
        lock (_samplingSync)
        {
            if (!Equals(context, _decisionContext))
            {
                _recentDecisions.Clear();
                _decisionContext = context;
            }
        }
        scope.Context = context;
    }

    internal IDisposable? BeginInput()
    {
        if (!Enabled) return null;
        var previous = _currentScope.Value;
        _currentScope.Value = new InputScope(
            Interlocked.Increment(ref _nextInputId), Interlocked.Read(ref _generation));
        return new ScopeLease(this, previous);
    }

    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void SetApplication(string? application)
    {
        if (_currentScope.Value is { } scope)
            scope.Application = application is { Length: <= 128 } ? application : null;
    }

    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordAnalysis(
        string token, CorrectionDecision decision,
        DetectedLanguage preferredLanguage, string delimiterType,
        int shortPrefixWordCount = 0, long analysisMicroseconds = 0)
    {
        if (!Enabled) return;

        var candidate = decision.DiagnosticLayoutCandidate ?? decision;
        var knownLayoutWord = candidate.DiagnosticEvidence?.ReplacementKnownWord == true &&
            candidate.TargetLanguage == DetectedLanguage.Russian &&
            string.Equals(candidate.Original, token, StringComparison.Ordinal) &&
            Mapper.ConvertToRussian(token) == candidate.Replacement &&
            candidate.Replacement.All(character =>
                character is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё');
        var allowed = CanStoreKind(decision.Classification.Kind) && CanStoreWord(token) ||
            knownLayoutWord && token.Length is > 0 and <= 96;
        var scope = _currentScope.Value;
        if (scope is not null)
        {
            scope.Token = allowed ? token : null;
            scope.KnownLayoutWord = knownLayoutWord;
        }
        var details = new
        {
            ObservedAt = _now(),
            Token = allowed ? token : null,
            TokenLength = token.Length,
            OriginalCore = allowed ? WordOrNull(candidate.Original, scope) : null,
            ReplacementCore = allowed ? WordOrNull(candidate.Replacement, scope) : null,
            ShortPrefixWordCount = shortPrefixWordCount,
            TextOmitted = !allowed,
            Classification = decision.Classification.Kind.ToString(),
            Action = decision.Action.ToString(),
            decision.Reason,
            PreferredLanguage = preferredLanguage.ToString(),
            TargetLanguage = decision.TargetLanguage.ToString(),
            DelimiterType = delimiterType,
            decision.OriginalScore,
            decision.ReplacementScore,
            decision.ScoreDifference,
            decision.OriginalHeuristicScore,
            decision.ReplacementHeuristicScore,
            decision.OriginalNGramScore,
            decision.ReplacementNGramScore,
            decision.OriginalFrequencyScore,
            decision.ReplacementFrequencyScore,
            DataVersion = EmbeddedRecognitionDataProvider.Instance.GetData().DataVersion,
            PolicyEvidence = candidate.DiagnosticEvidence,
            LayoutCandidate = knownLayoutWord && decision.DiagnosticLayoutCandidate is not null
                ? candidate.Replacement : null,
            LayoutCandidateEvidence = knownLayoutWord && decision.DiagnosticLayoutCandidate is not null
                ? new
                {
                    candidate.Reason,
                    candidate.OriginalScore,
                    candidate.ReplacementScore,
                    candidate.ScoreDifference,
                    candidate.OriginalHeuristicScore,
                    candidate.ReplacementHeuristicScore,
                    candidate.OriginalNGramScore,
                    candidate.ReplacementNGramScore
                } : null,
            AnalysisMicroseconds = analysisMicroseconds,
            ErrorConfirmed = false
        };

        if (scope is not null && allowed)
        {
            scope.Analysis = details;
            if (!decision.ShouldCorrect && scope.Context is not null &&
                decision.Classification.Kind != TokenKind.UserExcludedWord)
            {
                lock (_samplingSync)
                {
                    scope.DecisionAt = _now();
                    _recentDecisions.RemoveAll(item =>
                        _now() - item.DecisionAt > DecisionLifetime);
                    _recentDecisions.Add(scope);
                    if (_recentDecisions.Count > MaximumRecentDecisions)
                        _recentDecisions.RemoveAt(0);
                }
            }
        }
        if (IsReviewCandidate(token, decision) ||
            decision.Classification.Kind == TokenKind.CodeOrCommand && knownLayoutWord)
        {
            if (decision.Classification.Kind == TokenKind.MixedAlphabet ||
                TryReserveUnconfirmedSample(token, _currentScope.Value))
            {
                Enqueue("Analysis", details);
                if (scope is not null) scope.AnalysisWritten = true;
            }
            else
            {
                Interlocked.Increment(ref _sampledOutCandidates);
            }
        }
    }

    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordReplacement(
        string kind, string original, string replacement,
        int charactersToReplace, string? source = null, bool isManualCycle = false)
    {
        if (!Enabled || _currentScope.Value is not { } scope) return;

        var singleOriginal = original.Trim();
        var singleReplacement = replacement.Trim();
        if (kind == "Manual" && !isManualCycle && source != "ManualCycle" &&
            scope.Context is not null)
        {
            lock (_samplingSync)
            {
                scope.RelatedDecision = _recentDecisions.LastOrDefault(item =>
                    Equals(item.Context, scope.Context) &&
                    item.Token == singleOriginal &&
                    _now() - item.DecisionAt <= DecisionLifetime);
            }
        }
        if (kind == "Automatic")
        {
            scope.DisplayWord = WordOrNull(singleOriginal, scope) is { } from &&
                WordOrNull(singleReplacement, scope) is { } to
                ? $"{from} → {to}" : null;
        }
        var originals = original.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var replacements = replacement.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (originals.Length is >= 1 and <= 4 && originals.Length == replacements.Length)
        {
            for (var index = 0; index < originals.Length; index++)
            {
                scope.Replacements.Add(new
                {
                    ObservedAt = _now(),
                    Kind = kind,
                    Original = WordOrNull(originals[index], scope),
                    Replacement = WordOrNull(replacements[index], scope),
                    OriginalLength = originals[index].Length,
                    ReplacementLength = replacements[index].Length,
                    CharactersToReplace = charactersToReplace,
                    WordIndex = index,
                    WordCount = originals.Length,
                    Source = source,
                    ActualResultVerified = false
                });
            }
        }
        else
        {
            // Never serialize a selection, sentence or expansion as a phrase.
            scope.Replacements.Add(new
            {
                ObservedAt = _now(),
                Kind = kind,
                Original = WordOrNull(original, scope),
                Replacement = WordOrNull(replacement, scope),
                OriginalLength = original.Length,
                ReplacementLength = replacement.Length,
                CharactersToReplace = charactersToReplace,
                TextOmitted = true,
                Source = source,
                ActualResultVerified = false
            });
        }
    }

    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordBufferReset(string reason, int wordLength, int tokenLength)
    {
        if (!Enabled || (wordLength == 0 && tokenLength == 0) ||
            !IsReviewableBufferReset(reason)) return;
        Enqueue("BufferReset", new
        {
            Reason = reason,
            BufferedWordLength = wordLength,
            BufferedTokenLength = tokenLength
        });
    }

    [System.Diagnostics.Conditional("BETA_DIAGNOSTICS")]
    internal void RecordRuntimeEvent(string eventName, object? details)
    {
        if (!Enabled || !IsRuntimeEvent(eventName)) return;
        try
        {
            var scope = _currentScope.Value;
            if (eventName == "AutomaticCorrectionCompleted")
            {
                if (scope is not null)
                {
                    var completionMetadata =
                        new Dictionary<string, object?>();
                    if (details is not null)
                    {
                        CopyMetadata(
                            JsonSerializer.SerializeToElement(details),
                            completionMetadata);
                    }
                    var observedAt = _now();
                    completionMetadata["ObservedAt"] = observedAt;
                    completionMetadata["Outcome"] = "CommandDispatched";
                    completionMetadata["ActualResultVerified"] = false;
                    scope.AutomaticCompletion = completionMetadata;
                    scope.AutomaticCompletedAt = observedAt;
                    lock (_reportableAutomaticSync)
                    {
                        PruneReportableScopes();
                        _reportableAutomaticScopes.Add(scope);
                        if (_reportableAutomaticScopes.Count > 5)
                            _reportableAutomaticScopes.RemoveAt(0);
                        _lastAutomaticScope = scope;
                    }
                }
                return;
            }
            if (eventName == "AutomaticCorrectionUndoInvalidated")
            {
                lock (_reportableAutomaticSync) _lastAutomaticScope = null;
                return;
            }
            var completed = eventName.EndsWith("Completed", StringComparison.Ordinal);
            var failed = eventName.EndsWith("Failed", StringComparison.Ordinal);
            var skipped = eventName.EndsWith("Skipped", StringComparison.Ordinal);
            var undo = eventName == "AutomaticCorrectionUndoCompleted";
            var manual = eventName is "ManualCorrectionCompleted" or "SelectionCorrectionCompleted";
            var metadata = new Dictionary<string, object?>();
            if (details is not null) CopyMetadata(JsonSerializer.SerializeToElement(details), metadata);

            if (completed)
            {
                metadata["Outcome"] = "CommandDispatched";
                metadata["ActualResultVerified"] = false;
            }
            if (eventName == "ManualCorrectionCompleted" &&
                scope?.RelatedDecision is { } previous)
            {
                bool removed;
                lock (_samplingSync) removed = _recentDecisions.Remove(previous);
                if (removed && previous.Generation == Interlocked.Read(ref _generation))
                {
                    FlushEvidence(previous);
                    metadata["RelatedInputId"] = previous.Id;
                    metadata["PossibleRecognitionMiss"] = true;
                    metadata["ErrorConfirmed"] = false;
                }
            }
            if (undo && _lastAutomaticScope is { } automatic)
            {
                FlushEvidence(automatic);
                metadata["RelatedInputId"] = automatic.Id;
                ClearReportableAutomaticScope(automatic);
                _lastAutomaticScope = null;
            }
            if (failed || skipped || undo || manual) FlushEvidence(scope);

            // Routine starts/completions remain in aggregate counters and the
            // technical log. The word journal records only reviewable episodes.
            if (failed || skipped || undo || manual ||
                eventName is "InputContextBlocked" or "InputContextRejected" or
                    "InputQueueBacklog" or "InputQueueRecovered" or
                    "ApplicationStarted" or "ApplicationClosing")
                Enqueue(eventName, metadata);
        }
        catch (Exception exception)
        {
            ReportWriteError(exception);
        }
    }

    private void FlushEvidence(InputScope? scope)
    {
        if (scope is null ||
            scope.Generation != Interlocked.Read(ref _generation)) return;
        if (Interlocked.Exchange(ref scope.EvidenceWritten, 1) != 0) return;
        if (scope.Analysis is not null && !scope.AnalysisWritten)
            Enqueue("Analysis", scope.Analysis, scope);
        foreach (var replacement in scope.Replacements)
            Enqueue("ReplacementPlanned", replacement, scope);
        if (scope.AutomaticCompletion is not null)
            Enqueue("AutomaticCorrectionCompleted", scope.AutomaticCompletion, scope);
    }

    private InputScope? GetReportableAutomaticScope()
    {
        if (!Enabled)
        {
            return null;
        }

        lock (_reportableAutomaticSync)
        {
            PruneReportableScopes();
            return _reportableAutomaticScopes.LastOrDefault();
        }
    }

    private void PruneReportableScopes() =>
        _reportableAutomaticScopes.RemoveAll(scope => !Enabled || !IsReportable(scope));

    internal void ExpireTransientEvidence()
    {
        lock (_reportableAutomaticSync)
        {
            PruneReportableScopes();
            if (_lastAutomaticScope?.AutomaticCompletedAt is { } completedAt &&
                _now() - completedAt > ReportableAutomaticLifetime)
                _lastAutomaticScope = null;
        }
        lock (_samplingSync)
        {
            _recentDecisions.RemoveAll(scope => !Enabled ||
                _now() - scope.DecisionAt > DecisionLifetime);
            if (_recentDecisions.Count == 0) _decisionContext = null;
        }
    }

    private bool IsReportable(InputScope? scope) =>
        scope is not null &&
        scope.Generation == Interlocked.Read(ref _generation) &&
        Volatile.Read(ref scope.EvidenceWritten) == 0 &&
        scope.AutomaticCompletedAt is { } completedAt &&
        _now() - completedAt <= ReportableAutomaticLifetime;

    private void ClearReportableAutomaticScope(InputScope? expected = null)
    {
        lock (_reportableAutomaticSync)
        {
            if (expected is null) _reportableAutomaticScopes.Clear();
            else _reportableAutomaticScopes.Remove(expected);
        }
    }

    private static bool IsReviewCandidate(string token, CorrectionDecision decision)
    {
        if (decision.Action == RecognitionAction.Ambiguous) return true;
        if (decision.Classification.Kind == TokenKind.MixedAlphabet) return true;
        return decision.Classification.Kind == TokenKind.TooShort &&
               token.Any(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z') &&
               RussianShortWords.Value.Contains(Mapper.ConvertToRussian(token));
    }

    private bool TryReserveUnconfirmedSample(
        string token,
        InputScope? scope)
    {
        var hour = _now().UtcDateTime.Ticks / TimeSpan.TicksPerHour;
        var application = scope?.Application ?? "<unknown>";
        var normalizedToken = token.ToUpperInvariant();

        lock (_samplingSync)
        {
            if (!_candidateSamplingWindows.TryGetValue(
                    application,
                    out var window) ||
                window.Hour != hour)
            {
                RemoveExpiredSamplingWindows(hour);
                EnsureSamplingCapacity();
                window = new CandidateSamplingWindow(hour);
                _candidateSamplingWindows[application] = window;
            }

            if (window.Tokens.Contains(normalizedToken) ||
                window.Tokens.Count >=
                    UnconfirmedSamplesPerApplicationHour)
            {
                return false;
            }

            window.Tokens.Add(normalizedToken);
            return true;
        }
    }

    private void RemoveExpiredSamplingWindows(long currentHour)
    {
        foreach (var application in _candidateSamplingWindows
                     .Where(pair => pair.Value.Hour < currentHour - 1)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _candidateSamplingWindows.Remove(application);
        }
    }

    private void EnsureSamplingCapacity()
    {
        if (_candidateSamplingWindows.Count < MaximumSamplingApplications)
        {
            return;
        }

        var oldest = _candidateSamplingWindows.MinBy(pair => pair.Value.Hour);
        _candidateSamplingWindows.Remove(oldest.Key);
    }

    private void ResetCandidateSampling()
    {
        lock (_samplingSync)
        {
            _candidateSamplingWindows.Clear();
            _recentDecisions.Clear();
            _decisionContext = null;
        }
    }

    private static bool IsReviewableBufferReset(string reason) =>
        reason is "InputChangedBeforeManualCorrection" or
            "InputChangedBeforeUndo" or "PrivacyContextMismatch" or
            "StaleInputEvent";

    private static bool IsRuntimeEvent(string name) =>
        name.StartsWith("AutomaticCorrection", StringComparison.Ordinal) ||
        name.StartsWith("ManualCorrection", StringComparison.Ordinal) ||
        name.StartsWith("SelectionCorrection", StringComparison.Ordinal) ||
        name.StartsWith("InputInjection", StringComparison.Ordinal) ||
        name is "InputContextBlocked" or "InputContextAllowed" or
            "InputContextRejected" or "InputWorkerFailed" or
            "InputQueueBacklog" or "InputQueueRecovered" or
            "ClipboardRestoreFailed" or "KeyboardHookStartFailed" or
            "ApplicationStarted" or "ApplicationClosing";

    private static void CopyMetadata(JsonElement element, Dictionary<string, object?> target)
    {
        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == "Details") CopyMetadata(property.Value, target);
            else if (MetadataFields.Contains(property.Name) &&
                     property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or
                         JsonValueKind.False or JsonValueKind.String or JsonValueKind.Null &&
                     property.Value.GetRawText().Length <= 256)
                target[property.Name] = property.Value.Clone();
        }
    }

    private static bool CanStoreKind(TokenKind kind) => kind is
        TokenKind.NormalWord or TokenKind.TooShort or TokenKind.MixedAlphabet or
        TokenKind.UserRule or TokenKind.UserExcludedWord;

    private static string? WordOrNull(string? value) =>
        value is not null && CanStoreWord(value) ? value : null;

    private static string? WordOrNull(string? value, InputScope? scope) =>
        value is not null && (CanStoreWord(value) ||
            scope is { KnownLayoutWord: true } && scope.Token == value ||
            scope?.RelatedDecision is { KnownLayoutWord: true } related &&
            related.Token == value) ? value : null;

    private static bool CanStoreWord(string value)
    {
        if (value.Length is 0 or > 96) return false;
        foreach (var character in value)
        {
            if (character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or
                >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё') continue;
            if (!"[]{};'\",.<>?`~!-".Contains(character)) return false;
        }
        return CanStoreKind(Classifier.Value.Classify(value, 3).Kind);
    }

    private sealed class InputScope(long id, long generation)
    {
        public long Id { get; } = id;
        public long Generation { get; } = generation;
        public string? Application { get; set; }
        public object? Context { get; set; }
        public string? Token { get; set; }
        public bool KnownLayoutWord { get; set; }
        public bool AnalysisWritten { get; set; }
        public DateTimeOffset DecisionAt { get; set; }
        public InputScope? RelatedDecision { get; set; }
        public string? DisplayWord { get; set; }
        public object? Analysis { get; set; }
        public object? AutomaticCompletion { get; set; }
        public DateTimeOffset? AutomaticCompletedAt { get; set; }
        public List<object> Replacements { get; } = [];
        public int EvidenceWritten;
    }

    private sealed class CandidateSamplingWindow(long hour)
    {
        public long Hour { get; } = hour;
        public HashSet<string> Tokens { get; } =
            new(StringComparer.Ordinal);
    }

    private sealed class ScopeLease(RecognitionJournal owner, InputScope? previous) : IDisposable
    {
        public void Dispose() => owner._currentScope.Value = previous;
    }
}

internal enum AutomaticIncidentKind { WrongReplacement, WordDisappeared, OriginalRemained }
internal sealed record ReportableAutomaticCorrection(long InputId, DateTimeOffset CompletedAt, string Word);
