param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$NotesPath
)
$ErrorActionPreference = 'Stop'
if ($Tag -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' -or $Repository -ne 'remicks/RustyLlama') { throw 'Invalid release identity.' }
$hook = $null
if (-not [Uri]::TryCreate($env:DISCORD_WEBHOOK_URL, [UriKind]::Absolute, [ref]$hook) -or $hook.Scheme -ne 'https' -or $hook.Host -notin @('discord.com', 'discordapp.com') -or -not $hook.IsDefaultPort -or $hook.UserInfo -or $hook.AbsolutePath -notmatch '^/api/webhooks/[0-9]+/[A-Za-z0-9_-]+$') { throw 'Configure a supported HTTPS Discord webhook in DISCORD_WEBHOOK_URL.' }
$summary = @(Get-Content -LiteralPath $NotesPath -Encoding utf8 | Where-Object { $_.StartsWith('- ') } | Select-Object -First 3) -join "`n"
if ([string]::IsNullOrWhiteSpace($summary)) { throw 'Release notes must include a short bullet summary.' }
if ($summary.Length -gt 3000) { $summary = $summary.Substring(0, 3000) }
$url = "https://github.com/$Repository/releases/tag/$Tag"
$payload = @{
    username = 'RustyLlama Releases'
    allowed_mentions = @{ parse = @() }
    embeds = @(@{
        title = "RustyLlama $Tag is available"
        url = $url
        description = $summary
        color = 13994751
        fields = @(@{ name = 'Downloads'; value = "[Installer and portable ZIP]($url)" })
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
