using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using RustyLlama;

internal static class ManagedImageBrokerTests
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLink(string link,string target,IntPtr reserved);
    public static async Task RunAsync(string root,Action<bool,string> check)
    {
        // All paths under isolated test root. The apphost copy runs only FakeImageAsync, never real inference.
        // Regression for the exact former race: cancellation after last preflight returned true,
        // before receipt construction. The production commit-or-drain path must not publish restored.
        using(var boundary=new CancellationTokenSource())
        {
            bool drained=false;
            var decision=await ModelServer.CommitRestoredOrDrainAsync(
                ()=>{boundary.Cancel();return true;},
                ()=>boundary.IsCancellationRequested?null:new ManagedJobResponse(1,"image_completed"),
                ()=>{drained=true;return Task.FromResult(true);});
            check(decision.Committed is null&&decision.CleanupVerified&&drained,"Final cancellation between preflight and commit drains instead of publishing restored");
        }
        {
            int epoch=1;bool drained=false;
            var decision=await ModelServer.CommitRestoredOrDrainAsync(
                ()=>{epoch=2;return true;},()=>epoch==1?new ManagedJobResponse(1,"image_completed"):null,
                ()=>{drained=true;return Task.FromResult(false);});
            check(decision.Committed is null&&!decision.CleanupVerified&&drained,"Final changed epoch with unverified cleanup never commits restored");
        }
        {
            bool drained=false;
            var decision=await ModelServer.CommitRestoredOrDrainAsync(()=>true,()=>new ManagedJobResponse(1,"image_completed"),
                ()=>{drained=true;return Task.FromResult(true);});
            check(decision.Committed?.Status=="image_completed"&&!drained,"Committed final restore is not re-drained by fictitious retry");
        }
        {
            bool drained=false;
            var decision=await ModelServer.CommitRestoredOrDrainAsync(()=>true,()=>throw new IOException("synthetic final guard failure"),
                ()=>{drained=true;return Task.FromResult(true);});
            check(decision.Committed is null&&decision.CleanupVerified&&drained,"Unexpected final commit exception also drains restored owner");
        }
        var poisoned=new ManagedJobQueue();
        using(var owner=await poisoned.EnterAsync("image uncertain",default))
        {
            var pending=poisoned.EnterAsync("queued text",default);
            poisoned.BlockUntilRestart();
            bool denied=false;try{await pending;}catch(InvalidOperationException){denied=true;}
            check(denied&&poisoned.RestartRequired&&poisoned.Snapshot.Active=="image uncertain"&&poisoned.TryEnter("new") is null,
                "Unverified cleanup poisons queue without revoking/transferring the actual owner");
            owner.Dispose();check(poisoned.TryEnter("new") is null&&poisoned.RestartRequired,
                "Poisoned queue remains fail-closed after uncertain owner returns");
        }
        var store=new ProfileStore(root);
        var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");
        var fakeRuntime=Path.Combine(root,"fake-image-runtime");Directory.CreateDirectory(fakeRuntime);
        foreach(var f in Directory.EnumerateFiles(AppContext.BaseDirectory))
            File.Copy(f,Path.Combine(fakeRuntime,Path.GetFileName(f)));
        var sdcli=Path.Combine(fakeRuntime,"sd-cli.exe");File.Copy(exe,sdcli);
        var model=Path.Combine(root,"broker.gguf");File.WriteAllText(model,"synthetic text");
        var imageModel=Path.Combine(root,"sd_xl_base_1.0.safetensors");File.WriteAllText(imageModel,"synthetic image");
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var text=new ModelProfile {Name="Synthetic Byte",Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var other=new ModelProfile {Name="Other synthetic",Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var prefs=store.Load();prefs.Profiles.Add(text);prefs.Profiles.Add(other);prefs.SelectedId=text.Id;prefs.ManagedJobs=true;
        prefs.Image=new(){Executable=sdcli,Model=imageModel,Family="SDXL",Backend="Vulkan"};store.Save(prefs);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var server=new ModelServer(store,false,true);bool disposed=false;
        try
        {
            string Discovery(string name)
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return doc.RootElement.GetProperty(name).GetString()!;
            }
            int? OwnerPid()
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(store.StatusPath));
                var v=doc.RootElement.GetProperty("processId");return v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out var n)?n:null;
            }
            async Task Wait(Func<bool> condition,string name,int seconds=10)
            {
                var until=DateTime.UtcNow.AddSeconds(seconds);
                while(!condition()&&DateTime.UtcNow<until)await Task.Delay(20);
                if(!condition())throw new Exception("Timed out: "+name+" state="+server.State+" owner="+server.Jobs.Snapshot.Active);
            }
            async Task<NamedPipeClientStream> Connect()
            {
                var pipe=new NamedPipeClientStream(".",Discovery("brokerPipe"),PipeDirection.InOut,PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(pipe);return pipe;
            }
            async Task<ManagedJobResponse> Call(ManagedJobRequest request)
            {
                using var time=new CancellationTokenSource(TimeSpan.FromSeconds(45));using var pipe=await Connect();
                await ManagedJobPipe.WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(request,wire),time.Token);
                return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(pipe,time.Token),wire)!;
            }
            async Task<ManagedJobRequest> Request(string prompt,string preset="sdxl-draft-512")
            {
                var status=await Call(new(1,"status"));
                var info=((JsonElement)status.Runtime!).GetProperty("imageDispatch");
                if(!info.GetProperty("available").GetBoolean())throw new Exception("Synthetic image dispatch unavailable.");
                return new(1,"image",TimeoutSeconds:60,HostInstance:Discovery("brokerInstance"),RequestId:Guid.NewGuid().ToString("N"),Image:
                    new(preset,prompt,42,info.GetProperty("selectedProfileId").GetString(),info.GetProperty("textIdentity").GetString(),info.GetProperty("imageIdentity").GetString()));
            }
            void VerifyOutput(ManagedJobResponse r,int w,int h)
            {
                var m=r.Image??throw new Exception("Missing image metadata");
                if(m.OutputId is not {Length:32} id||m.OutputRelativePath!=$"ManagedImages/{id}/image.png"||
                    m.Width!=w||m.Height!=h||m.Seed!=42||m.Sha256 is not {Length:64}||m.ByteLength is not >0)
                    throw new Exception("Unexpected managed output contract");
                var result=ManagedPngVerifier.Verify(Path.Combine(store.LocalFolder,"ManagedImages"),
                    Path.Combine(store.LocalFolder,m.OutputRelativePath.Replace('/' ,Path.DirectorySeparatorChar)),w,h);
                if(result.Sha256!=m.Sha256||result.ByteLength!=m.ByteLength)throw new Exception("Output receipt mismatch");
            }
            void SaveSelection(string id){prefs.SelectedId=id;store.Save(prefs);server.NotifySavedConfiguration(prefs);}
            bool StoppedOwner(int? pid)
            {
                if(pid is not int n)return true;
                try{using var p=Process.GetProcessById(n);return p.HasExited;}
                catch(ArgumentException){return true;}
            }

            await server.StartAsync(text);int? firstOwner=OwnerPid();
            var status=await Call(new(1,"status"));var capabilities=((JsonElement)status.Runtime!).GetProperty("imageDispatch");
            check(capabilities.GetProperty("available").GetBoolean() && capabilities.GetProperty("presets").GetArrayLength()==2 &&
                capabilities.GetProperty("selectedProfileId").GetString()==text.Id,"Managed image status advertises exact selected profile and fixed bounded presets");

            var valid=await Request("synthetic valid");
            check((await Call(valid with {Image=valid.Image! with {PresetId="arbitrary"}})).Status=="rejected" && server.IsReady,"Unknown image preset rejected before swap");
            valid=await Request("synthetic valid");
            check((await Call(valid with {Image=valid.Image! with {Seed=-1}})).Status=="rejected"&&server.IsReady,"Implicit/random seed rejected before swap");
            valid=await Request("synthetic valid");
            check((await Call(valid with {Image=valid.Image! with {ExpectedImageIdentity=new string('0',64)}})).Status=="rejected"&&server.IsReady,"Stale image profile fingerprint rejected before swap");
            valid=await Request("synthetic valid");
            check((await Call(valid with {MaxTokens=256})).Status=="rejected"&&server.IsReady,"Image request cannot smuggle Byte fields");
            valid=await Request("synthetic valid");
            var node=JsonSerializer.SerializeToNode(valid,wire)!.AsObject();node["image"]!.AsObject()["outputPath"]="C:\\arbitrary.png";
            using(var malformed=await Connect())
            {
                await ManagedJobPipe.WriteFrameAsync(malformed,JsonSerializer.SerializeToUtf8Bytes(node,wire),default);
                var refused=JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(malformed,default),wire);
                check(refused?.Status=="rejected"&&server.IsReady,"Unexpected arbitrary output path rejected by typed wire");
            }
            valid=await Request("synthetic valid");
            var image=await Call(valid);
            check(image.Status=="image_completed"&&image.Image?.Restoration=="restored"&&image.Image.PriorTextProfileId==text.Id&&
                image.Image.RestoredTextProfileId==text.Id&&server.IsReady&&StoppedOwner(firstOwner)&&OwnerPid()!=firstOwner,
                "Managed image swaps exact Ready text owner, then restores exact profile under same lease");
            VerifyOutput(image,512,512);
            check(true,"Managed image strict 512 PNG output ID/path/hash/bytes/dimensions verified");
            var rootOut=Path.Combine(store.LocalFolder,"ManagedImages");
            var exactImage=Path.Combine(store.LocalFolder,image.Image!.OutputRelativePath!.Replace('/',Path.DirectorySeparatorChar));
            bool invalidPath=false;try{ManagedPngVerifier.Verify(rootOut,Path.Combine(root,"outside.png"),512,512);}catch(IOException){invalidPath=true;}
            check(invalidPath,"Managed image verifier refuses unconfined output path");
            bool wrongDimensions=false;try{ManagedPngVerifier.Verify(rootOut,exactImage,1024,1024);}catch(IOException){wrongDimensions=true;}
            check(wrongDimensions,"Managed verifier requires preset exact pixel dimensions");
            var linkRun=Path.Combine(rootOut,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(linkRun);
            var linkPath=Path.Combine(linkRun,"image.png");
            if(CreateHardLink(linkPath,exactImage,IntPtr.Zero))
            {
                bool linkRejected=false;try{ManagedPngVerifier.Verify(rootOut,linkPath,512,512);}catch(IOException){linkRejected=true;}
                check(linkRejected,"Managed output rejects hardlinked file handles");
                File.Delete(linkPath);
            }
            else Console.WriteLine("SKIPPED: hardlink test unsupported by this filesystem.");
            check((await Call(valid)).Status=="rejected","Replayed image request ID rejected");
            using(var discovery=JsonDocument.Parse(File.ReadAllText(store.StatusPath)))
                check(discovery.RootElement.GetProperty("endpoint").ValueKind==JsonValueKind.Null&&discovery.RootElement.GetProperty("protectedApiKey").ValueKind==JsonValueKind.Null,
                    "Managed image restoration never publishes raw backend credentials");

            await server.StopAsync();
            image=await Call(await Request("synthetic square","sdxl-square-1024"));
            VerifyOutput(image,1024,1024);
            check(image.Status=="image_completed"&&image.Image?.Restoration=="not_needed"&&image.Image.PriorTextProfileId is null&&
                image.Image.RestoredTextProfileId is null&&!server.IsReady,"Image with previously stopped text does not auto-start it");
            await server.StartAsync(text);
            check(await server.TryUnloadIdleAsync(text.Id,1,DateTime.UtcNow.AddMinutes(2)),"Fixture text idle-unloaded");
            image=await Call(await Request("synthetic idle"));
            check(image.Status=="image_completed"&&image.Image?.Restoration=="not_needed"&&!server.IsReady&&server.ManagedIdleProfileId==text.Id,
                "Managed image preserves prior idle-unloaded text metadata without hidden wake");
            await server.WakeManagedIdleAsync(text.Id,default);
            check(server.IsReady,"Explicit chat wake still starts the exact idle profile");

            foreach(string bad in new[]{"bad-image","wrong-size-image","trailing-image","truncated-image","crc-image","invalid-deflate-image","trailing-deflate-image","invalid-filter-image","text-metadata-image","unexpected-file-image"})
            {
                image=await Call(await Request(bad));
                check(image.Status=="rejected"&&image.Image?.OutputRelativePath is null&&image.Image?.Restoration=="restored"&&server.IsReady,
                    "Invalid managed PNG rejected; verified cleanup restores prior profile ("+bad+")");
            }

            var queuedRequest=await Request("synthetic queued");
            firstOwner=OwnerPid();
            using(var held=await server.Jobs.EnterAsync("text fixture",default))
            {
                var queue=Call(queuedRequest);await Wait(()=>server.Jobs.Snapshot.Queued==1,"queued image");
                check(server.IsReady&&OwnerPid()==firstOwner&&!server.ImageBusy,"Queued managed image cannot stop text before its lease");
                held.Dispose();image=await queue;
                check(image.Status=="image_completed"&&image.Image?.Restoration=="restored","Queued managed image runs after holder release");
            }
            queuedRequest=await Request("must not run");
            firstOwner=OwnerPid();
            using(var held=await server.Jobs.EnterAsync("text fixture",default))
            using(var client=await Connect())
            {
                await ManagedJobPipe.WriteFrameAsync(client,JsonSerializer.SerializeToUtf8Bytes(queuedRequest,wire),default);
                await Wait(()=>server.Jobs.Snapshot.Queued==1,"queued client");
                client.Dispose();await Wait(()=>server.Jobs.Snapshot.Queued==0,"disconnect removal");
                check(server.IsReady&&OwnerPid()==firstOwner,"Disconnected queued image never stops text");
            }

            var reviewedBeforeAba=await Request("reviewed before ABA");
            SaveSelection(other.Id);SaveSelection(text.Id);
            check((await Call(reviewedBeforeAba)).Status=="rejected"&&server.IsReady,
                "Reviewed but not yet enqueued proposal is stale after A-B-A via opaque epoch identity");

            queuedRequest=await Request("stale queued");
            firstOwner=OwnerPid();
            using(var held=await server.Jobs.EnterAsync("text fixture",default))
            {
                var queue=Call(queuedRequest);await Wait(()=>server.Jobs.Snapshot.Queued==1,"queued ABA");
                long epoch=server.DesiredEpoch;SaveSelection(other.Id);SaveSelection(text.Id);
                check(server.DesiredEpoch>=epoch+2,"App observed profile A-B-A increments desired epoch twice");
                held.Dispose();image=await queue;
                check(image.Status=="rejected"&&server.IsReady&&OwnerPid()==firstOwner,"Queued image rejects stale A-B-A desired epoch without swap");
            }

            firstOwner=OwnerPid();
            var running=Call(await Request("short-image"));
            await Wait(()=>server.State=="Imaging","active profile ABA");
            check(StoppedOwner(firstOwner)&&OwnerPid() is null,"Managed text process confirmed gone before image inference phase");
            SaveSelection(other.Id);SaveSelection(text.Id);
            image=await running;
            check(image.Status=="image_incomplete"&&image.Image?.Restoration=="suppressed"&&!server.IsReady,
                "Active image may finish, but A-B-A selection change suppresses stale restore");
            VerifyOutput(image,512,512);

            await server.StartAsync(text);
            running=Call(await Request("short-image"));
            await Wait(()=>server.State=="Imaging","active external settings change");
            // A non-notified external write with identical content conservatively invalidates desire.
            File.SetLastWriteTimeUtc(store.SettingsPath,File.GetLastWriteTimeUtc(store.SettingsPath).AddSeconds(2));
            image=await running;
            check(image.Status=="image_incomplete"&&image.Image?.Restoration=="suppressed"&&!server.IsReady,
                "Observed external settings write invalidates restore even if visible config is unchanged");

            await server.StartAsync(text);
            running=Call(await Request("slow-image"));
            await Wait(()=>server.State=="Imaging","active gaming image");
            await server.SetGamingModeAsync(true);
            image=await running;
            check(image.Status=="cancelled"&&image.Image?.OutputRelativePath is null&&!server.IsReady&&
                server.Jobs.Snapshot.Active is null&&server.GamingMode,"Gaming cancels and drains active managed image without restore");
            await server.SetGamingModeAsync(false);
            check(!server.IsReady,"Gaming off never replays cancelled image or restores stale text");

            await server.StartAsync(text);
            File.WriteAllText(Path.Combine(root,"restore-delay-ms.txt"),"1500");
            running=Call(await Request("child-image"));
            string childMarker=Path.Combine(fakeRuntime,"fixture-descendant-pid.txt");
            string pidFile=Path.Combine(root,"restore-started-pid.txt");
            await Wait(()=>server.State=="Starting"&&File.Exists(pidFile)&&File.Exists(childMarker),"restore after managed child runtime",15);
            int childPid=int.Parse(File.ReadAllText(childMarker));
            check(StoppedOwner(childPid),"Attached image descendant with independent stdio confirmed terminated before text restoration");
            image=await running;
            check(image.Status=="image_completed"&&image.Image?.Restoration=="restored"&&server.IsReady,"Attached process tree drain permits exact normal restore: "+image.Status+"/"+image.Error+"/"+image.Image?.Restoration+"/"+server.State);
            File.Delete(pidFile);File.Delete(childMarker);

            File.WriteAllText(Path.Combine(root,"restore-delay-ms.txt"),"30000");
            running=Call(await Request("synthetic recovery cancellation"));
            await Wait(()=>server.State=="Starting"&&File.Exists(pidFile),"restoration process launched",15);
            int restorePid=int.Parse(File.ReadAllText(pidFile));
            int imagePid=int.Parse(File.ReadAllText(Path.Combine(fakeRuntime,"fixture-image-pid.txt")));
            check(StoppedOwner(imagePid),"Managed image runtime confirmed gone before restored text process starts");
            check(server.Jobs.Snapshot.Active=="Managed image","Image lease retained through exact text restoration startup");
            await server.StopAsync();image=await running;
            check(image.Status=="cancelled"&&image.Image?.OutputRelativePath is null&&!server.IsReady&&StoppedOwner(restorePid)&&
                server.Jobs.Snapshot.Active is null,"Explicit Stop after restore launch kills/drains that owner before lease release");
            File.Delete(pidFile);

            await server.StartAsync(text);
            File.WriteAllText(Path.Combine(root,"restore-delay-ms.txt"),"3000");
            var existing=Directory.EnumerateDirectories(rootOut).ToHashSet(StringComparer.OrdinalIgnoreCase);
            running=Call(await Request("synthetic output changed"));
            await Wait(()=>server.State=="Starting"&&File.Exists(pidFile),"restore while image tampered",15);
            var newRun=Directory.EnumerateDirectories(rootOut).Single(x=>!existing.Contains(x));
            File.AppendAllText(Path.Combine(newRun,"image.png"),"tampered");
            image=await running;File.Delete(pidFile);
            check(image.Status=="rejected"&&image.Image?.OutputRelativePath is null&&image.Image?.Restoration=="restored"&&server.IsReady,
                "Output changed during restore fails revalidation and is never published");

            // Explicit image cancellation (not Stop) also avoids hidden restoration.
            running=Call(await Request("slow-image"));
            await Wait(()=>server.State=="Imaging","active explicit image cancel");
            server.CancelImage();image=await running;
            check(image.Status=="cancelled"&&!server.IsReady&&server.Jobs.Snapshot.Active is null,
                "Explicit image cancel leaves text stopped after verified cleanup");

            await server.StartAsync(text);
            running=Call(await Request("slow-image"));
            await Wait(()=>server.State=="Imaging","active shutdown");
            await server.DisposeAsync();disposed=true;
            try{await running;}catch(IOException){}catch(OperationCanceledException){}
            check(!server.IsReady&&server.Jobs.Snapshot.Active is null,"Shutdown drains image owner and never restores text");
        }
        finally {if(!disposed)await server.DisposeAsync();}
    }
}
