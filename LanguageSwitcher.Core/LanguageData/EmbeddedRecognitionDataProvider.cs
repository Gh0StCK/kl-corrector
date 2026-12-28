using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Core.LanguageData;

/// <summary>
/// Loads the built-in RU/EN recognition data once and shares the immutable
/// result between all recognition components.
/// </summary>
public sealed class EmbeddedRecognitionDataProvider : IRecognitionDataProvider
{
    private const int SupportedSchemaVersion = 7;
    private const string ResourceName =
        "LanguageSwitcher.Core.Models.recognition-data.json";

    private readonly Lazy<RecognitionDataPack> _data =
        new(LoadData, LazyThreadSafetyMode.ExecutionAndPublication);

    private EmbeddedRecognitionDataProvider()
    {
    }

    public static EmbeddedRecognitionDataProvider Instance { get; } = new();

    public RecognitionDataPack GetData() => _data.Value;

    public TextReader OpenNGramModel(DetectedLanguage language)
    {
        var data = GetData();
        var resourceName = language switch
        {
            DetectedLanguage.Russian => data.Russian.NGramResourceName,
            DetectedLanguage.English => data.English.NGramResourceName,
            _ => throw new ArgumentOutOfRangeException(
                nameof(language),
                language,
                "An n-gram model is available only for Russian or English.")
        };

        return OpenTextResource(resourceName, "n-gram model");
    }

    public TextReader OpenFrequencyLexicon(DetectedLanguage language)
    {
        var data = GetData();
        var resourceName = language switch
        {
            DetectedLanguage.Russian =>
                data.Russian.FrequencyLexicon.ResourceName,
            DetectedLanguage.English =>
                data.English.FrequencyLexicon.ResourceName,
            _ => throw new ArgumentOutOfRangeException(
                nameof(language),
                language,
                "A frequency lexicon is available only for Russian or English.")
        };

        return OpenTextResource(resourceName, "frequency lexicon");
    }

    public TextReader OpenShortWordLexicon(DetectedLanguage language)
    {
        var data = GetData();
        var resource = language switch
        {
            DetectedLanguage.Russian => data.Russian.ShortWordLexicon,
            DetectedLanguage.English => data.English.ShortWordLexicon,
            _ => throw new ArgumentOutOfRangeException(
                nameof(language),
                language,
                "A short-word lexicon is available only for a known language.")
        };
        if (resource is null)
        {
            throw new NotSupportedException(
                $"A short-word lexicon is not configured for {language}.");
        }

        return OpenTextResource(resource.ResourceName, "short-word lexicon");
    }

