using System.Reflection;
using System.Text.Json;

namespace LanguageSwitcher.Tests;

internal sealed record ShortPhraseCorpusEntry
{
    public required string Input { get; init; }

    public required string Expected { get; init; }

    public bool ShouldCorrect { get; init; }

    public required string Category { get; init; }
}

internal static class ShortPhraseCorpus
{
    private const string ResourceName =
        "LanguageSwitcher.Tests.TestData.short-phrase-corpus.jsonl";

    public static IReadOnlyList<ShortPhraseCorpusEntry> LoadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Short phrase corpus was not found: {ResourceName}.");
        using var reader = new StreamReader(stream);
        var entries = new List<ShortPhraseCorpusEntry>();
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ShortPhraseCorpusEntry entry;
            try
            {
                entry = JsonSerializer.Deserialize<ShortPhraseCorpusEntry>(line)
                    ?? throw new InvalidDataException(
                        "The short phrase corpus entry is empty.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Invalid short phrase corpus entry at line {lineNumber}.",
                    exception);
            }

            var words = entry.Input.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is < 2 or > 4 ||
                string.IsNullOrWhiteSpace(entry.Expected) ||
                string.IsNullOrWhiteSpace(entry.Category) ||
                !inputs.Add(entry.Input))
            {
                throw new InvalidDataException(
                    $"Invalid short phrase corpus values at line {lineNumber}.");
            }

            entries.Add(entry);
        }

        return entries.Count > 0
            ? entries
            : throw new InvalidDataException(
                "The short phrase corpus is empty.");
    }
}
