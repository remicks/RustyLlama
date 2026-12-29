using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using RustyLlama;

internal static class ManagedStatusNativeTests
{
    internal static async Task RunAsync(string root,Action<bool,string> check)
    {
        Directory.CreateDirectory(root);
        var exe=Path.Combine(root,"synthetic-text.exe");var model=Path.Combine(root,"synthetic.gguf");
        var sdcli=Path.Combine(root,"sd-cli.exe");var imageModel=Path.Combine(root,"sd_xl_base_1.0.safetensors");
        // Not executable, not real model data. No valid Start/image request is dispatched.
        byte[] original=[1,2,3,4];File.WriteAllBytes(exe,original);File.WriteAllBytes(sdcli,[8,7,6,5]);File.WriteAllBytes(model,[0]);File.WriteAllBytes(imageModel,[0]);
        var store=new ProfileStore(root);
        var profile=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192};
        var prefs=store.Load();prefs.Profiles.Add(profile);prefs.SelectedId=profile.Id;prefs.ManagedJobs=true;
        prefs.Image=new(){Executable=sdcli,Model=imageModel,Family="SDXL",Backend="Vulkan"};store.Save(prefs);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);await using var server=new ModelServer(store,false,true);
        string Discover(string key){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return d.RootElement.GetProperty(key).GetString()!;}
        async Task<ManagedJobResponse> Call(ManagedJobRequest r){using var c=new NamedPipeClientStream(".",Discover("brokerPipe"),PipeDirection.InOut,PipeOptions.Asynchronous);using var t=new CancellationTokenSource(TimeSpan.FromSeconds(20));await c.ConnectAsync(t.Token);ManagedJobPipe.RequireCurrentUserPipeOwner(c);await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(r,wire),t.Token);return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(c,t.Token),wire)!;}
        async Task<JsonElement> Status(){var r=await Call(new(1,"status"));if(r.Status!="ok")throw new Exception("Status did not complete");return (JsonElement)r.Runtime!;}
        var statuses=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Status()));
        check(statuses.All(s=>s.GetProperty("imageDispatch").GetProperty("available").GetBoolean()&&s.GetProperty("startControl").GetProperty("available").GetBoolean()&&!s.GetProperty("lifecycleControl").GetProperty("available").GetBoolean()),"Actual eight-worker pipe reports image and Start capabilities but no stopped-owner lifecycle control");
        var prior=statuses[0];var start=prior.GetProperty("startControl");var image=prior.GetProperty("imageDispatch");
        string oldText=start.GetProperty("textIdentity").GetString()!;string oldImage=image.GetProperty("imageIdentity").GetString()!;
        check(statuses.All(s=>s.GetProperty("startControl").GetProperty("textIdentity").GetString()==oldText&&s.GetProperty("imageDispatch").GetProperty("textIdentity").GetString()==oldText&&s.GetProperty("imageDispatch").GetProperty("imageIdentity").GetString()==oldImage),"Actual status preserves matching deterministic text and image wire identities across requests");
        check(!server.IsReady&&server.State=="Stopped"&&server.Jobs.Snapshot.Active is null&&server.Jobs.Snapshot.Queued==0&&server.ManagedIdleProfileId is null,"Status does not take leases, wake or launch any process");
        using(var scope=new StatusRuntimeProofs(default))
        {
            _=scope.Identity(exe);bool blocked=false;try{File.WriteAllBytes(exe,[4,3,2,1]);}catch(IOException){blocked=true;}
            check(blocked,"Ordinary held status proof handle denies a concurrent write on Windows");
            _=scope.Identity(exe);
        }
        var writeTime=File.GetLastWriteTimeUtc(exe);var createTime=File.GetCreationTimeUtc(exe);
        File.WriteAllBytes(exe,[4,3,2,1]);File.SetLastWriteTimeUtc(exe,writeTime);File.SetCreationTimeUtc(exe,createTime);
        check(File.GetLastWriteTimeUtc(exe)==writeTime&&new FileInfo(exe).Length==original.Length,"Same-length, same-write-timestamp tamper fixture established");
        var stale=new ManagedJobRequest(1,"start",TimeoutSeconds:30,HostInstance:Discover("brokerInstance"),RequestId:Guid.NewGuid().ToString("N"),Start:new(profile.Id,oldText));
        check((await Call(stale)).Error=="START_IDENTITY_MISMATCH"&&!server.IsReady,"Start admission freshly hashes runtime and rejects old status identity despite unchanged metadata");
        var staleImage=new ManagedJobRequest(1,"image",TimeoutSeconds:30,HostInstance:Discover("brokerInstance"),RequestId:Guid.NewGuid().ToString("N"),Image:new("sdxl-draft-512","synthetic rejection only",42,profile.Id,oldText,oldImage));
        check((await Call(staleImage)).Error=="IMAGE_PROFILE_IDENTITY_MISMATCH"&&!server.IsReady,"Image mutation admission freshly hashes text runtime and rejects old status identity");
        var after=await Status();check(after.GetProperty("startControl").GetProperty("textIdentity").GetString()!=oldText,"Later actual status does not return a cross-request cached runtime hash");
        using(var cancelled=new CancellationTokenSource())
        { cancelled.Cancel();bool refused=false;try{server.BrokerStatus(cancelled.Token);}catch(OperationCanceledException){refused=true;}check(refused&&server.State=="Stopped","Actual status entrypoint honors cancellation without model wake"); }
        // Independent image-runtime tampering must also fail before the swap.
        string textAfter=after.GetProperty("imageDispatch").GetProperty("textIdentity").GetString()!;var imageWrite=File.GetLastWriteTimeUtc(sdcli);
        File.WriteAllBytes(sdcli,[5,6,7,8]);File.SetLastWriteTimeUtc(sdcli,imageWrite);
        check((await Call(staleImage with{RequestId=Guid.NewGuid().ToString("N"),Image=staleImage.Image! with{ExpectedTextIdentity=textAfter}})).Error=="IMAGE_PROFILE_IDENTITY_MISMATCH"&&!server.IsReady,"Image admission independently rehashes image executable and rejects unchanged-metadata tamper");
        check(server.Jobs.Snapshot.Active is null&&server.Jobs.Snapshot.Queued==0&&server.State=="Stopped","All stale requests rejected before owning a mutation lease or launching any process");
        // New status accepts legitimate current state, but this fixture never runs it.
        var latest=await Status();check(latest.GetProperty("imageDispatch").GetProperty("imageIdentity").GetString()!=oldImage,"Later image status remembers no old file digest");
    }
}
