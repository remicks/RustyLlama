$ErrorActionPreference = 'Stop'
$savedHook = $env:DISCORD_WEBHOOK_URL
$savedSummary = $env:GITHUB_STEP_SUMMARY
$notes = Join-Path ([IO.Path]::GetTempPath()) ('RustyLlama-announcement-' + [Guid]::NewGuid().ToString('N') + '.md')
$capture = @{ Sent=$null; Fail=$false }
function Invoke-RestMethod {
    param($Uri, $Method, $ContentType, $Body, $MaximumRedirection, $TimeoutSec)
    $capture.Sent = @{ Uri=$Uri; Payload=([Text.Encoding]::UTF8.GetString($Body) | ConvertFrom-Json); Redirections=$MaximumRedirection }
    if ($capture.Fail) { throw "Simulated failure containing $env:DISCORD_WEBHOOK_URL" }
    return @{ id='123456789'; channel_id='987654321' }
}
function Check($condition, $label) { if (-not $condition) { throw "FAIL: $label" }; Write-Output "PASS: $label" }
try {
    $env:GITHUB_STEP_SUMMARY = ''
    $env:DISCORD_WEBHOOK_URL = 'https://discord.com/api/webhooks/123456789/testtoken'
    Set-Content -LiteralPath $notes -Value "# Notes`n- First @everyone`n- Second`n- Third`n- Fourth"
    $output = & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes
    Check ($capture.Sent.Uri.Query -eq '?wait=true' -and $capture.Sent.Redirections -eq 0) 'Discord message creation is confirmed without following redirects'
    Check ($capture.Sent.Payload.allowed_mentions.parse.Count -eq 0) 'Discord mentions are disabled'
    Check ($capture.Sent.Payload.embeds[0].description -match 'Third' -and $capture.Sent.Payload.embeds[0].description -notmatch 'Fourth') 'Announcement includes only the first three summary bullets'
    Check (($output -join '') -notmatch 'testtoken') 'Successful output excludes the webhook token'
    $capture.Fail = $true
    $failed = $false
    try { & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes }
    catch { $failed = $_.Exception.Message -like 'Discord announcement failed.*' -and $_.Exception.Message -notmatch 'testtoken' }
    Check $failed 'Webhook errors fail clearly without exposing the secret'
    $capture.Sent = $null
    $env:DISCORD_WEBHOOK_URL = 'https://example.com/api/webhooks/123456789/testtoken'
    $failed = $false
    try { & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes }
    catch { $failed = $true }
    Check ($failed -and $null -eq $capture.Sent) 'Untrusted webhook hosts are rejected before sending'
} finally {
    $env:DISCORD_WEBHOOK_URL = $savedHook
    $env:GITHUB_STEP_SUMMARY = $savedSummary
    Remove-Item -LiteralPath $notes -Force
}