    private static RecognitionDataPack LoadData()
    {
        var assembly = typeof(EmbeddedRecognitionDataProvider).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded recognition data was not found: {ResourceName}.");

        var document = JsonSerializer.Deserialize<DataDocument>(
            stream,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException(
                "Embedded recognition data is empty.");

        Validate(document);

        return new RecognitionDataPack(
            document.SchemaVersion,
            document.DataVersion,
            CreatePolicyData(document.Policy),
            CreateLanguageData(document.Russian),
            CreateLanguageData(document.English),
            document.ProtectedCodeTerms.ToFrozenSet(
                StringComparer.OrdinalIgnoreCase));
    }

    private static RecognitionPolicyData CreatePolicyData(
        PolicyDocument document) =>
        new(
            document.MinimumWordLength,
            document.FrequencyEvidenceWeight,
            new ContextualRecognitionThresholdData(
                document.ContextualCandidate.MinimumReplacementScore,
                document.ContextualCandidate.MinimumScoreDifference,
                document.ContextualCandidate.MinimumHeuristicScore),
            new StandaloneLayoutKeyThresholdData(
                document.StandaloneLayoutKeyCandidate.MinimumLength,
                document.StandaloneLayoutKeyCandidate.MinimumReplacementScore,
                document.StandaloneLayoutKeyCandidate.MinimumScoreDifference,
                document.StandaloneLayoutKeyCandidate.MinimumHeuristicScore),
            CreateThresholdBands(document.EnglishToRussian),
            CreateThresholdBands(document.RussianToEnglish))
        {
            KnownEnglishWordCandidate = document.KnownEnglishWordCandidate is { } english
                ? CreateThresholdBand(english) : null,
            ShortConversationalWords = document.KnownWordCandidate.ShortConversationalWords.ToFrozenSet(StringComparer.Ordinal),
            KnownWordCandidate = new KnownWordRecognitionThresholdData(
                document.KnownWordCandidate.MinimumReplacementScore,
                document.KnownWordCandidate.MinimumScoreDifference,
                document.KnownWordCandidate.MinimumHeuristicScore,
                document.KnownWordCandidate.MaximumOriginalNGramScore)
            {
                MaximumReplacementScoreDeficit = document.KnownWordCandidate.MaximumReplacementScoreDeficit
            }
        };

    private static IReadOnlyList<RecognitionThresholdBand> CreateThresholdBands(
        IEnumerable<ThresholdBandDocument> documents) =>
        Array.AsReadOnly(documents.Select(CreateThresholdBand).ToArray());

    private static RecognitionThresholdBand CreateThresholdBand(ThresholdBandDocument document) =>
        new(document.MinimumLength, document.MaximumLength,
            new RecognitionThresholdData(document.MinimumReplacementScore, document.MinimumScoreDifference));

    private static LanguageRecognitionData CreateLanguageData(
        LanguageDataDocument document) =>
        new(
            document.Vowels,
            Array.AsReadOnly(document.CommonStarts.ToArray()),
            Array.AsReadOnly(document.CommonEndings.ToArray()),
            Array.AsReadOnly(document.InvalidCombinations.ToArray()),
            document.InvalidStartCharacters,
            document.InvalidEndCharacters,
            document.PenalizeQWithoutU,
            document.NGramResourceName,
            new FrequencyLexiconResourceData(
                document.FrequencyLexicon.ResourceName,
                document.FrequencyLexicon.DataVersion,
                document.FrequencyLexicon.Source,
                document.FrequencyLexicon.License),
            document.ShortWordLexicon is null
                ? null
                : new FrequencyLexiconResourceData(
                    document.ShortWordLexicon.ResourceName,
                    document.ShortWordLexicon.DataVersion,
                    document.ShortWordLexicon.Source,
                    document.ShortWordLexicon.License))
        {
            SupplementalWordForms = document.SupplementalWordForms
                .ToFrozenSet(StringComparer.Ordinal)
        };

    private static TextReader OpenTextResource(
        string resourceName,
        string description)
    {
        var stream = typeof(EmbeddedRecognitionDataProvider)
            .Assembly
            .GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded {description} was not found: {resourceName}.");

        return new StreamReader(stream);
    }

    private static void Validate(DataDocument document)
    {
        if (document.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported recognition data schema: " +
                $"{document.SchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(document.DataVersion))
        {
            throw new InvalidDataException(
                "Recognition data version is empty.");
        }

        ValidateLanguage("Russian", document.Russian);
        ValidateLanguage("English", document.English);
        ValidatePolicy(document.Policy);

        if (document.ProtectedCodeTerms.Length == 0 ||
            document.ProtectedCodeTerms.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException(
                "Protected code terms are empty or invalid.");
        }
    }

    private static void ValidatePolicy(PolicyDocument document)
    {
        if (document.MinimumWordLength < 1)
        {
            throw new InvalidDataException(
                "Recognition minimum word length must be positive.");
        }

        if (!double.IsFinite(document.FrequencyEvidenceWeight) ||
            document.FrequencyEvidenceWeight is < 0 or > 1)
        {
            throw new InvalidDataException(
                "Frequency evidence weight must be between 0 and 1.");
        }

        if (document.ContextualCandidate is null)
        {
            throw new InvalidDataException(
                "Contextual recognition thresholds are missing.");
        }

        if (!double.IsFinite(
                document.ContextualCandidate.MinimumReplacementScore) ||
            document.ContextualCandidate.MinimumReplacementScore is < 0 or > 100 ||
            !double.IsFinite(
                document.ContextualCandidate.MinimumScoreDifference) ||
            document.ContextualCandidate.MinimumScoreDifference is < 0 or > 100 ||
            !double.IsFinite(
                document.ContextualCandidate.MinimumHeuristicScore) ||
            document.ContextualCandidate.MinimumHeuristicScore is < 0 or > 100)
        {
            throw new InvalidDataException(
                "Contextual recognition threshold scores are invalid.");
        }

        if (document.StandaloneLayoutKeyCandidate is null)
        {
            throw new InvalidDataException(
                "Standalone layout-key thresholds are missing.");
        }

        if (document.StandaloneLayoutKeyCandidate.MinimumLength <
                document.MinimumWordLength ||
            !double.IsFinite(document.StandaloneLayoutKeyCandidate
                .MinimumReplacementScore) ||
            document.StandaloneLayoutKeyCandidate.MinimumReplacementScore
                is < 0 or > 100 ||
            !double.IsFinite(document.StandaloneLayoutKeyCandidate
                .MinimumScoreDifference) ||
            document.StandaloneLayoutKeyCandidate.MinimumScoreDifference
                is < 0 or > 100 ||
            !double.IsFinite(document.StandaloneLayoutKeyCandidate
                .MinimumHeuristicScore) ||
            document.StandaloneLayoutKeyCandidate.MinimumHeuristicScore
                is < 0 or > 100)
        {
            throw new InvalidDataException(
                "Standalone layout-key threshold scores are invalid.");
        }

        ValidateThresholdBands(
            "EnglishToRussian",
            document.MinimumWordLength,
            document.EnglishToRussian);
        ValidateThresholdBands(
            "RussianToEnglish",
            document.MinimumWordLength,
            document.RussianToEnglish);

        if (document.KnownEnglishWordCandidate is { } english)
        {
            if (english.MinimumLength < document.MinimumWordLength)
                throw new InvalidDataException("Invalid English candidate length.");
            ValidateThresholdBands("KnownEnglishWordCandidate", english.MinimumLength, [english]);
        }

        var known = document.KnownWordCandidate;
        if (known is null ||
            known.ShortConversationalWords is null ||
            known.ShortConversationalWords.Any(word => word is not { Length: 3 or 4 } ||
                !word.All(char.IsLower)) ||
            !double.IsFinite(known.MinimumReplacementScore) ||
            known.MinimumReplacementScore is < 0 or > 100 ||
            !double.IsFinite(known.MinimumScoreDifference) ||
            known.MinimumScoreDifference is < 0 or > 100 ||
            !double.IsFinite(known.MinimumHeuristicScore) ||
            known.MinimumHeuristicScore is < 0 or > 100 ||
            !double.IsFinite(known.MaximumOriginalNGramScore) ||
            known.MaximumOriginalNGramScore is < 0 or > 100 ||
            !double.IsFinite(known.MaximumReplacementScoreDeficit) ||
            known.MaximumReplacementScoreDeficit is < 0 or > 100)
        {
            throw new InvalidDataException("Known-word recognition thresholds are invalid.");
        }
    }

    private static void ValidateThresholdBands(
        string name,
        int minimumWordLength,
        IReadOnlyList<ThresholdBandDocument> bands)
    {
        if (bands.Count == 0)
        {
            throw new InvalidDataException(
                $"{name} recognition thresholds are empty.");
        }

        var expectedMinimum = minimumWordLength;
        for (var index = 0; index < bands.Count; index++)
        {
            var band = bands[index];
            if (band.MinimumLength != expectedMinimum)
            {
                throw new InvalidDataException(
                    $"{name} recognition thresholds contain a gap or overlap " +
                    $"at length {expectedMinimum}.");
            }

            if (!double.IsFinite(band.MinimumReplacementScore) ||
                band.MinimumReplacementScore is < 0 or > 100 ||
                !double.IsFinite(band.MinimumScoreDifference) ||
                band.MinimumScoreDifference is < 0 or > 100)
            {
                throw new InvalidDataException(
                    $"{name} recognition threshold scores are invalid.");
            }

            if (band.MaximumLength is null)
            {
                if (index != bands.Count - 1)
                {
                    throw new InvalidDataException(
                        $"{name} open-ended recognition threshold must be last.");
                }

                return;
            }

            if (band.MaximumLength < band.MinimumLength ||
                band.MaximumLength == int.MaxValue)
            {
                throw new InvalidDataException(
                    $"{name} recognition threshold length is invalid.");
            }

            expectedMinimum = band.MaximumLength.Value + 1;
        }

        throw new InvalidDataException(
            $"{name} recognition thresholds must end with an open range.");
    }

    private static void ValidateLanguage(
        string name,
        LanguageDataDocument document)
    {
        if (document.SupplementalWordForms is null ||
            document.SupplementalWordForms.Distinct(StringComparer.Ordinal).Count() !=
                document.SupplementalWordForms.Length ||
            document.SupplementalWordForms.Any(word =>
                string.IsNullOrEmpty(word) || word.Length < 3 ||
                word.Any(character => name == "Russian"
                    ? character is not (>= 'а' and <= 'я' or 'ё')
                    : character is not (>= 'a' and <= 'z'))))
        {
            throw new InvalidDataException($"{name} supplemental word forms are invalid.");
        }

        if (string.IsNullOrWhiteSpace(document.Vowels) ||
            string.IsNullOrWhiteSpace(document.NGramResourceName) ||
            string.IsNullOrWhiteSpace(
                document.FrequencyLexicon.ResourceName) ||
            string.IsNullOrWhiteSpace(
                document.FrequencyLexicon.DataVersion) ||
            string.IsNullOrWhiteSpace(
                document.FrequencyLexicon.Source) ||
            string.IsNullOrWhiteSpace(
                document.FrequencyLexicon.License) ||
            document.CommonStarts.Length == 0 ||
            document.CommonEndings.Length == 0 ||
            document.InvalidCombinations.Length == 0 ||
            document.CommonStarts.Any(string.IsNullOrWhiteSpace) ||
            document.CommonEndings.Any(string.IsNullOrWhiteSpace) ||
            document.InvalidCombinations.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException(
                $"{name} recognition data is incomplete.");
        }

        if (document.ShortWordLexicon is not null &&
            (string.IsNullOrWhiteSpace(
                 document.ShortWordLexicon.ResourceName) ||
             string.IsNullOrWhiteSpace(
                 document.ShortWordLexicon.DataVersion) ||
             string.IsNullOrWhiteSpace(
                 document.ShortWordLexicon.Source) ||
             string.IsNullOrWhiteSpace(
                 document.ShortWordLexicon.License)))
        {
            throw new InvalidDataException(
                $"{name} short-word recognition data is incomplete.");
        }
    }

    private sealed record DataDocument
    {
        public int SchemaVersion { get; init; }

        public required string DataVersion { get; init; }

        public required PolicyDocument Policy { get; init; }

        public required LanguageDataDocument Russian { get; init; }

        public required LanguageDataDocument English { get; init; }

        public required string[] ProtectedCodeTerms { get; init; }
    }

    private sealed record PolicyDocument
    {
        public int MinimumWordLength { get; init; }

        public double FrequencyEvidenceWeight { get; init; }

        public required KnownWordCandidateDocument KnownWordCandidate { get; init; }
        public ThresholdBandDocument? KnownEnglishWordCandidate { get; init; }

        public required ContextualCandidateDocument ContextualCandidate { get; init; }

        public required StandaloneLayoutKeyCandidateDocument
            StandaloneLayoutKeyCandidate
        { get; init; }

        public required ThresholdBandDocument[] EnglishToRussian { get; init; }

        public required ThresholdBandDocument[] RussianToEnglish { get; init; }
    }

    private sealed record ContextualCandidateDocument
    {
        public double MinimumReplacementScore { get; init; }

        public double MinimumScoreDifference { get; init; }

        public double MinimumHeuristicScore { get; init; }
    }

    private sealed record KnownWordCandidateDocument
    {
        public double MinimumReplacementScore { get; init; }
        public double MinimumScoreDifference { get; init; }
        public double MinimumHeuristicScore { get; init; }
        public double MaximumOriginalNGramScore { get; init; }
        public double MaximumReplacementScoreDeficit { get; init; }
        public string[] ShortConversationalWords { get; init; } = [];
    }

    private sealed record StandaloneLayoutKeyCandidateDocument
    {
        public int MinimumLength { get; init; }

        public double MinimumReplacementScore { get; init; }

        public double MinimumScoreDifference { get; init; }

        public double MinimumHeuristicScore { get; init; }
    }

    private sealed record ThresholdBandDocument
    {
        public int MinimumLength { get; init; }

        public int? MaximumLength { get; init; }

        public double MinimumReplacementScore { get; init; }

        public double MinimumScoreDifference { get; init; }
    }

    private sealed record LanguageDataDocument
    {
        public string[] SupplementalWordForms { get; init; } = [];

        public required string Vowels { get; init; }

        public required string[] CommonStarts { get; init; }

        public required string[] CommonEndings { get; init; }

        public required string[] InvalidCombinations { get; init; }

        public required string InvalidStartCharacters { get; init; }

        public required string InvalidEndCharacters { get; init; }

        public bool PenalizeQWithoutU { get; init; }

        public required string NGramResourceName { get; init; }

        public required FrequencyLexiconDocument FrequencyLexicon { get; init; }

        public FrequencyLexiconDocument? ShortWordLexicon { get; init; }
    }

    private sealed record FrequencyLexiconDocument
    {
        public required string ResourceName { get; init; }

        public required string DataVersion { get; init; }

        public required string Source { get; init; }

        public required string License { get; init; }
    }
}
