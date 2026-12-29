using System.Text.Json;

namespace RustyLlama;

public sealed record ManagedStartRequest(string? ExpectedSelectedProfileId,string? ExpectedTextIdentity);
public sealed record ManagedStopDiagnostic(string Reason,string? ProfileId,string? RequestId,DateTimeOffset Utc,string Cleanup);
public sealed record ManagedByteFailureDiagnostic(string RequestId,string Reason,string Phase,bool Dispatched,DateTimeOffset Utc,string Cleanup)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ResponseDetail { get; init; }
}
public sealed record ManagedStopIntent(string Reason,DateTimeOffset Utc);
public sealed record ManagedStartFailure(string Code,string ProfileId,string? RequestId,DateTimeOffset Utc,bool RecoveryAvailable);

public sealed partial class ModelServer
{
    private ManagedStopDiagnostic? lastManagedStop;
    private ManagedByteFailureDiagnostic? lastByteFailure;
    private ManagedStopIntent? lastStopIntent;
    private ManagedStartFailure? lastStartFailure;
    private void RecordStartFailure(string code,string profileId,string? requestId,bool recoveryAvailable)
    { if(ManagedJobs)Volatile.Write(ref lastStartFailure,new(code,profileId,requestId,DateTimeOffset.UtcNow,recoveryAvailable)); }
    private void RecordStopIntent(string reason)
    { if(ManagedJobs)Volatile.Write(ref lastStopIntent,new(reason,DateTimeOffset.UtcNow)); }
    private void RecordStop(string reason,string? profileId,string? requestId)
    {
        if(ManagedJobs)Volatile.Write(ref lastManagedStop,new(reason,profileId,requestId,DateTimeOffset.UtcNow,
            ManagedRestartRequired?"unverified":"verified"));
    }
    private void RecordByteFailure(ManagedJobRequest request,string code,string phase,bool dispatched,ByteResponseDetail? responseDetail=null)
    {
        if(ManagedJobs && Guid.TryParseExact(request.RequestId,"N",out _))
        {
            Volatile.Write(ref lastByteFailure,new(request.RequestId!,code,phase,dispatched,DateTimeOffset.UtcNow,
                dispatched?(ManagedRestartRequired?"unverified":"verified"):"not_dispatched") { ResponseDetail=responseDetail?.ToString() });
            WriteStatus();
        }
    }
    internal object LifecycleDiagnostics()=>new { lastStop=Volatile.Read(ref lastManagedStop),lastByteFailure=Volatile.Read(ref lastByteFailure),
        lastStopIntent=Volatile.Read(ref lastStopIntent),lastStartFailure=Volatile.Read(ref lastStartFailure),restartRequired=ManagedRestartRequired };

