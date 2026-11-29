param(
    [switch]$SkipFullTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$qualityRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $PSScriptRoot ".."))
$qualitySolution = Join-Path $qualityRoot "LanguageSwitcher.slnx"
$qualityTests = Join-Path `
    $qualityRoot `
    "LanguageSwitcher.Tests\LanguageSwitcher.Tests.csproj"

$runningWorkspaceApplications = @(
    Get-Process -Name "KL-Corrector", "LanguageSwitcher" -ErrorAction SilentlyContinue |
        Where-Object {
            -not [string]::IsNullOrWhiteSpace($_.Path) -and
            [System.IO.Path]::GetFullPath($_.Path).StartsWith(
                $qualityRoot +
                    [System.IO.Path]::DirectorySeparatorChar,
                [System.StringComparison]::OrdinalIgnoreCase)
        })
if ($runningWorkspaceApplications.Count -gt 0) {
    $runningIds =
        ($runningWorkspaceApplications.Id | Sort-Object) -join ", "
    throw "Close the workspace LanguageSwitcher instance before the " +
        "quality gate. Running process IDs: $runningIds."
}

function Invoke-QualityCommand {
    param(
        [Parameter(Mandatory)]
        [string]$Title,
        [Parameter(Mandatory)]
        [scriptblock]$Command
    )

    Write-Host ""
    Write-Host "== $Title ==" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Title failed with exit code $LASTEXITCODE."
    }
}

