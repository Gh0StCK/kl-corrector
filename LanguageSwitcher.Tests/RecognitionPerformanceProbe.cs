using System.Diagnostics;
using System.Reflection;
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal sealed record RecognitionPerformanceResult(
    int EvaluationCount,
    double MeanMicroseconds,
    double AllocatedBytesPerEvaluation,
    TimeSpan Elapsed);

internal sealed record RecognitionInitializationResult(
    double Milliseconds,
    long AllocatedBytes);

internal static class RecognitionPerformanceProbe
{
    public static RecognitionPerformanceResult MeasureFrequencyLookups(
        FrequencyLexicon lexicon, IReadOnlyList<string> words, int passes)
    {
        ArgumentNullException.ThrowIfNull(lexicon);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentOutOfRangeException.ThrowIfLessThan(words.Count, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(passes, 1);
        var score = typeof(FrequencyLexicon).GetMethod("ScoreNormalized",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Func<string, double>>(lexicon);
        for (var index = 0; index < 20000; index++) _ = score(words[index % words.Count]);
        var stopwatch = new Stopwatch();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var checksum = 0D;
        stopwatch.Start();
        for (var pass = 0; pass < passes; pass++)
            for (var index = 0; index < words.Count; index++)
                checksum += score(words[index]);
        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        GC.KeepAlive(checksum);
        var count = checked(words.Count * passes);
        return new RecognitionPerformanceResult(count, stopwatch.Elapsed.TotalMicroseconds / count,
            (double)allocated / count, stopwatch.Elapsed);
    }

    public static RecognitionInitializationResult MeasureInitialization()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        var engine = new DecisionEngine();
        stopwatch.Stop();
        var allocated =
            GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        GC.KeepAlive(engine);

        return new RecognitionInitializationResult(
            stopwatch.Elapsed.TotalMilliseconds,
            allocated);
    }

    public static RecognitionPerformanceResult Measure(
        DecisionEngine engine,
        IReadOnlyList<RecognitionCorpusEntry> corpus,
        int passes)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentOutOfRangeException.ThrowIfLessThan(passes, 1);

        foreach (var entry in corpus)
        {
            _ = engine.Evaluate(entry.Input);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        var checksum = 0D;

        for (var pass = 0; pass < passes; pass++)
        {
            foreach (var entry in corpus)
            {
                var decision = engine.Evaluate(entry.Input);
                checksum +=
                    (int)decision.Action +
                    decision.OriginalScore +
                    decision.ReplacementScore;
            }
        }

        stopwatch.Stop();
        var allocated =
            GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var evaluationCount = checked(corpus.Count * passes);

        GC.KeepAlive(checksum);

        return new RecognitionPerformanceResult(
            evaluationCount,
            stopwatch.Elapsed.TotalMicroseconds / evaluationCount,
            (double)allocated / evaluationCount,
            stopwatch.Elapsed);
    }
}
