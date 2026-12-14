namespace LanguageSwitcher.Core.Correction;

public static class CorrectionTextComposer
{
    public static int PreservePunctuationIndex(
        string token, string originalCore, int replacementLength, int punctuationIndex)
    {
        if ((uint)punctuationIndex >= (uint)token.Length)
        {
            return -1;
        }

        var coreStart = token.IndexOf(originalCore, StringComparison.Ordinal);
        if (coreStart < 0)
        {
            return -1;
        }

        if (punctuationIndex < coreStart)
        {
            return punctuationIndex;
        }

        return punctuationIndex >= coreStart + originalCore.Length
            ? punctuationIndex - originalCore.Length + replacementLength
            : -1;
    }

    /// <summary>
    /// Заменяет распознанное ядро токена, сохраняя окружающую пунктуацию.
    /// </summary>
    public static string ReplaceCore(
        string token,
        string originalCore,
        string replacementCore)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentException.ThrowIfNullOrEmpty(originalCore);
        ArgumentNullException.ThrowIfNull(replacementCore);

        var index = token.IndexOf(originalCore, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new ArgumentException(
                "Исходное слово не найдено внутри токена.",
                nameof(originalCore));
        }

        return string.Concat(
            token.AsSpan(0, index),
            replacementCore,
            token.AsSpan(index + originalCore.Length));
    }
}
