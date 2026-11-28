# Third-party data notices

## Project-curated supplemental word forms

`supplementalWordForms` in `LanguageSwitcher.Core/Models/recognition-data.json`
is a project-authored list of 14 Russian conversational imperative forms absent
from the filtered news lexicon. It is not an extract from an external corpus.
It provides exact membership only: no corpus counts or frequencies are invented.
The Leipzig extracts and their attribution below remain unchanged.

## Leipzig Corpora Collection

The embedded English and Russian frequency lexicons are modified extracts
from the following downloadable corpora:

- `eng_news_2024_100K`
- `rus_news_2024_100K`

Source: Wortschatz Leipzig / Leipzig Corpora Collection,
<https://wortschatz.uni-leipzig.de/en/download>.

The downloadable text corpora are provided under the Creative Commons
Attribution 4.0 International license:
<https://creativecommons.org/licenses/by/4.0/>.

Language Switcher does not redistribute complete source sentences. Its main
frequency lexicons extract only the `word` and `frequency` columns from each
corpus word list, keep lowercase alphabetic word forms with at least three
characters and a corpus frequency of at least three, and sort the resulting
entries by word.

The Russian short-word lexicon is based on a separate modified extract from
the same Russian word list. It keeps lowercase Cyrillic word forms with one
or two characters and a corpus frequency of at least 30. The reproducible
filtering is implemented by `tools/Import-LeipzigFrequencyLexicon.ps1` using
`-MinimumLength 1 -MaximumLength 2 -MinimumFrequency 30`. Language Switcher
adds one project-curated compatibility entry, `б`, the conversational short
form of the Russian particle `бы`; it is not attributed to the Leipzig data.

The short-phrase regression corpus contains 416 balanced fragments. The
original 400 two- or three-token fragments are derived from the deterministic
validation partition (`sentence id modulo 5 equals 1`) of the English and
Russian sentence files. Sixteen four-token regression cases were added by the
project in matched positive and negative groups to validate three-word
prefixes. The corpus is used only by local automated tests and is not loaded
by the application at runtime.

The extended n-gram models are derived from those filtered frequency
lexicons. The original hand-reviewed n-gram weights are preserved. Missing
entries are added from the 192 most frequent bigrams and 256 most frequent
trigrams after applying `log(1 + frequency)` to each word frequency. The
preserved hand-reviewed inputs are stored in
`tools/NGramBaselines/en.ngram.v1` and
`tools/NGramBaselines/ru.ngram.v1`. The reproducible transformation is
implemented in `tools/Build-NGramModelFromFrequencyLexicon.ps1`; both
runtime models can be rebuilt with `tools/Rebuild-NGramModels.ps1`.

Source archive verification:

```text
eng_news_2024_100K.tar.gz
SHA-256 E1A6AE63DA7E87EAE880070BFBC454273DFACE822438F8FBEA076137F31DCF21

rus_news_2024_100K.tar.gz
SHA-256 C4AD10CBA62DE0075B1A05D482034AEA969B8F126CB6DD8142F7DE2E23FEC13D

tools/NGramBaselines/en.ngram.v1
SHA-256 708217D3CC07DD6F3793A5BB69141B4471F4DC032556336D1D745AF97F72B2F1

tools/NGramBaselines/ru.ngram.v1
SHA-256 A8A00216E1974BF886E1F1D4E05C8D1941E73DC48289C840410E1013A52A0572

LanguageSwitcher.Core/Models/en.ngram
SHA-256 BF0197408EE3259BB100A6E6EF99EDD012E596CACD1DA6996619B9658707700C

LanguageSwitcher.Core/Models/ru.ngram
SHA-256 7D840D9DDBC151308821CC01D7CAAB5CD2F558ADDE286E411674A0E06D001773

LanguageSwitcher.Core/Models/ru.short.frequency
SHA-256 92196A32D96C2A8171E4F486432667B5B645789EC6E00404EC2DAFFB1CACF066

LanguageSwitcher.Tests/TestData/short-phrase-corpus.jsonl
SHA-256 F4282E91BDAE63F5FBE4621DF3EE9669607DDBD9B2E7933475ABD37F05C4F086
```
