#requires -Version 7.5
param([Parameter(Mandatory)][string]$FixtureExe)
$ErrorActionPreference='Stop'
$l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$l.ExclusiveAddressUse=$true
try{
 $l.Start();$port=$l.LocalEndpoint.Port;$c=[Net.Sockets.TcpClient]::new();$c.Connect('127.0.0.1',$port);$a=$l.AcceptTcpClient()
 try{$a.Client.Shutdown([Net.Sockets.SocketShutdown]::Send);Start-Sleep -Milliseconds 200;$c.Client.Close();$a.Close()}finally{$a.Dispose();$c.Dispose()}
}finally{$l.Stop()}
Start-Sleep -Milliseconds 200;$rows=@(Get-NetTCPConnection -LocalPort $port -ErrorAction SilentlyContinue)
if(!$rows.Count -or @($rows|Where-Object State -ne TimeWait).Count){throw 'Ephemeral TIME_WAIT native fixture unavailable'}
'PASS: Native ephemeral OS table reports TIME_WAIT only.'
& $FixtureExe --port-recovery-only $port
if($LASTEXITCODE){throw 'Port recovery fixture failed'}
