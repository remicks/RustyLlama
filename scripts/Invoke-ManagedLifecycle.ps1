#requires -Version 7.5
# Review-only capture and explicitly approved single-use managed Stop/Restart. Never launches the app or sends inference.
[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateSet('Capture','Execute')][string]$Mode,
 [Parameter(Mandatory)][ValidateSet('stop','restart')][string]$Action,
 [Parameter(Mandatory)][string]$ExpectedHostExecutable,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHostSha256,
 [Parameter(Mandatory)][string]$StatusPath,
 [Parameter(Mandatory)][string]$ProposalFile,
 [ValidatePattern('^[a-f0-9]{64}$')][string]$ConfirmProposalSha256
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ManagedJobClient.ps1')
function Require([bool]$condition){if(!$condition){throw 'MANAGED_LIFECYCLE_REFUSED_NO_RETRY'}}
function Write-New([string]$path,[string]$text){$f=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None);try{$buf=[Text.UTF8Encoding]::new($false).GetBytes($text);$f.Write($buf);$f.Flush($true)}finally{$f.Dispose()}}
function Require-LocalOrdinaryParent([string]$path){
 $root=[IO.Path]::GetPathRoot($path);Require ($root -cmatch '^[A-Za-z]:\\$' -and ([IO.DriveInfo]::new($root)).DriveType -eq [IO.DriveType]::Fixed -and $path.Substring($root.Length) -notmatch ':')
 $dir=Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($path)) -Force
 while($null -ne $dir){Require (($dir -is [IO.DirectoryInfo]) -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0);$dir=$dir.Parent}
}
function Read-Snapshot {
 $st=Get-Content -LiteralPath $StatusPath -Raw|ConvertFrom-Json -AsHashtable
 $res=Invoke-RustyLlamaManagedJob -ExpectedHostExecutable $ExpectedHostExecutable -ExpectedHostVersion 1.0.14 -ExpectedHostSha256 $ExpectedHostSha256 -StatusPath $StatusPath -Request @{protocol=1;operation='status';timeoutSeconds=10} -TimeoutSeconds 15
 $rt=$res.runtime;$control=$rt.lifecycleControl
 Require ($res.status -ceq 'ok' -and $rt.mode -ceq 'managed' -and $rt.state -ceq 'Ready' -and $rt.gamingMode -eq $false -and $null -eq $rt.active -and $rt.queued -eq 0 -and $control.available -eq $true -and @($control.operations).Count -eq 2 -and $Action -cin $control.operations -and $control.selectedProfileId -cmatch '^[a-f0-9]{32}$' -and $control.ownerIdentity -cmatch '^[a-f0-9]{64}$')
 $after=Get-Content -LiteralPath $StatusPath -Raw|ConvertFrom-Json -AsHashtable
 Require ($st.brokerInstance -cmatch '^[a-f0-9]{32}$' -and $after.brokerInstance -ceq $st.brokerInstance -and $after.hostProcessId -eq $st.hostProcessId)
 return [ordered]@{hostInstance=$st.brokerInstance;selectedProfileId=$control.selectedProfileId;ownerIdentity=$control.ownerIdentity}
}
try {
 $file=[IO.Path]::GetFullPath($ProposalFile); Require-LocalOrdinaryParent $file; Require-LocalOrdinaryParent ([IO.Path]::GetFullPath($StatusPath)); Require-LocalOrdinaryParent ([IO.Path]::GetFullPath($ExpectedHostExecutable))
 if($Mode -ceq 'Capture'){
  Require (!$ConfirmProposalSha256)
  $snap=Read-Snapshot
  $proposal=[ordered]@{schema=1;operation=$Action;hostVersion='1.0.14';hostSha256=$ExpectedHostSha256;hostInstance=$snap.hostInstance;requestId=[Guid]::NewGuid().ToString('N');selectedProfileId=$snap.selectedProfileId;ownerIdentity=$snap.ownerIdentity;timeoutSeconds=600}
  Write-New $file ($proposal|ConvertTo-Json -Compress)
  [ordered]@{status='lifecycle_proposed_not_approved';operation=$Action;proposalSha256=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant();requestId=$proposal.requestId;profileId=$proposal.selectedProfileId}|ConvertTo-Json -Compress
 }else{
  $fi=Get-Item -LiteralPath $file -Force;Require ($fi.Length -le 4096 -and ($fi.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and $ConfirmProposalSha256)
  # Hash exact bytes read, reconstruct typed payload only from explicitly validated fields.
  $bytes=[IO.File]::ReadAllBytes($file);Require (([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()) -ceq $ConfirmProposalSha256)
  $q=[Text.UTF8Encoding]::new($false,$true).GetString($bytes)|ConvertFrom-Json -AsHashtable
  Require ($q.Count -eq 9 -and $q.schema -eq 1 -and $q.operation -ceq $Action -and $q.hostVersion -ceq '1.0.14' -and $q.hostSha256 -ceq $ExpectedHostSha256 -and $q.requestId -cmatch '^[a-f0-9]{32}$' -and $q.hostInstance -cmatch '^[a-f0-9]{32}$' -and $q.selectedProfileId -cmatch '^[a-f0-9]{32}$' -and $q.ownerIdentity -cmatch '^[a-f0-9]{64}$' -and $q.timeoutSeconds -eq 600)
  $snap=Read-Snapshot
  Require ($snap.hostInstance -ceq $q.hostInstance -and $snap.selectedProfileId -ceq $q.selectedProfileId -and $snap.ownerIdentity -ceq $q.ownerIdentity)
  Write-New ($file+'.attempt') (@{requestId=$q.requestId;proposalSha256=$ConfirmProposalSha256;status='attempt_started_no_retry'}|ConvertTo-Json -Compress)
  $res=Invoke-RustyLlamaManagedJob -ExpectedHostExecutable $ExpectedHostExecutable -ExpectedHostVersion 1.0.14 -ExpectedHostSha256 $ExpectedHostSha256 -StatusPath $StatusPath -Request @{protocol=1;operation=$Action;hostInstance=$q.hostInstance;requestId=$q.requestId;timeoutSeconds=600;control=@{expectedSelectedProfileId=$q.selectedProfileId;expectedOwnerIdentity=$q.ownerIdentity}} -TimeoutSeconds 610
  if($res.status -ceq ($Action+'_completed')){
   $rt=$res.runtime;Require ($rt.requestId -ceq $q.requestId -and $rt.hostInstance -ceq $q.hostInstance -and $rt.profileId -ceq $q.selectedProfileId -and $rt.cleanup -ceq 'verified' -and (($Action -ceq 'stop' -and $rt.state -ceq 'Stopped') -or ($Action -ceq 'restart' -and $rt.state -ceq 'Ready' -and $rt.compute -cmatch '^GPU' -and $rt.context -is [long] -and $rt.context -gt 0)))
   $receipt=[ordered]@{status=($Action+'_completed');requestId=$q.requestId;profileId=$rt.profileId;state=$rt.state;cleanup=$rt.cleanup;proposalSha256=$ConfirmProposalSha256}
   if($Action -ceq 'restart'){$receipt.context=$rt.context;$receipt.compute=$rt.compute}
  }else{$receipt=[ordered]@{status='lifecycle_not_completed_no_retry';requestId=$q.requestId;proposalSha256=$ConfirmProposalSha256}}
  Write-New ($file+'.result') ($receipt|ConvertTo-Json -Compress);$receipt|ConvertTo-Json -Compress
 }
}catch{throw [InvalidOperationException]::new('MANAGED_LIFECYCLE_REFUSED_OR_UNKNOWN_NO_RETRY')}
