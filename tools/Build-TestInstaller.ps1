param(
    [string]$Configuration = "Release",
    [string]$RuntimeIdentifier = "win-x64",
    [string]$InnoCompilerPath,
    [System.Security.Cryptography.RSA]$UpdateSigningKey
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
    "publish\KL-Corrector-$RuntimeIdentifier"
$installerDirectory = Join-Path $artifactsRoot "installer"
$publishKeyArgs = @()
if ($null -ne $UpdateSigningKey) {
    if ($PSVersionTable.PSVersion -lt [version]'7.2') {
        throw 'A signed update build requires PowerShell 7.2 or later.'
    }
    if ($Configuration -ne 'Release' -or $RuntimeIdentifier -ne 'win-x64' -or $UpdateSigningKey.KeySize -lt 3072) {
        throw 'Signed updates require Release, win-x64 and an RSA key of at least 3072 bits.'
    }

    # Fail before touching artifacts if the supplied key only contains the public part.
    $probe = [System.Text.Encoding]::UTF8.GetBytes('KL Corrector update signing preflight')
    try {
        $null = $UpdateSigningKey.SignData($probe,
            [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    }
    catch {
        throw 'A usable private update signing key is required. No artifacts have been changed.'
    }
    $publicKey = [Convert]::ToBase64String($UpdateSigningKey.ExportSubjectPublicKeyInfo())
    $publishKeyArgs += "-p:KLUpdatePublicKey=$publicKey"
    $publishDirectory = Join-Path $artifactsRoot "publish\KL-Corrector-$RuntimeIdentifier-signed\$version"
    $installerDirectory = Join-Path $installerDirectory $version
}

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
$hashProvider = [System.Security.Cryptography.SHA256]::Create()
try {
    $rootBytes = [System.Text.Encoding]::UTF8.GetBytes($repositoryRoot.ToUpperInvariant())
    $rootId = [BitConverter]::ToString($hashProvider.ComputeHash($rootBytes)).Replace('-', '')
}
finally { $hashProvider.Dispose() }

$buildMutex = [System.Threading.Mutex]::new($false, 'Local\KL-Corrector.InstallerBuild.' + $rootId)
$ownsBuildMutex = $false
try {
    try { $ownsBuildMutex = $buildMutex.WaitOne(0) }
    catch [System.Threading.AbandonedMutexException] { $ownsBuildMutex = $true }
    if (-not $ownsBuildMutex) { throw 'Another installer build is already running for this workspace.' }

    $manifestPath = $null
    if ($null -ne $UpdateSigningKey) {
        $manifestPath = Join-Path $installerDirectory 'KL-Corrector-update.json'
        if (Test-Path -LiteralPath $manifestPath) {
            throw 'A signed manifest already exists for this version. Use a new version for a new signed installer.'
        }
    }

    if (Test-Path -LiteralPath $publishDirectory) {
        if ($null -ne $UpdateSigningKey) {
            throw "Signed staging already exists: $publishDirectory"
        }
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
        -p:Deterministic=true `
        @publishKeyArgs
    if ($LASTEXITCODE -ne 0) {
        throw "The publish build failed."
    }

    $applicationPath = Join-Path `
        $publishDirectory `
        "KL-Corrector.exe"
    if (-not (Test-Path -LiteralPath $applicationPath)) {
        throw "KL-Corrector.exe is missing from the publish output."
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

    if ($null -ne $manifestPath) {
        $manifest = & (Join-Path $PSScriptRoot 'New-ReleaseUpdateManifest.ps1') `
            -InstallerPath $installerPath -SigningKey $UpdateSigningKey -SupportsSilentUpdate
        $manifest | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    }

    [pscustomobject]@{
        Version = $version
        Installer = $installerPath
        Sha256 = $hash
        Checksum = $checksumPath
        Manifest = $manifestPath
        PublishDirectory = $publishDirectory
    }
}
finally {
    if ($ownsBuildMutex) { $buildMutex.ReleaseMutex() }
    $buildMutex.Dispose()
}
