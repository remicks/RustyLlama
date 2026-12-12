#Requires -Version 7
<#
Signs RustyLlama releases for in-app updates and publishes them.

The release workflow builds each release as a draft. This script runs on the maintainer's PC, where the private
signing key lives (never on GitHub). It checks the draft, signs its SHA256SUMS.txt, uploads SHA256SUMS.txt.sig and
publishes the release, which sends the Discord announcement. RustyLlama's in-app updater refuses any release whose
checksum list isn't signed with this key, so someone who takes over the GitHub account or the workflow still can't
push an update through the in-app updater.

  ./Sign-Release.ps1 -Version 1.2.3      Sign and publish the draft for that version.
  ./Sign-Release.ps1 -NoPublish          Sign and upload the signature, but leave the release as a draft.
  ./Sign-Release.ps1 -NewKey             Create the signing key (once). Writes a passphrase-encrypted backup to move offline.
  ./Sign-Release.ps1 -Restore <pem>      Load the key from a backup on a new or rebuilt PC (asks for its passphrase).

The key is stored in %USERPROFILE%\.release-signing, encrypted with Windows DPAPI for the current Windows account,
in a folder only that account and SYSTEM can open. The backup that -NewKey writes is encrypted with a passphrase you
choose (AES-256, PBKDF2-SHA256), so the key is never on disk in plain text. Keep the passphrase apart from the backup.
Nothing secret is printed or written to this repository.
#>
[CmdletBinding(DefaultParameterSetName = 'Sign')]
param(
    [Parameter(ParameterSetName = 'Sign', Mandatory)][string]$Version,
    [Parameter(ParameterSetName = 'Sign')][switch]$NoPublish,
    [Parameter(ParameterSetName = 'NewKey', Mandatory)][switch]$NewKey,
    [Parameter(ParameterSetName = 'Restore', Mandatory)][string]$Restore
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Security

# --- Per-app settings ---
$Repo = 'remicks/RustyLlama'
$KeyName = 'RustyLlama'
$SourceKeyFile = Join-Path $PSScriptRoot 'RustyLlama.Core\UpdateSignature.cs'
$Branch = 'main'
# -------------------------
$KeyFolder = Join-Path $HOME '.release-signing'
$KeyFile = Join-Path $KeyFolder "$KeyName.key"
$BackupFile = Join-Path $KeyFolder "$KeyName-BACKUP-private-key.encrypted.pem"
# Older versions of this script wrote an unencrypted backup here.
$PlainBackupFile = Join-Path $KeyFolder "$KeyName-BACKUP-private-key.pem"
$Entropy = [Text.Encoding]::UTF8.GetBytes("$KeyName update signing v1")

# Must match Payload() in the app's UpdateSignature source file.
function Get-Payload([string]$Tag, [byte[]]$Sums) {
    $header = [Text.Encoding]::UTF8.GetBytes("$Repo update signature v1`n$Tag`n")
    return [byte[]]($header + $Sums)
}

function Get-SourcePublicKey {
    $text = Get-Content -LiteralPath $SourceKeyFile -Raw
    if ($text -notmatch 'PublicKey\s*=\s*"([A-Za-z0-9+/=]+)"') { throw "No public key found in $SourceKeyFile." }
    return $Matches[1]
}

# PowerShell can't pass the span arguments these .NET methods take, so a few lines of C# call them.
function Initialize-KeyBackup {
    if ('ReleaseSigning.KeyBackup' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Security.Cryptography;
namespace ReleaseSigning {
    public static class KeyBackup {
        public static string Export(ECDsa key, string passphrase) =>
            key.ExportEncryptedPkcs8PrivateKeyPem(passphrase.AsSpan(), new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600000));
        public static void Import(ECDsa key, string pem, string passphrase) => key.ImportFromEncryptedPem(pem.AsSpan(), passphrase.AsSpan());
    }
}
'@
}

function Read-Passphrase([string]$Prompt, [switch]$Confirm) {
    $first = [Net.NetworkCredential]::new('', (Read-Host $Prompt -AsSecureString)).Password
    if ($Confirm) {
        if ($first.Length -lt 12) { throw 'Use a passphrase of at least 12 characters. Nothing was saved.' }
        $second = [Net.NetworkCredential]::new('', (Read-Host 'Type the passphrase again' -AsSecureString)).Password
        if ($first -cne $second) { throw 'The passphrases do not match. Nothing was saved.' }
    }
    return $first
}

function Show-PlainBackupWarning {
    if (Test-Path -LiteralPath $PlainBackupFile) {
        Write-Warning "An unencrypted key backup is still on this PC: $PlainBackupFile. Anything running as this Windows account can read it. Make sure you have an offline copy (or an encrypted one), then delete it."
    }
}

function Protect-KeyFolder {
    New-Item -ItemType Directory -Force -Path $KeyFolder | Out-Null
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    icacls $KeyFolder /inheritance:r /grant:r "*${me}:(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the key folder.' }
}

function Save-Key([Security.Cryptography.ECDsa]$Key) {
    Protect-KeyFolder
    $pkcs8 = $Key.ExportPkcs8PrivateKey()
    try { [IO.File]::WriteAllBytes($KeyFile, [Security.Cryptography.ProtectedData]::Protect($pkcs8, $Entropy, 'CurrentUser')) }
    finally { [Array]::Clear($pkcs8, 0, $pkcs8.Length) }
}

function Open-Key {
    if (-not (Test-Path -LiteralPath $KeyFile)) { throw "No signing key at $KeyFile. Create one with -NewKey or load a backup with -Restore." }
    $pkcs8 = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($KeyFile), $Entropy, 'CurrentUser')
    try { $key = [Security.Cryptography.ECDsa]::Create(); $key.ImportPkcs8PrivateKey($pkcs8, [ref]$null) | Out-Null; return $key }
    finally { [Array]::Clear($pkcs8, 0, $pkcs8.Length) }
}

