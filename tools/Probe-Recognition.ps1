[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Token,

    [ValidateSet('none', 'ru', 'en')]
    [string]$Context = 'none'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'LanguageSwitcher.Tests\LanguageSwitcher.Tests.csproj'

dotnet run `
    --project $project `
    --no-restore `
    -- --probe $Token --context $Context
exit $LASTEXITCODE
