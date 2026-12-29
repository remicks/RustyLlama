# Dot-source this file in PowerShell 7. No eval, raw key, remote server, or arbitrary HTTP route.
# Pass a typed request object in memory; do not put private prompt text on the command line.
if (-not ('RustyLlama.ManagedPipeNative' -as [type])) {
    Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace RustyLlama {
 public static class ManagedPipeNative {
  [DllImport("kernel32.dll", SetLastError=true)]
  public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
 }
}
"@
}
function Assert-RustyLlamaManagedPipeOwner([IO.Pipes.PipeStream]$Pipe) {
    # CurrentUserOnly on Windows compares token default Owner, which may be Administrators
    # on elevation (dotnet/runtime#123903). Verify the actual connected handle's owner is
    # the current User SID before sending any data; no fallback or broader server DACL.
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $pipeOwner=[IO.Pipes.PipesAclExtensions]::GetAccessControl($Pipe).GetOwner([Security.Principal.SecurityIdentifier])
        if($null -eq $identity.User -or $pipeOwner -ne $identity.User){throw 'PIPE_OWNER_SID'}
    } finally {$identity.Dispose()}
}
function Invoke-RustyLlamaManagedJob {
    [CmdletBinding()]
    param(
      [Parameter(Mandatory)][System.Collections.IDictionary]$Request,
      [Parameter(Mandatory)][string]$ExpectedHostExecutable,
      [Parameter(Mandatory)][string]$StatusPath,
      [ValidateRange(15,610)][int]$TimeoutSeconds=185,
      [ValidateSet('1.0.7','1.0.8','1.0.9','1.0.10','1.0.11','1.0.12','1.0.13','1.0.14')][string]$ExpectedHostVersion='1.0.14',
      [string]$ExpectedHostSha256
    )
    $ErrorActionPreference='Stop'
    $client=$null; $cancel=$null; $owner=$null
    try {
        $f=Get-Item -LiteralPath $StatusPath -Force
        if($f.Length -gt 16384 -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'STATUS_INVALID'}
        $status=Get-Content -LiteralPath $StatusPath -Raw | ConvertFrom-Json -AsHashtable
        $expected=[IO.Path]::GetFullPath($ExpectedHostExecutable)
        if($status.app -cne 'RustyLlama' -or $status.version -cne $ExpectedHostVersion -or $status.mode -cne 'managed' -or
            $status.protectedApiKey -ne $null -or $status.endpoint -ne $null -or $status.brokerPipe -cnotmatch '^RustyLlama-Jobs-[A-F0-9]{24}$' -or
            $status.brokerInstance -cnotmatch '^[a-f0-9]{32}$' -or $status.hostProcessId -isnot [long] -or $status.hostProcessId -le 0 -or $status.hostProcessId -gt [int]::MaxValue){throw 'STATUS_INVALID'}
        $version=[Diagnostics.FileVersionInfo]::GetVersionInfo($expected)
        if(("$($version.FileMajorPart).$($version.FileMinorPart).$($version.FileBuildPart)") -cne $ExpectedHostVersion){throw 'HOST_VERSION'}
        if($ExpectedHostSha256) {
            if($ExpectedHostSha256 -cnotmatch '^[a-f0-9]{64}$' -or (Get-FileHash -LiteralPath $expected -Algorithm SHA256).Hash.ToLowerInvariant() -cne $ExpectedHostSha256){throw 'HOST_HASH'}
        }
        $owner=Get-Process -Id ([int]$status.hostProcessId)
        if(-not [string]::Equals($owner.Path,$expected,[StringComparison]::OrdinalIgnoreCase)){throw 'HOST_IDENTITY'}
        $started=$owner.StartTime.ToUniversalTime().Ticks
        $cancel=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($TimeoutSeconds))
        $client=[IO.Pipes.NamedPipeClientStream]::new('.',[string]$status.brokerPipe,[IO.Pipes.PipeDirection]::InOut,
            [IO.Pipes.PipeOptions]::Asynchronous)
        [void]$client.ConnectAsync(5000,$cancel.Token).GetAwaiter().GetResult()
        Assert-RustyLlamaManagedPipeOwner $client
        [uint32]$actual=0
        if(-not [RustyLlama.ManagedPipeNative]::GetNamedPipeServerProcessId($client.SafePipeHandle,[ref]$actual) -or $actual -ne $status.hostProcessId){throw 'PIPE_OWNER'}
        $owner.Refresh()
        if($owner.HasExited -or $owner.StartTime.ToUniversalTime().Ticks -ne $started){throw 'HOST_CHANGED'}
        $utf8=[Text.UTF8Encoding]::new($false,$true)
        if($Request.operation -ceq 'byte') {
            if($Request.Contains('hostInstance') -or $Request.Contains('requestId')){throw 'CALLER_REPLAY_ID'}
            $payload=[ordered]@{}; foreach($k in $Request.Keys){$payload[$k]=$Request[$k]}
            $payload.hostInstance=$status.brokerInstance; $payload.requestId=[Guid]::NewGuid().ToString('N')
        } elseif($Request.operation -ceq 'image') {
            if($ExpectedHostVersion -cnotin @('1.0.8','1.0.9','1.0.10','1.0.11','1.0.12','1.0.13','1.0.14') -or !$ExpectedHostSha256 -or
                $Request.hostInstance -cne $status.brokerInstance -or $Request.requestId -cnotmatch '^[a-f0-9]{32}$' -or
                $Request.timeoutSeconds -lt 30 -or $Request.timeoutSeconds -gt 600 -or $TimeoutSeconds -lt ($Request.timeoutSeconds+5)){throw 'IMAGE_PROPOSAL_IDENTITY'}
            $payload=$Request
        } elseif($Request.operation -ceq 'start') {
            if($ExpectedHostVersion -cnotin @('1.0.9','1.0.10','1.0.11','1.0.12','1.0.13','1.0.14') -or !$ExpectedHostSha256 -or
                $Request.hostInstance -cne $status.brokerInstance -or $Request.requestId -cnotmatch '^[a-f0-9]{32}$' -or
                $Request.timeoutSeconds -lt 30 -or $Request.timeoutSeconds -gt 600 -or $TimeoutSeconds -lt ($Request.timeoutSeconds+5)){throw 'START_PROPOSAL_IDENTITY'}
            $payload=$Request
        } elseif($Request.operation -cin @('stop','restart')) {
            if($ExpectedHostVersion -cnotin @('1.0.10','1.0.11','1.0.12','1.0.13','1.0.14') -or !$ExpectedHostSha256 -or
                $Request.hostInstance -cne $status.brokerInstance -or $Request.requestId -cnotmatch '^[a-f0-9]{32}$' -or
                $Request.timeoutSeconds -lt 30 -or $Request.timeoutSeconds -gt 600 -or $TimeoutSeconds -lt ($Request.timeoutSeconds+5)){throw 'LIFECYCLE_PROPOSAL_IDENTITY'}
            $payload=$Request
        } else {$payload=$Request}
        $bytes=$utf8.GetBytes((ConvertTo-Json -InputObject $payload -Depth 8 -Compress))
        if($bytes.Length -lt 1 -or $bytes.Length -gt 262144){throw 'FRAME_INVALID'}
        $header=[BitConverter]::GetBytes([int]$bytes.Length)
        [void]$client.WriteAsync($header,0,4,$cancel.Token).GetAwaiter().GetResult()
        [void]$client.WriteAsync($bytes,0,$bytes.Length,$cancel.Token).GetAwaiter().GetResult()
        [void]$client.FlushAsync($cancel.Token).GetAwaiter().GetResult()
        function Read-Exact([byte[]]$buffer) {
            $offset=0
            while($offset -lt $buffer.Length){
                $n=$client.ReadAsync($buffer,$offset,$buffer.Length-$offset,$cancel.Token).GetAwaiter().GetResult()
                if($n -le 0){throw 'PIPE_DISCONNECTED'}; $offset+=$n
            }
        }
        Read-Exact $header
        $size=[BitConverter]::ToInt32($header,0)
        if($size -lt 1 -or $size -gt 262144){throw 'FRAME_INVALID'}
        $response=[byte[]]::new($size); Read-Exact $response
        $owner.Refresh()
        if($owner.HasExited -or $owner.StartTime.ToUniversalTime().Ticks -ne $started){throw 'HOST_CHANGED'}
        $value=ConvertFrom-Json -InputObject ($utf8.GetString($response)) -AsHashtable
        $allowed=if($Request.operation -ceq 'image'){@('image_completed','image_incomplete','rejected','cancelled')}elseif($Request.operation -ceq 'start'){@('start_completed','rejected','cancelled')}elseif($Request.operation -ceq 'stop'){@('stop_completed','rejected','cancelled')}elseif($Request.operation -ceq 'restart'){@('restart_completed','rejected','cancelled')}else{@('ok','draft_unverified','rejected','cancelled')}
        if($value.protocol -ne 1 -or $value.status -cnotin $allowed){throw 'INVALID_RESPONSE'}
        return $value
    } catch {
        # No raw exception may print a prompt, request or runtime credential.
        throw [InvalidOperationException]::new('MANAGED_JOB_CLIENT_FAILED')
    } finally {
        if($client){$client.Dispose()}
        if($cancel){$cancel.Dispose()}
        if($owner){$owner.Dispose()}
    }
}