function Get-PublicKey([Security.Cryptography.ECDsa]$Key) { [Convert]::ToBase64String($Key.ExportSubjectPublicKeyInfo()) }

function Test-Signature([string]$PublicKey, [string]$Tag, [byte[]]$Sums, [string]$Signature) {
    $verifier = [Security.Cryptography.ECDsa]::Create()
    try {
        $verifier.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($PublicKey), [ref]$null) | Out-Null
        return $verifier.VerifyData((Get-Payload $Tag $Sums), [Convert]::FromBase64String($Signature.Trim()), 'SHA256', 'IeeeP1363FixedFieldConcatenation')
    } finally { $verifier.Dispose() }
}

if ($NewKey) {
    if (Test-Path -LiteralPath $KeyFile) { throw "A signing key already exists at $KeyFile. Replacing it would stop in-app updates for every installed copy, so this script won't do it." }
    Initialize-KeyBackup
    $passphrase = Read-Passphrase 'Passphrase for the key backup (at least 12 characters; keep it apart from the backup)' -Confirm
    $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        $backup = [ReleaseSigning.KeyBackup]::Export($key, $passphrase)
        Save-Key $key
        [IO.File]::WriteAllText($BackupFile, $backup + "`n")
        Write-Output "Signing key saved (DPAPI, this Windows account only): $KeyFile"
        Write-Output "Passphrase-encrypted backup to move offline, then delete from this PC: $BackupFile"
        Write-Output "Public key for ${SourceKeyFile}: $(Get-PublicKey $key)"
    } finally { $key.Dispose() }
    return
}

if ($Restore) {
    if (Test-Path -LiteralPath $KeyFile) { throw "A signing key already exists at $KeyFile." }
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $pem = Get-Content -LiteralPath $Restore -Raw
        if ($pem -match '-----BEGIN ENCRYPTED PRIVATE KEY-----') { Initialize-KeyBackup; [ReleaseSigning.KeyBackup]::Import($key, $pem, (Read-Passphrase 'Passphrase of the key backup')) }
        else { $key.ImportFromPem($pem) } # backups from older versions of this script are not encrypted
        if ((Get-PublicKey $key) -ne (Get-SourcePublicKey)) { throw 'This backup does not match the public key built into the app. Nothing was saved.' }
        Save-Key $key
        Write-Output "Signing key restored to $KeyFile. You can move the backup offline again."
        Show-PlainBackupWarning
    } finally { $key.Dispose() }
    return
}

# --- Sign and publish a draft release ---
Show-PlainBackupWarning
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Unsupported version '$Version'." }
$tag = "v$Version"

Push-Location $PSScriptRoot
try {
    git fetch -q origin $Branch; if ($LASTEXITCODE -ne 0) { throw 'git fetch failed.' }
    $head = (git rev-parse HEAD).Trim(); $remote = (git rev-parse "origin/$Branch").Trim()
    if (git status --porcelain --untracked-files=no) { throw "The working tree has uncommitted changes. Sign only from a clean checkout of $Branch." }
    if ($head -ne $remote) { throw "This checkout ($head) isn't origin/$Branch ($remote)." }
} finally { Pop-Location }

