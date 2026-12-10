using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Input;

/// <summary>
/// Remembers only the two variants of the most recently corrected word.
/// The cycle is valid only in the same protected input context.
/// </summary>
internal sealed record ManualCorrectionCycle(
    InputFocusIdentity FocusIdentity,
    string CurrentText,
    string AlternateText,
    char? TrailingCharacter,
    KeyboardLanguage CurrentLayout,
    KeyboardLanguage AlternateLayout,
    int AlternateLiteralPunctuationIndex)
{
    public static ManualCorrectionCycle AfterCorrection(
        InputFocusIdentity focusIdentity,
        CorrectionCandidate previousCandidate,
        string replacement,
        KeyboardLanguage replacementLayout = KeyboardLanguage.Unknown,
        KeyboardLanguage originalLayout = KeyboardLanguage.Unknown,
        int alternateLiteralPunctuationIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(focusIdentity);
        ArgumentNullException.ThrowIfNull(previousCandidate);
        ArgumentNullException.ThrowIfNull(replacement);

        return new ManualCorrectionCycle(
            focusIdentity,
            replacement,
            previousCandidate.Text,
            previousCandidate.TrailingCharacter,
            replacementLayout,
            originalLayout,
            alternateLiteralPunctuationIndex);
    }

    public bool TryGetAlternate(
        InputFocusIdentity? focusIdentity,
        CorrectionCandidate candidate,
        out string replacement) =>
        TryGetAlternate(
            focusIdentity,
            candidate,
            out replacement,
            out _);

    public bool TryGetAlternate(
        InputFocusIdentity? focusIdentity,
        CorrectionCandidate candidate,
        out string replacement,
        out KeyboardLanguage replacementLayout)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (focusIdentity == FocusIdentity &&
            candidate.TrailingCharacter == TrailingCharacter &&
            string.Equals(
                candidate.Text,
                CurrentText,
                StringComparison.Ordinal))
        {
            replacement = AlternateText;
            replacementLayout = AlternateLayout;
            return true;
        }

        replacement = string.Empty;
        replacementLayout = KeyboardLanguage.Unknown;
        return false;
    }
}
