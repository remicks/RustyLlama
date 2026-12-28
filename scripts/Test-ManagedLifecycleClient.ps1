#requires -Version 7.5
param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root already exists'}
New-Item -ItemType Directory -Path $FixtureRoot|Out-Null
$hostHash=(Get-FileHash -LiteralPath $FixtureExe).Hash.ToLowerInvariant()
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--managed-image-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try{
 $statusPath=Join-Path $FixtureRoot 'connection.json';$until=[DateTime]::UtcNow.AddSeconds(15)
 do{Start-Sleep -Milliseconds 100;$status=if(Test-Path -LiteralPath $statusPath){Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable}else{$null}}while(($null -eq $status -or $status.state -ne 'Ready') -and [DateTime]::UtcNow -lt $until)
 if($status.state -ne 'Ready'){throw 'Fixture not Ready'}
 $common=@{ExpectedHostExecutable=$FixtureExe;ExpectedHostSha256=$hostHash;StatusPath=$statusPath;ProposalFile=(Join-Path $FixtureRoot 'restart-proposal.json')};$old=$status.processId
 $capture=& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Capture -Action restart|ConvertFrom-Json
 if($capture.status -cne 'lifecycle_proposed_not_approved' -or (Test-Path -LiteralPath ($common.ProposalFile+'.attempt'))){throw 'Capture launched control'}
 'PASS: Native lifecycle capture authenticates exact Ready owner and writes only reviewed proposal.'
 $bad=$false;try{& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Execute -Action stop -ConfirmProposalSha256 $capture.proposalSha256}catch{$bad=$true}
 if(!$bad -or (Test-Path -LiteralPath ($common.ProposalFile+'.attempt'))){throw 'Changed action accepted'}
 'PASS: Action substitution refused before any attempt.'
 $r=& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Execute -Action restart -ConfirmProposalSha256 $capture.proposalSha256|ConvertFrom-Json
 if($r.status -cne 'restart_completed' -or $r.profileId -cne $capture.profileId -or $r.context -ne 8192 -or $r.compute -notmatch '25 layers' -or $r.cleanup -cne 'verified'){throw 'Restart receipt mismatch'}
 $meta=Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable;if($meta.state -cne 'Ready' -or $meta.processId -eq $old){throw 'Owner did not restart'}
 'PASS: Reviewed Restart runs exact synthetic profile and verifies old-owner cleanup and new Ready.'
 $bad=$false;try{& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Execute -Action restart -ConfirmProposalSha256 $capture.proposalSha256}catch{$bad=$true};if(!$bad){throw 'Replay accepted'}
 'PASS: Repeated Restart cannot recycle replacement owner.'
 $common.ProposalFile=Join-Path $FixtureRoot 'stop-proposal.json';$capture=& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Capture -Action stop|ConvertFrom-Json
 $r=& (Join-Path $PSScriptRoot 'Invoke-ManagedLifecycle.ps1') @common -Mode Execute -Action stop -ConfirmProposalSha256 $capture.proposalSha256|ConvertFrom-Json
 $meta=Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable;if($r.status -cne 'stop_completed' -or $r.state -cne 'Stopped' -or $r.cleanup -cne 'verified' -or $meta.state -cne 'Stopped' -or $null -ne $meta.processId){throw 'Stop receipt mismatch'}
 'PASS: Reviewed Stop confirms only exact synthetic owner stopped, no restart or inference.'
 Set-Content -LiteralPath (Join-Path $FixtureRoot 'finish.flag') -Value 'done';if(!$p.WaitForExit(10000) -or $p.ExitCode -ne 0){throw 'Synthetic host did not exit cleanly'}
}finally{$p.Refresh();if(!$p.HasExited){Stop-Process -InputObject $p;[void]$p.WaitForExit(5000)};$p.Dispose()}
