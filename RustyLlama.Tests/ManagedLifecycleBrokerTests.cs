using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using RustyLlama;

internal static class ManagedLifecycleBrokerTests
{
    public static async Task RunAsync(string root,Action<bool,string> check)
    {
        var store=new ProfileStore(root);var model=Path.Combine(root,"broker.gguf");File.WriteAllText(model,"synthetic only");
        var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var profile=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var other=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var prefs=store.Load();prefs.Profiles.Add(profile);prefs.Profiles.Add(other);prefs.SelectedId=profile.Id;prefs.ManagedJobs=true;store.Save(prefs);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);await using var server=new ModelServer(store,false,true);
        JsonElement Discovery(){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return d.RootElement.Clone();}
        int Owner()=>Discovery().GetProperty("processId").GetInt32();
        async Task<NamedPipeClientStream> Connect(){var c=new NamedPipeClientStream(".",Discovery().GetProperty("brokerPipe").GetString()!,PipeDirection.InOut,PipeOptions.Asynchronous);await c.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(c);return c;}
        async Task<ManagedJobResponse> Call(ManagedJobRequest r){using var token=new CancellationTokenSource(TimeSpan.FromSeconds(15));using var c=await Connect();await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(r,wire),token.Token);return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(c,token.Token),wire)!;}
        async Task<JsonElement> Status()=>(JsonElement)(await Call(new(1,"status"))).Runtime!;
        async Task<ManagedJobRequest> Proposal(string action){var s=(await Status()).GetProperty("lifecycleControl");if(!s.GetProperty("available").GetBoolean())throw new Exception("No synthetic lifecycle capability");return new(1,action,TimeoutSeconds:30,HostInstance:Discovery().GetProperty("brokerInstance").GetString(),RequestId:Guid.NewGuid().ToString("N"),Control:new(s.GetProperty("selectedProfileId").GetString(),s.GetProperty("ownerIdentity").GetString()));}
        async Task Wait(Func<bool> predicate){var until=DateTime.UtcNow.AddSeconds(8);while(!predicate()&&DateTime.UtcNow<until)await Task.Delay(20);if(!predicate())throw new Exception("Timed out waiting for isolated runtime transition");}
        bool Gone(int pid){try{using var p=Process.GetProcessById(pid);return p.HasExited;}catch(ArgumentException){return true;}}
        check(!(await Status()).GetProperty("lifecycleControl").GetProperty("available").GetBoolean(),"Graceful control unavailable while text stopped");await server.StartAsync(profile);
        var stop=await Proposal("stop");int first=Owner();
        check((await Call(stop with{HostInstance=Guid.NewGuid().ToString("N")})).Status=="rejected"&&Owner()==first,"Lifecycle stale host denied without touching owner");
        check((await Call(stop with{RequestId=Guid.NewGuid().ToString("N"),Messages=[new("user","not lifecycle")]})).Error=="INVALID_LIFECYCLE_REQUEST"&&Owner()==first,"Lifecycle crossed fields rejected");
        check((await Call(stop with{RequestId=Guid.NewGuid().ToString("N"),Control=new(other.Id,stop.Control!.ExpectedOwnerIdentity)})).Error=="LIFECYCLE_IDENTITY_MISMATCH"&&Owner()==first,"Wrong selected profile denied");
        using(var held=await server.Jobs.EnterAsync("fixture job",default))
        {check((await Call(stop with{RequestId=Guid.NewGuid().ToString("N")})).Error=="LIFECYCLE_BUSY"&&Owner()==first&&server.Jobs.Snapshot.Queued==0,"Control does not cancel or queue behind other jobs");}
        var completed=await Call(stop);var meta=(JsonElement)completed.Runtime!;
        check(completed.Status=="stop_completed"&&meta.GetProperty("cleanup").GetString()=="verified"&&server.State=="Stopped"&&Gone(first),"Typed Stop drains only exact owned runtime and verifies Stopped");
        var diagnostics=(await Status()).GetProperty("lifecycle");check(diagnostics.GetProperty("lastStop").GetProperty("reason").GetString()=="managed_explicit_stop"&&diagnostics.GetProperty("lastStop").GetProperty("requestId").GetString()==stop.RequestId,"Explicit managed Stop records metadata-only reason and request correlation");
        check((await Call(stop)).Status=="rejected"&&!server.IsReady,"Repeated admitted Stop cannot replay");
        await server.StartAsync(profile);int replacement=Owner();check((await Call(stop with{RequestId=Guid.NewGuid().ToString("N")})).Status=="rejected"&&Owner()==replacement,"Old Stop proposal cannot affect replacement owner");
        var idleAba=await Proposal("stop");check(await server.TryUnloadIdleAsync(profile.Id,1,DateTime.UtcNow.AddMinutes(2)),"Fixture idle-unloaded exact owner");await server.WakeManagedIdleAsync(profile.Id,default);replacement=Owner();
        check((await Call(idleAba)).Error=="LIFECYCLE_IDENTITY_MISMATCH"&&Owner()==replacement,"Idle unload/wake owner-instance ABA invalidates old control identity");
        var aba=await Proposal("restart");prefs.SelectedId=other.Id;store.Save(prefs);server.NotifySavedConfiguration(prefs);prefs.SelectedId=profile.Id;store.Save(prefs);server.NotifySavedConfiguration(prefs);
        check((await Call(aba)).Error=="LIFECYCLE_IDENTITY_MISMATCH"&&Owner()==replacement,"Saved profile A-B-A invalidates reviewed Restart");
        var restart=await Proposal("restart");var rr=await Call(restart);var newOwner=Owner();meta=(JsonElement)rr.Runtime!;
        check(rr.Status=="restart_completed"&&meta.GetProperty("cleanup").GetString()=="verified"&&meta.GetProperty("context").GetInt32()==8192&&server.Compute.Contains("25 layers")&&newOwner!=replacement&&Gone(replacement),"Typed Restart stops old owner and starts exact new Vulkan owner under one lease");
        check((await Call(restart)).Status=="rejected"&&Owner()==newOwner,"Restart replay cannot recycle new owner");
        var marker=Path.Combine(root,"restore-started-pid.txt");var delay=Path.Combine(root,"restore-delay-ms.txt");var game=await Proposal("restart");File.WriteAllText(delay,"4000");var task=Call(game);await Wait(()=>File.Exists(marker));int launched=int.Parse(File.ReadAllText(marker));await server.SetGamingModeAsync(true);var result=await task;
        check(result.Status!="restart_completed"&&!server.IsReady&&Gone(launched)&&Gone(newOwner)&&server.Jobs.Snapshot.Active is null,"Gaming during Restart drains new runtime and never replays");await server.SetGamingModeAsync(false);check(!server.IsReady,"Gaming exit leaves restart stopped");
        await server.StartAsync(profile);File.Delete(marker);var cancel=await Proposal("restart");File.WriteAllText(delay,"4000");using(var c=await Connect()){await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(cancel,wire),default);await Wait(()=>File.Exists(marker));launched=int.Parse(File.ReadAllText(marker));}await Wait(()=>server.Jobs.Snapshot.Active is null);
        check(!server.IsReady&&Gone(launched),"Disconnect during Restart drains replacement before lease release");check((await Call(cancel)).Status=="rejected","Disconnected Restart cannot replay");
        await server.StartAsync(profile);File.Delete(marker);var manual=await Proposal("restart");File.WriteAllText(delay,"4000");task=Call(manual);await Wait(()=>File.Exists(marker));launched=int.Parse(File.ReadAllText(marker));await server.StopAsync();result=await task;
        check(result.Status!="restart_completed"&&!server.IsReady&&Gone(launched),"Owner native Stop overrides managed Restart without hidden recovery");
        diagnostics=(await Status()).GetProperty("lifecycle");check(diagnostics.GetProperty("lastStopIntent").GetProperty("reason").GetString()=="explicit_stop","Native override intent retained separately from cleanup caller");
        await server.StartAsync(profile);var blocked=await Proposal("stop");server.Jobs.BlockUntilRestart();check((await Call(blocked)).Status=="rejected"&&server.IsReady,"Poisoned managed queue refuses lifecycle control without touching current owner");
    }
}
