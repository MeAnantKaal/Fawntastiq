#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Notes,
    [string]$Repository,
    [switch]$Publish,
    [switch]$Initialize,
    [string]$Backup,
    [string]$Restore
)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$state=Join-Path $env:LOCALAPPDATA 'DeskPairPublisher'
$keyFile=Join-Path $state 'release-key.dpapi'
$settings=Join-Path $PSScriptRoot 'ReleaseSettings.json'
$scope=[Security.Cryptography.DataProtectionScope]::CurrentUser
if(Test-Path -LiteralPath $settings){$config=Get-Content -Raw -LiteralPath $settings | ConvertFrom-Json}
if(!$Repository){$Repository=if($config){$config.Repository}else{'MeAnantKaal/Fawntastiq'}}
if($Repository -notmatch '^[a-zA-Z0-9-]+/[a-zA-Z0-9_-]+$'){throw 'Use owner/repository for -Repository.'}
if($Publish -and !(Get-Command gh -ErrorAction SilentlyContinue)){throw 'Install GitHub CLI and run gh auth login, or omit -Publish for manual upload.'}
$key=[Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $exists=Test-Path -LiteralPath $keyFile
    if($Restore -and $exists){throw 'A publisher key already exists. Restore only on a new Windows profile.'}
    if($exists){
        $raw=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile),$null,$scope)
        $used=0
        $key.ImportPkcs8PrivateKey($raw,[ref]$used)
        [Array]::Clear($raw)
    }elseif($Restore){
        $password=Read-Host 'Enter the backup password' -AsSecureString
        $plain=[Net.NetworkCredential]::new('',$password).Password
        $used=0
        $key.ImportEncryptedPkcs8PrivateKey($plain.ToCharArray(),[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Restore).Path),[ref]$used)
        $plain=$null
    }elseif(!$Initialize -or $config){throw 'Publisher key missing. Use -Restore with your encrypted backup. Never replace a published signing key.'}
    $public=[Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    if($config -and $public -cne $config.PublicKey){throw 'Key mismatch. This key cannot update existing installations.'}
    if(!$exists){
        [IO.Directory]::CreateDirectory($state)|Out-Null
        $secret=$key.ExportPkcs8PrivateKey()
        $protected=[Security.Cryptography.ProtectedData]::Protect($secret,$null,$scope)
        [Array]::Clear($secret)
        $file=[IO.File]::Open($keyFile,[IO.FileMode]::CreateNew)
        try{$file.Write($protected)}finally{$file.Dispose()}
    }
    if($Initialize){
        @{Repository=$Repository;PublicKey=$public} | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8NoBOM
        Write-Host "Configured github.com/$Repository. Signing key protected for this Windows user."
    }
    if($Backup){
        $password=Read-Host 'Choose a long backup password' -AsSecureString
        $confirm=Read-Host 'Repeat the password' -AsSecureString
        $plain=[Net.NetworkCredential]::new('',$password).Password
        if($plain.Length -lt 14 -or $plain -cne [Net.NetworkCredential]::new('',$confirm).Password){throw 'Passwords must match and have at least 14 characters.'}
        $pbe=[Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)
        $bytes=$key.ExportEncryptedPkcs8PrivateKey($plain.ToCharArray(),$pbe)
        $plain=$null
        $file=[IO.File]::Open([IO.Path]::GetFullPath($Backup,$PSScriptRoot),[IO.FileMode]::CreateNew)
        try{$file.Write($bytes)}finally{$file.Dispose()}
        Write-Host 'Encrypted key backup created. Store it offline separately from its password.'
    }
    if(!$Version -and ($Initialize -or $Restore -or $Backup)){return}
    if(!$Initialize -and $Repository -cne $config.Repository){throw 'Use -Initialize to change the embedded repository before first distribution.'}
    $dir=Join-Path $PSScriptRoot 'release'
    $exe=Join-Path $dir 'Fawntastiq.exe'
    $manifest=Join-Path $dir 'update.json'
    $last=$null
    if(Test-Path $manifest){
        $old=Get-Content -LiteralPath $manifest -Raw|ConvertFrom-Json
        $last=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($old.Payload))|ConvertFrom-Json
    }
    if(!$Version){
        if($Publish){throw 'Choose a version explicitly before publishing.'}
        $Version=if($last){$last.Version}else{([xml](Get-Content -Raw Fawntastiq.csproj)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText}
    }
    if($Version -notmatch '^[1-9]\d{0,4}\.(0|[1-9]\d{0,4})(\.(0|[1-9]\d{0,4}))?$' -or [string]::IsNullOrWhiteSpace($Notes) -or $Notes.Length -gt 3000){throw 'Use a two- or three-part version and 1 to 3000 characters of release notes.'}
    if($last -and !$Initialize){
        $nextVersion=[version]($Version -replace '^(\d+\.\d+)$','$1.0')
        $lastVersion=[version]($last.Version -replace '^(\d+\.\d+)$','$1.0')
        if($nextVersion -lt $lastVersion){throw 'Cannot roll back an existing release during a routine rebuild.'}
    }
    dotnet publish Fawntastiq.csproj -c Release -r win-x64 --self-contained true "-p:Version=$Version" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:NuGetAudit=false -o $dir
    if($LASTEXITCODE -ne 0){throw 'Build failed. Do not publish.'}
    $build=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FilePrivatePart
    if($Publish -and $last -and $last.Version -eq $Version -and $build -le [int]$last.Build){throw 'Raise BuildNumber in Fawntastiq.csproj, or installed copies will not see this rebuild.'}
    $metadata=[ordered]@{Build=$build;Repository=$Repository;Version=$Version;Notes=$Notes;Size=(Get-Item $exe).Length;Sha256=(Get-FileHash $exe -Algorithm SHA256).Hash}
    $data=[Text.Encoding]::UTF8.GetBytes(($metadata|ConvertTo-Json -Compress))
    $signature=$key.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256)
    if(!$key.VerifyData($data,$signature,[Security.Cryptography.HashAlgorithmName]::SHA256)){throw 'Signing failed.'}
    @{Payload=[Convert]::ToBase64String($data);Signature=[Convert]::ToBase64String($signature)}|ConvertTo-Json -Compress|Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
    & ./Package-Installer.ps1
    $portable=Join-Path $dir 'Fawntastiq-Portable.exe'
    Copy-Item -LiteralPath $exe -Destination $portable -Force
    $setup=Join-Path $dir 'Fawntastiq-Setup.msi'
    Write-Host "Prepared v$Version. Release assets are $portable, $setup and $manifest"
    if($Publish){
        gh release create "v$Version" $portable $setup $manifest --repo $Repository --title "Fawntastiq $Version" --notes $Notes --latest
        if($LASTEXITCODE -ne 0){throw 'Check GitHub Releases for a draft or failed upload before retrying.'}
    }
}finally{if($key){$key.Dispose()}}


