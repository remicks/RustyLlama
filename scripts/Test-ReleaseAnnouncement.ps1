$ErrorActionPreference = 'Stop'
$savedHook = $env:DISCORD_WEBHOOK_URL
$savedSummary = $env:GITHUB_STEP_SUMMARY
$notes = Join-Path ([IO.Path]::GetTempPath()) ('RustyLlama-announcement-' + [Guid]::NewGuid().ToString('N') + '.md')
$capture = @{ Sent=$null; Fail=$false; Release=$null }
function Invoke-RestMethod {
    param($Uri, $Method, $ContentType, $Body, $MaximumRedirection, $TimeoutSec, $Headers)
    if ($Method -eq 'Get') { return $capture.Release }
    $capture.Sent = @{ Uri=$Uri; Payload=([Text.Encoding]::UTF8.GetString($Body) | ConvertFrom-Json); Redirections=$MaximumRedirection }
    if ($capture.Fail) { throw "Simulated failure containing $env:DISCORD_WEBHOOK_URL" }
    return @{ id='123456789'; channel_id='987654321' }
}
function Check($condition, $label) { if (-not $condition) { throw "FAIL: $label" }; Write-Output "PASS: $label" }
try {
    $env:GITHUB_STEP_SUMMARY = ''
    $env:DISCORD_WEBHOOK_URL = 'https://discord.com/api/webhooks/123456789/testtoken'
    Set-Content -LiteralPath $notes -Value "# Notes`n- First @everyone`n- Second`n- Third`n- Fourth"
    $base = 'https://github.com/remicks/RustyLlama/releases'
    $capture.Release = @{
        draft=$false; prerelease=$false; tag_name='v0.1.11'; html_url="$base/tag/v0.1.11"; published_at='2026-11-30T12:00:00Z'
        assets=@(foreach ($name in @('RustyLlama-Setup-0.1.11-x64.exe','RustyLlama-0.1.11-win-x64.zip','SHA256SUMS.txt')) {
            @{ name=$name; state='uploaded'; size=100; browser_download_url="$base/download/v0.1.11/$name" }
        })
    }
    $output = & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes
    Check ($capture.Sent.Uri.Query -eq '?wait=true' -and $capture.Sent.Redirections -eq 0) 'Discord message creation is confirmed without following redirects'
    Check ($capture.Sent.Payload.allowed_mentions.parse.Count -eq 0) 'Discord mentions are disabled'
    Check ($capture.Sent.Payload.embeds[0].description -match 'Third' -and $capture.Sent.Payload.embeds[0].description -notmatch 'Fourth') 'Announcement includes only the first three summary bullets'
    $embed = $capture.Sent.Payload.embeds[0]
    Check ($embed.color -eq 12462926 -and $embed.footer.text -eq 'RustyLlama · Bad Decisions. Great AI management.' -and $embed.title -eq 'RustyLlama v0.1.11') 'Announcement matches the RMPCS and LootDrop accent, title and branded footer layout'
    Check ($embed.description.StartsWith('**New release**') -and $embed.description.IndexOf('[Install RustyLlama]') -lt $embed.description.IndexOf('First') -and
        $embed.description.Contains('[Portable ZIP]') -and $embed.description.Contains('[Checksums]') -and $embed.description.Contains('[Full release notes and all downloads]') -and $null -eq $embed.fields) 'Direct download links appear above highlights in a single-column announcement'
    Check ($capture.Sent.Payload.avatar_url.EndsWith('/RustyLlama.App/Assets/RustyLlama.png') -and [DateTimeOffset]::Parse($embed.timestamp).UtcDateTime -eq [DateTime]::Parse('2026-11-30T12:00:00Z').ToUniversalTime()) 'Announcement uses the app icon and actual release publication time'
    Check ($capture.Sent.Payload.allowed_mentions.users.Count -eq 0 -and $capture.Sent.Payload.allowed_mentions.roles.Count -eq 0 -and $capture.Sent.Payload.allowed_mentions.replied_user -eq $false) 'All user, role and reply mention categories are explicitly disabled'
    Check (($output -join '') -notmatch 'testtoken') 'Successful output excludes the webhook token'
    $capture.Release.prerelease = $true
    $null = & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes
    Check ($capture.Sent.Payload.embeds[0].title.EndsWith('(Preview)') -and $capture.Sent.Payload.embeds[0].description.StartsWith('**Preview release**')) 'Preview releases are visibly labeled'
    $capture.Release.prerelease = $false
    $long = ('Lengthy highlight ' * 20) + '[site](https://example.com) @everyone'
    Set-Content -LiteralPath $notes -Value ('# Notes' + "`n" + '```text' + "`n- Never announce code`n" + '```' + "`n- $long`n- Duplicate`n- Duplicate`n- Third")
    $null = & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes
    $description = $capture.Sent.Payload.embeds[0].description
    $highlights = @($description -split "`n" | Where-Object { $_.StartsWith('• ') })
    Check ($highlights.Count -eq 3 -and @($highlights | Where-Object { $_.Length -gt 112 }).Count -eq 0 -and $description -notmatch 'Never announce code|example.com|@everyone' -and $description.Length -le 1600) 'Highlights are compact, unique, exclude code blocks and remove arbitrary links and mentions'
    $capture.Fail = $true
    $failed = $false
    try { & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes }
    catch { $failed = $_.Exception.Message -like 'Discord announcement failed.*' -and $_.Exception.Message -notmatch 'testtoken' }
    Check $failed 'Webhook errors fail clearly without exposing the secret'
    $capture.Fail = $false
    $original = $capture.Release
    foreach ($kind in @('draft','missing','uploading','duplicate','wrong-link','timestamp')) {
        $capture.Release = $original.Clone()
        switch ($kind) {
            draft { $capture.Release.draft = $true }
            missing { $capture.Release.assets = @() }
            uploading { $capture.Release.assets = @($original.assets | ForEach-Object { $a=$_.Clone(); $a.state='new'; $a }) }
            duplicate { $capture.Release.assets = @($original.assets) + @($original.assets[0]) }
            wrong-link { $capture.Release.html_url = 'https://example.com/release' }
            timestamp { $capture.Release.published_at = 'invalid' }
        }
        $capture.Sent = $null; $failed = $false
        try { & "$PSScriptRoot/Announce-Release.ps1" -Tag v0.1.11 -Repository remicks/RustyLlama -NotesPath $notes }
        catch { $failed = $true }
        Check ($failed -and $null -eq $capture.Sent) "Invalid $kind release is blocked before Discord delivery"
    }
    $capture.Release = $original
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
