param([Parameter(Mandatory)][string]$FixtureExe,[Parameter(Mandatory)][string]$FixtureRoot,[switch]$RequireElevatedOwnerFixture)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ManagedJobClient.ps1')
if(Test-Path -LiteralPath $FixtureRoot){throw 'Fixture root already exists'}
New-Item -ItemType Directory -Path $FixtureRoot | Out-Null
$p=Start-Process -FilePath $FixtureExe -ArgumentList @('--managed-client-fixture',('"'+$FixtureRoot+'"')) -WindowStyle Hidden -PassThru
try {
  $status=Join-Path $FixtureRoot 'connection.json'
  $deadline=[DateTime]::UtcNow.AddSeconds(10)
  while(!(Test-Path -LiteralPath $status) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 50}
  $r=Invoke-RustyLlamaManagedJob -Request @{protocol=1;operation='status'} -ExpectedHostExecutable $FixtureExe -ExpectedHostVersion 1.0.14 -StatusPath $status
  if($r -isnot [System.Collections.IDictionary] -or $r.status -cne 'ok' -or $r.runtime.mode -cne 'managed'){throw 'status contract failed'}
  'PASS: PowerShell client connected to trusted same-user process, checked version/PID and returned one typed object.'
  $fakeName='RustyLlama-Jobs-'+[Guid]::NewGuid().ToString('N').Substring(0,24).ToUpperInvariant()
  $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
  try {
    $security=[IO.Pipes.PipeSecurity]::new(); $security.SetOwner($identity.User); $security.SetAccessRuleProtection($true,$false)
    $security.AddAccessRule([IO.Pipes.PipeAccessRule]::new($identity.User,[IO.Pipes.PipeAccessRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))
    $fakePipe=[IO.Pipes.NamedPipeServerStreamAcl]::Create($fakeName,'InOut',1,'Byte',[IO.Pipes.PipeOptions]::Asynchronous,0,0,$security)
  } finally {$identity.Dispose()}
  try {
    $spoof=Get-Content -LiteralPath $status -Raw | ConvertFrom-Json -AsHashtable; $spoof.brokerPipe=$fakeName
    $spoofPath=Join-Path $FixtureRoot 'spoof.json'; $spoof | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $spoofPath -Encoding utf8
    $wait=$fakePipe.WaitForConnectionAsync()
    $rejected=$false
    try {Invoke-RustyLlamaManagedJob -Request @{protocol=1;operation='status'} -ExpectedHostExecutable $FixtureExe -ExpectedHostVersion 1.0.14 -StatusPath $spoofPath | Out-Null}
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
  # Only an elevated process can assign Administrators ownership. On hosted elevated Windows,
  # exercise a real connected handle with a user-only DACL but the wrong actual owner SID.
  $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
  try {
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
      $wrongName='RustyLlama-Jobs-'+[Guid]::NewGuid().ToString('N').Substring(0,24).ToUpperInvariant()
      $wrongSecurity=[IO.Pipes.PipeSecurity]::new()
      $wrongSecurity.SetOwner([Security.Principal.SecurityIdentifier]::new([Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid,$null))
      $wrongSecurity.SetAccessRuleProtection($true,$false)
      $wrongSecurity.AddAccessRule([IO.Pipes.PipeAccessRule]::new($identity.User,[IO.Pipes.PipeAccessRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))
      $wrong=[IO.Pipes.NamedPipeServerStreamAcl]::Create($wrongName,'InOut',1,'Byte',[IO.Pipes.PipeOptions]::Asynchronous,0,0,$wrongSecurity)
      $client=[IO.Pipes.NamedPipeClientStream]::new('.',$wrongName,'InOut',[IO.Pipes.PipeOptions]::Asynchronous)
      try {
        $wait=$wrong.WaitForConnectionAsync();$client.Connect(3000);[void]$wait.Wait(3000)
        $refused=$false
        try {Assert-RustyLlamaManagedPipeOwner $client} catch {$refused=$_.Exception.Message -eq 'PIPE_OWNER_SID'}
        if(!$refused){throw 'wrong pipe owner accepted'}
        $client.Dispose();$byte=[byte[]]::new(1)
        try {$n=$wrong.ReadAsync($byte,0,1).GetAwaiter().GetResult()}catch [IO.IOException]{$n=0}
        if($n -ne 0){throw 'request bytes leaked to wrong owner'}
        'PASS: Connected elevated Administrators-owned pipe rejected by exact User SID before request bytes.'
      } finally {$client.Dispose();$wrong.Dispose()}
    } elseif($RequireElevatedOwnerFixture){throw 'Hosted release gate requires an elevated wrong-owner pipe fixture.'} else {'SKIP: Actual foreign-owner pipe fixture requires an elevated disposable Windows runner.'}
  } finally {$identity.Dispose()}

} finally {
  $p.Refresh(); if(!$p.HasExited){Stop-Process -InputObject $p; $p.WaitForExit(5000) | Out-Null}
  $p.Dispose()
}
