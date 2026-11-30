param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$out = Join-Path $PSScriptRoot 'artifacts\RustyLlama-0.1.3-win-x64'
$selfContained = (-not $FrameworkDependent.IsPresent).ToString().ToLowerInvariant()
dotnet publish .\RustyLlama.App\RustyLlama.App.csproj -c Release -r win-x64 --self-contained $selfContained -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item .\README.md,.\THIRD-PARTY-NOTICES.md,.\SECURITY-REVIEW.md,.\Get-LocalModelStatus.ps1 -Destination $out -Force
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip" -Force
Write-Output "Built $out.zip"

# Keep a versioned portable copy in the Windows user's actual Documents folder.
# GitHub-hosted runners cannot write to the user's PC; their ZIP remains an artifact.
if ($env:GITHUB_ACTIONS -ne 'true') {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        throw "Built $out.zip, but copying to My Documents requires the user's Windows PC."
    }
    $documentsFolder = [Environment]::GetFolderPath([Environment+SpecialFolder]::MyDocuments)
    if ([string]::IsNullOrWhiteSpace($documentsFolder)) {
        throw "Built $out.zip, but Windows did not provide a Documents folder."
    }
    $archiveFolder = Join-Path $documentsFolder 'RustyLlama'
    New-Item -ItemType Directory -Path $archiveFolder -Force | Out-Null
    $archivePath = Join-Path $archiveFolder ([IO.Path]::GetFileName("$out.zip"))
    Copy-Item -LiteralPath "$out.zip" -Destination $archivePath -Force
    Write-Output "Copied portable build to $archivePath"
}
