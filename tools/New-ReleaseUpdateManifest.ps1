#Requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][System.Security.Cryptography.RSA]$SigningKey,
    [switch]$SupportsSilentUpdate
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$installer = Get-Item -LiteralPath $InstallerPath
if ($installer -isnot [IO.FileInfo] -or
    $installer.Name -cnotmatch '^KL-Corrector-((?:0|[1-9][0-9]{0,9})(?:\.(?:0|[1-9][0-9]{0,9})){2}(?:-beta\.(?:0|[1-9][0-9]{0,9}))?)-win-x64-setup\.exe$') {
    throw 'Invalid KL Corrector installer name.'
}
$version = $Matches[1]
if ($SigningKey.KeySize -lt 3072) { throw 'RSA key must be at least 3072 bits.' }

$inputFile = [IO.File]::Open($installer.FullName, 'Open', 'Read', 'Read')
try {
    if ($inputFile.Length -le 0 -or $inputFile.Length -gt 128MB) { throw 'Installer size is outside the update limit.' }
    $payload = [ordered]@{
        Version = $version
        Installer = $installer.Name
        Size = $inputFile.Length
        Sha256 = (Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash
    }
}
finally { $inputFile.Dispose() }

if ($SupportsSilentUpdate) { $payload['SilentUpdateProtocol'] = 1 }

$bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
$signature = $SigningKey.SignData($bytes,
    [Security.Cryptography.HashAlgorithmName]::SHA256,
    [Security.Cryptography.RSASignaturePadding]::Pkcs1)
[ordered]@{
    Payload = [Convert]::ToBase64String($bytes)
    Signature = [Convert]::ToBase64String($signature)
} | ConvertTo-Json -Compress
