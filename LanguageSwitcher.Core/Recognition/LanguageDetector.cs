using LanguageSwitcher.Core.LanguageData;

namespace LanguageSwitcher.Core.Recognition;

public sealed class LanguageDetector
{
    private const double HeuristicWeight = 0.35;
    private const double NGramWeight = 0.65;

    private readonly HeuristicScorer _heuristicScorer;
    private readonly NGramModel _russianModel;
    private readonly NGramModel _englishModel;
    private readonly FrequencyLexicon _russianFrequencyLexicon;
    private readonly FrequencyLexicon _englishFrequencyLexicon;
    private readonly double _frequencyEvidenceWeight;
    private readonly IReadOnlySet<string> _russianSupplementalWords;
    private readonly IReadOnlySet<string> _englishSupplementalWords;

    public LanguageDetector(IRecognitionDataProvider? dataProvider = null)
    {
        var provider =
            dataProvider ?? EmbeddedRecognitionDataProvider.Instance;
        var data = provider.GetData();
        _frequencyEvidenceWeight =
            data.Policy.FrequencyEvidenceWeight;
        _russianSupplementalWords = data.Russian.SupplementalWordForms;
        _englishSupplementalWords = data.English.SupplementalWordForms;
        _heuristicScorer = new HeuristicScorer(provider);

        using var russianReader =
            provider.OpenNGramModel(DetectedLanguage.Russian);
        using var englishReader =
            provider.OpenNGramModel(DetectedLanguage.English);
        _russianModel = NGramModel.Load(russianReader);
        _englishModel = NGramModel.Load(englishReader);

        using var russianFrequencyReader =
            provider.OpenFrequencyLexicon(DetectedLanguage.Russian);
        using var englishFrequencyReader =
            provider.OpenFrequencyLexicon(DetectedLanguage.English);
        _russianFrequencyLexicon =
            FrequencyLexicon.Load(russianFrequencyReader);
        _englishFrequencyLexicon =
            FrequencyLexicon.Load(englishFrequencyReader);
    }

    public LanguageAnalysis AnalyzeDetailed(string word)
    {
        ArgumentNullException.ThrowIfNull(word);

        var normalized = word.ToLowerInvariant();
        var russian = AnalyzeNormalized(
            normalized,
            DetectedLanguage.Russian);
        var english = AnalyzeNormalized(
            normalized,
            DetectedLanguage.English);

        return new LanguageAnalysis(
            CreateScore(russian.Combined, english.Combined),
            CreateScore(russian.Heuristic, english.Heuristic),
            CreateScore(russian.NGram, english.NGram),
            CreateScore(russian.Frequency, english.Frequency));
    }

    internal LanguageEvidence AnalyzeForLanguage(
        string word,
        DetectedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(word);
        return AnalyzeNormalized(word.ToLowerInvariant(), language);
    }

    private double Combine(
        double heuristic,
        double ngram,
        double frequency)
    {
        var baseline =
            heuristic * HeuristicWeight +
            ngram * NGramWeight;
        if (_frequencyEvidenceWeight <= 0 || frequency <= 0)
        {
            return baseline;
        }

        return Math.Clamp(
            baseline +
            (100 - baseline) *
            (frequency / 100) *
            _frequencyEvidenceWeight,
            0,
            100);
    }

    private static LanguageScore CreateScore(double russian, double english) =>
        new(
            russian,
            english,
            Math.Max(0, 100 - Math.Max(russian, english)));

    private LanguageEvidence AnalyzeNormalized(
        string normalized,
        DetectedLanguage language)
    {
        var (model, frequencyLexicon, supplementalWords) = language switch
        {
            DetectedLanguage.Russian =>
                (_russianModel, _russianFrequencyLexicon, _russianSupplementalWords),
            DetectedLanguage.English =>
                (_englishModel, _englishFrequencyLexicon, _englishSupplementalWords),
            _ => throw new ArgumentOutOfRangeException(
                nameof(language),
                language,
                "Only Russian and English can be analyzed.")
        };
        var heuristic =
            _heuristicScorer.ScoreNormalized(normalized, language);
        var isKnownWord = supplementalWords.Contains(normalized);
        if (heuristic <= 0)
        {
            return new LanguageEvidence(0, 0, 0, 0,
                isKnownWord || frequencyLexicon.Contains(normalized));
        }
        var ngram = model.ScoreNormalized(normalized);
        var frequency =
            frequencyLexicon.ScoreNormalized(normalized);

        return new LanguageEvidence(
            Combine(heuristic, ngram, frequency),
            heuristic,
            ngram,
            frequency,
            isKnownWord || frequency > 0);
    }

}

internal readonly record struct LanguageEvidence(
    double Combined,
    double Heuristic,
    double NGram,
    double Frequency,
    bool IsKnownWord);
