using System.Text.Json;
using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher.Tests;

internal static class DiagnosticLogTests
{
    internal static void CloseFailureLeavesDurableEvidence() => WithDirectory(directory =>
    {
        using var log = new DiagnosticLog(directory);
        using var writer = new FailingCloseWriter();
        var close = typeof(DiagnosticLog).GetMethod("CloseWriterSafelyAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Writer-close failures have no shared reporting path.");
        ((ValueTask)close.Invoke(log, [writer, 3])!).AsTask().GetAwaiter().GetResult();
        log.Info("AfterCloseFailureTest");
        log.Dispose();
        var recovered = Directory.EnumerateFiles(directory, "*.jsonl")
            .SelectMany(File.ReadAllLines).Select(line => JsonDocument.Parse(line)).ToArray();
        try
        {
            var marker = recovered.Single(document => document.RootElement.GetProperty("event").GetString() ==
                "DiagnosticLogWriteRecovered").RootElement.GetProperty("details");
            Require(marker.GetProperty("WriteFailures").GetInt64() == 1 &&
                marker.GetProperty("BufferedRecordsAtRisk").GetInt64() == 3,
                "Closing failure and the buffered-record risk were not persisted.");
            Require(!marker.TryGetProperty("Message", out _), "Recovery exposed the exception message.");
        }
        finally { foreach (var document in recovered) document.Dispose(); }
    });

    private sealed class FailingCloseWriter() : StreamWriter(new MemoryStream())
    {
        public override ValueTask DisposeAsync() =>
            ValueTask.FromException(new IOException("test-only close failure"));
    }

    internal static void InitializationFailureIsVisible() => WithDirectory(directory =>
    {
        var blockedPath = Path.Combine(directory, "not-a-directory");
        File.WriteAllText(blockedPath, "fixture");
        using var log = new DiagnosticLog(blockedPath);
        Require(!log.IsAvailable, "A file cannot be used as a log directory.");
        Require(log.LastWriteError is not null, "Initialization failed without diagnostic evidence.");
    });

    internal static void ResumesAfterTemporaryFileLock() => WithDirectory(directory =>
    {
        using var log = new DiagnosticLog(directory);
        var path = Path.Combine(directory, log.IncludesUserText
            ? $"language-switcher-development-{DateTime.Now:yyyy-MM-dd}.jsonl"
            : $"language-switcher-{DateTime.Now:yyyy-MM-dd}.jsonl");
        using (var heldFile = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            log.Info("BlockedFileTest");
            Require(SpinWait.SpinUntil(() => log.LastWriteError is not null, TimeSpan.FromSeconds(3)),
                "The file lock did not reach the writer.");
        }

        for (var index = 0; index < 8; index++) log.Info("RecoveredFileTest", new { Index = index });
        log.Dispose();
        Require(Events(directory).Count(name => name == "RecoveredFileTest") == 8,
            "A temporary file lock permanently stopped subsequent diagnostic records.");
        Require(log.DroppedEntryCount == 1, "The failed record was not counted exactly once.");
        Require(Events(directory).Contains("DiagnosticLogWriteRecovered"),
            "Recovered logging leaves no durable evidence of the preceding storage failure.");
    });

    internal static void BadDetailsDoNotStopFollowingRecords() => WithDirectory(directory =>
    {
        using var log = new DiagnosticLog(directory);
        log.Info("BadDetailsTest", typeof(DiagnosticLog));
        for (var index = 0; index < 8; index++) log.Info("ValidDetailsTest", new { Index = index });
        log.Dispose();
        Require(Events(directory).Count(name => name == "ValidDetailsTest") == 8,
            "One unserializable record stopped all later records.");
        Require(log.LastWriteError is not null && log.DroppedEntryCount == 1,
            "Serialization failure is missing from the writer health counters.");
    });

    internal static void CriticalRecordsFlushBeforeShutdown() => WithDirectory(directory =>
    {
        using var log = new DiagnosticLog(directory);
        log.Warning("SingleWarningTest");
        Require(SpinWait.SpinUntil(() => Events(directory).Contains("SingleWarningTest"), TimeSpan.FromSeconds(3)),
            "A standalone warning remains buffered until more input or shutdown.");
        log.Error("SingleErrorTest", new InvalidOperationException("test-only error"));
        Require(SpinWait.SpinUntil(() => Events(directory).Contains("SingleErrorTest"), TimeSpan.FromSeconds(3)),
            "A standalone error remains buffered until more input or shutdown.");
    });

    private static string[] Events(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.jsonl")
                .SelectMany(path =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd().Split('\n');
                }).Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line =>
                {
                    using var document = JsonDocument.Parse(line);
                    return document.RootElement.GetProperty("event").GetString()!;
                }).ToArray();
        }
        catch (IOException) { return []; }
        catch (JsonException) { return []; } // The writer may currently be completing a line.
    }

    private static void WithDirectory(Action<string> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { check(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
