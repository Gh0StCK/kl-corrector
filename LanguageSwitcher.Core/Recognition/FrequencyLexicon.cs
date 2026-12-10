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
        Span<Range> fields = stackalloc Range[3];

        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            var trimmed = line.AsSpan().Trim();
            if (trimmed.IsEmpty || trimmed[0] == '#')
            {
                continue;
            }

            if (trimmed.SplitAny(fields, " \t", StringSplitOptions.RemoveEmptyEntries) != 2 ||
                !IsWord(trimmed[fields[0]]) ||
                !double.TryParse(
                    trimmed[fields[1]],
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

            var word = trimmed[fields[0]].ToString().ToLowerInvariant();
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

    private static bool IsWord(ReadOnlySpan<char> word)
    {
        foreach (var character in word)
        {
            if (!char.IsLetter(character))
            {
                return false;
            }
        }

        return !word.IsEmpty;
    }
}
