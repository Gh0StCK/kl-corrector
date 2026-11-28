param(
    [string]$Configuration = "Release",
    [string]$RuntimeIdentifier = "win-x64",
    [string]$InnoCompilerPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repositoryRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $PSScriptRoot ".."))
$projectPath = Join-Path `
    $repositoryRoot `
    "LanguageSwitcher\LanguageSwitcher.csproj"
$installerScript = Join-Path `
    $repositoryRoot `
    "installer\LanguageSwitcher.iss"
$artifactsRoot = Join-Path $repositoryRoot "artifacts"

[xml]$project = Get-Content -LiteralPath $projectPath -Encoding utf8
$version = [string]$project.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "The project version is missing."
}

$fileVersion = $version.Split("-", 2)[0]
$publishDirectory = Join-Path `
    $artifactsRoot `
    "publish\LanguageSwitcher-$RuntimeIdentifier"
$installerDirectory = Join-Path $artifactsRoot "installer"

function Assert-ArtifactPath {
    param([string]$Path)

    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $fullArtifactsRoot = [System.IO.Path]::GetFullPath(
        $artifactsRoot + [System.IO.Path]::DirectorySeparatorChar)
    if (-not $fullPath.StartsWith(
            $fullArtifactsRoot,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Artifact path is outside the artifacts directory: $fullPath"
    }
}

Assert-ArtifactPath $publishDirectory
Assert-ArtifactPath $installerDirectory

if (Test-Path -LiteralPath $publishDirectory) {
    Remove-Item -LiteralPath $publishDirectory -Recurse -Force
}

New-Item -ItemType Directory -Path $publishDirectory -Force |
    Out-Null
New-Item -ItemType Directory -Path $installerDirectory -Force |
    Out-Null

& dotnet restore $projectPath `
    --runtime $RuntimeIdentifier `
    --disable-build-servers `
    -m:1 `
    --ignore-failed-sources `
    -p:SelfContained=true `
    -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) {
    throw "The runtime-specific restore failed."
}

& dotnet publish $projectPath `
    --configuration $Configuration `
    --runtime $RuntimeIdentifier `
    --disable-build-servers `
    -m:1 `
    --self-contained true `
    --no-restore `
    --output $publishDirectory `
    -p:PublishSingleFile=true `
    -p:PublishTrimmed=false `
    -p:PublishReadyToRun=false `
    -p:ContinuousIntegrationBuild=true `
    -p:Deterministic=true
if ($LASTEXITCODE -ne 0) {
    throw "The publish build failed."
}

$applicationPath = Join-Path `
    $publishDirectory `
    "LanguageSwitcher.exe"
if (-not (Test-Path -LiteralPath $applicationPath)) {
    throw "LanguageSwitcher.exe is missing from the publish output."
}

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath)) {
    $compilerCandidates = @(
        (Join-Path `
            $env:LOCALAPPDATA `
            "Programs\Inno Setup 6\ISCC.exe"),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    $InnoCompilerPath = $compilerCandidates |
        Where-Object { Test-Path -LiteralPath $_ } |
        Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath) -or
    -not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw "Inno Setup 6 compiler (ISCC.exe) was not found."
}

& $InnoCompilerPath `
    "/DMyAppVersion=$version" `
    "/DMyAppFileVersion=$fileVersion" `
    "/DMySourceDir=$publishDirectory" `
    "/DMyOutputDir=$installerDirectory" `
    $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "The installer build failed."
}

$installerPath = Join-Path `
    $installerDirectory `
    "KL-Corrector-$version-win-x64-setup.exe"
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "The installer compiler did not create the expected file."
}

$hash = (Get-FileHash `
        -LiteralPath $installerPath `
        -Algorithm SHA256).Hash.ToLowerInvariant()
$checksumPath = "$installerPath.sha256"
"$hash  $([System.IO.Path]::GetFileName($installerPath))" |
    Set-Content `
        -LiteralPath $checksumPath `
        -Encoding ascii

[pscustomobject]@{
    Version = $version
    Installer = $installerPath
    Sha256 = $hash
    Checksum = $checksumPath
    PublishDirectory = $publishDirectory
}
