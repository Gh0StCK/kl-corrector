using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal enum ExpectedRecognitionAction
{
    Keep,
    Convert
}

internal sealed record RecognitionCorpusEntry
{
    public required string Input { get; init; }

    public required ExpectedRecognitionAction ExpectedAction { get; init; }

    public string? ExpectedReplacement { get; init; }

    public required string Category { get; init; }

    public required string Direction { get; init; }
}

internal sealed record RecognitionCorpusSplit(
    IReadOnlyList<RecognitionCorpusEntry> All,
    IReadOnlyList<RecognitionCorpusEntry> Tuning,
    IReadOnlyList<RecognitionCorpusEntry> Validation);

internal sealed record RecognitionBenchmarkMismatch(
    string Input,
    ExpectedRecognitionAction ExpectedAction,
    string? ExpectedReplacement,
    RecognitionAction ActualAction,
    string ActualReplacement,
    string Reason);

internal sealed record RecognitionBenchmarkResult(
    int Total,
    int ExpectedConversions,
    int ExpectedKeeps,
    int PredictedConversions,
    int AmbiguousPredictions,
    int CorrectConversions,
    int TrueNegatives,
    int FalsePositives,
    int FalseNegatives,
    int IncorrectReplacements,
    IReadOnlyList<RecognitionBenchmarkMismatch> Mismatches,
    IReadOnlyDictionary<string, RecognitionDirectionMetrics> Directions,
    IReadOnlyDictionary<string, RecognitionGroupMetrics> Categories,
    IReadOnlyDictionary<string, RecognitionGroupMetrics> LengthBands)
{
    public double Precision =>
        PredictedConversions == 0
            ? 1
            : (double)CorrectConversions / PredictedConversions;

    public double Recall =>
        ExpectedConversions == 0
            ? 1
            : (double)CorrectConversions / ExpectedConversions;

    public double FalsePositiveRate =>
        ExpectedKeeps == 0
            ? 0
            : (double)FalsePositives / ExpectedKeeps;

    public double AmbiguousRate =>
        Total == 0
            ? 0
            : (double)AmbiguousPredictions / Total;

    public double Accuracy =>
        Total == 0
            ? 1
            : (double)(CorrectConversions + TrueNegatives) / Total;
}

internal sealed record RecognitionGroupMetrics(
    int Total,
    int ExpectedConversions,
    int ExpectedKeeps,
    int PredictedConversions,
    int AmbiguousPredictions,
    int CorrectConversions,
    int TrueNegatives,
    int FalsePositives,
    int FalseNegatives,
    int IncorrectReplacements)
{
    public double Precision =>
        PredictedConversions == 0
            ? 1
            : (double)CorrectConversions / PredictedConversions;

    public double Recall =>
        ExpectedConversions == 0
            ? 1
            : (double)CorrectConversions / ExpectedConversions;

    public double FalsePositiveRate =>
        ExpectedKeeps == 0
            ? 0
            : (double)FalsePositives / ExpectedKeeps;

    public double AmbiguousRate =>
        Total == 0
            ? 0
            : (double)AmbiguousPredictions / Total;

    public double Accuracy =>
        Total == 0
            ? 1
            : (double)(CorrectConversions + TrueNegatives) / Total;
}

internal sealed record RecognitionDirectionMetrics(
    int Total,
    int Correct,
    int Missed,
    int IncorrectReplacement)
{
    public double Recall =>
        Total == 0
            ? 1
            : (double)Correct / Total;
}

internal static class RecognitionCorpus
{
    private const string ResourceName =
        "LanguageSwitcher.Tests.TestData.recognition-corpus.jsonl";

    private static readonly JsonSerializerOptions JsonOptions =
        CreateJsonOptions();

