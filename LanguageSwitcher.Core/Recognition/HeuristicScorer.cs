using LanguageSwitcher.Core.LanguageData;

namespace LanguageSwitcher.Core.Recognition;

/// <summary>
/// Простая оценка правдоподобия слова без словаря и n-граммной модели.
/// </summary>
public sealed class HeuristicScorer
{
    private readonly LanguageRecognitionData _russian;
    private readonly LanguageRecognitionData _english;

    public HeuristicScorer(IRecognitionDataProvider? dataProvider = null)
    {
        var data = (dataProvider ?? EmbeddedRecognitionDataProvider.Instance)
            .GetData();
        _russian = data.Russian;
        _english = data.English;
    }

    internal double ScoreNormalized(
        string normalized,
        DetectedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(normalized);

        var data = language switch
        {
            DetectedLanguage.Russian => _russian,
            DetectedLanguage.English => _english,
            _ => throw new ArgumentOutOfRangeException(
                nameof(language),
                language,
                "Only Russian and English can be scored.")
        };

        if (normalized.Length == 0)
        {
            return 0;
        }

        var vowelCount = 0;
        var longestConsonantRun = 0;
        var currentConsonantRun = 0;
        foreach (var character in normalized)
        {
            if (!IsLanguageLetter(character, language))
            {
                return 0;
            }

            if (data.Vowels.Contains(character))
            {
                vowelCount++;
                currentConsonantRun = 0;
            }
            else
            {
                currentConsonantRun++;
                longestConsonantRun = Math.Max(
                    longestConsonantRun,
                    currentConsonantRun);
            }
        }

        var score = 50D;
        var vowelRatio = (double)vowelCount / normalized.Length;

        score += vowelCount == 0 ? -35 : 12;

        if (vowelCount > 0)
        {
            score += vowelRatio switch
            {
                >= 0.20 and <= 0.65 => 15,
                < 0.12 or > 0.80 => -15,
                _ => 5
            };
        }

        score += longestConsonantRun switch
        {
            <= 3 => 10,
            4 => -10,
            _ => -25
        };

        var invalidCount = 0;
        foreach (var combination in data.InvalidCombinations)
        {
            if (normalized.Contains(
                    combination,
                    StringComparison.Ordinal))
            {
                invalidCount++;
            }
        }

        score -= invalidCount * 22;

        if (data.InvalidStartCharacters.Contains(normalized[0]))
        {
            score -= 30;
        }
        else if (StartsWithAny(normalized, data.CommonStarts))
        {
            score += 5;
        }

        if (data.InvalidEndCharacters.Contains(normalized[^1]))
        {
            score -= 20;
        }
        else if (EndsWithAny(normalized, data.CommonEndings))
        {
            score += 5;
        }

        if (data.PenalizeQWithoutU && HasEnglishQWithoutU(normalized))
        {
            score -= 25;
        }

        return Math.Clamp(score, 0, 100);
    }

    private static bool StartsWithAny(
        string word,
        IReadOnlyList<string> starts)
    {
        foreach (var start in starts)
        {
            if (word.StartsWith(start, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsWithAny(
        string word,
        IReadOnlyList<string> endings)
    {
        foreach (var ending in endings)
        {
            if (word.EndsWith(ending, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasEnglishQWithoutU(string word)
    {
        for (var index = 0; index < word.Length; index++)
        {
            if (word[index] == 'q' &&
                (index == word.Length - 1 || word[index + 1] != 'u'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLanguageLetter(
        char character,
        DetectedLanguage language) =>
        language switch
        {
            DetectedLanguage.English =>
                character is >= 'a' and <= 'z',
            DetectedLanguage.Russian =>
                character is 'ё' or >= 'а' and <= 'я',
            _ => false
        };
}