Push-Location $qualityRoot
try {
    Invoke-QualityCommand "Test runner routing" {
        & powershell -NoProfile -ExecutionPolicy Bypass -File `
            (Join-Path $PSScriptRoot "Test-TestRunnerRouting.ps1")
    }

    Invoke-QualityCommand "Debug build" {
        & dotnet build `
            $qualitySolution `
            --disable-build-servers `
            -m:1 `
            -p:TreatWarningsAsErrors=true
    }

    if (-not $SkipFullTests) {
        Invoke-QualityCommand "Full test suite" {
            & dotnet run --project $qualityTests --no-build
        }
    }

    Invoke-QualityCommand "Release build" {
        & dotnet build `
            $qualitySolution `
            -c Release `
            --disable-build-servers `
            -m:1 `
            -p:TreatWarningsAsErrors=true `
            -p:ContinuousIntegrationBuild=true
    }

    Invoke-QualityCommand "Formatting" {
        & dotnet format `
            $qualitySolution `
            --verify-no-changes `
            --no-restore
    }

    Invoke-QualityCommand "Warning analyzers" {
        & dotnet format `
            $qualitySolution `
            analyzers `
            --verify-no-changes `
            --severity warn `
            --no-restore
    }

    Write-Host ""
    Write-Host "== Test group coverage ==" -ForegroundColor Cyan
    $qualityTestList = & dotnet run `
        --project $qualityTests `
        --no-build `
        -- `
        --list
    if ($LASTEXITCODE -ne 0) {
        throw "Test list failed with exit code $LASTEXITCODE."
    }

    $qualityUngrouped = @(
        $qualityTestList |
            Where-Object { $_ -match '^\[other\]' })
    if ($qualityUngrouped.Count -gt 0) {
        $qualityUngrouped | ForEach-Object { Write-Host $_ }
        throw "$($qualityUngrouped.Count) tests have no profile group."
    }

    Write-Host "All tests belong to a profile group."

    Write-Host ""
    Write-Host "== Source and packaging policy ==" -ForegroundColor Cyan
    $qualityProjectFiles = Get-ChildItem `
        -Path $qualityRoot `
        -Filter *.csproj `
        -Recurse
    $qualityPackageReferences = @(
        $qualityProjectFiles |
            Select-String -Pattern '<PackageReference\b')
    if ($qualityPackageReferences.Count -gt 0) {
        throw "Unreviewed PackageReference items were found."
    }

    $qualitySourceFiles = Get-ChildItem `
        -Path (Join-Path $qualityRoot "LanguageSwitcher"), `
              (Join-Path $qualityRoot "LanguageSwitcher.Core") `
        -Filter *.cs `
        -Recurse |
            Where-Object {
                $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]'
            }
    $qualityTemporaryMarkers = @(
        $qualitySourceFiles |
            Select-String -Pattern `
                '\b(?:TODO|FIXME|HACK)\b|NotImplementedException')
    if ($qualityTemporaryMarkers.Count -gt 0) {
        $qualityTemporaryMarkers | ForEach-Object { Write-Host $_ }
        throw "Temporary implementation markers were found."
    }

    $qualityNetworkApis = @(
        $qualitySourceFiles |
            Select-String -Pattern `
                'System\.Net\.(?:Http|Sockets)|HttpClient|WebRequest|WebClient')

    # Approve the reviewed request implementation, not every future use of this file.
    # Public GitHub Releases feed and signed assets only; no credentials or arbitrary redirects.
    $approvedReleaseCheck = Join-Path $qualityRoot 'LanguageSwitcher\UpdateCheckService.cs'
    if (Test-Path -LiteralPath $approvedReleaseCheck -PathType Leaf) {
        $approvedReleaseCheckHash = 'F44EFBBF0CCF7273E2630736E8B8843516744F370F0207FBD31BB6E5341FA0B4'
        $releaseCheckSource = Get-Content -LiteralPath $approvedReleaseCheck -Raw -Encoding UTF8
        $releaseCheckBytes = [Text.Encoding]::UTF8.GetBytes($releaseCheckSource.Replace("`r`n", "`n"))
        $sourceHasher = [Security.Cryptography.SHA256]::Create()
        try {
            $releaseCheckHash = [BitConverter]::ToString($sourceHasher.ComputeHash($releaseCheckBytes)).Replace('-', '')
        }
        finally {
            $sourceHasher.Dispose()
        }
        if ($releaseCheckHash -ne $approvedReleaseCheckHash) {
            throw 'The approved GitHub release check changed. Review its network behavior before updating its fingerprint.'
        }
        $qualityNetworkApis = @(
            $qualityNetworkApis | Where-Object { $_.Path -ne $approvedReleaseCheck })
    }

    if ($qualityNetworkApis.Count -gt 0) {
        $qualityNetworkApis | ForEach-Object { Write-Host $_ }
        throw "Network APIs were found in the local-only application."
    }

    $qualityProjectPath = Join-Path `
        $qualityRoot `
        "LanguageSwitcher\LanguageSwitcher.csproj"
    [xml]$qualityProject = Get-Content `
        -LiteralPath $qualityProjectPath `
        -Encoding utf8
    $qualityVersion = [string]$qualityProject.Project.PropertyGroup.Version
    $qualityInstallerText = Get-Content `
        -LiteralPath (Join-Path `
            $qualityRoot `
            "installer\LanguageSwitcher.iss") `
        -Raw
    $qualityReadmeText = Get-Content `
        -LiteralPath (Join-Path $qualityRoot "README.md") `
        -Raw
    if ($qualityInstallerText -notmatch
        [regex]::Escape("#define MyAppVersion `"$qualityVersion`"")) {
        throw "Installer default version does not match the application."
    }

    if ($qualityReadmeText -notmatch
        [regex]::Escape("**$qualityVersion**")) {
        throw "README version does not match the application."
    }

    $qualityNoticesPath = Join-Path `
        $qualityRoot `
        "THIRD-PARTY-NOTICES.md"
    if (-not (Test-Path -LiteralPath $qualityNoticesPath)) {
        throw "THIRD-PARTY-NOTICES.md is missing."
    }

    $qualityInstallerRequirements = @(
        'AppId={{5BF952C9-9D54-45AB-8A7B-5ED7103907C2}',
        'PrivilegesRequired=lowest',
        'RestartApplications=no',
        'Excludes: "*.pdb"',
        'RegDeleteValue('
    )
    foreach ($qualityRequirement in $qualityInstallerRequirements) {
        if ($qualityInstallerText -notmatch
            [regex]::Escape($qualityRequirement)) {
            throw "Installer safety requirement is missing: $qualityRequirement"
        }
    }

    $qualityBuildInstallerText = Get-Content `
        -LiteralPath (Join-Path `
            $qualityRoot `
            "tools\Build-TestInstaller.ps1") `
        -Raw
    $qualityBuildRequirements = @(
        '--self-contained true',
        '-p:PublishTrimmed=false',
        'Get-FileHash',
        '-Algorithm SHA256'
    )
    foreach ($qualityRequirement in $qualityBuildRequirements) {
        if ($qualityBuildInstallerText -notmatch
            [regex]::Escape($qualityRequirement)) {
            throw "Installer build requirement is missing: $qualityRequirement"
        }
    }

    $qualityNoticesText = Get-Content `
        -LiteralPath $qualityNoticesPath `
        -Raw
    $qualityLicensedModels = @(
        "tools\NGramBaselines\en.ngram.v1",
        "tools\NGramBaselines\ru.ngram.v1",
        "LanguageSwitcher.Core\Models\en.ngram",
        "LanguageSwitcher.Core\Models\ru.ngram",
        "LanguageSwitcher.Core\Models\ru.short.frequency",
        "LanguageSwitcher.Tests\TestData\short-phrase-corpus.jsonl"
    )
    foreach ($qualityModel in $qualityLicensedModels) {
        $qualityModelPath = Join-Path $qualityRoot $qualityModel
        if (-not (Test-Path -LiteralPath $qualityModelPath)) {
            throw "Licensed recognition model is missing: $qualityModel"
        }

        $qualityModelHash = (Get-FileHash `
            -LiteralPath $qualityModelPath `
            -Algorithm SHA256).Hash
        if ($qualityNoticesText -notmatch
            [regex]::Escape($qualityModelHash)) {
            throw "Licensed recognition model hash is undocumented: $qualityModel"
        }
    }

    Write-Host "Source and packaging policy passed."
    Write-Host ""
    Write-Host "Product quality gate passed." -ForegroundColor Green
}
finally {
    Pop-Location
}
