using System.IO;
using System.Diagnostics;
using System.Text.Json;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.UI;

namespace LanguageSwitcher.Tests;

internal static class RecognitionJournalTests
{
    internal static void RecentHistoryIsBoundedAndSelectable()
    {
        WithDirectory(directory =>
        {
            var now = DateTimeOffset.Now;
            using var journal = new RecognitionJournal(directory, () => now);
            journal.SetEnabled(true);
            for (var index = 0; index < 7; index++)
            {
                using (journal.BeginInput())
                {
                    journal.RecordReplacement("Automatic", "ghbdtn", "привет", 7);
                    journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", new { OperationId = index });
                }
                now = now.AddSeconds(1);
            }
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0, "successful history reached disk");
            var history = journal.GetRecentAutomaticCorrections();
            Require(history.Count == 5 && history[0].InputId == 7 && history[^1].InputId == 3,
                "recent history is not bounded/newest-first");
            journal.RecordRuntimeEvent("AutomaticCorrectionFailed", null);
            Require(journal.GetRecentAutomaticCorrections().Count == 5,
                "another attempt erased history");
            Require(journal.ReportAutomaticIncident(history[3].InputId,
                AutomaticIncidentKind.OriginalRemained), "selected older operation missing");
            Require(!journal.ReportAutomaticIncident(history[3].InputId,
                AutomaticIncidentKind.WordDisappeared), "incident recorded twice");
            journal.FlushAsync().GetAwaiter().GetResult();
            var report = Read(directory).Single(item => Event(item) == "AutomaticCorrectionReported");
            Require(report.GetProperty("inputId").GetInt64() == history[3].InputId &&
                report.GetProperty("details").GetProperty("incidentKind").GetString() == "OriginalRemained",
                "selected operation or incident kind lost");
            Require(!report.GetProperty("details").GetProperty("actualResultVerified").GetBoolean(),
                "user report falsely proves actual field text");
            now = now.AddMinutes(6);
            journal.ExpireTransientEvidence();
            Require(journal.GetRecentAutomaticCorrections().Count == 0, "expired history survived");
            using (journal.BeginInput())
            {
                journal.RecordReplacement("Automatic", "hello", "руддщ", 6);
                journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", null);
            }
            journal.SetEnabled(false);
            Require(journal.GetRecentAutomaticCorrections().Count == 0 &&
                !journal.ReportLastAutomaticIncident(), "disabled history survived");
            journal.SetEnabled(true);
            Require(journal.GetRecentAutomaticCorrections().Count == 0, "history restored on enabling");
        });
    }

    internal static void ManualCorrectionLinksOnlyMatchingSuccessfulDecision()
    {
        WithDirectory(directory =>
        {
            var now = DateTimeOffset.Now;
            using var journal = new RecognitionJournal(directory, () => now);
            journal.SetEnabled(true);
            var decision = new DecisionEngine().Evaluate("apple");
            void Analyze(string context)
            {
                using var scope = journal.BeginInput();
                journal.SetInputContext(context);
                journal.RecordAnalysis("apple", decision, DetectedLanguage.Unknown, "Whitespace");
            }
            void Manual(string context, string word, string outcome, bool cycle = false)
            {
                using var scope = journal.BeginInput();
                journal.SetInputContext(context);
                journal.RecordReplacement("Manual", word, "фззду", word.Length, isManualCycle: cycle);
                journal.RecordRuntimeEvent(outcome, null);
            }
            Analyze("field-a");
            Manual("field-b", "apple", "ManualCorrectionCompleted");
            Analyze("field-a");
            Manual("field-a", "hello", "ManualCorrectionCompleted");
            Manual("field-a", "apple", "ManualCorrectionFailed");
            Manual("field-a", "apple", "ManualCorrectionCompleted");
            Manual("field-a", "apple", "ManualCorrectionCompleted", cycle: true);
            Manual("field-a", "apple", "ManualCorrectionCompleted");
            Analyze("field-a");
            now = now.AddMinutes(3);
            Manual("field-a", "apple", "ManualCorrectionCompleted");
            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            var linked = entries.Where(item => Event(item) == "ManualCorrectionCompleted" &&
                item.GetProperty("details").TryGetProperty("relatedInputId", out _)).ToArray();
            Require(linked.Length == 1, "failed/different-field/different-word/cycle/expired decision linked");
            var details = linked[0].GetProperty("details");
            Require(details.GetProperty("possibleRecognitionMiss").GetBoolean() &&
                !details.GetProperty("errorConfirmed").GetBoolean(), "intent was treated as proven error");
            var previousId = details.GetProperty("relatedInputId").GetInt64();
            Require(entries.Any(item => IsAnalysis(item) &&
                item.GetProperty("inputId").GetInt64() == previousId &&
                item.GetProperty("details").GetProperty("reason").GetString() == decision.Reason),
                "prior recognition reason was lost");
        });
    }

    internal static void LayoutCandidatesKeepExistingPrivacyAndEvidence()
    {
        WithDirectory(directory =>
        {
            using var journal = new RecognitionJournal(directory);
            journal.SetEnabled(true);
            var engine = new DecisionEngine(new RecognitionSettings(
                MinimumReplacementScore: 99, MinimumScoreDifference: 99));
            var decision = engine.Evaluate("j,]zcyb");
            Require(decision.Reason == "Excluded:CodeOrCommand", "test no longer exercises rejected layout keys");
            using (journal.BeginInput())
            {
                journal.SetInputContext("allowed-field");
                journal.RecordAnalysis("j,]zcyb", decision, DetectedLanguage.Unknown,
                    "Whitespace", analysisMicroseconds: 123);
            }
            using (journal.BeginInput())
            {
                journal.RecordAnalysis("foo[bar]", engine.Evaluate("foo[bar]"),
                    DetectedLanguage.Unknown, "Whitespace");
                journal.RecordReplacement("Manual", "foo[bar]", "foo[bar]", 8);
                journal.RecordRuntimeEvent("ManualCorrectionFailed", null);
            }
            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            var analysis = entries.Single(IsAnalysis).GetProperty("details");
            Require(analysis.GetProperty("token").GetString() == "j,]zcyb" &&
                analysis.GetProperty("layoutCandidate").GetString() == "объясни",
                "known layout candidate was redacted");
            var evidence = analysis.GetProperty("policyEvidence");
            Require(evidence.GetProperty("replacementKnownWord").GetBoolean() &&
                evidence.GetProperty("minimumReplacementScore").GetDouble() == 99 &&
                evidence.GetProperty("userThresholdOverride").GetBoolean() &&
                analysis.GetProperty("analysisMicroseconds").GetInt64() == 123,
                "actual policy/membership/timing evidence missing");
            Require(analysis.GetProperty("layoutCandidateEvidence")
                .GetProperty("replacementScore").GetDouble() > 0,
                "excluded final decision hid the computed layout-candidate score");
            Require(!string.Join('\n', entries.Select(item => item.GetRawText()))
                .Contains("foo[bar]", StringComparison.Ordinal), "arbitrary code leaked");
        });
    }

    internal static void RecordingOverheadKeepsSuccessesInMemory()
    {
        WithDirectory(directory =>
        {
            using var journal = new RecognitionJournal(directory);
            var decision = new DecisionEngine().Evaluate("ghbdtn");
            const int iterations = 5000;
            double Measure()
            {
                var timer = Stopwatch.StartNew();
                for (var index = 0; index < iterations; index++)
                {
                    using var scope = journal.BeginInput();
                    journal.RecordAnalysis("ghbdtn", decision, DetectedLanguage.Unknown, "Whitespace");
                    journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", null);
                }
                return timer.Elapsed.TotalMicroseconds / iterations;
            }
            var disabled = Measure();
            journal.SetEnabled(true);
            Measure(); // Warm-up is not a performance claim.
            var enabled = Measure();
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0 && journal.GetRecentAutomaticCorrections().Count == 5,
                "routine recording grew beyond memory limit");
            Console.WriteLine($"  Recording overhead: disabled={disabled:F2} us; enabled={enabled:F2} us/op (not field latency)");
        });
    }

    internal static void ProductionDiagnosticsStayOff()
    {
#if !BETA_DIAGNOSTICS
        WithDirectory(directory =>
        {
            using var log = new DiagnosticLog(directory);
            using var stats = new LanguageSwitcher.Statistics.UsageStatisticsStore(directory);
            Require(!log.RecognitionJournal.SetEnabled(true), "production journal can enable");
            stats.SetCollectionEnabled(true);
            stats.RecordAnalysis(new DecisionEngine().Evaluate("ghbdtn"));
            stats.Clear();
            stats.Flush();
            log.Info("AutomaticCorrectionCompleted");
            log.Error("TestFailure", new InvalidOperationException("private"));
            Require(!stats.CollectionEnabled && !log.IsAvailable &&
                !log.RecognitionJournal.Enabled && !Directory.Exists(directory),
                "production diagnostics read/write/collect");
            Require(typeof(DiagnosticLog).Assembly.GetType(
                "LanguageSwitcher.UI.RecognitionJournalForm") is null,
                "word-journal UI not excluded from binary");
            Require(new DecisionEngine().Evaluate("ghbdtn").DiagnosticEvidence is null,
                "production recognition allocates beta evidence");
        });
#endif
    }

    internal static void StoresRejectedWordsAndLifecycle()
    {
        WithDirectory(directory =>
        {
            using var journal = new RecognitionJournal(directory);
            // Storage/sampling must exercise an uncertain result independently
            // of improvements to the language data used by default recognition.
            var engine = new DecisionEngine(new RecognitionSettings(MinimumReplacementScore: 100));
            journal.RecordAnalysis("leiybks", engine.Evaluate("leiybks"),
                DetectedLanguage.Unknown, "Whitespace", 0);
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0, "opt-in must default to off");
            Require(journal.SetEnabled(true), "enable failed");
            foreach (var token in new[] { "[fyf", "ye", "ds", "b", "leiybks", "фьфzing" })
            {
                using var scope = journal.BeginInput();
                journal.SetApplication("test-editor");
                journal.RecordAnalysis(token, engine.Evaluate(token),
                    DetectedLanguage.Unknown, "Whitespace", 0);
                if (token == "[fyf")
                    journal.RecordRuntimeEvent("AutomaticCorrectionSkipped", new { Reason = "TestSkip" });
            }

            using (journal.BeginInput())
            {
                journal.RecordReplacement("Automatic", "ghbdtn", "привет", 7);
                journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", null);
            }
            using (journal.BeginInput())
            {
                journal.RecordReplacement("Undo", "привет", "ghbdtn", 7);
                journal.RecordRuntimeEvent("AutomaticCorrectionUndoCompleted", null);
                journal.RecordBufferReset("InputFocusChanged", 4, 4);
            }

            journal.SetEnabled(false);
            journal.RecordAnalysis("hiddenword", engine.Evaluate("hiddenword"),
                DetectedLanguage.Unknown, "Whitespace", 0);
            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            var analyses = entries.Where(IsAnalysis).ToArray();
            Require(analyses.Length == 6, "rejected/short/mixed examples were lost");
            Require(analyses.Select(Token).SequenceEqual(
                new[] { "[fyf", "ye", "ds", "b", "leiybks", "фьфzing" }),
                "saved examples differ from observed tokens");
            Require(analyses[^1].GetProperty("details").GetProperty("reason")
                .GetString() == "Excluded:MixedAlphabet", "mixed token reason missing");
            Require(analyses[4].GetProperty("details").GetProperty("replacementCore")
                .GetString() == "душнилы", "rejected alternative missing");
            Require(analyses.All(item => item.GetProperty("inputId").GetInt64() > 0 &&
                item.GetProperty("details").TryGetProperty("dataVersion", out _)),
                "event/version correlation missing");
            var sent = entries.Single(item => Event(item) == "ReplacementPlanned" &&
                item.GetProperty("details").GetProperty("kind").GetString() == "Automatic");
            var undo = entries.Single(item => Event(item) == "AutomaticCorrectionUndoCompleted");
            Require(!sent.GetProperty("details").GetProperty("actualResultVerified").GetBoolean(),
                "dispatched command was declared visually verified");
            Require(undo.GetProperty("details").GetProperty("relatedInputId").GetInt64() ==
                sent.GetProperty("inputId").GetInt64(), "undo did not link to automatic operation");
        });
    }

    internal static void SavesOnlyReviewableSingleWords()
    {
        WithDirectory(directory =>
        {
            using var journal = new RecognitionJournal(directory);
            journal.SetEnabled(true);
            var engine = new DecisionEngine();
            foreach (var token in new[] { "hello", "apple", "привет", "на", "ghbdtn" })
            {
                using var scope = journal.BeginInput();
                journal.RecordAnalysis(token, engine.Evaluate(token), DetectedLanguage.Unknown, "Whitespace");
                if (token == "ghbdtn")
                {
                    journal.RecordReplacement("Automatic", token, "привет", 7);
                    journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", null);
                }
            }
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0, "ordinary successful words reached disk");
            using (journal.BeginInput())
            {
                journal.RecordReplacement("Undo", "привет", "ghbdtn", 7);
                journal.RecordRuntimeEvent("AutomaticCorrectionUndoCompleted", null);
            }
            using (journal.BeginInput())
            {
                journal.RecordReplacement("Manual", "ye ds b leiybks", "ну вы и душнилы", 16);
                journal.RecordRuntimeEvent("ManualCorrectionCompleted", null);
            }
            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            Require(entries.Any(IsAnalysis), "undo lost the original automatic decision");
            foreach (var item in entries)
                foreach (var field in new[] { "token", "original", "replacement", "shortPrefix" })
                {
                    if (item.GetProperty("details").TryGetProperty(field, out var value) &&
                        value.ValueKind == JsonValueKind.String)
                        Require(!value.GetString()!.Any(char.IsWhiteSpace), "journal stored a phrase");
                }
            var manual = entries.Where(item => Event(item) == "ReplacementPlanned" &&
                item.GetProperty("details").GetProperty("kind").GetString() == "Manual").ToArray();
            Require(manual.Length == 4, "phrase operation was not split into individual word examples");
        });
    }

    internal static void ReportsLastAutomaticVisualMismatch()
    {
        WithDirectory(directory =>
        {
            var now = new DateTimeOffset(
                2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
            using var journal = new RecognitionJournal(directory, () => now);
            Require(journal.SetEnabled(true), "enable failed");

            using (journal.BeginInput())
            {
                var engine = new DecisionEngine();
                journal.RecordAnalysis(
                    "ghbdtn",
                    engine.Evaluate("ghbdtn"),
                    DetectedLanguage.Unknown,
                    "Whitespace");
                journal.RecordReplacement(
                    "Automatic", "ghbdtn", "привет", 7);
                journal.RecordRuntimeEvent(
                    "AutomaticCorrectionCompleted",
                    new
                    {
                        OperationId = 17L,
                        BoundaryDecisionGateId = 9L,
                        TransactionPath = "ContinuedBoundaryGate",
                        DeferredEventCount = 2,
                        ElapsedMicroseconds = 14300L,
                        InputPacketAccepted = true
                    });
            }

            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0,
                "ordinary successful correction reached disk");
            Require(journal.CanReportLastAutomaticIncident,
                "recent automatic correction cannot be reported");
            journal.RecordRuntimeEvent(
                "AutomaticCorrectionUndoInvalidated", null);
            Require(journal.CanReportLastAutomaticIncident,
                "ordinary typing invalidated the reportable correction");
            Require(journal.ReportLastAutomaticIncident(),
                "visual mismatch report was rejected");
            Require(!journal.ReportLastAutomaticIncident(),
                "same automatic correction was reported twice");

            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            var completion = entries.Single(
                item => Event(item) == "AutomaticCorrectionCompleted");
            var details = completion.GetProperty("details");
            Require(details.GetProperty("operationId").GetInt64() == 17 &&
                    details.GetProperty("boundaryDecisionGateId").GetInt64() == 9,
                "operation correlation was lost");
            Require(details.GetProperty("transactionPath").GetString() ==
                    "ContinuedBoundaryGate" &&
                    details.GetProperty("deferredEventCount").GetInt32() == 2 &&
                    details.GetProperty("elapsedMicroseconds").GetInt64() == 14300 &&
                    details.GetProperty("inputPacketAccepted").GetBoolean(),
                "transaction diagnostics were lost");
            Require(entries.Count(item =>
                    Event(item) == "AutomaticCorrectionReported") == 1,
                "visual mismatch event missing");

            using (journal.BeginInput())
            {
                journal.RecordReplacement(
                    "Automatic", "apple", "фззду", 6);
                journal.RecordRuntimeEvent(
                    "AutomaticCorrectionCompleted", null);
            }
            Require(journal.CanReportLastAutomaticIncident,
                "new successful correction was not reportable");
            journal.RecordRuntimeEvent(
                "AutomaticCorrectionStarted", null);
            Require(journal.CanReportLastAutomaticIncident,
                "new automatic attempt lost an older correction");

            using (journal.BeginInput())
            {
                journal.RecordReplacement(
                    "Automatic", "table", "ефиду", 6);
                journal.RecordRuntimeEvent(
                    "AutomaticCorrectionCompleted", null);
            }
            now = now.AddMinutes(6);
            Require(!journal.CanReportLastAutomaticIncident &&
                    !journal.ReportLastAutomaticIncident(),
                "expired automatic correction remained reportable");
        });
    }

    internal static void AnalyzerSeparatesSessionsAndKeepsFailureDetails()
    {
        WithDirectory(directory =>
        {
            Directory.CreateDirectory(directory);
            var timestamp = DateTimeOffset.Now;
            var entries = new object[]
            {
                new { schemaVersion = 1, timestamp, sessionId = "first", inputId = 1,
                    application = "test", @event = "ReplacementPlanned",
                    details = new { kind = "Automatic", original = "alpha", replacement = "result",
                        charactersToReplace = 6 } },
                new { schemaVersion = 1, timestamp, sessionId = "first", inputId = 1,
                    @event = "AutomaticCorrectionFailed",
                    details = new { transactionPath = "ReplayPath", failureStage = "DeferredReplay",
                        inputPacketAccepted = true, deferredEventCount = 3, elapsedMicroseconds = 12000 } },
                new { schemaVersion = 1, timestamp, sessionId = "second", inputId = 1,
                    application = "test", @event = "ReplacementPlanned",
                    details = new { kind = "Automatic", original = "beta", replacement = "result",
                        charactersToReplace = 5 } },
                new { schemaVersion = 1, timestamp, sessionId = "second", inputId = 1,
                    @event = "AutomaticCorrectionFailed",
                    details = new { transactionPath = "SendPath", failureStage = "Injection",
                        inputPacketAccepted = false, deferredEventCount = 0, elapsedMicroseconds = 7000 } },
                new { schemaVersion = 1, timestamp, sessionId = "legacy", inputId = 1,
                    application = "test", @event = "ReplacementPlanned",
                    details = new { kind = "Manual", original = "gamma", replacement = "result",
                        charactersToReplace = 6 } },
                new { schemaVersion = 1, timestamp, sessionId = "legacy", inputId = 1,
                    @event = "ManualCorrectionCompleted", details = new { } }
            };
            File.WriteAllLines(Path.Combine(directory, "recognition-test.jsonl"),
                entries.Select(item =>
                {
                    var fixture = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                        JsonSerializer.Serialize(item))!;
                    foreach (var field in new[]
                        { "droppedEntries", "sampledOutCandidates", "writeErrors", "prunedFiles" })
                    {
                        fixture[field] = 0;
                    }
                    return JsonSerializer.Serialize(fixture);
                }));
            var sourceRoot = new DirectoryInfo(AppContext.BaseDirectory);
            while (sourceRoot is not null && !File.Exists(Path.Combine(sourceRoot.FullName, "LanguageSwitcher.slnx")))
                sourceRoot = sourceRoot.Parent;
            Require(sourceRoot is not null, "project root for journal analyzer was not found");
            var script = Path.Combine(sourceRoot!.FullName, "tools", "Read-RecognitionJournal.ps1");
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"& '{script.Replace("'", "''")}' " +
                $"-Directory '{directory.Replace("'", "''")}' | Out-String -Width 4096");
            using var process = Process.Start(start)!;
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            Require(process.WaitForExit(30000), "journal analyzer timed out");
            var output = outputTask.GetAwaiter().GetResult();
            var error = errorTask.GetAwaiter().GetResult();
            Require(process.ExitCode == 0 && string.IsNullOrWhiteSpace(error),
                "journal analyzer failed: " + error);
            var rows = output.Split('\n');
            var first = rows.Single(row => row.Contains("alpha", StringComparison.Ordinal));
            var second = rows.Single(row => row.Contains("beta", StringComparison.Ordinal));
            Require(first.Contains("ReplayPath", StringComparison.Ordinal) &&
                    first.Contains("DeferredReplay", StringComparison.Ordinal) &&
                    first.Contains("True", StringComparison.Ordinal),
                "replay failure details were lost or mixed with another session");
            Require(second.Contains("SendPath", StringComparison.Ordinal) &&
                    second.Contains("Injection", StringComparison.Ordinal) &&
                    second.Contains("False", StringComparison.Ordinal),
                "injection failure details were lost or mixed with another session");
            Require(rows.Any(row => row.Contains("gamma", StringComparison.Ordinal) &&
                    row.Contains("ManualCorrectionCompleted", StringComparison.Ordinal)),
                "legacy outcome without transaction fields was lost");
        });
    }

    internal static void RedactsStructuredContentAndPersistsConsent()
    {
        WithDirectory(directory =>
        {
            var engine = new DecisionEngine();
            using (var journal = new RecognitionJournal(directory))
            {
                journal.SetEnabled(true);
                foreach (var value in new[] { "https://secret.example", "name@example.com", "123456", new string('a', 100) })
                {
                    using var input = journal.BeginInput();
                    journal.RecordAnalysis(value, engine.Evaluate(value),
                        DetectedLanguage.Unknown, "Whitespace", 0);
                    journal.RecordReplacement("Manual", value, value, value.Length);
                    journal.RecordRuntimeEvent("ManualCorrectionCompleted", null);
                }
                journal.RecordRuntimeEvent("ManualCorrectionFailed", new
                {
                    Message = "private exception content",
                    Word = "private",
                    ForegroundWindow = "private-window",
                    ExceptionType = "ExampleError",
                    Details = new
                    {
                        CandidateLength = 6,
                        TransactionPath = "Fresh",
                        FailureStage = "DeferredReplay",
                        InputPacketAccepted = true,
                        DeferredEventCount = 3
                    }
                });
            }
            using (var reopened = new RecognitionJournal(directory))
            {
                Require(reopened.Enabled, "consent did not survive restart");
                var entries = Read(directory);
                Require(entries.Where(IsAnalysis).All(item =>
                    !item.GetProperty("details").TryGetProperty("token", out _)),
                    "structured or long content leaked");
                var replacements = entries.Where(item => item.GetProperty("event").GetString() ==
                    "ReplacementPlanned").ToArray();
                Require(replacements.Length == 4, "redaction was not exercised");
                Require(replacements.All(item =>
                    !item.GetProperty("details").TryGetProperty("original", out _) &&
                    !item.GetProperty("details").TryGetProperty("replacement", out _)),
                    "structured replacement text leaked");
                Require(!string.Join('\n', entries.Select(item => item.GetRawText()))
                    .Contains("private", StringComparison.Ordinal), "unapproved metadata leaked");
                var failure = entries.Single(item => Event(item) == "ManualCorrectionFailed")
                    .GetProperty("details");
                Require(failure.GetProperty("failureStage").GetString() == "DeferredReplay" &&
                        failure.GetProperty("inputPacketAccepted").GetBoolean() &&
                        failure.GetProperty("deferredEventCount").GetInt32() == 3,
                    "failure diagnostics were redacted with user content");
                reopened.SetEnabled(false);
            }
            using var disabled = new RecognitionJournal(directory);
            Require(!disabled.Enabled, "disabled consent did not survive restart");
        });
    }

    internal static void SamplesUnconfirmedCandidatesAndKeepsOutcomes()
    {
        WithDirectory(directory =>
        {
            var now = new DateTimeOffset(
                2026, 9, 12, 10, 0, 0, TimeSpan.Zero);
            using var journal = new RecognitionJournal(directory, () => now);
            Require(journal.SetEnabled(true), "enable failed");
            var engine = new DecisionEngine(new RecognitionSettings(MinimumReplacementScore: 100));
            var ambiguous = engine.Evaluate("leiybks");

            for (var index = 0; index < 20; index++)
            {
                using var input = journal.BeginInput();
                journal.SetApplication("game.exe");
                journal.RecordAnalysis(
                    "leiybks",
                    ambiguous,
                    DetectedLanguage.Unknown,
                    "Whitespace");
            }

            now = now.AddHours(1);
            using (journal.BeginInput())
            {
                journal.SetApplication("game.exe");
                journal.RecordAnalysis(
                    "leiybks",
                    ambiguous,
                    DetectedLanguage.Unknown,
                    "Whitespace");
            }

            for (var index = 0; index < 2; index++)
            {
                using var input = journal.BeginInput();
                journal.SetApplication("game.exe");
                journal.RecordAnalysis(
                    "фьфzing",
                    engine.Evaluate("фьфzing"),
                    DetectedLanguage.Unknown,
                    "Whitespace");
            }

            using (journal.BeginInput())
            {
                journal.SetApplication("game.exe");
                journal.RecordReplacement(
                    "Manual", "leiybks", "душнилы", 8);
                journal.RecordRuntimeEvent(
                    "ManualCorrectionCompleted", null);
                journal.RecordBufferReset("PointerPressed", 4, 4);
                journal.RecordBufferReset(
                    "InputChangedBeforeManualCorrection", 4, 4);
            }

            journal.FlushAsync().GetAwaiter().GetResult();
            var entries = Read(directory);
            var analyses = entries.Where(IsAnalysis).ToArray();
            Require(analyses.Count(item => Token(item) == "leiybks") == 2,
                "repeated unconfirmed candidate was not sampled by time window");
            Require(analyses.Count(item => Token(item) == "фьфzing") == 2,
                "mixed-alphabet failure evidence was sampled out");
            Require(journal.SampledOutCandidates == 19,
                "sampled-out candidate count is inaccurate");
            Require(entries.Count(item => Event(item) == "ReplacementPlanned") == 1 &&
                    entries.Count(item => Event(item) ==
                        "ManualCorrectionCompleted") == 1,
                "confirmed manual outcome was sampled out");
            Require(entries.Count(item => Event(item) == "BufferReset") == 1,
                "routine buffer reset was stored or diagnostic reset was lost");
        });
    }

    internal static void BoundsStorageAndClearsOnlyOwnFiles()
    {
        WithDirectory(directory =>
        {
            var now = DateTimeOffset.Now;
            var limits = new RecognitionJournalLimits(45, 8192, 4096, 128);
            using var journal = new RecognitionJournal(directory, () => now, limits);
            journal.SetEnabled(true);
            var sentinel = Path.Combine(directory, "keep.txt");
            File.WriteAllText(sentinel, "unrelated");
            for (var index = 0; index < 40; index++)
            {
                journal.RecordRuntimeEvent(
                    "ManualCorrectionFailed",
                    new { Reason = "StorageLimitExercise" });
            }
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(journal.GetStoredBytes() <= limits.MaximumBytes, "disk limit exceeded");
            Require(journal.PrunedFiles > 0, "size cleanup did not run");
            Require(Read(directory).Length > 0, "retention erased all recent data");
            now = now.AddDays(46);
            journal.RecordRuntimeEvent(
                "ManualCorrectionFailed",
                new { Reason = "RetentionExercise" });
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).All(item => item.GetProperty("timestamp")
                .GetDateTimeOffset().Date == now.Date), "expired entries survived");
            for (var index = 0; index < 20; index++)
            {
                journal.RecordRuntimeEvent(
                    "ManualCorrectionFailed",
                    new { Reason = "ClearQueueExercise" });
            }
            Require(journal.Clear(), "clear failed");
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(Read(directory).Length == 0, "queued words reappeared after clear");
            Require(File.Exists(sentinel) && journal.Enabled, "clear erased other data or consent");
        });
    }

    internal static void ReportsStorageFailuresWithoutThrowing()
    {
        WithDirectory(directory =>
        {
            var journalPath = Path.Combine(directory, "journal");
            using var journal = new RecognitionJournal(journalPath);
            Require(journal.SetEnabled(true), "enable failed");
            Directory.Delete(journalPath, recursive: true);
            File.WriteAllText(journalPath, "blocks directory creation");
            journal.RecordAnalysis("leiybks", new DecisionEngine(
                    new RecognitionSettings(MinimumReplacementScore: 100)).Evaluate("leiybks"),
                DetectedLanguage.Unknown, "Whitespace", 0);
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(journal.WriteErrors > 0 && journal.LastError is not null,
                "write failure was not visible");
        });
    }

    internal static void PreservesConsentOutsideClearedLogs()
    {
        WithDirectory(directory =>
        {
            var logs = Path.Combine(directory, "logs", "recognition");
            var options = Path.Combine(directory, "recognition-options.json");
            using (var journal = new RecognitionJournal(logs, optionsPath: options))
                Require(journal.SetEnabled(true), "enable failed");
            Directory.Delete(Path.Combine(directory, "logs"), recursive: true);
            using var reopened = new RecognitionJournal(logs, optionsPath: options);
            Require(reopened.Enabled, "clearing logs silently disabled diagnosis");
            reopened.RecordAnalysis("leiybks", new DecisionEngine(
                    new RecognitionSettings(MinimumReplacementScore: 100)).Evaluate("leiybks"),
                DetectedLanguage.Unknown, "Whitespace");
            reopened.FlushAsync().GetAwaiter().GetResult();
            Require(Read(logs).Length == 1, "journal did not recreate cleared storage");
        });
    }

    internal static void ExposesQueueOverflow()
    {
        WithDirectory(directory =>
        {
            using var journal = new RecognitionJournal(directory,
                limits: new RecognitionJournalLimits(45, 131072, 65536, 1));
            journal.SetEnabled(true);
            for (var index = 0; index < 10000; index++)
                journal.RecordRuntimeEvent(
                    "ManualCorrectionFailed",
                    new { Reason = "QueueOverflowExercise" });
            journal.FlushAsync().GetAwaiter().GetResult();
            Require(journal.DroppedEntries > 0, "overflow was not counted");
            Require(journal.GetStoredBytes() <= 131072 && journal.WriteErrors == 0,
                "overload broke bounded storage");
        });
    }

    internal static void WindowMakesConsentVisible()
    {
#if BETA_DIAGNOSTICS
        WithDirectory(directory =>
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var journal = new RecognitionJournal(directory);
                    using var form = new RecognitionJournalForm(journal);
                    Require(form.FormBorderStyle == FormBorderStyle.FixedDialog &&
                        !form.MaximizeBox && !form.MinimizeBox && form.AutoScaleMode == AutoScaleMode.Dpi,
                        "journal uses a fixed dialog while keeping Windows DPI scaling");
                    foreach (var title in new[] { "Журнал распознавания", "Что сохраняется",
                                 "Конфиденциальность", "Хранение" })
                    {
                        Require(Descendants(form).OfType<Label>().Any(label => label.Text == title),
                            $"Journal UI is missing the section '{title}'");
                    }
                    var check = Descendants(form).OfType<CheckBox>().Single();
                    Require(!check.Checked, "UI silently enabled word collection");
                    check.Checked = true;
                    Require(journal.Enabled, "UI did not enable journal");
                    for (var index = 0; index < 3; index++)
                    {
                        using var scope = journal.BeginInput();
                        journal.RecordReplacement("Automatic", "ghbdtn", "привет", 7);
                        journal.RecordRuntimeEvent("AutomaticCorrectionCompleted", null);
                    }
                    var refresh = typeof(RecognitionJournalForm).GetMethod(
                        "RefreshStatus", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!;
                    refresh.Invoke(form, null);
                    var operations = Descendants(form).OfType<DataGridView>().Single();
                    Require(Descendants(form).OfType<Label>().Any(label =>
                        label.Text == "Последние автозамены (временный список)"),
                        "recent corrections are clearly distinguished from stored journal files");
                    Require(operations.Rows.Count == 3, "UI lost the recent operations");
                    operations.CurrentCell = operations.Rows[1].Cells[0];
                    var selectedId = ((ReportableAutomaticCorrection)operations.CurrentRow!.Tag!).InputId;
                    refresh.Invoke(form, null);
                    Require(((ReportableAutomaticCorrection)operations.CurrentRow!.Tag!).InputId == selectedId,
                        "refresh jumped to another operation");
                    check.Checked = false;
                    Require(!journal.Enabled, "UI did not disable journal");
                    Require(operations.Rows.Count == 0, "disabled UI retained operation words");
                    Require(Descendants(form).OfType<Label>().Any(label =>
                        label.Text.Contains("личные слова", StringComparison.Ordinal)),
                        "privacy explanation missing");
                    var report = Descendants(form).OfType<Button>().Single(button =>
                        button.Text == "Отметить сбой");
                    Require(!report.Enabled,
                        "failure report was enabled without a recent correction");
                    form.Show();
                    Application.DoEvents();
                    Require(Descendants(form).OfType<Label>().Count(label =>
                            label.Visible && label.Font.Name == "Segoe MDL2 Assets") >= 4,
                        "the journal heading and three explanatory cards have icons");
                    if (!SystemInformation.HighContrast)
                    {
                        var notes = new[] { "Что сохраняется", "Конфиденциальность", "Хранение" };
                        var colors = Descendants(form).OfType<SettingsCard>()
                            .Where(card => Descendants(card).OfType<Label>().Any(label => notes.Contains(label.Text)))
                            .Select(card => card.BackColor).Distinct().Count();
                        Require(colors == 3, "the three information cards have separate colors");
                    }
                    var reportArea = report.RectangleToScreen(report.ClientRectangle);
                    Require(form.RectangleToScreen(form.ClientRectangle).Contains(reportArea),
                        "the failure action was clipped at the default window size");
                    var incidentKind = Descendants(form).OfType<ComboBox>().Single();
                    var viewport = form.Controls.OfType<Panel>().Single(panel => panel.AutoScroll);
                    Require(viewport.RectangleToScreen(viewport.ClientRectangle)
                            .Contains(incidentKind.RectangleToScreen(incidentKind.ClientRectangle)),
                        "the kind of failure was clipped at the default window size");
                    form.Size = form.MinimumSize;
                    Application.DoEvents();
                    Require(!form.HorizontalScroll.Visible && Descendants(form).OfType<Panel>()
                            .All(panel => !panel.HorizontalScroll.Visible),
                        "the journal requires horizontal scrolling at the minimum window size");
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null)
            {
                throw new InvalidOperationException("Journal UI test failed", failure);
            }
        });
#endif
    }

    internal static JsonElement[] Read(string directory) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "recognition-*.jsonl")
                .SelectMany(ReadSharedLines).Select(line =>
                {
                    using var document = JsonDocument.Parse(line);
                    return document.RootElement.Clone();
                }).OrderBy(item => item.GetProperty("timestamp").GetDateTimeOffset()).ToArray()
            : [];

    private static IEnumerable<string> ReadSharedLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child =>
            new[] { child }.Concat(Descendants(child)));
    private static bool IsAnalysis(JsonElement item) => Event(item) == "Analysis";
    private static string? Event(JsonElement item) => item.GetProperty("event").GetString();
    private static string? Token(JsonElement item) => item.GetProperty("details").GetProperty("token").GetString();
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void WithDirectory(Action<string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests",
            "journal-" + Guid.NewGuid().ToString("N"));
        try { test(directory); }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
