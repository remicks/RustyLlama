using System.Diagnostics;
using System.Text.Json;

namespace RustyLlama;

public sealed record ManagedLifecycleRequest(string? ExpectedSelectedProfileId,string? ExpectedOwnerIdentity);

public sealed partial class ModelServer
{
    private sealed record ReadyControlSnapshot(StartSnapshot Saved,Process Owner,string OwnerIdentity);
    private ReadyControlSnapshot CaptureReadyControl(StatusRuntimeProofs? statusProofs=null)
    {
        var saved=CaptureStart(false,statusProofs);
        if(!OwnedExactReady(saved.Profile)||process is not {HasExited:false} owner)
            throw new InvalidOperationException("Exact Ready owner required.");
        // Opaque owner identity changes even if an idle-unload / wake returns the same profile
        // without changing the desired settings epoch. Never expose the process details to callers.
        var ownerIdentity=Digest(JsonSerializer.Serialize(new { saved.Identity,pid=owner.Id,started=owner.StartTime.ToUniversalTime().Ticks }));
        if(!ReferenceEquals(process,owner)||saved.Epoch!=DesiredEpoch||GamingMode||!OwnedExactReady(saved.Profile))
            throw new InvalidOperationException("Ready owner changed.");
        return new(saved,owner,ownerIdentity);
    }
    private object ReadyLifecycleStatus(StatusRuntimeProofs proofs)
    {
        try
        {
            proofs.Cancellation.ThrowIfCancellationRequested();
            var q=Jobs.Snapshot;if(q.Active is not null||q.Queued!=0)throw new InvalidOperationException();
            // An owner-less state cannot produce a Ready control proof. Avoid a full hash to
            // prove an already unavailable capability; CaptureReadyControl still rechecks it.
            if(!IsReady || process is null || ActiveProfile is null)throw new InvalidOperationException();
            var s=CaptureReadyControl(proofs);
            return new {available=true,selectedProfileId=(string?)s.Saved.SelectedId,ownerIdentity=(string?)s.OwnerIdentity,operations=new[]{"stop","restart"}};
        }
        catch(OperationCanceledException) when(proofs.Cancellation.IsCancellationRequested){throw;}
        catch{return new {available=false,selectedProfileId=(string?)null,ownerIdentity=(string?)null,operations=new[]{"stop","restart"}};}
    }
    private static bool SameReadyControl(ReadyControlSnapshot a,ReadyControlSnapshot b)=>
        SameStart(a.Saved,b.Saved)&&ReferenceEquals(a.Owner,b.Owner)&&a.OwnerIdentity==b.OwnerIdentity;
    internal async Task<ManagedJobResponse> RunBrokerLifecycleAsync(ManagedJobRequest r,CancellationToken caller)
    {
        bool restart=r.Operation=="restart";
        if(r.Operation is not ("stop" or "restart")||r.Control is not { } a||r.ProfileId is not null||r.Messages is not null||r.MaxTokens is not null||r.Reasoning is not null||
            r.ExpectedModelBytes is not null||r.ExpectedModelType is not null||r.RuntimeSha256 is not null||r.ModelFileSize is not null||r.ModelLastWriteTicks is not null||r.Image is not null||r.Start is not null||
            r.TimeoutSeconds is not (>=30 and <=600)||!Guid.TryParseExact(a.ExpectedSelectedProfileId,"N",out _)||!IsHexIdentity(a.ExpectedOwnerIdentity))
            return new(1,"rejected","INVALID_LIFECYCLE_REQUEST");
        ReadyControlSnapshot proposed;
        try{proposed=CaptureReadyControl();}catch{return new(1,"rejected","LIFECYCLE_UNAVAILABLE");}
        if(a.ExpectedSelectedProfileId!=proposed.Saved.SelectedId||a.ExpectedOwnerIdentity!=proposed.OwnerIdentity)
            return new(1,"rejected","LIFECYCLE_IDENTITY_MISMATCH");
        using var lease=Jobs.TryEnter(restart?"Explicit managed restart":"Explicit managed stop");
        if(lease is null)return new(1,"rejected","LIFECYCLE_BUSY");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(caller,lease.Token);
        ReadyControlSnapshot accepted;
        try
        {
            linked.Token.ThrowIfCancellationRequested();accepted=CaptureReadyControl();
            if(!SameReadyControl(proposed,accepted))return new(1,"rejected","LIFECYCLE_IDENTITY_MISMATCH");
        }
        catch(OperationCanceledException){return new(1,"cancelled","LIFECYCLE_CANCELLED");}
        catch{return new(1,"rejected","LIFECYCLE_UNAVAILABLE");}
        lock(desiredSync)
        {
            if(linked.IsCancellationRequested||GamingMode||ManagedRestartRequired||accepted.Saved.Epoch!=DesiredEpoch||SettingsStamp()!=lastDesiredStamp)
                return new(1,"rejected","LIFECYCLE_DESIRED_STATE_CHANGED");
            Interlocked.Increment(ref desiredEpoch);
            Volatile.Write(ref imageRestoreCancellation,linked);
        }
        bool stopping=false,cleanupVerified=false;
        string reason=restart?"managed_explicit_restart":"managed_explicit_stop";
        try
        {
            var now=CaptureReadyControl();
            if(now.Saved.Epoch!=accepted.Saved.Epoch+1||now.Saved.SelectedId!=accepted.Saved.SelectedId||now.Saved.FileIdentity!=accepted.Saved.FileIdentity||!ReferenceEquals(now.Owner,accepted.Owner))
                return new(1,"rejected","LIFECYCLE_IDENTITY_MISMATCH");
            linked.Token.ThrowIfCancellationRequested();
            // The same app-owned StopCore is used by native Stop. No direct shell/process control,
            // external owner adoption, arbitrary PID or forced kill operation exposed to clients.
            RecordStopIntent(reason);idleProfile=null;stopping=true;
            await StopCoreAsync(reason,r.RequestId).ConfigureAwait(false);
            cleanupVerified=!ManagedRestartRequired && process is null && State=="Stopped";
            if(!cleanupVerified){QuarantineManagedRuntime();return new(1,"rejected","LIFECYCLE_RUNTIME_QUARANTINED");}
            if(linked.IsCancellationRequested)return new(1,"cancelled","LIFECYCLE_CANCELLED");
            var stopped=CaptureStart(true);
            if(!SameStart(now.Saved,stopped))return new(1,"rejected","LIFECYCLE_DESIRED_STATE_CHANGED");
            if(!restart)
            {
                lock(desiredSync)
                {
                    if(linked.IsCancellationRequested||GamingMode||ManagedRestartRequired||Volatile.Read(ref shuttingDown)!=0||stopped.Epoch!=DesiredEpoch||SettingsStamp()!=lastDesiredStamp||process is not null||State!="Stopped")
                        return new(1,linked.IsCancellationRequested?"cancelled":"rejected","LIFECYCLE_DESIRED_STATE_CHANGED");
                    return new(1,"stop_completed",Runtime:new {requestId=r.RequestId,hostInstance=r.HostInstance,profileId=stopped.SelectedId,state="Stopped",cleanup="verified"});
                }
            }
            linked.Token.ThrowIfCancellationRequested();
            await StartCoreAsync(stopped.Profile,linked.Token,r.RequestId).ConfigureAwait(false);
            var outcome=await CommitRestoredOrDrainAsync(()=>CanKeepStarted(stopped,linked.Token),()=>{
                lock(desiredSync)
                {
                    if(linked.IsCancellationRequested||GamingMode||ManagedRestartRequired||Volatile.Read(ref shuttingDown)!=0||stopped.Epoch!=DesiredEpoch||SettingsStamp()!=lastDesiredStamp||!OwnedExactReady(stopped.Profile))return null;
                    return new(1,"restart_completed",Runtime:new {requestId=r.RequestId,hostInstance=r.HostInstance,profileId=stopped.SelectedId,state="Ready",context=stopped.Profile.Context,compute=Compute,cleanup="verified"});
                }
            },async()=>{
                await StopCoreAsync("managed_restart_suppressed",r.RequestId).ConfigureAwait(false);
                return !ManagedRestartRequired && process is null && !IsReady;
            }).ConfigureAwait(false);
            if(outcome.Committed is not null)return outcome.Committed;
            if(!outcome.CleanupVerified)QuarantineManagedRuntime();
            return new(1,linked.IsCancellationRequested?"cancelled":"rejected",ManagedRestartRequired?"LIFECYCLE_RUNTIME_QUARANTINED":"LIFECYCLE_DESIRED_STATE_CHANGED");
        }
        catch(Exception ex)
        {
            if(stopping && !cleanupVerified)QuarantineManagedRuntime();
            else if(stopping && (process is not null || IsReady))
            {
                try{await StopCoreAsync("managed_restart_failed",r.RequestId).ConfigureAwait(false);}catch{QuarantineManagedRuntime();}
            }
            return new(1,linked.IsCancellationRequested?"cancelled":"rejected",ManagedRestartRequired?"LIFECYCLE_RUNTIME_QUARANTINED":linked.IsCancellationRequested?"LIFECYCLE_CANCELLED":ex is LocalPortUnavailableException?"LIFECYCLE_PORT_UNAVAILABLE":"LIFECYCLE_FAILED");
        }
        finally{Interlocked.CompareExchange(ref imageRestoreCancellation,null,linked);}
    }
}
