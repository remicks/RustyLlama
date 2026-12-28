param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# The version is set once, in Directory.Build.props; a release bump edits it and the two app.manifest files.
$version = ([xml](Get-Content .\Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Directory.Build.props has no x.y.z version (found '$version')." }
foreach ($manifest in @('.\RustyLlama.App\app.manifest', '.\RustyLlama.Setup\app.manifest')) {
    $manifestVersion = ([xml](Get-Content $manifest)).assembly.assemblyIdentity.version
    if ($manifestVersion -ne "$version.0") { throw "$manifest has version $manifestVersion; expected $version.0 to match Directory.Build.props." }
}
$out = Join-Path $PSScriptRoot "artifacts\RustyLlama-$version-win-x64"
$selfContained = (-not $FrameworkDependent.IsPresent).ToString().ToLowerInvariant()
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish .\RustyLlama.App\RustyLlama.App.csproj -c Release -r win-x64 --self-contained $selfContained -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item .\README.md,.\SHARING.md,.\THIRD-PARTY-NOTICES.md,.\SECURITY-REVIEW.md,.\Get-LocalModelStatus.ps1,.\docs\ManagedJobs.md,.\docs\ManagedImageDispatch.md,.\docs\ManagedExplicitStart.md,.\docs\ManagedLifecycleControl.md,.\docs\ManagedPortRecovery.md,.\scripts\Invoke-ManagedStart.ps1,.\scripts\Invoke-ManagedLifecycle.ps1,.\scripts\ManagedJobClient.ps1 -Destination $out -Force
$docOut = Join-Path $out "docs"
New-Item -ItemType Directory -Path $docOut -Force | Out-Null
Copy-Item .\docs\ManagedJobs.md,.\docs\ManagedImageDispatch.md,.\docs\ManagedExplicitStart.md,.\docs\ManagedLifecycleControl.md,.\docs\ManagedPortRecovery.md -Destination $docOut
if (Get-ChildItem -LiteralPath $out -File -Recurse | Where-Object { $_.Name -in @('settings.json','connection.json','local-engines.json','cloud-keys.dat','latest-server.log','prompt.txt','profile-pin.json','capability-pin.json','setup-handoff.json') -or $_.Extension -in @('.gguf','.safetensors','.partial','.key','.pem') -or $_.Name -like '*.resume.json' -or $_.Name -like '*Supervisor-ManagedHook*' -or $_.Name -like '*curriculum*' -or $_.Name -like '*capability-pin*' -or $_.Name -like '*receipt*.json' }) {
    throw 'Refusing to package private settings, keys, prompts, logs or model weights.'
}
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip" -Force
Write-Output "Built $out.zip"

# Themed installer: a single self-contained EXE with the portable ZIP embedded.
$setupOut = Join-Path $PSScriptRoot 'artifacts\setup'
$setupExe = Join-Path $PSScriptRoot "artifacts\RustyLlama-Setup-$version-x64.exe"
if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }
dotnet publish .\RustyLlama.Setup\RustyLlama.Setup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true "-p:AppZip=$out.zip" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw 'Setup publish failed.' }
Copy-Item (Join-Path $setupOut 'RustyLlama-Setup.exe') $setupExe -Force
Write-Output "Built $setupExe"

# Keep versioned copies in the Windows user's actual Documents folder.
# GitHub-hosted runners cannot write to the user's PC; their files remain artifacts.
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
    foreach ($file in @("$out.zip", $setupExe)) {
        $archivePath = Join-Path $archiveFolder ([IO.Path]::GetFileName($file))
        Copy-Item -LiteralPath $file -Destination $archivePath -Force
        Write-Output "Copied $archivePath"
    }
}
