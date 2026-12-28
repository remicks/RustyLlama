#requires -Version 7.5
# Review-only capture and explicitly approved single-use managed Start. Never launches the app or sends inference.
[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateSet('Capture','Start')][string]$Mode,
 [Parameter(Mandatory)][string]$ExpectedHostExecutable,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHostSha256,
 [Parameter(Mandatory)][string]$StatusPath,
 [Parameter(Mandatory)][string]$ProposalFile,
 [ValidatePattern('^[a-f0-9]{64}$')][string]$ConfirmProposalSha256
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ManagedJobClient.ps1')
function Require([bool]$condition){if(!$condition){throw 'MANAGED_START_REFUSED_NO_RETRY'}}
function Write-New([string]$path,[string]$text){$f=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None);try{$buf=[Text.UTF8Encoding]::new($false).GetBytes($text);$f.Write($buf);$f.Flush($true)}finally{$f.Dispose()}}
function Require-LocalOrdinaryParent([string]$path){
 $root=[IO.Path]::GetPathRoot($path);Require ($root -cmatch '^[A-Za-z]:\\$' -and ([IO.DriveInfo]::new($root)).DriveType -eq [IO.DriveType]::Fixed -and $path.Substring($root.Length) -notmatch ':')
 $dir=Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($path)) -Force
 while($null -ne $dir){Require (($dir -is [IO.DirectoryInfo]) -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0);$dir=$dir.Parent}
}
function Read-Snapshot {
 $st=Get-Content -LiteralPath $StatusPath -Raw|ConvertFrom-Json -AsHashtable
 $res=Invoke-RustyLlamaManagedJob -ExpectedHostExecutable $ExpectedHostExecutable -ExpectedHostVersion 1.0.12 -ExpectedHostSha256 $ExpectedHostSha256 -StatusPath $StatusPath -Request @{protocol=1;operation='status';timeoutSeconds=10} -TimeoutSeconds 15
 $rt=$res.runtime;$start=$rt.startControl
 Require ($res.status -ceq 'ok' -and $rt.mode -ceq 'managed' -and ($start.recoveryOnly -is [bool]) -and (($rt.state -ceq 'Stopped' -and !$start.recoveryOnly) -or ($rt.state -ceq 'Failed' -and $start.recoveryOnly -and !$rt.lifecycle.restartRequired)) -and $rt.gamingMode -eq $false -and $null -eq $rt.active -and $rt.queued -eq 0 -and $start.available -eq $true -and $start.selectedProfileId -cmatch '^[a-f0-9]{32}$' -and $start.textIdentity -cmatch '^[a-f0-9]{64}$')
 $after=Get-Content -LiteralPath $StatusPath -Raw|ConvertFrom-Json -AsHashtable
 Require ($st.brokerInstance -cmatch '^[a-f0-9]{32}$' -and $after.brokerInstance -ceq $st.brokerInstance -and $after.hostProcessId -eq $st.hostProcessId)
 return [ordered]@{hostInstance=$st.brokerInstance;selectedProfileId=$start.selectedProfileId;textIdentity=$start.textIdentity;recoveryOnly=$start.recoveryOnly}
}
try {
 $file=[IO.Path]::GetFullPath($ProposalFile); Require-LocalOrdinaryParent $file; Require-LocalOrdinaryParent ([IO.Path]::GetFullPath($StatusPath)); Require-LocalOrdinaryParent ([IO.Path]::GetFullPath($ExpectedHostExecutable))
 if($Mode -ceq 'Capture'){
  Require (!$ConfirmProposalSha256)
  $snap=Read-Snapshot
  $proposal=[ordered]@{schema=1;operation='start';hostVersion='1.0.12';hostSha256=$ExpectedHostSha256;hostInstance=$snap.hostInstance;requestId=[Guid]::NewGuid().ToString('N');selectedProfileId=$snap.selectedProfileId;textIdentity=$snap.textIdentity;recoveryOnly=$snap.recoveryOnly;timeoutSeconds=600}
  Write-New $file ($proposal|ConvertTo-Json -Compress)
  [ordered]@{status='start_proposed_not_approved';proposalSha256=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant();requestId=$proposal.requestId;profileId=$proposal.selectedProfileId;recoveryOnly=$proposal.recoveryOnly}|ConvertTo-Json -Compress
 }else{
  $fi=Get-Item -LiteralPath $file -Force;Require ($fi.Length -le 4096 -and ($fi.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and $ConfirmProposalSha256)
  # Hash exact bytes read, reconstruct typed payload only from explicitly validated fields.
  $bytes=[IO.File]::ReadAllBytes($file);Require (([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()) -ceq $ConfirmProposalSha256)
  $q=[Text.UTF8Encoding]::new($false,$true).GetString($bytes)|ConvertFrom-Json -AsHashtable
  Require ($q.Count -eq 10 -and $q.recoveryOnly -is [bool] -and $q.schema -eq 1 -and $q.operation -ceq 'start' -and $q.hostVersion -ceq '1.0.12' -and $q.hostSha256 -ceq $ExpectedHostSha256 -and $q.requestId -cmatch '^[a-f0-9]{32}$' -and $q.hostInstance -cmatch '^[a-f0-9]{32}$' -and $q.selectedProfileId -cmatch '^[a-f0-9]{32}$' -and $q.textIdentity -cmatch '^[a-f0-9]{64}$' -and $q.timeoutSeconds -eq 600)
  $snap=Read-Snapshot
  Require ($snap.hostInstance -ceq $q.hostInstance -and $snap.selectedProfileId -ceq $q.selectedProfileId -and $snap.textIdentity -ceq $q.textIdentity -and $snap.recoveryOnly -eq $q.recoveryOnly)
  Write-New ($file+'.attempt') (@{requestId=$q.requestId;proposalSha256=$ConfirmProposalSha256;status='attempt_started_no_retry'}|ConvertTo-Json -Compress)
  $res=Invoke-RustyLlamaManagedJob -ExpectedHostExecutable $ExpectedHostExecutable -ExpectedHostVersion 1.0.12 -ExpectedHostSha256 $ExpectedHostSha256 -StatusPath $StatusPath -Request @{protocol=1;operation='start';hostInstance=$q.hostInstance;requestId=$q.requestId;timeoutSeconds=600;start=@{expectedSelectedProfileId=$q.selectedProfileId;expectedTextIdentity=$q.textIdentity}} -TimeoutSeconds 610
  if($res.status -ceq 'start_completed'){
   $rt=$res.runtime;Require ($rt.requestId -ceq $q.requestId -and $rt.hostInstance -ceq $q.hostInstance -and $rt.profileId -ceq $q.selectedProfileId -and $rt.state -ceq 'Ready' -and $rt.compute -cmatch '^GPU' -and $rt.context -is [long] -and $rt.context -gt 0)
   $receipt=[ordered]@{status='start_completed';requestId=$q.requestId;profileId=$rt.profileId;context=$rt.context;compute=$rt.compute;proposalSha256=$ConfirmProposalSha256}
  }else{$receipt=[ordered]@{status='start_not_completed_no_retry';requestId=$q.requestId;proposalSha256=$ConfirmProposalSha256}}
  Write-New ($file+'.result') ($receipt|ConvertTo-Json -Compress);$receipt|ConvertTo-Json -Compress
 }
}catch{throw [InvalidOperationException]::new('MANAGED_START_REFUSED_OR_UNKNOWN_NO_RETRY')}
