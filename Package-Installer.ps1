#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $envelope = Get-Content -Raw release/update.json | ConvertFrom-Json
    $config = Get-Content -Raw ReleaseSettings.json | ConvertFrom-Json
    $data = [Convert]::FromBase64String($envelope.Payload)
    $public = [Security.Cryptography.ECDsa]::Create()
    try {
        $public.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($config.PublicKey), [ref]$null)
        if (!$public.VerifyData($data,[Convert]::FromBase64String($envelope.Signature),[Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Invalid release signature.' }
    } finally { $public.Dispose() }
    $release = [Text.Encoding]::UTF8.GetString($data) | ConvertFrom-Json
    if ($release.Repository -cne $config.Repository -or (Get-FileHash release/Fawntastiq.exe).Hash -ne $release.Sha256) { throw 'Portable file does not match the signed release.' }
    $wix = './obj/installer-tools/wix.exe'
    if (!(Test-Path $wix)) {
        dotnet tool install wix --version 4.0.6 --tool-path obj/installer-tools
        if ($LASTEXITCODE) { throw 'Could not install the WiX packaging tool.' }
    }
    $version = [version]$release.Version
    $dest = 'release/Fawntastiq-Setup.msi'
    & $wix build Installer.wxs -arch x64 -d "AppVersion=$version" -intermediateFolder obj/installer -pdbtype none -o $dest
    if ($LASTEXITCODE) { throw 'MSI packaging failed.' }
    Get-FileHash $dest
} finally { Pop-Location }
