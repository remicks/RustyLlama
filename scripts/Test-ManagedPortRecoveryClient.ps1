#requires -Version 7.5
param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root exists'}
New-Item -ItemType Directory $FixtureRoot|Out-Null;$h=(Get-FileHash -LiteralPath $FixtureExe).Hash.ToLowerInvariant()
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--port-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try{
 $statusPath=Join-Path $FixtureRoot 'connection.json';$until=[DateTime]::UtcNow.AddSeconds(15)
 do{Start-Sleep -Milliseconds 100;$status=if(Test-Path -LiteralPath $statusPath){Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable}else{$null}}while(($null -eq $status -or $status.state -ne 'Stopped') -and [DateTime]::UtcNow -lt $until)
 if($status.state -ne 'Stopped'){throw 'Fixture not stopped'}
 $common=@{ExpectedHostExecutable=$FixtureExe;ExpectedHostSha256=$h;StatusPath=$statusPath;ProposalFile=(Join-Path $FixtureRoot 'initial-proposal.json')}
 $capture=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Capture|ConvertFrom-Json
 if($capture.recoveryOnly){throw 'initial normal start classified as recovery'}
 $result=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Start -ConfirmProposalSha256 $capture.proposalSha256|ConvertFrom-Json
 $status=Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable
 if($result.status -cne 'start_not_completed_no_retry' -or $status.state -cne 'Failed' -or $status.lifecycle.lastStartFailure.Code -cne 'PORT_UNAVAILABLE'){throw 'fixture failure not recorded'}
 'PASS: Exact typed client records initial foreign-port refusal and no-retry result.'
 Set-Content -LiteralPath (Join-Path $FixtureRoot 'release-port.flag') -Value 'release';Start-Sleep -Milliseconds 300
 $status=Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable;if($status.state -cne 'Failed'){throw 'unexpected automatic retry'}
 'PASS: Releasing foreign listener does not auto-retry or launch model.'
 $common.ProposalFile=Join-Path $FixtureRoot 'recovery-proposal.json';$cap=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Capture|ConvertFrom-Json
 if(!$cap.recoveryOnly -or $cap.profileId -cne $capture.profileId){throw 'fresh recovery capture mismatch'}
 'PASS: Fresh reviewed proposal explicitly identifies clean-failure recovery.'
 $r=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Start -ConfirmProposalSha256 $cap.proposalSha256|ConvertFrom-Json
 if($r.status -cne 'start_completed' -or $r.profileId -cne $cap.profileId -or $r.context -ne 8192 -or $r.compute -notmatch '25 layers'){throw 'Recovery failed'}
 'PASS: Fresh explicit recovery succeeds exact synthetic Vulkan profile with one attempt.'
 Set-Content -LiteralPath (Join-Path $FixtureRoot 'finish.flag') -Value 'done';if(!$p.WaitForExit(10000) -or $p.ExitCode -ne 0){throw 'Synthetic host did not exit cleanly'}
}finally{$p.Refresh();if(!$p.HasExited){Stop-Process -InputObject $p;[void]$p.WaitForExit(5000)};$p.Dispose()}
