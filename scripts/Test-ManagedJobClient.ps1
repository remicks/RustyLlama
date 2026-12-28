param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ManagedJobClient.ps1')
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root already exists'}
New-Item -ItemType Directory -Path $FixtureRoot | Out-Null
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--managed-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try {
  $status=Join-Path $FixtureRoot 'connection.json'
  $deadline=[DateTime]::UtcNow.AddSeconds(10)
  while(!(Test-Path -LiteralPath $status) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 50}
  $r=Invoke-RustyLlamaManagedJob -Request @{protocol=1;operation='status'} -ExpectedHostExecutable $FixtureExe -ExpectedHostVersion 1.0.12 -StatusPath $status
  if($r -isnot [System.Collections.IDictionary] -or $r.status -cne 'ok' -or $r.runtime.mode -cne 'managed'){throw 'status contract failed'}
  'PASS: PowerShell client connected to trusted same-user process, checked version/PID and returned one typed object.'
  $fakeName='RustyLlama-Jobs-'+[Guid]::NewGuid().ToString('N').Substring(0,24).ToUpperInvariant()
  $fakePipe=[IO.Pipes.NamedPipeServerStream]::new($fakeName,'InOut',1,'Byte',([IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly))
  try {
    $spoof=Get-Content -LiteralPath $status -Raw | ConvertFrom-Json -AsHashtable; $spoof.brokerPipe=$fakeName
    $spoofPath=Join-Path $FixtureRoot 'spoof.json'; $spoof | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $spoofPath -Encoding utf8
    $wait=$fakePipe.WaitForConnectionAsync()
    $rejected=$false
    try {Invoke-RustyLlamaManagedJob -Request @{protocol=1;operation='status'} -ExpectedHostExecutable $FixtureExe -ExpectedHostVersion 1.0.12 -StatusPath $spoofPath | Out-Null}
    catch {$rejected=$true}
    if(!$rejected){throw 'spoofed peer accepted'}
    [void]$wait.Wait(3000)
    if($wait.IsCompletedSuccessfully) {
      $byte=[byte[]]::new(1)
      try {$n=$fakePipe.ReadAsync($byte,0,1).GetAwaiter().GetResult()}catch [IO.IOException]{$n=0}
      if($n -ne 0){throw 'request bytes leaked to wrong peer'}
    }
    'PASS: forged discovery pointing to different same-user pipe PID rejected before request bytes.'
  } finally {$fakePipe.Dispose()}
} finally {
  $p.Refresh(); if(!$p.HasExited){Stop-Process -InputObject $p; $p.WaitForExit(5000) | Out-Null}
  $p.Dispose()
}
