using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using RustyLlama;

internal static class ManagedStartBrokerTests
{
    public static async Task RunAsync(string root,Action<bool,string> check)
    {
        var store=new ProfileStore(root);var model=Path.Combine(root,"broker.gguf"); File.WriteAllText(model,"synthetic only");
        var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var profile=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var other=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};
        var prefs=store.Load();prefs.Profiles.Add(profile);prefs.Profiles.Add(other);prefs.SelectedId=profile.Id;prefs.ManagedJobs=true;store.Save(prefs);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await using var server=new ModelServer(store,false,true);
        string Discover(string prop){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return d.RootElement.GetProperty(prop).GetString()!;}
        async Task<NamedPipeClientStream> Connect(){var c=new NamedPipeClientStream(".",Discover("brokerPipe"),PipeDirection.InOut,PipeOptions.Asynchronous);await c.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(c);return c;}
        async Task<ManagedJobResponse> Call(ManagedJobRequest r){using var token=new CancellationTokenSource(TimeSpan.FromSeconds(15));using var c=await Connect();await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(r,wire),token.Token);return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(c,token.Token),wire)!;}
        async Task<JsonElement> Status()=>(JsonElement)(await Call(new(1,"status"))).Runtime!;
        async Task<ManagedJobRequest> Proposal(){var s=(await Status()).GetProperty("startControl");if(!s.GetProperty("available").GetBoolean())throw new Exception("No synthetic start capability");return new(1,"start",TimeoutSeconds:30,HostInstance:Discover("brokerInstance"),RequestId:Guid.NewGuid().ToString("N"),Start:new(s.GetProperty("selectedProfileId").GetString(),s.GetProperty("textIdentity").GetString()));}
        async Task Wait(Func<bool> pred){var until=DateTime.UtcNow.AddSeconds(8);while(!pred() && DateTime.UtcNow<until)await Task.Delay(20);if(!pred())throw new Exception("Timed out waiting for isolated synthetic transition");}
        bool Gone(int pid){try{using var proc=Process.GetProcessById(pid);return proc.HasExited;}catch(ArgumentException){return true;}}
        var initial=await Proposal();
        check((await Call(initial with {HostInstance=Guid.NewGuid().ToString("N")})).Status=="rejected"&&!server.IsReady,"Explicit Start rejects stale host instance");
        check((await Call(initial with {RequestId=Guid.NewGuid().ToString("N"),Messages=[new("user","not a start field")]})).Error=="INVALID_START_REQUEST","Start rejects crossed Byte fields");
        check((await Call(initial with {RequestId=Guid.NewGuid().ToString("N"),Start=new(other.Id,initial.Start!.ExpectedTextIdentity)})).Error=="START_IDENTITY_MISMATCH","Start rejects wrong saved profile without dispatch");
        using(var held=await server.Jobs.EnterAsync("fixture owner",default))
        {check(!(await Status()).GetProperty("startControl").GetProperty("available").GetBoolean() && (await Call(initial with {RequestId=Guid.NewGuid().ToString("N")})).Error=="START_BUSY"&&!server.IsReady,"Start never queues or displaces current lease");}
        var completed=await Call(initial);
        check(completed.Status=="start_completed"&&server.IsReady&&server.ActiveProfile?.Id==profile.Id&&server.Compute.Contains("25 layers"),"Typed same-user explicit Start owns exact selected Vulkan profile");
        check((await Call(initial)).Status=="rejected"&&server.IsReady,"Duplicate admitted start never replays");
        check(!(await Status()).GetProperty("startControl").GetProperty("available").GetBoolean(),"Start unavailable on already Ready owner");
        check((await Call(initial with {RequestId=Guid.NewGuid().ToString("N")})).Status=="rejected"&&server.IsReady,"Old reviewed request with changed ID cannot restart Ready owner");
        await server.StopAsync();
        var stop=(await Status()).GetProperty("lifecycle").GetProperty("lastStop");
        check(stop.GetProperty("reason").GetString()=="explicit_stop"&&stop.GetProperty("cleanup").GetString()=="verified"&&stop.GetProperty("profileId").GetString()==profile.Id,"Explicit Stop records metadata-only verified cleanup and profile");
        check((await Call(initial with {RequestId=Guid.NewGuid().ToString("N")})).Error=="START_IDENTITY_MISMATCH","Start epoch prevents old proposal replay after stopped again");
        var aba=await Proposal();prefs.SelectedId=other.Id;store.Save(prefs);server.NotifySavedConfiguration(prefs);prefs.SelectedId=profile.Id;store.Save(prefs);server.NotifySavedConfiguration(prefs);
        check((await Call(aba)).Error=="START_IDENTITY_MISMATCH","Saved profile A→B→A invalidates reviewed Start");
        var change=await Proposal();File.AppendAllText(model,"changed fixture");check((await Call(change)).Error=="START_IDENTITY_MISMATCH","Model file metadata change invalidates reviewed Start");
        var gaming=await Proposal();await server.SetGamingModeAsync(true);check((await Call(gaming)).Status=="rejected"&&!server.IsReady,"Gaming Mode prevents explicit Start");await server.SetGamingModeAsync(false);check(!server.IsReady,"Gaming exit does not replay Start");
        var delayed=await Proposal();File.WriteAllText(Path.Combine(root,"restore-delay-ms.txt"),"4000");var delayedCall=Call(delayed);string marker=Path.Combine(root,"restore-started-pid.txt");await Wait(()=>File.Exists(marker));int pid=int.Parse(File.ReadAllText(marker));await server.SetGamingModeAsync(true);var cancelled=await delayedCall;
        check(cancelled.Status!="start_completed"&&!server.IsReady&&Gone(pid)&&server.Jobs.Snapshot.Active is null,"Gaming during startup drains actual owned fake process before lease release");await server.SetGamingModeAsync(false);
        File.Delete(marker);var disconnect=await Proposal();File.WriteAllText(Path.Combine(root,"restore-delay-ms.txt"),"4000");using(var c=await Connect()){await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(disconnect,wire),default);await Wait(()=>File.Exists(marker));pid=int.Parse(File.ReadAllText(marker));}
        await Wait(()=>server.Jobs.Snapshot.Active is null);check(Gone(pid)&&!server.IsReady,"Disconnect during explicit Start drains process before lease release");
        check((await Call(disconnect)).Status=="rejected"&&!server.IsReady,"Disconnected request cannot replay");
        var final=await Proposal();check((await Call(final)).Status=="start_completed"&&server.IsReady,"New reviewed request after verified cancellation works");
        await server.StopAsync();
        var last=await Proposal();server.Jobs.BlockUntilRestart();check((await Call(last)).Status=="rejected"&&!server.IsReady&&!((await Status()).GetProperty("startControl").GetProperty("available").GetBoolean()),"Quarantine permanently blocks explicit Start");
    }
}
