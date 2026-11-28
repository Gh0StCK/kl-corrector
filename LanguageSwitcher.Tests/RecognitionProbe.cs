using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal static class RecognitionProbe
{
    public static int Run(
        string token,
        DetectedLanguage preferredLanguage)
    {
        var engine = new DecisionEngine();
        var decision = engine.Evaluate(
            token,
            userPolicy: null,
            preferredLanguage: preferredLanguage);
        var manualCore = engine.ResolveManualConversionCore(token);

        Console.WriteLine($"Input:        {token}");
        Console.WriteLine($"Action:       {decision.Action}");
        Console.WriteLine($"Reason:       {decision.Reason}");
        Console.WriteLine($"Classification: {decision.Classification.Kind}");
        Console.WriteLine($"Original:     {decision.Original}");
        Console.WriteLine($"Replacement:  {decision.Replacement}");
        Console.WriteLine($"Target:       {decision.TargetLanguage}");
        Console.WriteLine(
            $"Scores:       {decision.OriginalScore:F1} -> " +
            $"{decision.ReplacementScore:F1} " +
            $"(difference {decision.ScoreDifference:F1})");
        Console.WriteLine(
            $"Evidence:     heuristic " +
            $"{decision.OriginalHeuristicScore:F1} -> " +
            $"{decision.ReplacementHeuristicScore:F1}; " +
            $"n-gram {decision.OriginalNGramScore:F1} -> " +
            $"{decision.ReplacementNGramScore:F1}; " +
            $"frequency {decision.OriginalFrequencyScore:F1} -> " +
            $"{decision.ReplacementFrequencyScore:F1}");
        Console.WriteLine($"Context:      {preferredLanguage}");
        Console.WriteLine($"Manual core:  {manualCore}");

        return 0;
    }
}
