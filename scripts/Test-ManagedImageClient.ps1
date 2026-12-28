#requires -Version 7.5
param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ManagedJobClient.ps1')
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root already exists'}
New-Item -ItemType Directory -Path $FixtureRoot|Out-Null
$hostHash=(Get-FileHash -LiteralPath $FixtureExe).Hash.ToLowerInvariant()
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--managed-image-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try {
 $statusPath=Join-Path $FixtureRoot 'connection.json'
 $until=[DateTime]::UtcNow.AddSeconds(15)
 do{
  Start-Sleep -Milliseconds 100
  $status=if(Test-Path -LiteralPath $statusPath){Get-Content -LiteralPath $statusPath -Raw|ConvertFrom-Json -AsHashtable}else{$null}
 }while(($null -eq $status -or $status.state -ne 'Ready') -and [DateTime]::UtcNow -lt $until)
 if($status.state -ne 'Ready'){throw 'Synthetic fixture not ready'}
 $common=@{ExpectedHostExecutable=$FixtureExe;ExpectedHostVersion='1.0.12';ExpectedHostSha256=$hostHash;StatusPath=$statusPath}
 $cap=Invoke-RustyLlamaManagedJob @common -Request @{protocol=1;operation='status'}
 $image=$cap.runtime.imageDispatch
 if($cap.status -ne 'ok' -or !$image.available){throw 'Synthetic image capability unavailable'}
 $id=[Guid]::NewGuid().ToString('N')
 $request=@{protocol=1;operation='image';hostInstance=$status.brokerInstance;requestId=$id;timeoutSeconds=60;
   image=@{presetId='sdxl-draft-512';prompt='Synthetic typed image client smoke';seed=42;
     expectedSelectedProfileId=$image.selectedProfileId;expectedTextIdentity=$image.textIdentity;expectedImageIdentity=$image.imageIdentity}}
 $r=Invoke-RustyLlamaManagedJob @common -Request $request -TimeoutSeconds 65
 $m=$r.image
 if($r.status -ne 'image_completed' -or $m.requestId -cne $id -or $m.hostInstance -cne $status.brokerInstance -or
   $m.restoration -cne 'restored' -or $m.priorTextProfileId -cne $image.selectedProfileId -or $m.restoredTextProfileId -cne $image.selectedProfileId -or
   $m.outputId -cnotmatch '^[a-f0-9]{32}$' -or $m.outputRelativePath -cne ("ManagedImages/"+$m.outputId+"/image.png") -or
   $m.width -ne 512 -or $m.height -ne 512 -or $m.seed -ne 42){throw 'Managed image typed receipt mismatch'}
 $file=Join-Path $FixtureRoot $m.outputRelativePath
 if((Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() -cne $m.sha256 -or (Get-Item -LiteralPath $file).Length -ne $m.byteLength){throw 'Managed image output identity mismatch'}
 'PASS: Actual v1.0.12 typed PowerShell image request through synthetic host, exact reviewed IDs and identities, image path/hash/size, exact prior text restored.'
 $replay=Invoke-RustyLlamaManagedJob @common -Request $request -TimeoutSeconds 65
 if($replay.status -ne 'rejected'){throw 'Image request replay was not rejected'}
 'PASS: Typed PowerShell image replay rejected; no raw fallback.'
 Set-Content -LiteralPath (Join-Path $FixtureRoot 'finish.flag') -Value 'done'
 if(!$p.WaitForExit(10000) -or $p.ExitCode -ne 0){throw 'Synthetic host did not exit cleanly'}
} finally {
 $p.Refresh()
 if(!$p.HasExited){Stop-Process -InputObject $p;[void]$p.WaitForExit(5000)}
 $p.Dispose()
}
