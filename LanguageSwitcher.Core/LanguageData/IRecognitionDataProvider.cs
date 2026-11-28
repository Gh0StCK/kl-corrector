using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Core.LanguageData;

/// <summary>
/// Supplies immutable language data to recognition algorithms.
/// Implementations may load the data from embedded or external resources.
/// </summary>
public interface IRecognitionDataProvider
{
    RecognitionDataPack GetData();

    TextReader OpenNGramModel(DetectedLanguage language);

    TextReader OpenFrequencyLexicon(DetectedLanguage language);

    TextReader OpenShortWordLexicon(DetectedLanguage language);
}
