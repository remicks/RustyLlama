using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RustyLlama;

internal static class ManagedImageReferenceTests
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLink(string link,string target,IntPtr reserved);
    internal static byte[] Png()
    {
        var pixels=new byte[64*64*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=165;pixels[i+1]=60;pixels[i+2]=22;pixels[i+3]=255;}
        var bitmap=BitmapSource.Create(64,64,96,96,PixelFormats.Bgra32,null,pixels,64*4);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms=new MemoryStream();encoder.Save(ms);return ms.ToArray();
    }
    private static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    internal static async Task RunAsync(string root,Action<bool,string> check)
    {
        var store=new ProfileStore(root);
        var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");
        var runtime=Path.Combine(root,"fake-runtime");Directory.CreateDirectory(runtime);
        foreach(var f in Directory.EnumerateFiles(AppContext.BaseDirectory))File.Copy(f,Path.Combine(runtime,Path.GetFileName(f)));
        var sdcli=Path.Combine(runtime,"sd-cli.exe");File.Copy(exe,sdcli);
        var model=Path.Combine(root,"broker.gguf");File.WriteAllText(model,"synthetic text");
        var image=Path.Combine(root,"sd_xl_base_1.0.safetensors");File.WriteAllText(image,"synthetic image");
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var text=new ModelProfile{Name="Synthetic reference text",Executable=exe,Model=model,Context=8192,Port=port,Runtime="llama.cpp",Acceleration="Vulkan"};
        var prefs=store.Load();prefs.Profiles.Add(text);prefs.SelectedId=text.Id;prefs.ManagedJobs=true;
        prefs.Image=new(){Executable=sdcli,Model=image,Family="SDXL",Backend="Vulkan"};store.Save(prefs);
        var runtimeManifest=Directory.EnumerateFiles(runtime).ToDictionary(p=>Path.GetFileName(p),p=>Hash(File.ReadAllBytes(p)),StringComparer.OrdinalIgnoreCase);
        await using var server=new ModelServer(store,false,true,runtimeManifest);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        string Discover(string k){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return d.RootElement.GetProperty(k).GetString()!;}
        int? Owner(){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));var v=d.RootElement.GetProperty("processId");return v.ValueKind==JsonValueKind.Number?v.GetInt32():null;}
        bool OwnerExited(int? pid){if(pid is not int id)return true;try{using var p=Process.GetProcessById(id);return p.HasExited;}catch(ArgumentException){return true;}}
        async Task<ManagedJobResponse> Call(ManagedJobRequest req)
        {
            using var pipe=new NamedPipeClientStream(".",Discover("brokerPipe"),PipeDirection.InOut,PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(pipe);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(80));
            await ManagedJobPipe.WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(req,wire),timeout.Token);
            return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(pipe,timeout.Token),wire)!;
        }
        async Task<ManagedJobRequest> Request(string sha,int size,string behavior="valid")
        {
            var status=await Call(new(1,"status"));var cap=((JsonElement)status.Runtime!).GetProperty("imageDispatch");
            return new(1,"image",TimeoutSeconds:60,HostInstance:Discover("brokerInstance"),RequestId:Guid.NewGuid().ToString("N"),
                Image:new("sdxl-draft-512",$"reference-fixture:{sha}:0.40:{behavior}",42,cap.GetProperty("selectedProfileId").GetString(),
                    cap.GetProperty("textIdentity").GetString(),cap.GetProperty("imageIdentity").GetString(),"img2img",sha,size,40));
        }
        async Task Wait(Func<bool> condition){var until=DateTime.UtcNow.AddSeconds(12);while(!condition()&&DateTime.UtcNow<until)await Task.Delay(20);if(!condition())throw new IOException("Reference fixture state timeout.");}
        string inbox=Path.Combine(store.LocalFolder,"ManagedImageReferences");
        var bytes=Png();var digest=Hash(bytes);string input=Path.Combine(inbox,digest+".png");File.WriteAllBytes(input,bytes);
        await server.StartAsync(text);var first=Owner();
        var status=await Call(new(1,"status"));var cap=((JsonElement)status.Runtime!).GetProperty("imageDispatch").GetProperty("referenceInput");
        check(cap.GetProperty("mode").GetString()=="img2img"&&cap.GetProperty("maxBytes").GetInt32()==16*1024*1024,"Reviewed runtime advertises bounded reference capability through actual pipe");
        var req=await Request(digest,bytes.Length);
        // An approved input is loaded/decoded before swap; cancelled materialization cannot leave a staged file.
        using var approved=ManagedImageReference.Load(store.LocalFolder,digest,bytes.Length,40,default);
        var cancelDir=Directory.CreateDirectory(Path.Combine(inbox,"cancel-fixture"));string cancelPath=Path.Combine(cancelDir.FullName,"reference.png");
        using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();bool cancelled=false;try{using var f=await approved.StageAsync(cancelPath,cts.Token);}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&!File.Exists(cancelPath),"Pre-cancelled reference materialization creates no temporary file");
        }
        // Verify the real delete-by-handle path for partial failed copy, and the same file-ID check
        // against a replaced identical-byte name. Nothing here targets the live app or a real image.
        string partial=Path.Combine(cancelDir.FullName,"partial.png");
        using(var file=ProfileStore.CreatePrivateFile(partial))
        {
            file.Write(bytes.AsSpan(0,20));file.Flush(true);
            check(ManagedImageReference.MarkOwnedHandleForDeletion(file.SafeFileHandle,partial),"Partial reference copy marked for deletion using exact still-open handle");
        }
        check(!File.Exists(partial),"Partial owned reference removed on handle close");
        var locked=await approved.StageAsync(cancelPath,default);FileStream? quarantinedLock=null;
        ManagedImageReference.CompleteLockedCopy(locked,cancelPath,approved.Metadata,false,h=>quarantinedLock=h);
        bool writeDenied=false,deleteDenied=false;
        try{using var writer=new FileStream(cancelPath,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}catch(IOException){writeDenied=true;}
        try{File.Delete(cancelPath);}catch(IOException){deleteDenied=true;}
        check(quarantinedLock==locked&&writeDenied&&deleteDenied,"Simulated unverified termination retains actual reference lock; write/delete denied");
        ManagedImageReference.CompleteLockedCopy(quarantinedLock!,cancelPath,approved.Metadata,true);
        check(!File.Exists(cancelPath),"Verified termination permits exact handle-based reference cleanup");
        locked=await approved.StageAsync(cancelPath,default);var identity=ManagedPngVerifier.CheckSingleLinkIdentity(locked.SafeFileHandle);locked.Dispose();
        var renamed=Path.Combine(cancelDir.FullName,"original.png");File.Move(cancelPath,renamed);File.Copy(renamed,cancelPath);
        bool foreignRefused=false;try{ManagedImageReference.DeleteOwnedStage(cancelPath,approved.Metadata,identity);}catch(IOException){foreignRefused=true;}
        check(foreignRefused&&File.Exists(cancelPath)&&File.Exists(renamed),"Identical-byte replacement with different file ID cannot be deleted as original reference");
        File.Delete(cancelPath);File.Delete(renamed);
        async Task Reject(ManagedJobRequest q,string code,string label){var result=await Call(q);check(result.Status=="rejected"&&result.Error==code&&server.IsReady&&Owner()==first,label);}
        await Reject(req with {Image=req.Image! with {Mode="txt2img"}},"INVALID_IMAGE_REFERENCE_REQUEST","Text mode cannot smuggle reference parameters");
        req=await Request(digest,bytes.Length);await Reject(req with {Image=req.Image! with {StrengthPercent=61}},"INVALID_IMAGE_REFERENCE_REQUEST","Out-of-policy denoise strength rejected before swap");
        req=await Request(digest,bytes.Length);await Reject(req with {Image=req.Image! with {ReferenceSha256="../"+digest}},"INVALID_IMAGE_REFERENCE_REQUEST","Reference path injection rejected before filesystem access");
        req=await Request(new string('a',64),bytes.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Missing approved reference rejected before stopping text");
        req=await Request(digest,bytes.Length+1);await Reject(req,"IMAGE_REFERENCE_INVALID","Reference length mismatch rejected before stopping text");
        var corrupt=bytes.ToArray();corrupt[^1]^=1;File.WriteAllBytes(input,corrupt);
        req=await Request(digest,bytes.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Changed reference with same length rejected by SHA before stopping text");File.WriteAllBytes(input,bytes);
        string badSha=Hash(corrupt),badPath=Path.Combine(inbox,badSha+".png");File.WriteAllBytes(badPath,corrupt);
        req=await Request(badSha,corrupt.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Matching digest cannot bypass complete PNG CRC/decode checks");File.Delete(badPath);
        var extraBytes=bytes.Concat(new byte[]{1,2,3}).ToArray();var extraSha=Hash(extraBytes);var extraPath=Path.Combine(inbox,extraSha+".png");File.WriteAllBytes(extraPath,extraBytes);
        req=await Request(extraSha,extraBytes.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Exact SHA with trailing PNG data cannot bypass strict decoding");File.Delete(extraPath);
        var huge=bytes.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16,4),4097);string hugeSha=Hash(huge);string hugePath=Path.Combine(inbox,hugeSha+".png");File.WriteAllBytes(hugePath,huge);
        req=await Request(hugeSha,huge.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Reference dimensions over limit refused before decoding or swap");File.Delete(hugePath);
        req=await Request(digest,bytes.Length);await Reject(req with {Image=req.Image! with {ReferenceSha256=digest.ToUpperInvariant()}},"INVALID_IMAGE_REFERENCE_REQUEST","Uppercase non-canonical reference digest rejected");
        req=await Request(digest,bytes.Length);await Reject(req with {Image=req.Image! with {Mode="IMG2IMG"}},"INVALID_IMAGE_REFERENCE_REQUEST","Reference mode casing cannot alter wire authority");
        // A permissive input DACL is rejected even if the filename and bytes match exactly.
        var infoFile=new FileInfo(input);var originalAcl=infoFile.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access);
        var broadened=infoFile.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access);
        broadened.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid,null),System.Security.AccessControl.FileSystemRights.Read, System.Security.AccessControl.AccessControlType.Allow));infoFile.SetAccessControl(broadened);
        try{req=await Request(digest,bytes.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Exact digest cannot authorize a non-private inbox file ACL");}
        finally{var restoreAcl=new System.Security.AccessControl.FileSecurity();restoreAcl.SetSecurityDescriptorSddlForm(originalAcl.GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access),System.Security.AccessControl.AccessControlSections.Access);infoFile.SetAccessControl(restoreAcl);}
        var original=File.ReadAllBytes(sdcli);var changed=original.ToArray();changed[^1]^=1;
        req=await Request(digest,bytes.Length);File.WriteAllBytes(sdcli,changed);
        try{await Reject(req,"IMAGE_PROFILE_IDENTITY_MISMATCH","Changed reviewed runtime binary rejects stale reference request before swap");}
        finally{File.WriteAllBytes(sdcli,original);}
        // A tampered sidecar is rejected under the reviewed manifest before stopping text.
        var sidecar=Directory.EnumerateFiles(runtime,"*.dll").First();var sideBytes=File.ReadAllBytes(sidecar);var altered=sideBytes.ToArray();altered[^1]^=1;
        req=await Request(digest,bytes.Length);File.WriteAllBytes(sidecar,altered);
        try{await Reject(req,"IMAGE_REFERENCE_UNAVAILABLE","Unreviewed runtime sidecar bytes reject reference before swap");}
        finally{File.WriteAllBytes(sidecar,sideBytes);}
        string extra=Path.Combine(runtime,"unreviewed-fixture.dll");req=await Request(digest,bytes.Length);File.WriteAllText(extra,"inert unexpected DLL");
        try{await Reject(req,"IMAGE_REFERENCE_UNAVAILABLE","Unreviewed sidecar filename rejects reference before swap");}finally{File.Delete(extra);}
        req=await Request(digest,bytes.Length);string redirection=Path.Combine(runtime,"sd-cli.exe.local");Directory.CreateDirectory(redirection);
        try{await Reject(req,"IMAGE_REFERENCE_UNAVAILABLE","Unexpected DLL redirection directory rejected before swap");}finally{Directory.Delete(redirection);}
        req=await Request(digest,bytes.Length);string foreignManifest=Path.Combine(runtime,"sd-cli.exe.manifest");File.WriteAllText(foreignManifest,"inert unexpected manifest");
        try{await Reject(req,"IMAGE_REFERENCE_UNAVAILABLE","Unexpected runtime manifest rejected before swap");}finally{File.Delete(foreignManifest);}
        var freshStatus=await Call(new(1,"status"));check(((JsonElement)freshStatus.Runtime!).GetProperty("imageDispatch").GetProperty("referenceInput").ValueKind==JsonValueKind.Object,"Restoring reviewed runtime permits a newly reviewed proposal only");
        string hard=Path.Combine(root,"synthetic-hardlink.png");if(!CreateHardLink(hard,input,IntPtr.Zero))throw new IOException("Fixture hard link unavailable");
        try{req=await Request(digest,bytes.Length);await Reject(req,"IMAGE_REFERENCE_INVALID","Reference hardlink rejected before swap");}finally{File.Delete(hard);}
        req=await Request(digest,bytes.Length);using(var hold=await server.Jobs.EnterAsync("fixture priority",default))
        {
            var pending=Call(req);await Wait(()=>server.Jobs.Snapshot.Queued==1);File.WriteAllBytes(input,corrupt);hold.Dispose();
            var result=await pending;check(result.Status=="rejected"&&result.Error=="IMAGE_REFERENCE_INVALID"&&Owner()==first,"Reference altered while queued rejected before swap (manual owner retains priority)");
        }File.WriteAllBytes(input,bytes);
        req=await Request(digest,bytes.Length);var priorVk=Environment.GetEnvironmentVariable("VK_ICD_FILENAMES");var priorBackend=Environment.GetEnvironmentVariable("GGML_BACKEND_PATH");Environment.SetEnvironmentVariable("VK_ICD_FILENAMES","inert-fixture-only");Environment.SetEnvironmentVariable("GGML_BACKEND_PATH","inert-fixture-only");
        ManagedJobResponse ok;try{ok=await Call(req);}finally{Environment.SetEnvironmentVariable("VK_ICD_FILENAMES",priorVk);Environment.SetEnvironmentVariable("GGML_BACKEND_PATH",priorBackend);}var receipt=ok.Image;
        check(ok.Status=="image_completed"&&receipt?.Restoration=="restored"&&receipt.Mode=="img2img"&&receipt.ReferenceSha256==digest&&receipt.ReferenceByteLength==bytes.Length&&receipt.StrengthPercent==40&&receipt.Sha256 is {Length:64},"Actual reference runtime flags, approved bytes, output digest and restore receipt verified");
        check(server.IsReady&&server.ActiveProfile?.Id==text.Id&&Owner()!=first&&OwnerExited(first),"Reference handoff stops exact old owner and restores same text profile once");
        var outPath=Path.Combine(store.LocalFolder,receipt!.OutputRelativePath!.Replace('/',Path.DirectorySeparatorChar));
        check(ManagedPngVerifier.Verify(Path.Combine(store.LocalFolder,"ManagedImages"),outPath,512,512).Sha256==receipt.Sha256&&!File.Exists(Path.Combine(Path.GetDirectoryName(outPath)!,"reference.png")),"Reference run removes locked private duplicate and publishes verified PNG only");
        check((await Call(req)).Status=="rejected"&&server.IsReady,"Exact img2img replay rejected");
        var failed=await Call(await Request(digest,bytes.Length,"bad-image"));
        check(failed.Status=="rejected"&&failed.Image?.Restoration=="restored"&&server.IsReady,"Invalid reference render output rejected with verified text restoration");
        string marker=Path.Combine(root,"fixture-reference-validated.txt");if(File.Exists(marker))File.Delete(marker);
        var pendingStop=Call(await Request(digest,bytes.Length,"slow-image"));await Wait(()=>server.ImageBusy&&File.Exists(marker));await server.StopAsync();var stopped=await pendingStop;
        check(stopped.Status=="cancelled"&&stopped.Image?.Restoration=="suppressed"&&!server.IsReady,"Explicit Stop during reference inference cancels and suppresses restore");
        await server.StartAsync(text);File.Delete(marker);var pendingGaming=Call(await Request(digest,bytes.Length,"slow-image"));await Wait(()=>server.ImageBusy&&File.Exists(marker));await server.SetGamingModeAsync(true);var gaming=await pendingGaming;
        check(gaming.Status=="cancelled"&&gaming.Image?.Restoration=="suppressed"&&server.GamingMode&&!server.IsReady,"Gaming mode cancels reference inference and suppresses restore");
        await server.SetGamingModeAsync(false);
        check(!server.IsReady&&!Directory.EnumerateFiles(Path.Combine(store.LocalFolder,"ManagedImages"),"reference.png",SearchOption.AllDirectories).Any(),"Cancelled/failed reference jobs remove private duplicate without waking text");
        check(File.ReadAllBytes(input).SequenceEqual(bytes),"Original explicitly staged reference never overwritten or removed by broker");
    }
}
