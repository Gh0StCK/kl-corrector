using System.Collections.Frozen;
using System.Globalization;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Компактная таблица весов буквенных сочетаний. Модель содержит только
/// n-граммы и не позволяет восстановить исходный словарь или корпус.
/// </summary>
public sealed class NGramModel
{
    private const double BigramWeight = 0.55;
    private const double TrigramWeight = 0.45;
    private const double CoverageWeight = 0.55;
    private const double FrequencyWeight = 0.45;

    private readonly IReadOnlyDictionary<ulong, double> _weights;

    private NGramModel(IReadOnlyDictionary<ulong, double> weights)
    {
        _weights = weights;
    }

    public int EntryCount => _weights.Count;

    public static NGramModel Load(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        return Parse(reader);
    }

    public double Score(string word)
    {
        ArgumentNullException.ThrowIfNull(word);

        var normalized = word.ToLowerInvariant();
        return ScoreNormalized(normalized);
    }

    internal double ScoreNormalized(string normalized)
    {
        ArgumentNullException.ThrowIfNull(normalized);

        if (normalized.Length < 2)
        {
            return 0;
        }

        var bigramScore = ScoreSize(normalized, 2);
        var trigramScore = normalized.Length >= 3
            ? ScoreSize(normalized, 3)
            : bigramScore;

        return Math.Clamp(
            bigramScore * BigramWeight + trigramScore * TrigramWeight,
            0,
            100);
    }

    private static NGramModel Parse(TextReader reader)
    {
        var weights = new Dictionary<ulong, double>();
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
                parts[0].Length is not (2 or 3) ||
                !double.TryParse(
                    parts[1],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var weight) ||
                weight is < 0 or > 100)
            {
                throw new InvalidDataException(
                    $"Некорректная n-грамма в строке {lineNumber}: {line}");
            }

            var normalizedNGram = parts[0].ToLowerInvariant();
            weights[CreateKey(normalizedNGram)] = weight / 100D;
        }

        if (weights.Count == 0)
        {
            throw new InvalidDataException("N-граммная модель пуста.");
        }

        return new NGramModel(weights.ToFrozenDictionary());
    }

    private double ScoreSize(string word, int size)
    {
        var total = word.Length - size + 1;
        if (total <= 0)
        {
            return 0;
        }

        var matches = 0;
        var normalizedWeightSum = 0D;

        for (var index = 0; index <= word.Length - size; index++)
        {
            var key = CreateKey(word.AsSpan(index, size));

            if (_weights.TryGetValue(key, out var weight))
            {
                matches++;
                normalizedWeightSum += weight;
            }
        }

        var coverage = (double)matches / total;
        var averageFrequency = normalizedWeightSum / total;

        return 100D *
               (coverage * CoverageWeight +
                averageFrequency * FrequencyWeight);
    }

    private static ulong CreateKey(string ngram) =>
        CreateKey(ngram.AsSpan());

    private static ulong CreateKey(ReadOnlySpan<char> ngram)
    {
        var key = (ulong)ngram.Length << 48;
        for (var index = 0; index < ngram.Length; index++)
        {
            key |= (ulong)ngram[index] << (index * 16);
        }

        return key;
    }
}