$release = gh release view $tag --repo $Repo --json isDraft,tagName,targetCommitish,assets | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $release) { throw "No release $tag found. Wait for the release workflow to finish building the draft." }
if (-not $release.isDraft) { throw "$tag is already published. Signatures are added only to drafts." }
if ($release.targetCommitish -ne $head) { throw "The draft was built from $($release.targetCommitish), not this checkout ($head). Nothing was signed." }
$assetNames = @($release.assets | ForEach-Object name)
if ($assetNames -contains 'SHA256SUMS.txt.sig') { throw "$tag already has a signature. Delete it by hand only if you're sure it's wrong." }
if ($assetNames -notcontains 'SHA256SUMS.txt') { throw "$tag has no SHA256SUMS.txt." }

$work = Join-Path ([IO.Path]::GetTempPath()) ("$($KeyName.ToLowerInvariant())-sign-" + [Guid]::NewGuid().ToString('n'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    gh release download $tag --repo $Repo --dir $work; if ($LASTEXITCODE -ne 0) { throw 'Downloading the draft files failed.' }
    $sumsBytes = [IO.File]::ReadAllBytes((Join-Path $work 'SHA256SUMS.txt'))
    $listed = @{}
    foreach ($line in ([Text.Encoding]::UTF8.GetString($sumsBytes) -split "`n")) {
        $line = $line.Trim(); if (-not $line) { continue }
        if ($line -notmatch '^([0-9a-f]{64})\s+\*?([^\\/:"]+)$') { throw "Unexpected checksum line: $line" }
        $listed[$Matches[2]] = $Matches[1]
    }
    $others = @($assetNames | Where-Object { $_ -ne 'SHA256SUMS.txt' })
    $missing = @($others | Where-Object { -not $listed.ContainsKey($_) }) + @($listed.Keys | Where-Object { $others -notcontains $_ })
    if ($missing) { throw "The checksum list and the draft's files don't match: $($missing -join ', ')" }
    foreach ($name in $others) {
        $actual = (Get-FileHash -LiteralPath (Join-Path $work $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $listed[$name]) { throw "$name doesn't match its checksum." }
    }
    Write-Output "Checked $($others.Count) files in the $tag draft against SHA256SUMS.txt (built from $head)."

    $key = Open-Key
    try {
        $publicKey = Get-SourcePublicKey
        if ((Get-PublicKey $key) -ne $publicKey) { throw 'The signing key on this PC does not match the public key built into the app.' }
        $signature = [Convert]::ToBase64String($key.SignData((Get-Payload $tag $sumsBytes), 'SHA256', 'IeeeP1363FixedFieldConcatenation'))
    } finally { $key.Dispose() }
    if (-not (Test-Signature $publicKey $tag $sumsBytes $signature)) { throw 'The new signature did not verify. Nothing was uploaded.' }
    $sigFile = Join-Path $work 'SHA256SUMS.txt.sig'
    [IO.File]::WriteAllText($sigFile, $signature + "`n", [Text.Encoding]::ASCII)
    gh release upload $tag $sigFile --repo $Repo; if ($LASTEXITCODE -ne 0) { throw 'Uploading the signature failed.' }
    Write-Output "Signed SHA256SUMS.txt for $tag and uploaded SHA256SUMS.txt.sig."
} finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }

if ($NoPublish) { Write-Output "$tag is signed and stays a draft. Publish it with: gh release edit $tag --repo $Repo --draft=false --latest"; return }
gh release edit $tag --repo $Repo --draft=false --latest; if ($LASTEXITCODE -ne 0) { throw 'Publishing failed. The signed draft is unchanged.' }

# Check what everyone now downloads, without GitHub credentials.
$base = "https://github.com/$Repo/releases/download/$tag"
$publicSums = (Invoke-WebRequest -Uri "$base/SHA256SUMS.txt" -UseBasicParsing -MaximumRedirection 5).Content
if ($publicSums -is [string]) { $publicSums = [Text.Encoding]::UTF8.GetBytes($publicSums) }
$publicSig = (Invoke-WebRequest -Uri "$base/SHA256SUMS.txt.sig" -UseBasicParsing -MaximumRedirection 5).Content
if ($publicSig -is [byte[]]) { $publicSig = [Text.Encoding]::ASCII.GetString($publicSig) }
if (-not (Test-Signature (Get-SourcePublicKey) $tag ([byte[]]$publicSums) $publicSig)) { throw "Published $tag, but its public signature did not verify. Check the release now." }
Write-Output "Published $tag. The public signature verifies; the Discord announcement workflow starts on publish."
