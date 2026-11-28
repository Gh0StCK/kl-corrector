Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$generatorPath = Join-Path $PSScriptRoot 'Build-NGramModelFromFrequencyLexicon.ps1'
$modelsDirectory = Join-Path $repositoryRoot 'LanguageSwitcher.Core\Models'
$baselinesDirectory = Join-Path $PSScriptRoot 'NGramBaselines'

& $generatorPath `
    -FrequencyLexiconPath (Join-Path $modelsDirectory 'en.frequency') `
    -BaselineModelPath (Join-Path $baselinesDirectory 'en.ngram.v1') `
    -OutputPath (Join-Path $modelsDirectory 'en.ngram') `
    -Language English `
    -CorpusName eng_news_2024_100K

& $generatorPath `
    -FrequencyLexiconPath (Join-Path $modelsDirectory 'ru.frequency') `
    -BaselineModelPath (Join-Path $baselinesDirectory 'ru.ngram.v1') `
    -OutputPath (Join-Path $modelsDirectory 'ru.ngram') `
    -Language Russian `
    -CorpusName rus_news_2024_100K
