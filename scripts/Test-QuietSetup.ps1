param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$IsWindows) {
    throw 'Quiet Setup fixture requires a disposable GitHub-hosted Windows runner.'
}
$setup = (Resolve-Path "artifacts/RustyLlama-Setup-$Version-x64.exe").Path
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\RustyLlama'
if (Test-Path -LiteralPath $key) { throw 'Refusing to overwrite any existing registration.' }
$root = Join-Path $env:USERPROFILE ('RustyLlama-QuietTest-' + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $root 'Registered Fixture With Spaces'
$fixtureProject = Join-Path $root 'fixture'
$ownedKey = $false
function Run-Quiet([string]$Expected, [int]$Code, [string]$Extra = '', [string]$Mode = '--quiet-update-only') {
    $argsLine = if ($Mode -eq '--quiet-update-only') { $Mode + ' --expected-install-dir "' + $target + '" --expected-installed-version ' + $Expected + $Extra } else { $Mode }
    $p = Start-Process -FilePath $setup -WindowStyle Hidden -ArgumentList $argsLine -PassThru
    try {
        if (!$p.WaitForExit(90000)) { $p.Kill(); $p.WaitForExit(); throw 'Quiet Setup timed out.' }
        if ($p.ExitCode -ne $Code) { throw "Expected $Code from quiet Setup, got $($p.ExitCode)." }
    } finally { $p.Dispose() }
}
try {
    New-Item -ItemType Directory -Path $root,$fixtureProject | Out-Null
    Run-Quiet 1.0.2 1603
    if (Test-Path -LiteralPath $target) { throw 'Quiet mode performed a fresh install.' }
    New-Item -ItemType Directory -Path $target | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>RustyLlama</AssemblyName><Product>RustyLlama</Product><Version>1.0.2</Version></PropertyGroup>
</Project>
"@ | Set-Content (Join-Path $fixtureProject 'Fixture.csproj')
    'return 99;' | Set-Content (Join-Path $fixtureProject 'Program.cs')
    dotnet publish (Join-Path $fixtureProject 'Fixture.csproj') -c Release -r win-x64 --self-contained false --output (Join-Path $fixtureProject 'out')
    if ($LASTEXITCODE -ne 0) { throw 'Could not build fixture metadata.' }
    $exe = Join-Path $target 'RustyLlama.exe'
    Copy-Item (Join-Path $fixtureProject 'out\RustyLlama.exe') $exe
    '["RustyLlama.exe"]' | Set-Content (Join-Path $target '.rustyllama-files.json')
    'keep me' | Set-Content (Join-Path $target 'unowned-note.txt')
    $hash = (Get-FileHash -LiteralPath $exe).Hash
    Run-Quiet 1.0.2 1603
    [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($key.Substring(6)).Dispose(); $ownedKey = $true
    @{'DisplayName'='RustyLlama'; 'Publisher'='Degenerates Inc.'; 'DisplayVersion'='1.0.2'; 'InstallLocation'=$target;
      'UninstallString'=('"' + $exe + '" --uninstall'); 'FixtureValue'='untouched'}.GetEnumerator() | ForEach-Object {
        New-ItemProperty -LiteralPath $key -Name $_.Key -Value $_.Value -PropertyType String | Out-Null
    }
    Run-Quiet 1.0.2 1603 ' --unrecognized'
    Run-Quiet 1.0.2 1603 -Mode '--quiet-update-only=1'
    Run-Quiet 1.0.2-beta 1603
    Run-Quiet 1.0.1 1603
    if ((Get-FileHash -LiteralPath $exe).Hash -ne $hash) { throw 'Negative cases changed the executable.' }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $busyLock = [Threading.Mutex]::new($true, ('Local\RustyLlama-' + $sid))
    try { Run-Quiet 1.0.2 1618 } finally { $busyLock.Dispose() }
    Run-Quiet 1.0.2 0
    $registration = Get-ItemProperty -LiteralPath $key
    if ($registration.DisplayVersion -ne $Version -or $registration.InstallLocation -ne $target -or
        $registration.FixtureValue -ne 'untouched' -or (Get-Content (Join-Path $target 'unowned-note.txt')) -ne 'keep me' -or
        (Get-FileHash -LiteralPath $exe).Hash -eq $hash -or
        (Get-FileHash -LiteralPath (Join-Path $target '_previous-version\RustyLlama.exe')).Hash -ne $hash) {
        throw 'Quiet Setup failed to update or preserve the expected files and registration.'
    }
    Run-Quiet 1.0.2 1603
    'Packaged quiet Setup: success, busy, replay, malformed flags, missing path/registration, version mismatch, and preserved data verified.'
} finally {
    if ($ownedKey) { Remove-Item -LiteralPath $key -Force }
    if ((Test-Path -LiteralPath $root) -and ((Resolve-Path -LiteralPath $root).Path -eq $root) -and
        (Split-Path $root -Parent) -eq $env:USERPROFILE) { Remove-Item -LiteralPath $root -Recurse -Force }
}