    public static IReadOnlyList<RecognitionCorpusEntry> LoadEmbedded(
        string resourceName = ResourceName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Recognition corpus resource was not found: {resourceName}.");
        using var reader = new StreamReader(stream);

        var entries = new List<RecognitionCorpusEntry>();
        var uniqueInputs = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            RecognitionCorpusEntry entry;
            try
            {
                entry = JsonSerializer.Deserialize<RecognitionCorpusEntry>(
                    trimmed,
                    JsonOptions)
                    ?? throw new InvalidDataException(
                        "The corpus entry is empty.");
            }
            catch (Exception exception)
                when (exception is JsonException or InvalidDataException)
            {
                throw new InvalidDataException(
                    $"Invalid recognition corpus entry at line {lineNumber}.",
                    exception);
            }

            ValidateEntry(entry, lineNumber);
            if (!uniqueInputs.Add(entry.Input))
            {
                throw new InvalidDataException(
                    $"Duplicate recognition corpus input at line " +
                    $"{lineNumber}: {entry.Input}");
            }

            entries.Add(entry);
        }

        if (entries.Count == 0)
        {
            throw new InvalidDataException(
                "The recognition corpus is empty.");
        }

        return entries;
    }

    public static RecognitionCorpusSplit LoadEmbeddedSplit()
    {
        var entries = LoadEmbedded();
        var families = entries
            .GroupBy(
                GetFamilyKey,
                StringComparer.Ordinal)
            .ToArray();
        var validationFamilies = families
            .GroupBy(CreatePartitionStratum)
            .SelectMany(stratum => stratum
                .OrderBy(family =>
                    CreateStablePartitionKey(family.Key))
                .Take(GetValidationFamilyCount(stratum.Count())))
            .Select(family => family.Key)
            .ToHashSet(StringComparer.Ordinal);

        var tuning = entries
            .Where(entry =>
                !validationFamilies.Contains(GetFamilyKey(entry)))
            .ToArray();
        var validation = entries
            .Where(entry =>
                validationFamilies.Contains(GetFamilyKey(entry)))
            .ToArray();

        return new RecognitionCorpusSplit(entries, tuning, validation);
    }

    private static void ValidateEntry(
        RecognitionCorpusEntry entry,
        int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(entry.Input) ||
            string.IsNullOrWhiteSpace(entry.Category) ||
            string.IsNullOrWhiteSpace(entry.Direction))
        {
            throw new InvalidDataException(
                $"Required recognition corpus value is empty at line " +
                $"{lineNumber}.");
        }

        if (entry.ExpectedAction == ExpectedRecognitionAction.Convert)
        {
            if (string.IsNullOrWhiteSpace(entry.ExpectedReplacement))
            {
                throw new InvalidDataException(
                    $"Expected replacement is empty at line {lineNumber}.");
            }

            var mapped = new LayoutMapper().ConvertLayout(entry.Input);
            if (!string.Equals(
                    mapped,
                    entry.ExpectedReplacement,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Expected replacement does not match the keyboard " +
                    $"layout at line {lineNumber}: {entry.Input} -> " +
                    $"{entry.ExpectedReplacement}, mapped value is {mapped}.");
            }
        }
        else if (entry.ExpectedReplacement is not null)
        {
            throw new InvalidDataException(
                $"Keep entry must not contain a replacement at line " +
                $"{lineNumber}.");
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string GetFamilyKey(RecognitionCorpusEntry entry) =>
        (entry.ExpectedReplacement ?? entry.Input).ToLowerInvariant();

    private static string CreatePartitionStratum(
        IGrouping<string, RecognitionCorpusEntry> family)
    {
        var language = family.Key switch
        {
            var value when value.All(character =>
                character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z') => "EN",
            var value when value.All(character =>
                character is 'Ё' or 'ё'
                or >= 'А' and <= 'Я'
                or >= 'а' and <= 'я') => "RU",
            _ => "Other"
        };
        var isPaired =
            family.Any(entry =>
                entry.ExpectedAction ==
                ExpectedRecognitionAction.Convert) &&
            family.Any(entry =>
                entry.ExpectedAction ==
                ExpectedRecognitionAction.Keep);

        return
            $"{language}:{GetPartitionLengthBand(family.Key.Length)}:" +
            (isPaired ? "Paired" : "Single");
    }

    private static int GetValidationFamilyCount(int familyCount) =>
        familyCount < 4
            ? 0
            : Math.Max(1, familyCount / 4);

    private static string CreateStablePartitionKey(string family) =>
        Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(family)));

    private static string GetPartitionLengthBand(int length) =>
        length switch
        {
            <= 2 => "1-2",
            3 => "3",
            <= 5 => "4-5",
            <= 8 => "6-8",
            _ => "9+"
        };
}

