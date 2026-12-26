[CmdletBinding()]
param(
    [switch]$Live,
    [switch]$CompareBreak,
    [string]$Baseline,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'LanguageSwitcher.Tests/LanguageSwitcher.Tests.csproj'
$standard = Join-Path $root '.tmp/live-release-build/standard'
$experiment = Join-Path $root '.tmp/live-release-build/experimental'
if ($Live -and (Get-Process -Name KL-Corrector,LanguageSwitcher -ErrorAction SilentlyContinue)) {
    throw 'Close KL Corrector before live checks.'
}
$oldTemp = $env:TEMP
$oldTmp = $env:TMP

function Get-Runner([string]$OutputDir, [bool]$Experimental) {
    if (!$NoBuild) {
        $options = @('build', $project, '-c', 'Release', '--no-restore', '-v:q',
            "-p:EnableBreakSelection=$Experimental", '-p:EnableDirectKeyboardInjection=true')
        $options += "-p:BaseOutputPath=$OutputDir/"
        & dotnet @options | Out-Host
        if ($LASTEXITCODE) { throw 'Build failed.' }
    }
    $folder = Join-Path $OutputDir 'Release/net10.0-windows10.0.19041.0'
    $version = (Get-Item (Join-Path $folder 'KL-Corrector.dll')).VersionInfo.ProductVersion
    if ($version -notmatch 'direct-input' -or ($version -match 'break-selection') -ne $Experimental) {
        throw "Unexpected build: $version"
    }
    $dll = (Get-Item (Join-Path $folder 'LanguageSwitcher.Tests.dll')).FullName
    $json = & dotnet $dll --list-release-input
    if ($LASTEXITCODE -or !$json) { throw 'No test cases.' }
    [pscustomobject]@{ Dll=$dll; Version=$version; Plan=$json }
}

function Compare-Case($Previous, $Current) {
    if (!$Previous) { return 'NEW' }
    if ($Previous.Spec -cne $Current.Spec) { return 'CHANGED' }
    if ($Current.Status -in 'SKIP','NOT_RUN') { return 'INCOMPLETE' }
    if ($Previous.Status -eq 'PASS' -and $Current.Status -eq 'FAIL') { return 'REGRESSION' }
    if ($Previous.Status -eq 'FAIL' -and $Current.Status -eq 'PASS') { return 'FIXED' }
    if ($Previous.Status -eq $Current.Status) { return 'SAME' }
    return 'NEW_RESULT'
}

$runs = [ordered]@{ standard = Get-Runner $standard $true }
if ($CompareBreak) {
    $runs.legacy = Get-Runner $experiment $false
    if ($runs.standard.Plan -cne $runs.legacy.Plan) { throw 'Different test plans.' }
}
$cases = $runs.standard.Plan | ConvertFrom-Json
if (!$Live) {
    $cases | Format-Table Name,Layout,Delay,Expected
    Write-Host "$($cases.Count) cases per build. Preview only. Use -Live with an idle desktop."
    return
}
$previous = @{}
if ($Baseline) {
    foreach ($row in Import-Csv -LiteralPath $Baseline -Encoding UTF8) {
        if (!$row.Spec -or !$row.Status -or $previous.ContainsKey($row.Name)) { throw 'Invalid baseline.' }
        $previous[$row.Name] = $row
    }
}
$report = Join-Path $root ('.tmp/live-release/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$null = New-Item -ItemType Directory -Path $report
Write-Host "Reports: $report"
$failed = $false
try {
    $env:TEMP = $env:TMP = $report
    foreach ($key in $runs.Keys) {
        $runner = $runs[$key]
        $results = @{}
        Write-Host "$key $($runner.Version)"
        $code = -1
        try {
            & dotnet $runner.Dll --live-release-input | ForEach-Object {
                if ($_.StartsWith('RESULT ')) {
                    $item = $_.Substring(7) | ConvertFrom-Json
                    $results[$item.Name] = $item
                } else { Write-Host $_ }
            }
            $code = $LASTEXITCODE
        } finally {
            $rows = foreach ($case in $cases) {
                $item = $results[$case.Name]
                $status = if ($item) { $item.Status } else { 'NOT_RUN' }
                $row = [pscustomobject]@{
                    Name=$case.Name; Status=$status; Reason=$item.Reason
                    Spec=($case | ConvertTo-Json -Compress)
                    Expected=($case.Expected | ConvertTo-Json -Compress)
                    Actual=($item.Actual | ConvertTo-Json -Compress)
                    Selection=($item.Selection | ConvertTo-Json -Compress)
                    Copies=$item.Copies; Version=$runner.Version; Change=''
                }
                $row.Change = Compare-Case $previous[$case.Name] $row
                $row
            }
            $rows | Export-Csv -LiteralPath (Join-Path $report "$key.csv") -Encoding UTF8 -NoTypeInformation
            $bad = @($rows | Where-Object Status -ne 'PASS')
            $removed = @($previous.Keys | Where-Object { $_ -notin $cases.Name })
            if ($removed.Count) { Write-Warning "Removed cases: $($removed -join ', ')" }
            $rows | Where-Object { $_.Status -ne 'PASS' -or $_.Change -eq 'FIXED' } |
                Format-Table Name,Status,Change,Expected,Actual
            Write-Host "$key passed: $($rows.Count - $bad.Count)/$($rows.Count)"
            if ($bad.Count -or $code -or $removed.Count) { $failed = $true }
            $previous = @{}
            foreach ($row in $rows) { $previous[$row.Name] = $row }
        }
        if ($results.Count -ne $cases.Count) { throw 'Interrupted run. See NOT_RUN in report.' }
    }
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
if ($failed) { throw 'Live checks failed or incomplete. See reports.' }
