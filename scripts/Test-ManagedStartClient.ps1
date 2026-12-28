#requires -Version 7.5
param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root already exists'}
New-Item -ItemType Directory -Path $FixtureRoot|Out-Null
$hostHash=(Get-FileHash -LiteralPath $FixtureExe).Hash.ToLowerInvariant()
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--managed-start-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try {
 $statusPath=Join-Path $FixtureRoot 'connection.json';$until=[DateTime]::UtcNow.AddSeconds(15)
 do{Start-Sleep -Milliseconds 100;$status=if(Test-Path -LiteralPath $statusPath){Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable}else{$null}}while(($null -eq $status -or $status.state -ne 'Stopped') -and [DateTime]::UtcNow -lt $until)
 if($status.state -ne 'Stopped'){throw 'Fixture not stopped'}
 $common=@{ExpectedHostExecutable=$FixtureExe;ExpectedHostSha256=$hostHash;StatusPath=$statusPath;ProposalFile=(Join-Path $FixtureRoot 'start-proposal.json')}
 $capture=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Capture | ConvertFrom-Json
 if($capture.status -cne 'start_proposed_not_approved' -or (Test-Path -LiteralPath ($common.ProposalFile+'.attempt'))){throw 'Capture launched work'}
 'PASS: Native typed Start capture authenticates exact peer and writes only proposal.'
 $bad=$false;try{& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Start -ConfirmProposalSha256 ('0'*64)}catch{$bad=$true}
 if(!$bad -or (Test-Path -LiteralPath ($common.ProposalFile+'.attempt'))){throw 'Wrong proposal pin accepted'}
 'PASS: Wrong confirmation digest refuses before attempt.'
 $result=& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Start -ConfirmProposalSha256 $capture.proposalSha256|ConvertFrom-Json
 if($result.status -cne 'start_completed' -or $result.profileId -cne $capture.profileId -or $result.context -ne 8192 -or $result.compute -notmatch '25 layers offloaded'){throw 'Native typed start result mismatch'}
 'PASS: Reviewed PowerShell Start request succeeds against isolated fake backend, exact profile and receipt.'
 $bad=$false;try{& (Join-Path $PSScriptRoot 'Invoke-ManagedStart.ps1') @common -Mode Start -ConfirmProposalSha256 $capture.proposalSha256}catch{$bad=$true}
 if(!$bad){throw 'Start replay accepted'}
 'PASS: Repeated exact proposal cannot start a second time.'
 Set-Content -LiteralPath (Join-Path $FixtureRoot 'finish.flag') -Value 'done'
 if(!$p.WaitForExit(10000) -or $p.ExitCode -ne 0){throw 'Synthetic host did not exit cleanly'}
} finally {
 $p.Refresh();if(!$p.HasExited){Stop-Process -InputObject $p;[void]$p.WaitForExit(5000)};$p.Dispose()
}
