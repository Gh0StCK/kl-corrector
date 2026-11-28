namespace LanguageSwitcher.Core.Rules;

/// <summary>
/// Неизменяемый набор пользовательских исключений и точных замен.
/// Сравнение выполняется без учёта регистра.
/// </summary>
public sealed class UserCorrectionPolicy
{
    private readonly HashSet<string> _excludedWords;
    private readonly Dictionary<string, string> _replacements;

    public static UserCorrectionPolicy Empty { get; } = new();

    public UserCorrectionPolicy(
        IEnumerable<string>? excludedWords = null,
        IEnumerable<UserCorrectionRule>? rules = null)
    {
        _excludedWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _replacements = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var word in excludedWords ?? [])
        {
            var normalized = NormalizeWord(word, nameof(excludedWords));
            _excludedWords.Add(normalized);
        }

        foreach (var rule in rules ?? [])
        {
            ArgumentNullException.ThrowIfNull(rule);

            var source = NormalizeWord(rule.Source, nameof(rules));
            var replacement = rule.Replacement?.Trim()
                ?? throw new ArgumentException(
                    "Замена пользовательского правила не может быть пустой.",
                    nameof(rules));

            if (replacement.Length == 0 ||
                replacement.IndexOfAny(['\r', '\n']) >= 0)
            {
                throw new ArgumentException(
                    "Замена пользовательского правила должна находиться на одной строке.",
                    nameof(rules));
            }

            if (string.Equals(
                    source,
                    replacement,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Правило «{source}» не изменяет слово.",
                    nameof(rules));
            }

            if (!_replacements.TryAdd(source, replacement))
            {
                throw new ArgumentException(
                    $"Правило для «{source}» указано несколько раз.",
                    nameof(rules));
            }
        }
    }

    public bool IsExcludedWord(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return _excludedWords.Contains(word.Trim());
    }

    public bool TryGetReplacement(string source, out string replacement)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _replacements.TryGetValue(source.Trim(), out replacement!);
    }

    private static string NormalizeWord(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);

        var normalized = value.Trim();
        if (normalized.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException(
                $"«{normalized}» должно быть одним словом без пробелов.",
                parameterName);
        }

        return normalized;
    }
}

public sealed record UserCorrectionRule(string Source, string Replacement);
