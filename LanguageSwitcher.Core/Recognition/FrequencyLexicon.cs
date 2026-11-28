using System.Collections.Frozen;
using System.Globalization;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Exact-word frequency evidence loaded from a separate language resource.
/// The recognition algorithm does not contain language-specific words.
/// </summary>
public sealed class FrequencyLexicon
{
    private readonly IReadOnlyDictionary<string, double> _scores;

    private FrequencyLexicon(
        IReadOnlyDictionary<string, double> scores)
    {
        _scores = scores;
    }

    public int EntryCount => _scores.Count;

    public static FrequencyLexicon Load(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var frequencies = new Dictionary<string, double>(
            StringComparer.Ordinal);
        string? line;
        var lineNumber = 0;

        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var parts = trimmed.Split(
                [' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 ||
                parts[0].Length == 0 ||
                parts[0].Any(character => !char.IsLetter(character)) ||
                !double.TryParse(
                    parts[1],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var frequency) ||
                !double.IsFinite(frequency) ||
                frequency <= 0)
            {
                throw new InvalidDataException(
                    $"Некорректная частотная запись в строке " +
                    $"{lineNumber}: {line}");
            }

            var word = parts[0].ToLowerInvariant();
            if (!frequencies.TryAdd(word, frequency))
            {
                throw new InvalidDataException(
                    $"Повтор слова в частотном словаре, строка " +
                    $"{lineNumber}: {word}");
            }
        }

        var maximumLogFrequency = frequencies.Count == 0
            ? 0
            : Math.Log(1 + frequencies.Values.Max());
        foreach (var entry in frequencies)
        {
            frequencies[entry.Key] = maximumLogFrequency <= 0 ? 0 : Math.Clamp(
                100D * Math.Log(1 + entry.Value) / maximumLogFrequency, 0, 100);
        }
        return new FrequencyLexicon(
            frequencies.ToFrozenDictionary(StringComparer.Ordinal));
    }

    public double Score(string word)
    {
        ArgumentNullException.ThrowIfNull(word);

        return ScoreNormalized(word.ToLowerInvariant());
    }

    public bool Contains(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return _scores.ContainsKey(word.ToLowerInvariant());
    }

    internal double ScoreNormalized(string normalizedWord)
    {
        ArgumentNullException.ThrowIfNull(normalizedWord);

        return _scores.TryGetValue(normalizedWord, out var score) ? score : 0;
    }
}
