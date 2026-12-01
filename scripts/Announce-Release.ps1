param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$NotesPath
)
$ErrorActionPreference = 'Stop'
if ($Tag -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' -or $Repository -ne 'remicks/RustyLlama') { throw 'Invalid release identity.' }
$hook = $null
if (-not [Uri]::TryCreate($env:DISCORD_WEBHOOK_URL, [UriKind]::Absolute, [ref]$hook) -or $hook.Scheme -ne 'https' -or $hook.Host -notin @('discord.com', 'discordapp.com') -or -not $hook.IsDefaultPort -or $hook.UserInfo -or $hook.AbsolutePath -notmatch '^/api/webhooks/[0-9]+/[A-Za-z0-9_-]+$') { throw 'Configure a supported HTTPS Discord webhook in DISCORD_WEBHOOK_URL.' }
$url = "https://github.com/$Repository/releases/tag/$Tag"
$headers = @{ Accept='application/vnd.github+json'; 'User-Agent'='RustyLlama-release-announcements' }
if ($env:GH_TOKEN) { $headers.Authorization = 'Bearer ' + $env:GH_TOKEN }
try {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/tags/$Tag" -Method Get -Headers $headers -MaximumRedirection 0 -TimeoutSec 20
} catch { throw 'The published GitHub release could not be verified. No Discord announcement was sent.' }
if ($release.draft -ne $false -or $release.prerelease -isnot [bool] -or $release.tag_name -cne $Tag -or $release.html_url -cne $url) { throw 'The requested release is not a valid published RustyLlama release.' }
$published = [DateTimeOffset]::MinValue
if (-not [DateTimeOffset]::TryParse([string]$release.published_at, [ref]$published)) { throw 'The release publication timestamp is invalid.' }
$version = $Tag.Substring(1)
$download = "https://github.com/$Repository/releases/download/$Tag"
$installer = "RustyLlama-Setup-$version-x64.exe"
$portable = "RustyLlama-$version-win-x64.zip"
foreach ($name in @($installer, $portable, 'SHA256SUMS.txt')) {
    $assets = @($release.assets | Where-Object { $_.name -ceq $name })
    if ($assets.Count -ne 1 -or $assets[0].state -ne 'uploaded' -or $assets[0].size -le 0 -or $assets[0].browser_download_url -cne "$download/$name") { throw 'Release files are missing or still uploading. No Discord announcement was sent.' }
}
# Match RMPCS and LootDrop: three short, plain-text highlights, with links above them.
$notes = Get-Content -LiteralPath $NotesPath -Encoding utf8 -Raw
if ($notes.Length -gt 65536) { throw 'Release notes exceed their size budget.' }
$notes = $notes -replace '(?ms)^\s*```[^\n]*\n.*?(?:^\s*```[^\n]*(?:\n|$)|\z)', ''
$highlights = [Collections.Generic.List[string]]::new()
foreach ($line in ($notes -split '\r?\n')) {
    if ($line -notmatch '^\s*[-*+]\s+(.+)$') { continue }
    $text = $Matches[1] -replace '!?\[([^\]]*)\]\([^)]*\)', '$1' -replace '<[^>]*>', '' -replace '[*_`~]', '' -replace '@', '＠' -replace '\s+', ' '
    $text = $text.Trim()
    if ($text -match '^.*?[.!?](?=\s|$)') { $text = $Matches[0] }
    if ($text.Length -gt 110) {
        $shortened = $text.Substring(0, 109) -replace '\s+\S*$', ''
        if ($shortened.Length -gt 0 -and [char]::IsHighSurrogate($shortened[$shortened.Length - 1])) { $shortened = $shortened.Substring(0, $shortened.Length - 1) }
        $text = $shortened.TrimEnd() + '…'
    }
    if ($text -and -not $highlights.Contains($text)) { $highlights.Add($text) }
    if ($highlights.Count -eq 3) { break }
}
$summary = if ($highlights.Count) { ($highlights | ForEach-Object { '• ' + $_ }) -join "`n" } else { 'See the release notes for changes.' }
$kind = if ($release.prerelease) { 'Preview release' } else { 'New release' }
$description = "**$kind**`n`n[Install RustyLlama]($download/$installer) | [Portable ZIP]($download/$portable)`n[Checksums]($download/SHA256SUMS.txt)`n`n$summary`n`n[Full release notes and all downloads]($url)"
if ($description.Length -gt 1600) { throw 'Announcement exceeds its description budget.' }
$payload = @{
    username = 'RustyLlama Releases'
    avatar_url = "https://raw.githubusercontent.com/$Repository/main/RustyLlama.App/Assets/RustyLlama.png"
    allowed_mentions = @{ parse = @(); users = @(); roles = @(); replied_user = $false }
    embeds = @(@{
        title = "RustyLlama $Tag" + $(if ($release.prerelease) { ' (Preview)' } else { '' })
        url = $url
        description = $description
        color = 12462926
        footer = @{ text = 'RustyLlama · Bad Decisions. Great AI management.' }
        timestamp = $published.ToUniversalTime().ToString('o')
    })
} | ConvertTo-Json -Depth 8 -Compress
# wait=true requires Discord to return the created message. Never print the webhook or raw errors.
$address = [UriBuilder]::new($hook)
$address.Query = 'wait=true'
$address.Fragment = ''
try {
    $message = Invoke-RestMethod -Uri $address.Uri -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($payload)) -MaximumRedirection 0 -TimeoutSec 30
} catch { throw 'Discord announcement failed. Check the webhook secret and Discord availability; the GitHub release remains published.' }
if ([string]$message.id -notmatch '^[0-9]+$' -or [string]$message.channel_id -notmatch '^[0-9]+$') { throw 'Discord did not confirm creation of the release message.' }
Write-Output "Discord confirmed release announcement: message $($message.id), channel $($message.channel_id)."
if ($env:GITHUB_STEP_SUMMARY) { "Discord confirmed the $Tag release announcement (message ID: $($message.id))." | Out-File -LiteralPath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8 }
