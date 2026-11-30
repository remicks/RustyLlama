param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$out = Join-Path $PSScriptRoot 'artifacts\RustyLlama-0.1.1-win-x64'
$selfContained = (-not $FrameworkDependent.IsPresent).ToString().ToLowerInvariant()
dotnet publish .\RustyLlama.App\RustyLlama.App.csproj -c Release -r win-x64 --self-contained $selfContained -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item .\README.md,.\THIRD-PARTY-NOTICES.md,.\SECURITY-REVIEW.md,.\Get-LocalModelStatus.ps1 -Destination $out -Force
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip" -Force
Write-Output "Built $out.zip"
