using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LanguageSwitcher.Core.Correction;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Storage;

namespace LanguageSwitcher.Personalization;

/// <summary>
/// Хранит локальные сигналы и подтверждённые пользователем решения
/// персонализации. Они не входят в settings.json.
/// </summary>
public sealed class LearningSignalStore
{
    public const int RequiredUndoCount = 3;
    public const int RequiredSessionCount = 2;
    public const int RequiredManualCorrectionCount = 3;
    public const int RequiredManualSessionCount = 2;

    private const int CurrentSchemaVersion = 5;

    private static readonly JsonSerializerOptions SerializerOptions =
        CreateSerializerOptions();

    private readonly object _sync = new();
    private readonly DiagnosticLog _diagnosticLog;
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly HashSet<SessionSuppressionKey> _sessionSuppressions = [];
    private LearningDataSnapshot _current;
    private int _editBatchDepth;
    private LearningDataSnapshot? _pendingBatchSnapshot;
    private LearningDecisionIndex _enabledDecisionIndex =
        LearningDecisionIndex.Empty;

    public LearningSignalStore(
        DiagnosticLog diagnosticLog,
        string settingsDirectory)
    {
        _diagnosticLog = diagnosticLog
            ?? throw new ArgumentNullException(nameof(diagnosticLog));
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);

