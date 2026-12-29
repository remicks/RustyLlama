using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RustyLlama;

public sealed record ManagedImageJobRequest(string? PresetId, string? Prompt, int? Seed,
    string? ExpectedSelectedProfileId, string? ExpectedTextIdentity, string? ExpectedImageIdentity,
    string? Mode=null,string? ReferenceSha256=null,long? ReferenceByteLength=null,int? StrengthPercent=null);
public sealed record ManagedImageJobReceipt(string RequestId, string HostInstance, string PresetId, string ImageIdentity,
    string? OutputId, string? OutputRelativePath, string? Sha256, long? ByteLength, int? Width, int? Height,
    int Seed, double ElapsedSeconds, string? PriorTextProfileId, string? RestoredTextProfileId, string Restoration,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Mode=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReferenceSha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? ReferenceByteLength=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? StrengthPercent=null);
public sealed record ManagedImagePreset(string Id,int Width,int Height,int Steps);

public sealed partial class ModelServer
{
    private readonly IReadOnlyDictionary<string,string> referenceRuntimeManifest;
    private static readonly object ReferenceInputCapability=new { mode="img2img",format="png-rgb8",maxBytes=ManagedPngVerifier.MaxBytes,
        maxPixels=4_194_304,maxDimension=4096,minStrengthPercent=20,maxStrengthPercent=60 };
    private bool ReferenceAvailable(ImageProfile image)
    {
        try { ManagedImageReference.CheckInbox(store.LocalFolder);return image.Family=="SDXL"&&image.Backend=="Vulkan"&&ManagedImageRuntimePin.Probe(image.Executable,referenceRuntimeManifest); }
        catch{return false;}
    }
    private static readonly ManagedImagePreset[] ImagePresets =
    [
        new("sdxl-draft-512",512,512,12),
        new("sdxl-square-1024",1024,1024,20)
    ];
    private readonly object desiredSync = new();
    private long desiredEpoch;
    private string? lastDesiredConfig;
    private (long Length,long Write,long Created) lastDesiredStamp;
    private CancellationTokenSource? imageRestoreCancellation;
    private int shuttingDown;
    internal long DesiredEpoch => Interlocked.Read(ref desiredEpoch);

