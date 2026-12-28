param([switch]$IncludeApiKey)
$ErrorActionPreference = 'Stop'
$path = Join-Path $env:LOCALAPPDATA 'RustyLlama\connection.json'
if (-not (Test-Path -LiteralPath $path)) {
    $actualUserPath = Join-Path $env:USERPROFILE 'AppData\Local\RustyLlama\connection.json'
    if (Test-Path -LiteralPath $actualUserPath) { $path = $actualUserPath }
}
if (-not (Test-Path -LiteralPath $path)) { [pscustomobject]@{ Ready=$false; Reason='Launch RustyLlama and start a model.' }; return }
$status = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
if ($status.mode -eq 'managed') {
    [pscustomobject]@{ Ready=($status.state -eq 'Ready'); Model=$status.model; Compute=$status.compute; Mode='Managed jobs'; Reason='Direct API discovery disabled. Use managed job client.' }
    return
}
if ($status.state -ne 'Ready') { [pscustomobject]@{ Ready=$false; Reason=$status.detail }; return }
$uri = [Uri]$status.endpoint
if ($uri.Scheme -ne 'http' -or $uri.Host -ne '127.0.0.1') { throw 'Unexpected model endpoint.' }
Add-Type -AssemblyName System.Security
$bytes = [Convert]::FromBase64String($status.protectedApiKey)
$key = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser))
try {
    $health = Invoke-RestMethod -Uri ($status.endpoint + '/health') -Headers @{ Authorization='Bearer ' + $key } -TimeoutSec 5
    $result = [ordered]@{ Ready=($health.status -eq 'ok'); Model=$status.model; Compute=$status.compute; Endpoint=$status.endpoint }
    if ($IncludeApiKey) { $result.ApiKey = $key }
    [pscustomobject]$result
} catch { [pscustomobject]@{ Ready=$false; Reason='Saved endpoint is no longer reachable. Restart the model from RustyLlama.' } }
