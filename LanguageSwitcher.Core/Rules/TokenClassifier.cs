using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.LanguageData;

namespace LanguageSwitcher.Core.Rules;

/// <summary>
/// Исключает токены, которые опасно автоматически менять.
/// Классификатор работает локально и не использует словарь.
/// </summary>
public sealed class TokenClassifier
{
    private static readonly char[] OuterPunctuation =
    [
        '"', '\'', '(', ')', '[', ']', '{', '}', '<', '>',
        ',', '.', '!', '?', ':', ';'
    ];

    private static readonly System.Buffers.SearchValues<char> CodeMarkers =
        System.Buffers.SearchValues.Create("(){};=");

    private readonly IReadOnlySet<string> _protectedCodeTerms;

    public TokenClassifier(IRecognitionDataProvider? dataProvider = null)
    {
        _protectedCodeTerms =
            (dataProvider ?? EmbeddedRecognitionDataProvider.Instance)
            .GetData()
            .ProtectedCodeTerms;
    }

    public TokenClassification Classify(string token, int minimumLength = 3)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumLength, 1);

        var trimmed = token.Trim();
        if (trimmed.Length == 0)
        {
            return Excluded(TokenKind.NonWord, string.Empty, "EmptyToken");
        }

        var coreWord = TrimOuterPunctuation(trimmed);
        if (LooksLikeEmail(coreWord))
        {
            return Excluded(TokenKind.Email, trimmed, "EmailPattern");
        }

        if (HasUrlPrefix(trimmed))
        {
            return Excluded(TokenKind.Url, trimmed, "UrlPrefix");
        }

        if (LooksLikeCode(trimmed, coreWord))
        {
            return Excluded(TokenKind.CodeOrCommand, trimmed, "CodePattern");
        }

        if (LooksLikeFilePath(coreWord))
        {
            return Excluded(TokenKind.FilePath, trimmed, "FilePathPattern");
        }

        if (LooksLikeMixedIdentifier(coreWord))
        {
            return Excluded(TokenKind.MixedIdentifier, trimmed, "IdentifierPattern");
        }

        if (LooksLikeDomain(coreWord))
        {
            return Excluded(TokenKind.Url, trimmed, "DomainPattern");
        }

        // OuterPunctuation contains only punctuation, so all digits are still in the core.
        var hasEnglish = false;
        var hasRussian = false;
        var hasOtherLetter = false;
        var hasNonLetter = false;
        foreach (var character in coreWord)
        {
            if (IsEnglishLetter(character))
            {
                hasEnglish = true;
            }
            else if (IsRussianLetter(character))
            {
                hasRussian = true;
            }
            else if (char.IsDigit(character))
            {
                return Excluded(TokenKind.ContainsDigits, trimmed, "ContainsDigit");
            }
            else if (char.IsLetter(character))
            {
                hasOtherLetter = true;
            }
            else
            {
                hasNonLetter = true;
            }
        }

        if (!hasEnglish && !hasRussian && !hasOtherLetter)
        {
            return Excluded(TokenKind.NonWord, coreWord, "NoLetters");
        }

        if (hasNonLetter)
        {
            return Excluded(TokenKind.CodeOrCommand, coreWord, "InnerPunctuation");
        }

        if (hasEnglish && hasRussian)
        {
            return Excluded(TokenKind.MixedAlphabet, coreWord, "MixedAlphabet");
        }

        if (!hasEnglish && !hasRussian)
        {
            return Excluded(TokenKind.NonWord, coreWord, "UnsupportedAlphabet");
        }

        if (coreWord.Length < minimumLength)
        {
            return Excluded(TokenKind.TooShort, coreWord, "BelowMinimumLength");
        }

        return new TokenClassification(
            TokenKind.NormalWord,
            IsExcluded: false,
            coreWord,
            "NormalWord");
    }

    internal static string TrimOuterPunctuation(string token) =>
        token.Trim(OuterPunctuation);

    internal static bool TryClassifyLayoutKeyCandidate(
        string token,
        int minimumLength,
        out TokenClassification classification)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumLength, 1);

        var value = token.Trim();
        var englishLetterCount = 0;
        var layoutLetterKeyCount = 0;

        if (value.Length < minimumLength)
        {
            classification = default!;
            return false;
        }

        foreach (var character in value)
        {
            if (IsEnglishLetter(character))
            {
                englishLetterCount++;
            }
            else if (LayoutMap.IsEnglishKeyForRussianLetter(character))
            {
                layoutLetterKeyCount++;
            }
            else
            {
                classification = default!;
                return false;
            }

            if (!LayoutMap.EnglishToRussian.TryGetValue(
                    character,
                    out var mappedCharacter) ||
                !IsRussianLetter(mappedCharacter))
            {
                classification = default!;
                return false;
            }
        }

        if (englishLetterCount < 2 || layoutLetterKeyCount == 0)
        {
            classification = default!;
            return false;
        }

        classification = new TokenClassification(
            TokenKind.NormalWord,
            IsExcluded: false,
            value,
            "LayoutLetterKeyCandidate");
        return true;
    }

    private static TokenClassification Excluded(
        TokenKind kind,
        string coreWord,
        string reason) =>
        new(kind, IsExcluded: true, coreWord, reason);

    private static bool LooksLikeEmail(string value)
    {
        var at = value.IndexOf('@');

        return at > 0 &&
               at == value.LastIndexOf('@') &&
               at < value.Length - 3 &&
               value.AsSpan(at + 1).Contains('.') &&
               !value.Any(char.IsWhiteSpace);
    }

    private static bool HasUrlPrefix(string token)
    {
        var value = token.AsSpan().TrimStart(OuterPunctuation);

        return value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("://", StringComparison.Ordinal);
    }

    private static bool LooksLikeFilePath(string value)
    {
        if (value.StartsWith("./", StringComparison.Ordinal) ||
            value.StartsWith("../", StringComparison.Ordinal) ||
            value.StartsWith(@".\", StringComparison.Ordinal) ||
            value.StartsWith(@"..\", StringComparison.Ordinal))
        {
            return true;
        }

        if (value.Length >= 3 &&
            IsEnglishLetter(value[0]) &&
            value[1] == ':' &&
            value[2] is '\\' or '/')
        {
            return true;
        }

        return value.Contains('\\') || value.Contains('/');
    }

    private bool LooksLikeCode(string token, string value)
    {
        if (_protectedCodeTerms.Contains(value))
        {
            return true;
        }

        if (token.AsSpan().ContainsAny(CodeMarkers) ||
            token.Contains("::", StringComparison.Ordinal))
        {
            return true;
        }

        var dot = value.IndexOf('.');
        return dot > 0 &&
               dot < value.Length - 1 &&
               char.IsUpper(value[dot + 1]);
    }

    private static bool LooksLikeMixedIdentifier(string value)
    {
        if (value.Contains('_'))
        {
            return true;
        }

        for (var index = 1; index < value.Length; index++)
        {
            if (char.IsLower(value[index - 1]) && char.IsUpper(value[index]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeDomain(string value)
    {
        var lastDot = value.LastIndexOf('.');
        if (lastDot <= 0)
        {
            return false;
        }

        var topLevelDomain = value.AsSpan(lastDot + 1);
        if (topLevelDomain.Length is < 2 or > 24)
        {
            return false;
        }

        foreach (var character in topLevelDomain)
        {
            if (!IsEnglishLetter(character))
            {
                return false;
            }
        }

        var previousWasDot = true;
        foreach (var character in value.AsSpan(0, lastDot))
        {
            if (character == '.')
            {
                if (previousWasDot)
                {
                    return false;
                }
                previousWasDot = true;
            }
            else
            {
                if (!IsEnglishLetter(character) &&
                    !char.IsDigit(character) && character != '-')
                {
                    return false;
                }
                previousWasDot = false;
            }
        }
        return !previousWasDot;
    }

    private static bool IsEnglishLetter(char character) =>
        character is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsRussianLetter(char character) =>
        character is 'Ё' or 'ё'
        or >= 'А' and <= 'Я'
        or >= 'а' and <= 'я';
}