        LearningPath = Path.Combine(settingsDirectory, "learning.json");
        _current = Load();
        _enabledDecisionIndex = LearningDecisionIndex.Create(_current);
    }

    public string LearningPath { get; }

    public string? LastError { get; private set; }

    public event Action<LearningDataSnapshot>? Changed;

    // Reuse existing edits, but persist and notify once for a UI multi-row command.
    internal void EditBatch(Action edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        LearningDataSnapshot? changed = null;
        try
        {
            lock (_sync)
            {
                _editBatchDepth++;
                try { edit(); }
                finally
                {
                    _editBatchDepth--;
                    if (_editBatchDepth == 0 && _pendingBatchSnapshot is { } snapshot)
                    {
                        _pendingBatchSnapshot = null;
                        TryWrite(snapshot);
                        changed = snapshot;
                    }
                }
            }
        }
        finally { if (changed is not null) Changed?.Invoke(changed); }
    }

    private void NotifyChanged(LearningDataSnapshot snapshot)
    {
        lock (_sync)
            if (_editBatchDepth > 0) return;
        Changed?.Invoke(snapshot);
    }

    public event Action<LearnedSuppressionDecision>? SuggestionCreated;

    public event Action<LearnedReplacementDecision>?
        ReplacementSuggestionCreated;

    public LearningDataSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public bool ShouldSuppressAutomaticCorrection(
        string token,
        DetectedLanguage targetLanguage,
        string? application)
    {
        var key = CreateKey(token, targetLanguage, application);

        lock (_sync)
        {
            return
                _sessionSuppressions.Contains(key) ||
                _enabledDecisionIndex.Suppresses(
                    key.Token,
                    key.TargetLanguage,
                    key.Application);
        }
    }

    public void SuppressForSession(
        string token,
        DetectedLanguage targetLanguage,
        string? application)
    {
        var key = CreateKey(token, targetLanguage, application);

        lock (_sync)
        {
            _sessionSuppressions.Add(key);
        }

        _diagnosticLog.Info("LearningSessionSuppressionAdded", new
        {
            Token = _diagnosticLog.IncludesUserText ? key.Token : null,
            TargetLanguage = key.TargetLanguage.ToString(),
            Application = key.Application
        });
    }

    public bool TryGetLearnedReplacement(
        string token,
        string? application,
        out LearnedReplacementDecision decision)
    {
        var normalizedToken = NormalizeToken(token);
        var normalizedApplication = NormalizeApplication(application);

        lock (_sync)
        {
            return _enabledDecisionIndex.TryGetReplacement(
                normalizedToken,
                normalizedApplication,
                out decision!);
        }
    }

    public bool HasEnabledLearnedDecisionForToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var normalizedToken = NormalizeToken(token);
        var index = Volatile.Read(ref _enabledDecisionIndex);
        return index.ContainsReplacementToken(normalizedToken);
    }

    public bool ShouldKeepLearnedReplacementOutput(
        string token,
        string reverseReplacement,
        string? application)
    {
        var normalizedToken = NormalizeToken(token);
        var normalizedReverseReplacement =
            NormalizeToken(reverseReplacement);
        var normalizedApplication = NormalizeApplication(application);

        lock (_sync)
        {
            return _enabledDecisionIndex.ProtectsReplacementOutput(
                normalizedToken,
                normalizedReverseReplacement,
                normalizedApplication);
        }
    }

    public LearningUndoSignal RecordUndo(
        CorrectionRecord correction,
        string? application,
        DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(correction);

        var token = NormalizeToken(correction.OriginalToken);
        var normalizedApplication = NormalizeApplication(application);
        var key = new SessionSuppressionKey(
            token,
            correction.TargetLanguage,
            normalizedApplication);

        LearningUndoSignal updated;
        LearnedSuppressionDecision? suggestionCreated = null;
        LearningDataSnapshot snapshot;
        lock (_sync)
        {
            _sessionSuppressions.Add(key);

            var signals = _current.UndoSignals.ToList();
            var index = signals.FindIndex(signal =>
                SignalMatches(
                    signal,
                    token,
                    correction.SourceLanguage,
                    correction.TargetLanguage,
                    normalizedApplication));

            if (index >= 0)
            {
                var previous = signals[index];
                var isNewSession = previous.LastSessionId != _sessionId;
                updated = previous with
                {
                    UndoCount = previous.UndoCount == int.MaxValue
                        ? int.MaxValue
                        : previous.UndoCount + 1,
                    SessionCount = isNewSession &&
                                   previous.SessionCount < int.MaxValue
                        ? previous.SessionCount + 1
                        : previous.SessionCount,
                    LastSessionId = _sessionId,
                    LastObservedAt = observedAt
                };
                signals[index] = updated;
            }
            else
            {
                updated = new LearningUndoSignal(
                    token,
                    correction.SourceLanguage,
                    correction.TargetLanguage,
                    normalizedApplication,
                    UndoCount: 1,
                    SessionCount: 1,
                    LastSessionId: _sessionId,
                    FirstObservedAt: observedAt,
                    LastObservedAt: observedAt);
                signals.Add(updated);
            }

            var decisions = _current.LearnedDecisions.ToList();
            var decisionIndex = decisions.FindIndex(decision =>
                DecisionMatches(
                    decision,
                    token,
                    correction.SourceLanguage,
                    correction.TargetLanguage,
                    normalizedApplication));
            if (decisionIndex >= 0)
            {
                decisions[decisionIndex] = decisions[decisionIndex] with
                {
                    EvidenceCount = updated.UndoCount,
                    SessionCount = updated.SessionCount,
                    UpdatedAt = observedAt
                };
            }
            else if (normalizedApplication is not null &&
                     updated.UndoCount >= RequiredUndoCount &&
                     updated.SessionCount >= RequiredSessionCount)
            {
                suggestionCreated = new LearnedSuppressionDecision(
                    token,
                    correction.SourceLanguage,
                    correction.TargetLanguage,
                    normalizedApplication,
                    updated.UndoCount,
                    updated.SessionCount,
                    LearnedDecisionState.Proposed,
                    NotificationPending: true,
                    CreatedAt: observedAt,
                    UpdatedAt: observedAt);
                decisions.Add(suggestionCreated);
            }

            snapshot = new LearningDataSnapshot(
                signals.ToArray(),
                _current.ManualCorrectionSignals,
                decisions.ToArray(),
                _current.LearnedReplacementDecisions);
            SetCurrent(snapshot);
            TryWrite(snapshot);

            _diagnosticLog.Info("LearningUndoSignalRecorded", new
            {
                Token = _diagnosticLog.IncludesUserText ? token : null,
                SourceLanguage = correction.SourceLanguage.ToString(),
                TargetLanguage = correction.TargetLanguage.ToString(),
                Application = normalizedApplication,
                updated.UndoCount,
                updated.SessionCount,
                SuggestionCreated = suggestionCreated is not null
            });
        }

        NotifyChanged(snapshot);
        if (suggestionCreated is not null)
        {
            SuggestionCreated?.Invoke(suggestionCreated);
        }

        return updated;
    }

    public LearningManualCorrectionSignal RecordManualCorrection(
        string inputToken,
        string replacementToken,
        DetectedLanguage sourceLanguage,
        DetectedLanguage targetLanguage,
        string? application,
        DateTimeOffset observedAt)
    {
        if (sourceLanguage == DetectedLanguage.Unknown ||
            targetLanguage == DetectedLanguage.Unknown ||
            sourceLanguage == targetLanguage)
        {
            throw new ArgumentException(
                "Manual correction must have two different known languages.");
        }

        var input = NormalizeToken(inputToken);
        var replacement = NormalizeToken(replacementToken);
        var normalizedApplication = NormalizeApplication(application);

        LearningManualCorrectionSignal updated;
        LearnedReplacementDecision? suggestionCreated = null;
        LearningDataSnapshot snapshot;
        lock (_sync)
        {
            var signals = _current.ManualCorrectionSignals.ToList();
            var index = signals.FindIndex(signal =>
                ManualSignalMatches(
                    signal,
                    input,
                    replacement,
                    sourceLanguage,
                    targetLanguage,
                    normalizedApplication));

            if (index >= 0)
            {
                var previous = signals[index];
                var isNewSession = previous.LastSessionId != _sessionId;
                updated = previous with
                {
                    CorrectionCount = previous.CorrectionCount == int.MaxValue
                        ? int.MaxValue
                        : previous.CorrectionCount + 1,
                    SessionCount = isNewSession &&
                                   previous.SessionCount < int.MaxValue
                        ? previous.SessionCount + 1
                        : previous.SessionCount,
                    LastSessionId = _sessionId,
                    LastObservedAt = observedAt
                };
                signals[index] = updated;
            }
            else
            {
                updated = new LearningManualCorrectionSignal(
                    input,
                    replacement,
                    sourceLanguage,
                    targetLanguage,
                    normalizedApplication,
                    CorrectionCount: 1,
                    SessionCount: 1,
                    LastSessionId: _sessionId,
                    FirstObservedAt: observedAt,
                    LastObservedAt: observedAt);
                signals.Add(updated);
            }

            var decisions = _current.LearnedReplacementDecisions.ToList();
            var decisionIndex = decisions.FindIndex(decision =>
                ReplacementDecisionMatches(
                    decision,
                    input,
                    replacement,
                    sourceLanguage,
                    targetLanguage,
                    normalizedApplication));
            if (decisionIndex >= 0)
            {
                decisions[decisionIndex] = decisions[decisionIndex] with
                {
                    EvidenceCount = updated.CorrectionCount,
                    SessionCount = updated.SessionCount,
                    UpdatedAt = observedAt
                };
            }
            else if (normalizedApplication is not null &&
                     IsEligibleReplacementSuggestion(input, replacement) &&
                     updated.CorrectionCount >=
                     RequiredManualCorrectionCount &&
                     updated.SessionCount >= RequiredManualSessionCount)
            {
                suggestionCreated = new LearnedReplacementDecision(
                    input,
                    replacement,
                    sourceLanguage,
                    targetLanguage,
                    normalizedApplication,
                    updated.CorrectionCount,
                    updated.SessionCount,
                    LearnedDecisionState.Proposed,
                    NotificationPending: true,
                    CreatedAt: observedAt,
                    UpdatedAt: observedAt);
                decisions.Add(suggestionCreated);
            }

            snapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                signals.ToArray(),
                _current.LearnedDecisions,
                decisions.ToArray());
            SetCurrent(snapshot);
            TryWrite(snapshot);

            _diagnosticLog.Info("LearningManualCorrectionSignalRecorded", new
            {
                InputToken = _diagnosticLog.IncludesUserText ? input : null,
                ReplacementToken =
                    _diagnosticLog.IncludesUserText ? replacement : null,
                SourceLanguage = sourceLanguage.ToString(),
                TargetLanguage = targetLanguage.ToString(),
                Application = normalizedApplication,
                updated.CorrectionCount,
                updated.SessionCount,
                SuggestionCreated = suggestionCreated is not null
            });
        }

        NotifyChanged(snapshot);
        if (suggestionCreated is not null)
        {
            ReplacementSuggestionCreated?.Invoke(suggestionCreated);
        }

        return updated;
    }

    private static bool IsEligibleReplacementSuggestion(
        string inputToken,
        string replacementToken) =>
        inputToken.Length >= 2 && replacementToken.Length >= 2;

    public void ApplySuggestion(LearnedSuppressionDecision decision) =>
        SetDecisionState(decision, LearnedDecisionState.Enabled);

    public void DismissSuggestion(LearnedSuppressionDecision decision) =>
        SetDecisionState(decision, LearnedDecisionState.Dismissed);

    public void SetDecisionEnabled(
        LearnedSuppressionDecision decision,
        bool enabled) =>
        SetDecisionState(
            decision,
            enabled
                ? LearnedDecisionState.Enabled
                : LearnedDecisionState.Disabled);

    public void ApplySuggestion(LearnedReplacementDecision decision) =>
        SetDecisionState(decision, LearnedDecisionState.Enabled);

    public void DismissSuggestion(LearnedReplacementDecision decision) =>
        SetDecisionState(decision, LearnedDecisionState.Dismissed);

    public void SetDecisionEnabled(
        LearnedReplacementDecision decision,
        bool enabled) =>
        SetDecisionState(
            decision,
            enabled
                ? LearnedDecisionState.Enabled
                : LearnedDecisionState.Disabled);

    public void MarkSuggestionNotified(
        LearnedSuppressionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var decisions = _current.LearnedDecisions.ToList();
            var index = FindDecisionIndex(decisions, decision);
            if (index < 0 || !decisions[index].NotificationPending)
            {
                return;
            }

            decisions[index] = decisions[index] with
            {
                NotificationPending = false,
                UpdatedAt = DateTimeOffset.Now
            };
            changedSnapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                _current.ManualCorrectionSignals,
                decisions.ToArray(),
                _current.LearnedReplacementDecisions);
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    public void MarkSuggestionNotified(
        LearnedReplacementDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var decisions =
                _current.LearnedReplacementDecisions.ToList();
            var index = FindDecisionIndex(decisions, decision);
            if (index < 0 || !decisions[index].NotificationPending)
            {
                return;
            }

            decisions[index] = decisions[index] with
            {
                NotificationPending = false,
                UpdatedAt = DateTimeOffset.Now
            };
            changedSnapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                _current.ManualCorrectionSignals,
                _current.LearnedDecisions,
                decisions.ToArray());
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    public void RemoveUndoSignal(LearningUndoSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var token = NormalizeToken(signal.Token);
            var application = NormalizeApplication(signal.Application);
            var remaining = _current.UndoSignals
                .Where(candidate => !SignalMatches(
                    candidate,
                    token,
                    signal.SourceLanguage,
                    signal.TargetLanguage,
                    application))
                .ToArray();

            var remainingDecisions = _current.LearnedDecisions
                .Where(candidate => !DecisionMatches(
                    candidate,
                    token,
                    signal.SourceLanguage,
                    signal.TargetLanguage,
                    application))
                .ToArray();

            if (remaining.Length == _current.UndoSignals.Count &&
                remainingDecisions.Length ==
                _current.LearnedDecisions.Count)
            {
                return;
            }

            _sessionSuppressions.Remove(new SessionSuppressionKey(
                token,
                signal.TargetLanguage,
                application));
            changedSnapshot = new LearningDataSnapshot(
                remaining,
                _current.ManualCorrectionSignals,
                remainingDecisions,
                _current.LearnedReplacementDecisions);
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    public void RemoveManualCorrectionSignal(
        LearningManualCorrectionSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var input = NormalizeToken(signal.InputToken);
            var replacement = NormalizeToken(signal.ReplacementToken);
            var application = NormalizeApplication(signal.Application);
            var remaining = _current.ManualCorrectionSignals
                .Where(candidate => !ManualSignalMatches(
                    candidate,
                    input,
                    replacement,
                    signal.SourceLanguage,
                    signal.TargetLanguage,
                    application))
                .ToArray();

            var remainingDecisions = _current.LearnedReplacementDecisions
                .Where(candidate => !ReplacementDecisionMatches(
                    candidate,
                    input,
                    replacement,
                    signal.SourceLanguage,
                    signal.TargetLanguage,
                    application))
                .ToArray();

            if (remaining.Length == _current.ManualCorrectionSignals.Count &&
                remainingDecisions.Length ==
                _current.LearnedReplacementDecisions.Count)
            {
                return;
            }

            changedSnapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                remaining,
                _current.LearnedDecisions,
                remainingDecisions);
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    public void Clear()
    {
        LearningDataSnapshot snapshot;
        lock (_sync)
        {
            _sessionSuppressions.Clear();
            snapshot = LearningDataSnapshot.Empty;
            SetCurrent(snapshot);
            TryWrite(snapshot);
        }

        NotifyChanged(snapshot);
    }

    private LearningDataSnapshot Load()
    {
        if (!File.Exists(LearningPath))
        {
            return LearningDataSnapshot.Empty;
        }

        try
        {
            var json = File.ReadAllText(LearningPath, Encoding.UTF8);
            var document = JsonSerializer.Deserialize<LearningDataDocument>(
                json,
                SerializerOptions)
                ?? throw new InvalidDataException(
                    "Файл персонализации не содержит данных.");

            if (document.SchemaVersion is not 1 and not 2 and not 3 and
                not 4 and not CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Версия персонализации {document.SchemaVersion} " +
                    "не поддерживается.");
            }

            var signals = (document.UndoSignals ?? [])
                .Select(NormalizeLoadedSignal)
                .ToArray();
            var manualSignals = (document.ManualCorrectionSignals ?? [])
                .Select(NormalizeLoadedManualSignal)
                .ToArray();
            var decisions = (document.LearnedDecisions ?? [])
                .Select(NormalizeLoadedDecision)
                .ToArray();
            var replacementDecisions =
                (document.LearnedReplacementDecisions ?? [])
                .Select(NormalizeLoadedReplacementDecision)
                .ToArray();

            _diagnosticLog.Info("LearningSignalsLoaded", new
            {
                UndoSignalCount = signals.Length,
                ManualCorrectionSignalCount = manualSignals.Length,
                LearnedDecisionCount = decisions.Length,
                LearnedReplacementDecisionCount =
                    replacementDecisions.Length
            });
            LastError = null;
            return new LearningDataSnapshot(
                signals,
                manualSignals,
                decisions,
                replacementDecisions);
        }
        catch (Exception exception)
        {
            var backup = LocalDataRecovery.PreserveInvalidFile(LearningPath);
            LastError =
                CreateLoadError(exception, backup);
            _diagnosticLog.Error(
                "LearningSignalsLoadFailed",
                exception,
                new
                {
                    EmptyDataApplied = true,
                    InvalidFileBackup = backup.FileName,
                    BackupErrorType = backup.ErrorType
                });
            return LearningDataSnapshot.Empty;
        }
    }

    private static string CreateLoadError(
        Exception exception,
        InvalidLocalFileBackup backup)
    {
        var message = $"{exception.GetType().Name}: {exception.Message}";
        if (backup.FileName is not null)
        {
            return $"{message} Повреждённый файл сохранён как {backup.FileName}.";
        }

        return backup.ErrorType is null
            ? message
            : $"{message} Не удалось создать резервную копию " +
              $"({backup.ErrorType}).";
    }

    private void TryWrite(LearningDataSnapshot snapshot)
    {
        if (_editBatchDepth > 0)
        {
            _pendingBatchSnapshot = snapshot;
            return;
        }
        try
        {
            var directory = Path.GetDirectoryName(LearningPath)
                ?? throw new InvalidDataException(
                    "Не удалось определить папку персонализации.");
            Directory.CreateDirectory(directory);

            var temporaryPath = Path.Combine(
                directory,
                $"learning-{Guid.NewGuid():N}.tmp");
            var document = new LearningDataDocument
            {
                SchemaVersion = CurrentSchemaVersion,
                UndoSignals = snapshot.UndoSignals.ToList(),
                ManualCorrectionSignals =
                    snapshot.ManualCorrectionSignals.ToList(),
                LearnedDecisions = snapshot.LearnedDecisions.ToList(),
                LearnedReplacementDecisions =
                    snapshot.LearnedReplacementDecisions.ToList()
            };
            var json = JsonSerializer.Serialize(document, SerializerOptions);

            try
            {
                File.WriteAllText(
                    temporaryPath,
                    json,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temporaryPath, LearningPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }

            LastError = null;
        }
        catch (Exception exception)
        {
            LastError =
                $"{exception.GetType().Name}: {exception.Message}";
            _diagnosticLog.Error(
                "LearningSignalsSaveFailed",
                exception,
                new
                {
                    UndoSignalCount = snapshot.UndoSignals.Count,
                    ManualCorrectionSignalCount =
                        snapshot.ManualCorrectionSignals.Count,
                    LearnedReplacementDecisionCount =
                        snapshot.LearnedReplacementDecisions.Count
                });
        }
    }

    private void SetDecisionState(
        LearnedSuppressionDecision decision,
        LearnedDecisionState state)
    {
        ArgumentNullException.ThrowIfNull(decision);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var decisions = _current.LearnedDecisions.ToList();
            var index = FindDecisionIndex(decisions, decision);
            if (index < 0)
            {
                return;
            }

            var current = decisions[index];
            decisions[index] = current with
            {
                State = state,
                NotificationPending = false,
                UpdatedAt = DateTimeOffset.Now
            };
            if (state is LearnedDecisionState.Disabled or
                LearnedDecisionState.Dismissed)
            {
                _sessionSuppressions.Remove(new SessionSuppressionKey(
                    current.Token,
                    current.TargetLanguage,
                    current.Application));
            }

            changedSnapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                _current.ManualCorrectionSignals,
                decisions.ToArray(),
                _current.LearnedReplacementDecisions);
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    private void SetDecisionState(
        LearnedReplacementDecision decision,
        LearnedDecisionState state)
    {
        ArgumentNullException.ThrowIfNull(decision);

        LearningDataSnapshot? changedSnapshot = null;
        lock (_sync)
        {
            var decisions =
                _current.LearnedReplacementDecisions.ToList();
            var index = FindDecisionIndex(decisions, decision);
            if (index < 0)
            {
                return;
            }

            decisions[index] = decisions[index] with
            {
                State = state,
                NotificationPending = false,
                UpdatedAt = DateTimeOffset.Now
            };

            changedSnapshot = new LearningDataSnapshot(
                _current.UndoSignals,
                _current.ManualCorrectionSignals,
                _current.LearnedDecisions,
                decisions.ToArray());
            SetCurrent(changedSnapshot);
            TryWrite(changedSnapshot);
        }

        NotifyChanged(changedSnapshot);
    }

    private static LearningUndoSignal NormalizeLoadedSignal(
        LearningUndoSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.UndoCount <= 0 ||
            signal.SourceLanguage == DetectedLanguage.Unknown ||
            signal.TargetLanguage == DetectedLanguage.Unknown ||
            signal.SourceLanguage == signal.TargetLanguage)
        {
            throw new InvalidDataException(
                "Файл персонализации содержит некорректный сигнал.");
        }

        return signal with
        {
            Token = NormalizeToken(signal.Token),
            Application = NormalizeApplication(signal.Application),
            SessionCount = Math.Max(1, signal.SessionCount)
        };
    }

    private static LearnedSuppressionDecision NormalizeLoadedDecision(
        LearnedSuppressionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.EvidenceCount < RequiredUndoCount ||
            decision.SessionCount < RequiredSessionCount ||
            decision.SourceLanguage == DetectedLanguage.Unknown ||
            decision.TargetLanguage == DetectedLanguage.Unknown ||
            decision.SourceLanguage == decision.TargetLanguage ||
            !Enum.IsDefined(decision.State))
        {
            throw new InvalidDataException(
                "Файл персонализации содержит некорректное решение.");
        }

        var application = NormalizeApplication(decision.Application)
            ?? throw new InvalidDataException(
                "Изученное решение не содержит область приложения.");
        return decision with
        {
            Token = NormalizeToken(decision.Token),
            Application = application
        };
    }

    private static LearningManualCorrectionSignal
        NormalizeLoadedManualSignal(
            LearningManualCorrectionSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.CorrectionCount <= 0 ||
            signal.SourceLanguage == DetectedLanguage.Unknown ||
            signal.TargetLanguage == DetectedLanguage.Unknown ||
            signal.SourceLanguage == signal.TargetLanguage)
        {
            throw new InvalidDataException(
                "The personalization file contains an invalid manual correction signal.");
        }

        return signal with
        {
            InputToken = NormalizeToken(signal.InputToken),
            ReplacementToken = NormalizeToken(signal.ReplacementToken),
            Application = NormalizeApplication(signal.Application),
            SessionCount = Math.Max(1, signal.SessionCount)
        };
    }

    private static LearnedReplacementDecision
        NormalizeLoadedReplacementDecision(
            LearnedReplacementDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.EvidenceCount < RequiredManualCorrectionCount ||
            decision.SessionCount < RequiredManualSessionCount ||
            decision.SourceLanguage == DetectedLanguage.Unknown ||
            decision.TargetLanguage == DetectedLanguage.Unknown ||
            decision.SourceLanguage == decision.TargetLanguage ||
            !Enum.IsDefined(decision.State))
        {
            throw new InvalidDataException(
                "Файл персонализации содержит некорректное решение замены.");
        }

        var application = NormalizeApplication(decision.Application)
            ?? throw new InvalidDataException(
                "Изученная замена не содержит область приложения.");
        return decision with
        {
            InputToken = NormalizeToken(decision.InputToken),
            ReplacementToken = NormalizeToken(decision.ReplacementToken),
            Application = application
        };
    }

    private static bool SignalMatches(
        LearningUndoSignal signal,
        string token,
        DetectedLanguage sourceLanguage,
        DetectedLanguage targetLanguage,
        string? application) =>
        string.Equals(signal.Token, token, StringComparison.Ordinal) &&
        signal.SourceLanguage == sourceLanguage &&
        signal.TargetLanguage == targetLanguage &&
        string.Equals(
            signal.Application,
            application,
            StringComparison.Ordinal);

    private static bool DecisionMatches(
        LearnedSuppressionDecision decision,
        string token,
        DetectedLanguage sourceLanguage,
        DetectedLanguage targetLanguage,
        string? application) =>
        string.Equals(decision.Token, token, StringComparison.Ordinal) &&
        decision.SourceLanguage == sourceLanguage &&
        decision.TargetLanguage == targetLanguage &&
        string.Equals(
            decision.Application,
            application,
            StringComparison.Ordinal);

    private static bool ManualSignalMatches(
        LearningManualCorrectionSignal signal,
        string inputToken,
        string replacementToken,
        DetectedLanguage sourceLanguage,
        DetectedLanguage targetLanguage,
        string? application) =>
        string.Equals(
            signal.InputToken,
            inputToken,
            StringComparison.Ordinal) &&
        string.Equals(
            signal.ReplacementToken,
            replacementToken,
            StringComparison.Ordinal) &&
        signal.SourceLanguage == sourceLanguage &&
        signal.TargetLanguage == targetLanguage &&
        string.Equals(
            signal.Application,
            application,
            StringComparison.Ordinal);

    private static bool ReplacementDecisionMatches(
        LearnedReplacementDecision decision,
        string inputToken,
        string replacementToken,
        DetectedLanguage sourceLanguage,
        DetectedLanguage targetLanguage,
        string? application) =>
        string.Equals(
            decision.InputToken,
            inputToken,
            StringComparison.Ordinal) &&
        string.Equals(
            decision.ReplacementToken,
            replacementToken,
            StringComparison.Ordinal) &&
        decision.SourceLanguage == sourceLanguage &&
        decision.TargetLanguage == targetLanguage &&
        string.Equals(
            decision.Application,
            application,
            StringComparison.Ordinal);

    private static int FindDecisionIndex(
        IReadOnlyList<LearnedSuppressionDecision> decisions,
        LearnedSuppressionDecision decision)
    {
        for (var index = 0; index < decisions.Count; index++)
        {
            if (DecisionMatches(
                    decisions[index],
                    NormalizeToken(decision.Token),
                    decision.SourceLanguage,
                    decision.TargetLanguage,
                    NormalizeApplication(decision.Application)))
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindDecisionIndex(
        IReadOnlyList<LearnedReplacementDecision> decisions,
        LearnedReplacementDecision decision)
    {
        for (var index = 0; index < decisions.Count; index++)
        {
            if (ReplacementDecisionMatches(
                    decisions[index],
                    NormalizeToken(decision.InputToken),
                    NormalizeToken(decision.ReplacementToken),
                    decision.SourceLanguage,
                    decision.TargetLanguage,
                    NormalizeApplication(decision.Application)))
            {
                return index;
            }
        }

        return -1;
    }

    private static SessionSuppressionKey CreateKey(
        string token,
        DetectedLanguage targetLanguage,
        string? application) =>
        new(
            NormalizeToken(token),
            targetLanguage,
            NormalizeApplication(application));

    private void SetCurrent(LearningDataSnapshot snapshot)
    {
        _current = snapshot;
        Volatile.Write(
            ref _enabledDecisionIndex,
            LearningDecisionIndex.Create(snapshot));
    }

    private static string NormalizeToken(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        return token.Trim().Normalize().ToLowerInvariant();
    }

    private static string? NormalizeApplication(string? application)
    {
        if (string.IsNullOrWhiteSpace(application))
        {
            return null;
        }

        var fileName = Path.GetFileNameWithoutExtension(application.Trim());
        return string.IsNullOrWhiteSpace(fileName)
            ? null
            : fileName.ToLowerInvariant();
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(
            namingPolicy: null,
            allowIntegerValues: false));
        return options;
    }

    private sealed class LearningDataDocument
    {
        public int SchemaVersion { get; init; } = CurrentSchemaVersion;

        public List<LearningUndoSignal>? UndoSignals { get; init; } = [];

        public List<LearningManualCorrectionSignal>? ManualCorrectionSignals
        {
            get;
            init;
        } = [];

        public List<LearnedSuppressionDecision>? LearnedDecisions
        {
            get;
            init;
        } = [];

        public List<LearnedReplacementDecision>? LearnedReplacementDecisions
        {
            get;
            init;
        } = [];
    }

    private sealed record SessionSuppressionKey(
        string Token,
        DetectedLanguage TargetLanguage,
        string? Application);
}
