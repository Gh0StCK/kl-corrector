using System.Collections.Frozen;

namespace LanguageSwitcher.Core.LanguageData;

public sealed record FrequencyLexiconResourceData(
    string ResourceName,
    string DataVersion,
    string Source,
    string License);

public sealed record LanguageRecognitionData(
    string Vowels,
    IReadOnlyList<string> CommonStarts,
    IReadOnlyList<string> CommonEndings,
    IReadOnlyList<string> InvalidCombinations,
    string InvalidStartCharacters,
    string InvalidEndCharacters,
    bool PenalizeQWithoutU,
    string NGramResourceName,
    FrequencyLexiconResourceData FrequencyLexicon,
    FrequencyLexiconResourceData? ShortWordLexicon)
{
    // Project-curated forms carry membership evidence, never invented frequencies.
    public IReadOnlySet<string> SupplementalWordForms { get; init; } =
        FrozenSet<string>.Empty;
}

public sealed record RecognitionDataPack(
    int SchemaVersion,
    string DataVersion,
    RecognitionPolicyData Policy,
    LanguageRecognitionData Russian,
    LanguageRecognitionData English,
    IReadOnlySet<string> ProtectedCodeTerms);