internal static class RecognitionBenchmark
{
    public static RecognitionBenchmarkResult Run(
        DecisionEngine engine,
        IReadOnlyList<RecognitionCorpusEntry> corpus)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(corpus);

        var expectedConversions = 0;
        var expectedKeeps = 0;
        var predictedConversions = 0;
        var ambiguousPredictions = 0;
        var correctConversions = 0;
        var trueNegatives = 0;
        var falsePositives = 0;
        var falseNegatives = 0;
        var incorrectReplacements = 0;
        var mismatches = new List<RecognitionBenchmarkMismatch>();
        var directionCounters =
            new Dictionary<string, DirectionCounter>(
                StringComparer.OrdinalIgnoreCase);
        var categoryCounters =
            new Dictionary<string, GroupCounter>(
                StringComparer.OrdinalIgnoreCase);
        var lengthBandCounters =
            new Dictionary<string, GroupCounter>(
                StringComparer.Ordinal);

        foreach (var entry in corpus)
        {
            var decision = engine.Evaluate(entry.Input);
            var actualAction = decision.Action;
            GetGroupCounter(categoryCounters, entry.Category)
                .Record(entry, decision);
            GetGroupCounter(
                    lengthBandCounters,
                    GetLengthBand(decision.Classification.CoreWord.Length))
                .Record(entry, decision);

            if (decision.Action == RecognitionAction.Convert)
            {
                predictedConversions++;
            }
            else if (decision.Action == RecognitionAction.Ambiguous)
            {
                ambiguousPredictions++;
            }

            if (entry.ExpectedAction == ExpectedRecognitionAction.Keep)
            {
                expectedKeeps++;
                if (decision.Action == RecognitionAction.Convert)
                {
                    falsePositives++;
                    mismatches.Add(CreateMismatch(
                        entry,
                        actualAction,
                        decision));
                }
                else
                {
                    trueNegatives++;
                }

                continue;
            }

            expectedConversions++;
            var direction = GetDirectionCounter(
                directionCounters,
                entry.Direction);
            direction.Total++;

            if (decision.Action != RecognitionAction.Convert)
            {
                falseNegatives++;
                direction.Missed++;
                mismatches.Add(CreateMismatch(
                    entry,
                    actualAction,
                    decision));
                continue;
            }

            if (!string.Equals(
                    decision.Replacement,
                    entry.ExpectedReplacement,
                    StringComparison.Ordinal))
            {
                incorrectReplacements++;
                direction.IncorrectReplacement++;
                mismatches.Add(CreateMismatch(
                    entry,
                    actualAction,
                    decision));
                continue;
            }

            correctConversions++;
            direction.Correct++;
        }

