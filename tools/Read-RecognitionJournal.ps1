param(
    [string]$Directory = (Join-Path $env:APPDATA 'LanguageSwitcher\logs\recognition'),
    [datetimeoffset]$Since = ([datetimeoffset]::Now.AddDays(-30)),
    [ValidateRange(1, 200)][int]$Top = 30
)

# Local, read-only analysis. The output contains private diagnostic words;
# nothing is uploaded and no source files are changed.
$ErrorActionPreference = 'Stop'
$entries = [System.Collections.Generic.List[object]]::new()
$invalidLines = 0
if (Test-Path -LiteralPath $Directory -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $Directory -Filter 'recognition-*.jsonl' -File) {
        $stream = [System.IO.File]::Open($file.FullName,
            [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read,
            [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        $reader = [System.IO.StreamReader]::new($stream)
        try {
            while ($null -ne ($line = $reader.ReadLine())) {
                try {
                    $entry = $line | ConvertFrom-Json
                    if ($entry.schemaVersion -ne 1) { $invalidLines++; continue }
                    if ([datetimeoffset]$entry.timestamp -ge $Since) {
                        $entries.Add($entry)
                    }
                }
                catch { $invalidLines++ }
            }
        }
        finally { $reader.Dispose() }
    }
}

if ($entries.Count -eq 0) {
    Write-Output "No word-journal entries in this period. Invalid/incomplete lines: $invalidLines"
    return
}

$analyses = @($entries | Where-Object event -eq 'Analysis')
$reviews = @($analyses | Where-Object {
    $_.details.action -ne 'Convert' -and $null -ne $_.details.token
})
$sent = @($entries | Where-Object {
    $_.event -in @('AutomaticCorrectionCompleted', 'ManualCorrectionCompleted',
        'SelectionCorrectionCompleted', 'AutomaticCorrectionUndoCompleted')
})
$health = @($entries | Group-Object sessionId | ForEach-Object {
    [pscustomobject]@{
        Dropped = ($_.Group | Measure-Object droppedEntries -Maximum).Maximum
        SampledOut = ($_.Group | ForEach-Object {
            if ($null -ne $_.sampledOutCandidates) {
                [long]$_.sampledOutCandidates
            }
            else { 0L }
        } | Measure-Object -Maximum).Maximum
        WriteErrors = ($_.Group | Measure-Object writeErrors -Maximum).Maximum
        PrunedFiles = ($_.Group | Measure-Object prunedFiles -Maximum).Maximum
    }
})
[pscustomobject]@{
    FirstEntry = ($entries | Sort-Object { [datetimeoffset]$_.timestamp } | Select-Object -First 1).timestamp
    LastEntry = ($entries | Sort-Object { [datetimeoffset]$_.timestamp } | Select-Object -Last 1).timestamp
    Sessions = @($entries | Group-Object sessionId).Count
    Entries = $entries.Count
    UnconfirmedCandidateSamples = $reviews.Count
    MixedAlphabetExamples = @($analyses | Where-Object { $_.details.classification -eq 'MixedAlphabet' }).Count
    ManualCorrections = @($entries | Where-Object event -eq 'ManualCorrectionCompleted').Count
    AutomaticUndos = @($entries | Where-Object event -eq 'AutomaticCorrectionUndoCompleted').Count
    UserReportedVisualMismatches = @($entries | Where-Object event -eq 'AutomaticCorrectionReported').Count
    PossibleRecognitionMisses = @($entries | Where-Object {
        $_.event -eq 'ManualCorrectionCompleted' -and $_.details.possibleRecognitionMiss -eq $true
    }).Count
    FailedOrSkippedOperations = @($entries | Where-Object { $_.event -match '(Failed|Skipped)$' }).Count
    RecordedCorrectionOutcomes = $sent.Count
    VisuallyVerified = @($sent | Where-Object { $_.details.actualResultVerified -eq $true }).Count
    BufferResets = @($entries | Where-Object event -eq 'BufferReset').Count
    UnconfirmedCandidatesSampledOut = ($health | Measure-Object SampledOut -Sum).Sum
    DroppedEntries = ($health | Measure-Object Dropped -Sum).Sum
    WriteErrors = ($health | Measure-Object WriteErrors -Sum).Sum
    PrunedFiles = ($health | Measure-Object PrunedFiles -Sum).Sum
    InvalidOrIncompleteLines = $invalidLines
} | Format-List

Write-Output 'DECISION REASONS (not confirmed recognition errors)'
$analyses | Group-Object { $_.details.reason } |
    Sort-Object Count -Descending | Select-Object Count, Name | Format-Table -AutoSize

Write-Output 'REPORTED VISUAL INCIDENT TYPES (user report, not a field snapshot)'
$entries | Where-Object event -eq 'AutomaticCorrectionReported' |
    Group-Object { if ($_.details.incidentKind) { $_.details.incidentKind } else { 'LegacyUnspecified' } } |
    Select-Object Count, Name | Format-Table -AutoSize

Write-Output 'MANUAL CORRECTIONS LINKED TO PRIOR DECISIONS (possible misses, not confirmed errors)'
$analysisByInput = @{}
foreach ($analysis in $analyses) {
    if ($null -ne $analysis.inputId) {
        $analysisByInput["$($analysis.sessionId)|$($analysis.inputId)"] = $analysis
    }
}
$entries | Where-Object {
    $_.event -eq 'ManualCorrectionCompleted' -and $_.details.possibleRecognitionMiss -eq $true
} | Select-Object -Last $Top | ForEach-Object {
    $previous = $analysisByInput["$($_.sessionId)|$($_.details.relatedInputId)"]
    [pscustomobject]@{
        Word = $previous.details.token
        PriorAction = $previous.details.action
        PriorReason = $previous.details.reason
        Application = $_.application
        AnalysisMicroseconds = $previous.details.analysisMicroseconds
    }
} | Format-Table -AutoSize

Write-Output 'UNCONFIRMED CANDIDATE SAMPLE (Keep/Ambiguous does not mean an error)'
$reviews | Group-Object {
    @($_.details.token, $_.details.replacementCore, $_.details.reason,
        $_.details.preferredLanguage, $_.application) -join [char]31
} | Sort-Object Count -Descending | Select-Object -First $Top | ForEach-Object {
    $sample = $_.Group[-1]
    [pscustomobject]@{
        Count = $_.Count
        Token = $sample.details.token
        Candidate = $sample.details.replacementCore
        Reason = $sample.details.reason
        Context = $sample.details.preferredLanguage
        Application = $sample.application
    }
} | Format-Table -AutoSize -Wrap

Write-Output 'RECENT CORRECTION TRACES (expected text, not observed screen contents)'
$outcomesByInput = [System.Collections.Generic.Dictionary[string, System.Collections.Generic.List[object]]]::new()
foreach ($entry in $entries) {
    if ($null -eq $entry.inputId -or
        $entry.event -notmatch '(Completed|Skipped|Failed|Reported)$') { continue }
    $key = "$($entry.sessionId)|$($entry.inputId)"
    if (-not $outcomesByInput.ContainsKey($key)) {
        $outcomesByInput[$key] = [System.Collections.Generic.List[object]]::new()
    }
    $outcomesByInput[$key].Add($entry)
}
$entries | Where-Object event -eq 'ReplacementPlanned' |
    Sort-Object { [datetimeoffset]$_.timestamp } -Descending |
    Select-Object -First $Top | ForEach-Object {
        $planned = $_
        $key = "$($planned.sessionId)|$($planned.inputId)"
        $outcomes = @(if ($null -ne $planned.inputId -and $outcomesByInput.ContainsKey($key)) {
            $outcomesByInput[$key].ToArray()
        })
        $transaction = $outcomes | Where-Object {
            $null -ne $_.details.transactionPath
        } | Select-Object -Last 1
        [pscustomobject]@{
            Time = $planned.timestamp
            Kind = $planned.details.kind
            Original = $planned.details.original
            IntendedReplacement = $planned.details.replacement
            SelectedPositions = $planned.details.charactersToReplace
            Application = $planned.application
            Outcome = if ($outcomes.Count) { ($outcomes.event -join ', ') } else { 'No recorded outcome' }
            TransactionPath = $transaction.details.transactionPath
            FailureStage = $transaction.details.failureStage
            PacketAccepted = $transaction.details.inputPacketAccepted
            DeferredEvents = $transaction.details.deferredEventCount
            ElapsedMicroseconds = $transaction.details.elapsedMicroseconds
        }
    } | Format-Table -Property Time, Kind, Original, IntendedReplacement,
        SelectedPositions, Application, Outcome, TransactionPath, FailureStage,
        PacketAccepted, DeferredEvents, ElapsedMicroseconds -AutoSize -Wrap

Write-Output 'EXCEPTIONAL BUFFER RESET CAUSES'
$entries | Where-Object event -eq 'BufferReset' |
    Group-Object { $_.details.reason } | Sort-Object Count -Descending |
    Select-Object Count, Name | Format-Table -AutoSize
