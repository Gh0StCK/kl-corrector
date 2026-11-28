[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'Test-LanguageSwitcher.ps1'
$routingState = @{
    Calls = [System.Collections.Generic.List[object]]::new()
    BuildExitCode = 0
    RunExitCode = 0
}

# Replace only the external CLI. Execute the real wrapper and inspect its
# command boundary; this test never builds or launches the application.
function dotnet {
    $commandArguments = @($args)
    $routingState.Calls.Add($commandArguments)
    $global:LASTEXITCODE = if ($commandArguments[0] -eq 'build') {
        $routingState.BuildExitCode
    } else {
        $routingState.RunExitCode
    }
}
Set-Item Function:dotnet -Value (${function:dotnet}.GetNewClosure())

function Assert-Routing {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Invoke-RoutingCase {
    param(
        [string]$Name,
        [hashtable]$Parameters,
        [string]$Property,
        [string[]]$ExpectedRunnerArguments,
        [int]$BuildFailure = 0,
        [int]$RunFailure = 0
    )

    $script:routingState.Calls.Clear()
    $script:routingState.BuildExitCode = $BuildFailure
    $script:routingState.RunExitCode = $RunFailure
    $global:LASTEXITCODE = 0
    & $runner @Parameters 6>$null
    $actualExitCode = $LASTEXITCODE

    $skipBuild = $Parameters.ContainsKey('NoBuild') -and $Parameters.NoBuild
    $expectedCount = if ($skipBuild -or $BuildFailure -ne 0) { 1 } else { 2 }
    Assert-Routing ($script:routingState.Calls.Count -eq $expectedCount) "$Name command count"
    foreach ($command in $script:routingState.Calls) {
        Assert-Routing (@($command | Where-Object { $_ -like '-p:EnableDirectKeyboardInjection=*' }).Count -eq 1) "$Name variant property count"
        Assert-Routing ($command -contains $Property) "$Name selected variant"
        Assert-Routing ($command -contains '--no-restore') "$Name must not restore"
    }

    if (-not $skipBuild) {
        Assert-Routing ($script:routingState.Calls[0][0] -eq 'build') "$Name build ordering"
    }
    if ($BuildFailure -ne 0) {
        Assert-Routing ($actualExitCode -eq $BuildFailure) "$Name failed build exit code"
        Assert-Routing (@($script:routingState.Calls | Where-Object { $_[0] -eq 'run' }).Count -eq 0) "$Name must not run after failed build"
    } else {
        $run = $script:routingState.Calls[$script:routingState.Calls.Count - 1]
        Assert-Routing ($run[0] -eq 'run') "$Name run command"
        Assert-Routing ($run -contains '--no-build') "$Name must not rebuild on run"
        # PowerShell consumes bare -- for a function double, unlike a native
        # executable. Check the application argument suffix here; actual CLI
        # dispatch is verified separately on already-built test binaries.
        $applicationStart = $run.Count - $ExpectedRunnerArguments.Count
        Assert-Routing ($applicationStart -gt [Array]::IndexOf($run, $Property)) "$Name MSBuild property before runner arguments"
        $actualRunnerArguments = @($run | Select-Object -Skip $applicationStart)
        Assert-Routing (($actualRunnerArguments -join '|') -eq ($ExpectedRunnerArguments -join '|')) "$Name runner arguments"
        Assert-Routing ($actualExitCode -eq $RunFailure) "$Name run exit code"
    }
    Write-Host "PASS $Name"
}

Invoke-RoutingCase 'Standard build and run' @{
    Mode = 'Quick'; Filter = 'word with spaces'; Timings = $true
} '-p:EnableDirectKeyboardInjection=true' @('--quick', '--filter', 'word with spaces', '--timings')
Invoke-RoutingCase 'Direct build and run' @{
    Mode = 'Input'; DirectInput = $true
} '-p:EnableDirectKeyboardInjection=true' @('--group', 'input')
Invoke-RoutingCase 'Standard without build' @{
    Mode = 'UI'; NoBuild = $true
} '-p:EnableDirectKeyboardInjection=true' @('--group', 'ui')
Invoke-RoutingCase 'Direct without build' @{
    Mode = 'Input'; NoBuild = $true; DirectInput = $true
} '-p:EnableDirectKeyboardInjection=true' @('--group', 'input')
Invoke-RoutingCase 'Legacy clipboard build and run' @{
    Mode = 'Input'; ClipboardInput = $true
} '-p:EnableDirectKeyboardInjection=false' @('--group', 'input')
Invoke-RoutingCase 'Legacy clipboard without build' @{
    Mode = 'Input'; NoBuild = $true; ClipboardInput = $true
} '-p:EnableDirectKeyboardInjection=false' @('--group', 'input')
Invoke-RoutingCase 'Failed build stops run' @{
    Mode = 'Quick'; DirectInput = $true
} '-p:EnableDirectKeyboardInjection=true' @() -BuildFailure 23
Invoke-RoutingCase 'Failed run preserves exit code' @{
    Mode = 'Quick'; NoBuild = $true
} '-p:EnableDirectKeyboardInjection=true' @('--quick') -RunFailure 29

$routingState.Calls.Clear()
$conflictingVariantsRejected = $false
try {
    & $runner -DirectInput -ClipboardInput 6>$null
} catch {
    $conflictingVariantsRejected = $true
}
Assert-Routing $conflictingVariantsRejected 'Conflicting input variants must be rejected'
Assert-Routing ($routingState.Calls.Count -eq 0) 'Conflicting variants must not build or run'
Write-Host 'PASS Conflicting variants are rejected before build'

Write-Host 'Test runner routing: 9/9'
exit 0