        return new RecognitionBenchmarkResult(
            corpus.Count,
            expectedConversions,
            expectedKeeps,
            predictedConversions,
            ambiguousPredictions,
            correctConversions,
            trueNegatives,
            falsePositives,
            falseNegatives,
            incorrectReplacements,
            mismatches,
            directionCounters.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToMetrics(),
                StringComparer.OrdinalIgnoreCase),
            categoryCounters.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToMetrics(),
                StringComparer.OrdinalIgnoreCase),
            lengthBandCounters.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToMetrics(),
                StringComparer.OrdinalIgnoreCase));
    }

    public static string FormatSummary(RecognitionBenchmarkResult result) =>
        $"cases={result.Total}, " +
        $"precision={result.Precision:P1}, " +
        $"recall={result.Recall:P1}, " +
        $"false-positive-rate={result.FalsePositiveRate:P1}, " +
        $"ambiguous-rate={result.AmbiguousRate:P1}, " +
        $"accuracy={result.Accuracy:P1}, " +
        $"mismatches={result.Mismatches.Count}";

    public static string FormatGroup(RecognitionGroupMetrics metrics)
    {
        var precision = metrics.PredictedConversions == 0
            ? "n/a"
            : metrics.Precision.ToString("P1");
        var recall = metrics.ExpectedConversions == 0
            ? "n/a"
            : metrics.Recall.ToString("P1");
        var falsePositiveRate = metrics.ExpectedKeeps == 0
            ? "n/a"
            : metrics.FalsePositiveRate.ToString("P1");

        return
            $"cases={metrics.Total} " +
            $"(convert={metrics.ExpectedConversions}, " +
            $"keep={metrics.ExpectedKeeps}), " +
            $"precision={precision}, " +
            $"recall={recall}, " +
            $"false-positive-rate={falsePositiveRate}, " +
            $"ambiguous-rate={metrics.AmbiguousRate:P1}, " +
            $"accuracy={metrics.Accuracy:P1}";
    }

    private static RecognitionBenchmarkMismatch CreateMismatch(
        RecognitionCorpusEntry entry,
        RecognitionAction actualAction,
        CorrectionDecision decision) =>
        new(
            entry.Input,
            entry.ExpectedAction,
            entry.ExpectedReplacement,
            actualAction,
            decision.Replacement,
            decision.Reason);

    private static DirectionCounter GetDirectionCounter(
        IDictionary<string, DirectionCounter> counters,
        string direction)
    {
        if (!counters.TryGetValue(direction, out var counter))
        {
            counter = new DirectionCounter();
            counters.Add(direction, counter);
        }

        return counter;
    }

    private static GroupCounter GetGroupCounter(
        IDictionary<string, GroupCounter> counters,
        string group)
    {
        if (!counters.TryGetValue(group, out var counter))
        {
            counter = new GroupCounter();
            counters.Add(group, counter);
        }

        return counter;
    }

    private static string GetLengthBand(int length) =>
        length switch
        {
            <= 2 => "1-2",
            3 => "3",
            <= 5 => "4-5",
            <= 8 => "6-8",
            _ => "9+"
        };

    private sealed class GroupCounter
    {
        public int Total { get; private set; }

        public int ExpectedConversions { get; private set; }

        public int ExpectedKeeps { get; private set; }

        public int PredictedConversions { get; private set; }

        public int AmbiguousPredictions { get; private set; }

        public int CorrectConversions { get; private set; }

        public int TrueNegatives { get; private set; }

        public int FalsePositives { get; private set; }

        public int FalseNegatives { get; private set; }

        public int IncorrectReplacements { get; private set; }

        public void Record(
            RecognitionCorpusEntry entry,
            CorrectionDecision decision)
        {
            Total++;

            if (decision.Action == RecognitionAction.Convert)
            {
                PredictedConversions++;
            }
            else if (decision.Action == RecognitionAction.Ambiguous)
            {
                AmbiguousPredictions++;
            }

            if (entry.ExpectedAction == ExpectedRecognitionAction.Keep)
            {
                ExpectedKeeps++;
                if (decision.Action == RecognitionAction.Convert)
                {
                    FalsePositives++;
                }
                else
                {
                    TrueNegatives++;
                }

                return;
            }

            ExpectedConversions++;
            if (decision.Action != RecognitionAction.Convert)
            {
                FalseNegatives++;
                return;
            }

            if (!string.Equals(
                    decision.Replacement,
                    entry.ExpectedReplacement,
                    StringComparison.Ordinal))
            {
                IncorrectReplacements++;
                return;
            }

            CorrectConversions++;
        }

        public RecognitionGroupMetrics ToMetrics() =>
            new(
                Total,
                ExpectedConversions,
                ExpectedKeeps,
                PredictedConversions,
                AmbiguousPredictions,
                CorrectConversions,
                TrueNegatives,
                FalsePositives,
                FalseNegatives,
                IncorrectReplacements);
    }

    private sealed class DirectionCounter
    {
        public int Total { get; set; }

        public int Correct { get; set; }

        public int Missed { get; set; }

        public int IncorrectReplacement { get; set; }

        public RecognitionDirectionMetrics ToMetrics() =>
            new(Total, Correct, Missed, IncorrectReplacement);
    }
}