    private void CancelImageRestore()
    {
        var source=Volatile.Read(ref imageRestoreCancellation);
        if(source is not null)_=CancelRestoreCallbacksAsync(source);
    }
    private static async Task CancelRestoreCallbacksAsync(CancellationTokenSource source)
    {
        try{await source.CancelAsync().ConfigureAwait(false);}catch{ /* desired epoch still invalidates restoration */ }
    }
    internal void InvalidateDesiredState()
    {
        lock(desiredSync) Interlocked.Increment(ref desiredEpoch);
        CancelImageRestore();
    }
    private static string DesiredConfig(Preferences prefs) =>
        JsonSerializer.Serialize(new { prefs.SelectedId, prefs.Profiles, prefs.Image, prefs.GamingMode, prefs.ManagedJobs });
    private (long Length,long Write,long Created) SettingsStamp()
    {
        try { var f=new FileInfo(store.SettingsPath); return f.Exists?(f.Length,f.LastWriteTimeUtc.Ticks,f.CreationTimeUtc.Ticks):(-1L,0L,0L); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (-2L,0L,0L); }
    }
    /// <summary>App calls only after a saved edit. Unrelated window/settings saves do not invalidate the desired text state.
    /// A changed external settings file observed outside that notification invalidates conservatively even if its bytes returned.</summary>
    public void NotifySavedConfiguration(Preferences prefs)
    {
        if(ManagedJobs){try{ObserveDesiredConfiguration(prefs,true);}catch{InvalidateDesiredState();}}
    }
    private long ObserveDesiredConfiguration(Preferences prefs,bool appNotified)
    {
        string config=DesiredConfig(prefs);var stamp=SettingsStamp();bool changed;
        long epoch;
        lock(desiredSync)
        {
            changed=lastDesiredConfig is not null &&
                (config!=lastDesiredConfig || (!appNotified && stamp!=lastDesiredStamp));
            lastDesiredConfig=config;lastDesiredStamp=stamp;
            if(changed)Interlocked.Increment(ref desiredEpoch);
            epoch=DesiredEpoch;
        }
        if(changed)CancelImageRestore();
        return epoch;
    }
    private sealed record ImageDispatchSnapshot(long Epoch,string SelectedId,string TextIdentity,string ImageIdentity,
        ModelProfile Text,ImageProfile ImageProfile);

    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static object FileIdentity(string path,bool hash)
    {
        var f=ManagedPngVerifier.CheckOrdinaryFile(path);
        string? h=null;
        if(hash){using var fd=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);ManagedPngVerifier.CheckFinalHandle(fd.SafeFileHandle,path);h=Convert.ToHexString(SHA256.HashData(fd)).ToLowerInvariant();}
        return new { length=f.Length,writeTicks=f.LastWriteTimeUtc.Ticks,sha256=h };
    }
    private static string TextDispatchIdentity(ModelProfile p,StatusRuntimeProofs? statusProofs=null) =>
        Digest(JsonSerializer.Serialize(new { profile=p, executable=statusProofs is null?FileIdentity(p.Executable,true):statusProofs.Identity(p.Executable), model=FileIdentity(p.Model,false) }));
    private static string ImageDispatchIdentity(ImageProfile p,StatusRuntimeProofs? statusProofs=null) =>
        Digest(JsonSerializer.Serialize(new { profile=p, executable=statusProofs is null?FileIdentity(p.Executable,true):statusProofs.Identity(p.Executable), model=FileIdentity(p.Model,false) }));
    private ImageDispatchSnapshot CaptureImageDispatch(StatusRuntimeProofs? statusProofs=null)
    {
        if(!ManagedJobs || GamingMode || ManagedRestartRequired || Jobs.Snapshot.Paused || State=="Failed" || Volatile.Read(ref shuttingDown)!=0)
            throw new InvalidOperationException("Managed image dispatch is unavailable.");
        var prefs=store.Load();
        long epoch=ObserveDesiredConfiguration(prefs,false);
        if(!prefs.ManagedJobs || prefs.GamingMode)throw new InvalidOperationException("Managed image dispatch is paused by settings.");
        var texts=prefs.Profiles.Where(p=>p.Id==prefs.SelectedId).ToArray();
        if(texts.Length!=1 || texts[0].Runtime!="llama.cpp" || texts[0].Acceleration!="Vulkan")
            throw new InvalidOperationException("Select an exact managed Vulkan text profile.");
        var text=texts[0];text.Validate();
        var image=prefs.Image;
        if(image.Family!="SDXL" || image.Backend!="Vulkan" ||
            !string.Equals(Path.GetFileName(image.Executable),"sd-cli.exe",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(image.Model),"sd_xl_base_1.0.safetensors",StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(image.Encoder) || !string.IsNullOrEmpty(image.Vae))
            throw new InvalidOperationException("Managed image dispatch requires the saved SDXL Base 1.0 Vulkan profile.");
        image.Validate();
        var textIdentity=Digest(JsonSerializer.Serialize(new {epoch,identity=TextDispatchIdentity(text,statusProofs)}));var imageIdentity=ImageDispatchIdentity(image,statusProofs);
        if(epoch!=DesiredEpoch || GamingMode || Volatile.Read(ref shuttingDown)!=0)throw new InvalidOperationException("Desired model configuration changed.");
        return new(epoch,prefs.SelectedId,textIdentity,imageIdentity,text,image);
    }
    private object ImageDispatchStatus(StatusRuntimeProofs proofs)
    {
        try
        {
            proofs.Cancellation.ThrowIfCancellationRequested();
            var s=CaptureImageDispatch(proofs);
            var referenceInput=ReferenceAvailable(s.ImageProfile)?ReferenceInputCapability:null;
            proofs.Cancellation.ThrowIfCancellationRequested();
            return new { available=true, selectedProfileId=(string?)s.SelectedId,textIdentity=(string?)s.TextIdentity,imageIdentity=(string?)s.ImageIdentity,presets=ImagePresets,referenceInput };
        }
        catch(OperationCanceledException) when(proofs.Cancellation.IsCancellationRequested){throw;}
        catch
        {
            return new { available=false, selectedProfileId=(string?)null,textIdentity=(string?)null,imageIdentity=(string?)null,presets=ImagePresets,referenceInput=(object?)null };
        }
    }
    private static bool SameDispatch(ImageDispatchSnapshot a,ImageDispatchSnapshot b) =>
        a.Epoch==b.Epoch && a.SelectedId==b.SelectedId && a.TextIdentity==b.TextIdentity && a.ImageIdentity==b.ImageIdentity;
    private bool OwnedExactReady(ModelProfile prior)
    {
        try{return IsReady && ActiveProfile is { } p && ProfileIdentity(p)==ProfileIdentity(prior) &&
            process is {HasExited:false} owner && Endpoint==$"http://127.0.0.1:{prior.Port}" &&
            apiKey.Length>0 && Compute.StartsWith("GPU",StringComparison.Ordinal) && OwnedLoopbackListener.IsExclusive(prior.Port,owner.Id);}
        catch(InvalidOperationException){return false;}
    }
    private bool CanRestore(ImageDispatchSnapshot initial,CancellationToken token)
    {
        if(token.IsCancellationRequested || GamingMode || ManagedRestartRequired || Volatile.Read(ref shuttingDown)!=0 || initial.Epoch!=DesiredEpoch)return false;
        try{return SameDispatch(initial,CaptureImageDispatch());}catch{return false;}
    }
    private static bool IsHexIdentity(string? s)=>s is {Length:64} && s.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool SafePrompt(string? p)=>!string.IsNullOrWhiteSpace(p)&&p.Length<=4000&&
        !p.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t'));

    /// <summary>Final linearization point: preflight is not commit. If cancellation/epoch/owner changes
    /// between the last asynchronous preflight and the locked receipt commit, drain the just-restored owner.</summary>
    internal static async Task<(ManagedJobResponse? Committed,bool CleanupVerified)> CommitRestoredOrDrainAsync(
        Func<bool> preflight,Func<ManagedJobResponse?> tryCommit,Func<Task<bool>> drain)
    {
        try { if(preflight() && tryCommit() is { } committed)return(committed,true); }
        catch { /* An unexpected precommit failure has no authority to keep the restored owner. */ }
        try {return(null,await drain().ConfigureAwait(false));}
        catch {return(null,false);}
    }

    internal async Task<ManagedJobResponse> RunBrokerImageAsync(ManagedJobRequest request,CancellationToken caller)
    {
        // Image uses a separate strictly typed body; Byte fields are never accepted here.
        if(request.Image is not { } args || request.ProfileId is not null || request.Messages is not null ||
            request.MaxTokens is not null || request.Reasoning is not null || request.ExpectedModelBytes is not null ||
            request.ExpectedModelType is not null || request.RuntimeSha256 is not null || request.ModelFileSize is not null ||
            request.ModelLastWriteTicks is not null || request.TimeoutSeconds is not (>=30 and <=600) ||
            !SafePrompt(args.Prompt) || args.Seed is not >=0 || !IsHexIdentity(args.ExpectedTextIdentity) ||
            !IsHexIdentity(args.ExpectedImageIdentity) || args.ExpectedSelectedProfileId is not {Length:32} id ||
            !Guid.TryParseExact(id,"N",out _))
            return new(1,"rejected","INVALID_IMAGE_REQUEST");
        bool referenceMode=args.Mode=="img2img";
        if(referenceMode ? (!ManagedImageReference.ValidDigest(args.ReferenceSha256)||args.ReferenceByteLength is not (>=45 and <=ManagedPngVerifier.MaxBytes)||args.StrengthPercent is not (>=20 and <=60)) :
            (args.Mode is not (null or "txt2img") || args.ReferenceSha256 is not null || args.ReferenceByteLength is not null || args.StrengthPercent is not null))
            return new(1,"rejected","INVALID_IMAGE_REFERENCE_REQUEST");
        var preset=ImagePresets.SingleOrDefault(p=>p.Id==args.PresetId);
        if(preset is null)return new(1,"rejected","INVALID_IMAGE_PRESET");
        ImageDispatchSnapshot submitted;
        try{submitted=CaptureImageDispatch();}catch{return new(1,"rejected","IMAGE_PROFILE_UNAVAILABLE");}
        if(submitted.SelectedId!=id || submitted.TextIdentity!=args.ExpectedTextIdentity || submitted.ImageIdentity!=args.ExpectedImageIdentity)
            return new(1,"rejected","IMAGE_PROFILE_IDENTITY_MISMATCH");
        if(referenceMode&&!ReferenceAvailable(submitted.ImageProfile))return new(1,"rejected","IMAGE_REFERENCE_UNAVAILABLE");
        using var lease=await Jobs.EnterAsync("Managed image",caller).ConfigureAwait(false);
        lease.Token.ThrowIfCancellationRequested();
        ImageDispatchSnapshot current;
        try{current=CaptureImageDispatch();}catch{return new(1,"rejected","IMAGE_DESIRED_STATE_CHANGED");}
        if(!SameDispatch(submitted,current))return new(1,"rejected","IMAGE_DESIRED_STATE_CHANGED");
        string root;
        try{root=ManagedPngVerifier.EnsureOutputRoot(store.LocalFolder);}catch{return new(1,"rejected","IMAGE_OUTPUT_ROOT_INVALID");}

        ManagedImageReference? reference=null;
        ManagedImageRuntimePin? runtimePin=null;
        if(referenceMode)
        {
            try
            {
                if(!ReferenceAvailable(current.ImageProfile))return new(1,"rejected","IMAGE_REFERENCE_UNAVAILABLE");
                reference=ManagedImageReference.Load(store.LocalFolder,args.ReferenceSha256!,args.ReferenceByteLength!.Value,args.StrengthPercent!.Value,lease.Token);
            }
            catch(OperationCanceledException){return new(1,"cancelled","IMAGE_CANCELLED");}
            catch{return new(1,"rejected","IMAGE_REFERENCE_INVALID");}
            try{runtimePin=ManagedImageRuntimePin.Acquire(current.ImageProfile.Executable,referenceRuntimeManifest,lease.Token);}
            catch(OperationCanceledException){reference.Dispose();return new(1,"cancelled","IMAGE_CANCELLED");}
            catch{reference.Dispose();return new(1,"rejected","IMAGE_REFERENCE_UNAVAILABLE");}
        }

        using var runtimeLifetime=runtimePin;
        using var referenceLifetime=reference;
        var clock=Stopwatch.StartNew();
        bool phase=false, priorReady=false, cancelled=false, entered=false;
        ModelProfile? priorIdle=null;
        GeneratedImage? generated=null;
        string? error=null;
        string restore="not_needed";
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
        try
        {
            await gate.WaitAsync(lease.Token).ConfigureAwait(false);entered=true;
            lease.Token.ThrowIfCancellationRequested();
            if(!SameDispatch(current,CaptureImageDispatch()))return new(1,"rejected","IMAGE_DESIRED_STATE_CHANGED");
            // A Ready owner must match the exact current selected saved text profile. No arbitrary current model eviction.
            priorReady=IsReady;
            if(priorReady && !OwnedExactReady(current.Text))return new(1,"rejected","IMAGE_TEXT_OWNER_MISMATCH");
            if(!priorReady && (process is not null || State!="Stopped"))return new(1,"rejected","IMAGE_TEXT_STATE_UNAVAILABLE");
            if(Interlocked.CompareExchange(ref imageBusy,1,0)!=0)return new(1,"rejected","IMAGE_ALREADY_BUSY");
            phase=true; imageCancellation=cancellation;
            priorIdle=idleProfile is { } sleeping && ProfileIdentity(sleeping)==ProfileIdentity(current.Text)?sleeping:null;
            idleProfile=null;
            try{await StopInternalAsync().ConfigureAwait(false); if(priorReady)RecordStop("image_swap",current.SelectedId,request.RequestId); }
            catch{QuarantineManagedRuntime();throw new ImageTerminationUnverifiedException();}
            if(quarantined)throw new ImageTerminationUnverifiedException();
            cancellation.Token.ThrowIfCancellationRequested();
            if(GamingMode || current.Epoch!=DesiredEpoch || Volatile.Read(ref shuttingDown)!=0)
                throw new OperationCanceledException("Image desired state changed.");
            Compute="Vulkan image engine";
            SetState("Imaging","Managed image running; text restoration is guarded.");
            var imageRequest=new ImageRequest(args.Prompt!,preset.Width,preset.Height,preset.Steps,args.Seed.Value);
            var generator=new ImageGenerator();
            generated=reference is null?await generator.GenerateAsync(current.ImageProfile,imageRequest,root,cancellation.Token,managed:true).ConfigureAwait(false):
                await generator.GenerateManagedReferenceAsync(current.ImageProfile,imageRequest,root,cancellation.Token,reference,runtimePin!).ConfigureAwait(false);
            if(generated.Verification is null)throw new IOException("Managed image verification missing.");
        }
        catch(OperationCanceledException){cancelled=true;error="IMAGE_CANCELLED";}
        catch(ImageTerminationUnverifiedException){QuarantineManagedRuntime();error="IMAGE_RUNTIME_QUARANTINED";}
        catch(Exception){error="IMAGE_RENDER_FAILED";}
        finally
        {
            try
            {
                if(phase)
                {
                    imageCancellation=null;Interlocked.Exchange(ref imageBusy,0);
                    Compute="Not running";
                    SetState(quarantined?"Failed":"Stopped",quarantined?"Owned image/text runtime exit not verified; managed jobs blocked.":"Image phase finished. Checking text restoration.");
                }
            }
            finally { if(entered)gate.Release(); }
        }

        cancelled|=cancellation.IsCancellationRequested || lease.Token.IsCancellationRequested;
        if(!phase) return new(1,cancelled?"cancelled":"rejected",cancelled?"IMAGE_CANCELLED":"IMAGE_RENDER_FAILED");

        if(quarantined || ManagedRestartRequired)restore="quarantined";
        else if(priorReady)
        {
            // Cancellation (including disconnect and request timeout) never initiates restoration.
            if(cancelled || !CanRestore(current,lease.Token))restore="suppressed";
            else
            {
                using var restoring=CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
                Volatile.Write(ref imageRestoreCancellation,restoring);
                try
                {
                    if(!CanRestore(current,restoring.Token))restore="suppressed";
                    else
                    {
                        await StartCoreAsync(current.Text,restoring.Token).ConfigureAwait(false);
                        // Even if Ready raced a Stop/Gaming/profile change, kill/drain that exact newly owned process before releasing.
                        if(!CanRestore(current,restoring.Token)||!OwnedExactReady(current.Text))
                        {
                            await StopCoreAsync().ConfigureAwait(false);
                            restore=quarantined?"quarantined":"suppressed";
                        }
                        else restore="restored";
                    }
                }
                catch
                {
                    try{await StopCoreAsync().ConfigureAwait(false);}
                    catch{QuarantineManagedRuntime();}
                    restore=quarantined?"quarantined":restoring.IsCancellationRequested||!CanRestore(current,restoring.Token)?"suppressed":"failed";
                }
                finally {Interlocked.CompareExchange(ref imageRestoreCancellation,null,restoring);}
            }
        }
        else if(!cancelled && priorIdle is not null && CanRestore(current,lease.Token))
        {
            // Preserve the previous idle-unloaded metadata, not a Ready process or automatic replay.
            idleProfile=priorIdle;WriteStatus();NotifyObservers(Changed);
        }

        // If a cancellation arrived during recovery, output is not published and an active recovered model
        // is stopped under the same lease. A Stop/Gaming pause can safely finish afterward.
        if(lease.Token.IsCancellationRequested || cancellation.IsCancellationRequested)
        {
            cancelled=true;
            if(restore=="restored")
            {
                try{await StopCoreAsync().ConfigureAwait(false);}catch{QuarantineManagedRuntime();}
                restore=quarantined?"quarantined":"suppressed";
            }
        }
        if(quarantined)restore="quarantined";
        string? outputId=null,relative=null,sha=null;long? bytes=null;int? width=null,height=null;
        if(!cancelled && generated?.Verification is { } verified)
        {
            try
            {
                // Recheck exact generated output after potentially long text recovery before publishing.
                outputId=ManagedPngVerifier.CheckOutputPath(root,generated.Path);
                var final=ManagedPngVerifier.Verify(root,generated.Path,preset.Width,preset.Height);
                if(final!=verified)throw new IOException("Managed image output changed after generation.");
                relative=$"ManagedImages/{outputId}/image.png";sha=final.Sha256;bytes=final.ByteLength;width=final.Width;height=final.Height;
            }
            catch {outputId=relative=sha=null;bytes=null;width=height=null;error="IMAGE_OUTPUT_CHANGED";}
        }
        // Build a receipt only at its final commit point. Output validation may have taken time while
        // cancellation or a desired-state change arrives. No cancelled/restored contradiction is emitted.
        ManagedJobResponse BuildResult()
        {
            var metadata=new ManagedImageJobReceipt(request.RequestId!,request.HostInstance!,preset.Id,current.ImageIdentity,
                outputId,relative,sha,bytes,width,height,args.Seed.Value,clock.Elapsed.TotalSeconds,
                priorReady?current.SelectedId:null,restore=="restored"?current.SelectedId:null,restore,
                reference is null?null:"img2img",reference?.Metadata.Sha256,reference?.Metadata.ByteLength,reference?.StrengthPercent);
            if(cancelled)return new(1,"cancelled","IMAGE_CANCELLED",Image:metadata);
            if(outputId is null)return new(1,"rejected",quarantined?"IMAGE_RUNTIME_QUARANTINED":error??"IMAGE_RENDER_FAILED",Image:metadata);
            if(restore is "restored" or "not_needed")return new(1,"image_completed",Image:metadata);
            return new(1,"image_incomplete",restore=="quarantined"?"IMAGE_RUNTIME_QUARANTINED":
                restore=="failed"?"IMAGE_RESTORE_FAILED":"IMAGE_RESTORE_SUPPRESSED",Image:metadata);
        }
        if(restore=="restored")
        {
            bool preflight=false, desiredInvalid=false;
            var decision=await CommitRestoredOrDrainAsync(
                ()=>{preflight=CanRestore(current,lease.Token);return preflight;},
                ()=>{
                    lock(desiredSync)
                    {
                        desiredInvalid=lease.Token.IsCancellationRequested||cancellation.IsCancellationRequested||
                            GamingMode||ManagedRestartRequired||Volatile.Read(ref shuttingDown)!=0||
                            current.Epoch!=DesiredEpoch||SettingsStamp()!=lastDesiredStamp;
                        if(desiredInvalid||!OwnedExactReady(current.Text))return null;
                        // This is the completed restoration/receipt linearization. Subsequent Stop/Gaming
                        // is ordinary next user intent; a lost response is unknown delivery, not a retry.
                        return BuildResult();
                    }
                },
                async()=>{
                    try{await StopCoreAsync().ConfigureAwait(false);}catch{QuarantineManagedRuntime();}
                    return !quarantined&&!IsReady&&process is null;
                }).ConfigureAwait(false);
            if(decision.Committed is not null)return decision.Committed;
            if(!decision.CleanupVerified)QuarantineManagedRuntime();
            restore=!decision.CleanupVerified?"quarantined":
                !preflight||desiredInvalid||lease.Token.IsCancellationRequested||cancellation.IsCancellationRequested?"suppressed":"failed";
        }
        if(lease.Token.IsCancellationRequested||cancellation.IsCancellationRequested)
        {cancelled=true;outputId=relative=sha=null;bytes=null;width=height=null;}
        return BuildResult();
    }
}
