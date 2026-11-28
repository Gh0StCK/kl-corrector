namespace LanguageSwitcher.Core.Correction;

public static class CorrectionTextComposer
{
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
