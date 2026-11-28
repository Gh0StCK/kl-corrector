param(
    [Parameter(Mandatory = $true)]
    [string] $FrequencyLexiconPath,

    [Parameter(Mandatory = $true)]
    [string] $BaselineModelPath,

    [Parameter(Mandatory = $true)]
    [string] $OutputPath,

    [Parameter(Mandatory = $true)]
    [ValidateSet('English', 'Russian')]
    [string] $Language,

    [Parameter(Mandatory = $true)]
    [string] $CorpusName,

    [ValidateSet('Raw', 'SquareRoot', 'Logarithmic')]
    [string] $FrequencyTransform = 'Logarithmic',

    [ValidateRange(1, 65536)]
    [int] $BigramLimit = 192,

    [ValidateRange(1, 65536)]
    [int] $TrigramLimit = 256
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$resolvedFrequencyPath =
    (Resolve-Path -LiteralPath $FrequencyLexiconPath).Path
$resolvedBaselinePath =
    (Resolve-Path -LiteralPath $BaselineModelPath).Path
$wordPattern = switch ($Language) {
    'English' { '^[a-z]{3,}$' }
    'Russian' { '^[\u0430-\u044f\u0451]{3,}$' }
}

$bigrams = [System.Collections.Generic.Dictionary[string, double]]::new(
    [System.StringComparer]::Ordinal)
$trigrams = [System.Collections.Generic.Dictionary[string, double]]::new(
    [System.StringComparer]::Ordinal)

function Add-NGrams {
    param(
        [string] $Word,
        [int] $Size,
        [double] $Contribution,
        [System.Collections.Generic.Dictionary[string, double]] $Counts
    )

    for ($index = 0; $index -le $Word.Length - $Size; $index++) {
        $ngram = $Word.Substring($index, $Size)
        $current = 0.0
        $Counts.TryGetValue($ngram, [ref] $current) | Out-Null
        $Counts[$ngram] = $current + $Contribution
    }
}

foreach ($line in [System.IO.File]::ReadLines($resolvedFrequencyPath)) {
    $trimmed = $line.Trim()
    if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) {
        continue
    }

    $separator = $trimmed.IndexOf(' ')
    $frequency = 0.0
    if ($separator -le 0 -or
        -not [double]::TryParse(
            $trimmed.Substring($separator + 1),
            [System.Globalization.NumberStyles]::Float,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [ref] $frequency)) {
        throw "Invalid frequency entry: $line"
    }

    $word = $trimmed.Substring(0, $separator)
    if ($word -cnotmatch $wordPattern -or $frequency -le 0) {
        throw "Invalid $Language word or frequency: $line"
    }

    $contribution = switch ($FrequencyTransform) {
        'Raw' { $frequency }
        'SquareRoot' { [Math]::Sqrt($frequency) }
        'Logarithmic' { [Math]::Log(1 + $frequency) }
    }

    Add-NGrams $word 2 $contribution $bigrams
    Add-NGrams $word 3 $contribution $trigrams
}

$entries = [System.Collections.Generic.Dictionary[string, string]]::new(
    [System.StringComparer]::Ordinal)

foreach ($line in [System.IO.File]::ReadLines($resolvedBaselinePath)) {
    $trimmed = $line.Trim()
    if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) {
        continue
    }

    $separator = $trimmed.IndexOf(' ')
    if ($separator -le 0) {
        throw "Invalid baseline n-gram entry: $line"
    }

    $entries[$trimmed.Substring(0, $separator)] =
        $trimmed.Substring($separator + 1).Trim()
}

$baselineCount = $entries.Count

function Add-TopNGrams {
    param(
        [System.Collections.Generic.Dictionary[string, double]] $Counts,
        [int] $Limit
    )

    $maximum = ($Counts.Values | Measure-Object -Maximum).Maximum
    $selected = $Counts.GetEnumerator() |
        Sort-Object -Property `
            @{ Expression = 'Value'; Descending = $true },
            @{ Expression = 'Key'; Descending = $false } |
        Select-Object -First $Limit

    foreach ($entry in $selected) {
        if ($entries.ContainsKey($entry.Key)) {
            continue
        }

        $weight = 100 * $entry.Value / $maximum
        $entries[$entry.Key] = $weight.ToString(
            '0.######',
            [System.Globalization.CultureInfo]::InvariantCulture)
    }
}

Add-TopNGrams $bigrams $BigramLimit
Add-TopNGrams $trigrams $TrigramLimit

$outputDirectory = Split-Path -Parent $OutputPath
if ($outputDirectory) {
    [System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("# Language Switcher $Language n-gram model v2")
$lines.Add("# Extended from the preserved v1 model and $CorpusName frequencies.")
$lines.Add('# Source: Leipzig Corpora Collection')
$lines.Add('# License: CC BY 4.0')
$lines.Add(
    "# Configuration: transform=$FrequencyTransform; " +
    "top bigrams=$BigramLimit; top trigrams=$TrigramLimit.")
$lines.Add("# Baseline entries: $baselineCount; total entries: $($entries.Count).")

foreach ($entry in $entries.GetEnumerator() |
         Sort-Object -Property `
             @{ Expression = { $_.Key.Length }; Descending = $false },
             @{ Expression = 'Key'; Descending = $false }) {
    $lines.Add("$($entry.Key) $($entry.Value)")
}

[System.IO.File]::WriteAllLines(
    $OutputPath,
    $lines,
    [System.Text.UTF8Encoding]::new($false))

Write-Output (
    "Created {0}: {1} baseline + {2} new = {3} entries." -f
    $OutputPath,
    $baselineCount,
    ($entries.Count - $baselineCount),
    $entries.Count)
