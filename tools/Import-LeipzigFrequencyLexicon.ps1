param(
    [Parameter(Mandatory = $true)]
    [string] $InputPath,

    [Parameter(Mandatory = $true)]
    [string] $OutputPath,

    [Parameter(Mandatory = $true)]
    [ValidateSet('English', 'Russian')]
    [string] $Language,

    [Parameter(Mandatory = $true)]
    [string] $CorpusName,

    [ValidateRange(1, [int]::MaxValue)]
    [int] $MinimumFrequency = 3,

    [ValidateRange(1, [int]::MaxValue)]
    [int] $MinimumLength = 3,

    [ValidateRange(1, [int]::MaxValue)]
    [int] $MaximumLength = [int]::MaxValue
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$resolvedInput = (Resolve-Path -LiteralPath $InputPath).Path
$wordPattern = switch ($Language) {
    'English' { '^[a-z]+$' }
    'Russian' { '^[\u0430-\u044f\u0451]+$' }
}

if ($MaximumLength -lt $MinimumLength) {
    throw 'MaximumLength must be greater than or equal to MinimumLength.'
}

$entries = [System.Collections.Generic.List[object]]::new()
$uniqueWords = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::Ordinal)

foreach ($line in [System.IO.File]::ReadLines($resolvedInput)) {
    $parts = $line.Split("`t")
    if ($parts.Count -ne 3) {
        throw "Invalid Leipzig word-list row: $line"
    }

    $word = $parts[1]
    $frequency = 0
    if (-not [int]::TryParse(
            $parts[2],
            [System.Globalization.NumberStyles]::Integer,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [ref] $frequency)) {
        throw "Invalid Leipzig frequency: $line"
    }

    if ($word -cnotmatch $wordPattern -or
        $word.Length -lt $MinimumLength -or
        $word.Length -gt $MaximumLength -or
        $frequency -lt $MinimumFrequency) {
        continue
    }

    if (-not $uniqueWords.Add($word)) {
        throw "Duplicate normalized word: $word"
    }

    $entries.Add([pscustomobject]@{
        Word = $word
        Frequency = $frequency
    })
}

if ($entries.Count -eq 0) {
    throw 'The filtered frequency lexicon is empty.'
}

$outputDirectory = Split-Path -Parent $OutputPath
if ($outputDirectory) {
    [System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('# Language Switcher frequency lexicon v1')
$lines.Add("# Derived from Leipzig Corpora Collection: $CorpusName")
$lines.Add('# Source: https://wortschatz.uni-leipzig.de/en/download')
$lines.Add('# License: CC BY 4.0')
$lengthDescription = if ($MaximumLength -eq [int]::MaxValue) {
    "length >= $MinimumLength"
}
elseif ($MinimumLength -eq $MaximumLength) {
    "length = $MinimumLength"
}
else {
    "length $MinimumLength-$MaximumLength"
}
$lines.Add(
    "# Changes: only lowercase alphabetic word forms with $lengthDescription;")
$lines.Add("#          minimum corpus frequency = $MinimumFrequency; sorted by word.")

foreach ($entry in $entries | Sort-Object Word) {
    $lines.Add("$($entry.Word) $($entry.Frequency)")
}

[System.IO.File]::WriteAllLines(
    $OutputPath,
    $lines,
    [System.Text.UTF8Encoding]::new($false))

Write-Output (
    "Created {0}: {1} entries from {2}." -f
    $OutputPath,
    $entries.Count,
    $CorpusName)