    private sealed record StartSnapshot(long Epoch, string SelectedId,string Identity,string FileIdentity,ModelProfile Profile);
    private StartSnapshot CaptureStart(bool requireStopped,StatusRuntimeProofs? statusProofs=null)
    {
        if(!ManagedJobs || GamingMode || ManagedRestartRequired || Jobs.Snapshot.Paused || ImageBusy || Volatile.Read(ref shuttingDown)!=0)
            throw new InvalidOperationException("Managed explicit start unavailable.");
        if(requireStopped && (State is not ("Stopped" or "Failed") || process is not null || ActiveProfile is not null))
            throw new InvalidOperationException("Explicit start requires stopped text.");
        var prefs=store.Load();long epoch=ObserveDesiredConfiguration(prefs,false);
        var selected=prefs.Profiles.Where(p=>p.Id==prefs.SelectedId).ToArray();
        if(!prefs.ManagedJobs||prefs.GamingMode||selected.Length!=1||selected[0].Runtime!="llama.cpp"||selected[0].Acceleration!="Vulkan")
            throw new InvalidOperationException("Explicit start requires exact saved Vulkan profile.");
        var p=selected[0];p.Validate();
        if(requireStopped && idleProfile is { } sleeping && ProfileIdentity(sleeping)!=ProfileIdentity(p))
            throw new InvalidOperationException("Idle snapshot changed; use native start.");
        var fileIdentity=TextDispatchIdentity(p,statusProofs);
        if(requireStopped && State=="Failed" && (Volatile.Read(ref recoverablePortFailure) is not { } prior || prior.ProfileIdentity!=ProfileIdentity(p)||prior.FileIdentity!=fileIdentity))
            throw new InvalidOperationException("Only exact verified-clean local port failure may be recovered explicitly.");
        var identity=Digest(JsonSerializer.Serialize(new {epoch,identity=fileIdentity}));
        if(epoch!=DesiredEpoch || GamingMode || Volatile.Read(ref shuttingDown)!=0)throw new InvalidOperationException("Desired start state changed.");
        return new(epoch,p.Id,identity,fileIdentity,p);
    }
    private object StartControlStatus(StatusRuntimeProofs proofs)
    {
        try
        {
            proofs.Cancellation.ThrowIfCancellationRequested();
            var q=Jobs.Snapshot;
            if(q.Active is not null||q.Queued!=0)throw new InvalidOperationException();
            var s=CaptureStart(true,proofs);
            return new {available=true,selectedProfileId=(string?)s.SelectedId,textIdentity=(string?)s.Identity,recoveryOnly=State=="Failed"};
        }
        catch(OperationCanceledException) when(proofs.Cancellation.IsCancellationRequested){throw;}
        catch{return new {available=false,selectedProfileId=(string?)null,textIdentity=(string?)null,recoveryOnly=false};}
    }
    private static bool SameStart(StartSnapshot a,StartSnapshot b)=>a.Epoch==b.Epoch&&a.SelectedId==b.SelectedId&&a.Identity==b.Identity;
    private bool CanKeepStarted(StartSnapshot captured,CancellationToken token)
    {
        try{return !token.IsCancellationRequested && SameStart(captured,CaptureStart(false)) && OwnedExactReady(captured.Profile);}
        catch{return false;}
    }
    internal async Task<ManagedJobResponse> RunBrokerStartAsync(ManagedJobRequest r,CancellationToken caller)
    {
        if(r.Start is not { } a || r.ProfileId is not null || r.Messages is not null || r.MaxTokens is not null || r.Reasoning is not null ||
            r.ExpectedModelBytes is not null || r.ExpectedModelType is not null || r.RuntimeSha256 is not null || r.ModelFileSize is not null ||
            r.ModelLastWriteTicks is not null || r.Image is not null || r.TimeoutSeconds is not (>=30 and <=600) ||
            !Guid.TryParseExact(a.ExpectedSelectedProfileId,"N",out _) || !IsHexIdentity(a.ExpectedTextIdentity))
            return new(1,"rejected","INVALID_START_REQUEST");
        StartSnapshot proposed;
        try{proposed=CaptureStart(true);}catch{return new(1,"rejected","START_UNAVAILABLE");}
        if(a.ExpectedSelectedProfileId!=proposed.SelectedId||a.ExpectedTextIdentity!=proposed.Identity)
            return new(1,"rejected","START_IDENTITY_MISMATCH");
        using var lease=Jobs.TryEnter("Explicit managed start");
        if(lease is null)return new(1,"rejected","START_BUSY");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(caller,lease.Token);
        StartSnapshot accepted;
        try
        {
            linked.Token.ThrowIfCancellationRequested();accepted=CaptureStart(true);
            if(!SameStart(proposed,accepted))return new(1,"rejected","START_IDENTITY_MISMATCH");
        }
        catch(OperationCanceledException){return new(1,"cancelled","START_CANCELLED");}
        catch{return new(1,"rejected","START_UNAVAILABLE");}
        // Reuse the same desired-state cancellation hook as image restoration; the shared lease
        // makes the two transitions mutually exclusive. Explicit Start consumes a new epoch.
        lock(desiredSync)
        {
            if(linked.IsCancellationRequested || GamingMode || ManagedRestartRequired || accepted.Epoch!=DesiredEpoch || SettingsStamp()!=lastDesiredStamp)
                return new(1,"rejected","START_DESIRED_STATE_CHANGED");
            Interlocked.Increment(ref desiredEpoch);
            Volatile.Write(ref imageRestoreCancellation,linked);
        }
        StartSnapshot started;
        try
        {
            started=CaptureStart(true);
            if(started.SelectedId!=accepted.SelectedId || started.Epoch!=accepted.Epoch+1 || started.FileIdentity!=accepted.FileIdentity)
                return new(1,"rejected","START_DESIRED_STATE_CHANGED");
            linked.Token.ThrowIfCancellationRequested();idleProfile=null;
            await StartCoreAsync(started.Profile,linked.Token,r.RequestId).ConfigureAwait(false);
            var outcome=await CommitRestoredOrDrainAsync(()=>CanKeepStarted(started,linked.Token),()=>{
                lock(desiredSync)
                {
                    if(linked.IsCancellationRequested||GamingMode||ManagedRestartRequired||Volatile.Read(ref shuttingDown)!=0||started.Epoch!=DesiredEpoch||SettingsStamp()!=lastDesiredStamp||!OwnedExactReady(started.Profile))return null;
                    return new(1,"start_completed",Runtime:new { requestId=r.RequestId,hostInstance=r.HostInstance,profileId=started.SelectedId,state="Ready",context=started.Profile.Context,compute=Compute });
                }
            },async()=>{
                await StopCoreAsync("managed_start_suppressed",r.RequestId).ConfigureAwait(false);
                return !ManagedRestartRequired && !IsReady && process is null;
            }).ConfigureAwait(false);
            if(outcome.Committed is not null)return outcome.Committed;
            if(!outcome.CleanupVerified)QuarantineManagedRuntime();
            return new(1,linked.IsCancellationRequested?"cancelled":"rejected",ManagedRestartRequired?"START_RUNTIME_QUARANTINED":"START_DESIRED_STATE_CHANGED");
        }
        catch(Exception ex)
        {
            // StartCore owns its partial launch cleanup; any still-owned process is drained under this lease.
            if(process is not null || IsReady)
            {
                try{await StopCoreAsync("managed_start_failed",r.RequestId).ConfigureAwait(false);}catch{QuarantineManagedRuntime();}
            }
            return new(1,linked.IsCancellationRequested?"cancelled":"rejected",ManagedRestartRequired?"START_RUNTIME_QUARANTINED":linked.IsCancellationRequested?"START_CANCELLED":ex is LocalPortUnavailableException?"START_PORT_UNAVAILABLE":"START_FAILED");
        }
        finally{Interlocked.CompareExchange(ref imageRestoreCancellation,null,linked);}
    }
}
