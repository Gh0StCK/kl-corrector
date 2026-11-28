[CmdletBinding()]
param(
    [ValidateSet(
        'Quick',
        'Full',
        'Recognition',
        'RecognitionAnalysis',
        'Input',
        'Settings',
        'UI',
        'Personalization',
        'Diagnostics')]
    [string]$Mode = 'Quick',

    [string]$Filter,

    [switch]$NoBuild,

    [switch]$Timings,

    [switch]$DirectInput,

    [switch]$ClipboardInput
)

$ErrorActionPreference = 'Stop'
if ($DirectInput -and $ClipboardInput)
{
    throw 'Choose either direct input or legacy clipboard input, not both.'
}
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'LanguageSwitcher.Tests\LanguageSwitcher.Tests.csproj'
$inputProperty = '-p:EnableDirectKeyboardInjection=' +
    (-not $ClipboardInput).ToString().ToLowerInvariant()
$inputVariant = if ($ClipboardInput) { 'legacy clipboard (diagnostic only)' } else { 'standard direct keyboard' }
Write-Host "Input variant: $inputVariant"

if (-not $NoBuild)
{
    dotnet build `
        $project `
        $inputProperty `
        --no-restore `
        --disable-build-servers `
        -m:1
    if ($LASTEXITCODE -ne 0)
    {
        exit $LASTEXITCODE
    }
}

$runnerArguments = @()
switch ($Mode)
{
    'Quick' { $runnerArguments += '--quick' }
    'Recognition' { $runnerArguments += @('--group', 'recognition-core') }
    'RecognitionAnalysis' { $runnerArguments += @('--group', 'recognition-analysis') }
    'Input' { $runnerArguments += @('--group', 'input') }
    'Settings' { $runnerArguments += @('--group', 'settings') }
    'UI' { $runnerArguments += @('--group', 'ui') }
    'Personalization' { $runnerArguments += @('--group', 'personalization') }
    'Diagnostics' { $runnerArguments += @('--group', 'diagnostics') }
}

if (-not [string]::IsNullOrWhiteSpace($Filter))
{
    $runnerArguments += @('--filter', $Filter)
}

if ($Timings)
{
    $runnerArguments += '--timings'
}

dotnet run `
    --project $project `
    --no-build `
    --no-restore `
    $inputProperty `
    -- @runnerArguments
exit $LASTEXITCODE
