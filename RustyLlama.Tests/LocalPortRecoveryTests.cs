using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using RustyLlama;

internal static class LocalPortRecoveryTests
{
    internal static async Task RunAsync(string root,Action<bool,string> check,int? actualTimeWaitPort=null)
    {
        // Windows TIME_WAIT integration fixture can be supplied by the PowerShell harness,
        // whose real ephemeral socket close is observed by this exact production classifier.
        // The full suite independently exercises forced bind timing without requiring a long OS cooldown.
        int timeWaitPort;Func<int,LocalPortReadiness.PortTableState> inspect;
        if(actualTimeWaitPort is int real)
        {
            timeWaitPort=real;inspect=LocalPortReadiness.Inspect;
            check(inspect(real)==LocalPortReadiness.PortTableState.TimeWaitOnly,"Real Windows loopback TIME_WAIT table classified by production code");
        }
        else
        {
            using var fresh=new TcpListener(IPAddress.Loopback,0);fresh.Start();timeWaitPort=((IPEndPoint)fresh.LocalEndpoint).Port;fresh.Stop();
            inspect=_=>LocalPortReadiness.PortTableState.TimeWaitOnly;
        }
        var nativeBind=LocalPortReadiness.NormalBind(timeWaitPort);
        if(nativeBind is null)
        {
            int observed=0;await LocalPortReadiness.WaitCoreAsync(timeWaitPort,true,default,TimeSpan.FromSeconds(1),LocalPortReadiness.NormalBind,inspect,()=>observed++);
            check(observed==0,"Successful ordinary bind never waits unnecessarily");
        }
        else check(nativeBind is SocketError.AddressAlreadyInUse or SocketError.AccessDenied,"Ordinary bind conflict is expected socket error");
        SocketError? Busy(int _) => SocketError.AddressAlreadyInUse;
        bool refused=false;try{await LocalPortReadiness.WaitCoreAsync(timeWaitPort,false,default,TimeSpan.FromSeconds(2),Busy,inspect);}catch(LocalPortUnavailableException e){refused=e.Code=="PORT_UNAVAILABLE";}
        check(refused,"Unproven previous owner does not authorize cooldown waiting");
        int notices=0;bool expired=false;try{await LocalPortReadiness.WaitCoreAsync(timeWaitPort,true,default,TimeSpan.FromMilliseconds(400),Busy,inspect,()=>notices++);}catch(LocalPortUnavailableException e){expired=e.Code=="PORT_COOLDOWN_TIMEOUT";}
        check(expired&&notices==1,"Verified-owner TIME_WAIT with injected bind conflict is bounded, no reuse");
        using(var cancel=new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {bool canceled=false;try{await LocalPortReadiness.WaitCoreAsync(timeWaitPort,true,cancel.Token,TimeSpan.FromSeconds(10),Busy,inspect);}catch(OperationCanceledException){canceled=true;}check(canceled,"Cancellation interrupts TIME_WAIT wait immediately");}
        int polls=0;SocketError? ClearAfterOne(int _) => ++polls==1?SocketError.AddressAlreadyInUse:LocalPortReadiness.NormalBind(timeWaitPort);
        if(nativeBind is null){await LocalPortReadiness.WaitCoreAsync(timeWaitPort,true,default,TimeSpan.FromSeconds(2),ClearAfterOne,inspect);check(polls==2,"Cooldown exit requires a successful normal bind, no runtime launch or reuse");}
        else {using var q=new TcpListener(IPAddress.Loopback,0);q.Start();int fresh=((IPEndPoint)q.LocalEndpoint).Port;q.Stop();int attempts=0;await LocalPortReadiness.WaitCoreAsync(fresh,true,default,TimeSpan.FromSeconds(2),n=>++attempts==1?SocketError.AddressAlreadyInUse:LocalPortReadiness.NormalBind(n),_=>LocalPortReadiness.PortTableState.TimeWaitOnly);check(attempts==2,"Injected cooldown clearance still requires real ordinary bind");}
        using(var foreign=new TcpListener(IPAddress.Loopback,0))
        {
            foreign.Start();var n=((IPEndPoint)foreign.LocalEndpoint).Port;notices=0;refused=false;
            try{await LocalPortReadiness.WaitAsync(n,true,default,TimeSpan.FromSeconds(5),()=>notices++);}catch(LocalPortUnavailableException e){refused=e.Code=="PORT_UNAVAILABLE";}
            check(refused&&notices==0&&foreign.Server.IsBound,"Even a verified previous owner cannot wait on or displace a foreign active listener");
        }
        // Exact broker recovery: a foreign listener prevents initial startup BEFORE the owned
        // runtime starts; once voluntarily released, a fresh explicit reviewed action can recover.
        var store=new ProfileStore(root);var model=Path.Combine(root,"broker.gguf");File.WriteAllText(model,"synthetic only");var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");
        using var blocker=new TcpListener(IPAddress.Loopback,0);blocker.Start();int port=((IPEndPoint)blocker.LocalEndpoint).Port;
        var profile=new ModelProfile{Executable=exe,Model=model,Runtime="llama.cpp",Acceleration="Vulkan",Context=8192,Port=port};var prefs=store.Load();prefs.Profiles.Add(profile);prefs.SelectedId=profile.Id;prefs.ManagedJobs=true;store.Save(prefs);
        var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);await using var server=new ModelServer(store,false,true);
        JsonElement Discovery(){using var d=JsonDocument.Parse(File.ReadAllText(store.StatusPath));return d.RootElement.Clone();}
        async Task<ManagedJobResponse> Call(ManagedJobRequest r){using var token=new CancellationTokenSource(TimeSpan.FromSeconds(15));using var c=new NamedPipeClientStream(".",Discovery().GetProperty("brokerPipe").GetString()!,PipeDirection.InOut,PipeOptions.Asynchronous);await c.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(c);await ManagedJobPipe.WriteFrameAsync(c,JsonSerializer.SerializeToUtf8Bytes(r,wire),token.Token);return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(c,token.Token),wire)!;}
        async Task<JsonElement> Status()=>(JsonElement)(await Call(new(1,"status"))).Runtime!;
        async Task<ManagedJobRequest> Proposal(){var s=(await Status()).GetProperty("startControl");if(!s.GetProperty("available").GetBoolean())throw new Exception("No start capability");return new(1,"start",TimeoutSeconds:30,HostInstance:Discovery().GetProperty("brokerInstance").GetString(),RequestId:Guid.NewGuid().ToString("N"),Start:new(s.GetProperty("selectedProfileId").GetString(),s.GetProperty("textIdentity").GetString()));}
        var initial=await Proposal();var rejected=await Call(initial);
        check(rejected.Error=="START_PORT_UNAVAILABLE"&&server.State=="Failed"&&!server.IsReady&&blocker.Server.IsBound,"Actual broker start fails closed before launch on foreign listener");
        var failed=await Status();var lifecycle=failed.GetProperty("lifecycle");
        check(failed.GetProperty("startControl").GetProperty("recoveryOnly").GetBoolean()&&lifecycle.GetProperty("lastStartFailure").GetProperty("code").GetString()=="PORT_UNAVAILABLE"&&!lifecycle.GetProperty("restartRequired").GetBoolean(),"Known clean port failure exposes explicit recovery-only capability and metadata");
        check((await Call(initial)).Status=="rejected"&&!server.IsReady,"Original failed Start request never replays");
        blocker.Stop();await Task.Delay(50);
        check(!server.IsReady&&server.State=="Failed","Port becoming available never auto-starts runtime");
        var recovery=await Proposal();var completed=await Call(recovery);
        check(completed.Status=="start_completed"&&server.IsReady&&server.Compute.Contains("25 layers")&&server.ActiveProfile?.Id==profile.Id,"Fresh verified explicit recovery starts exact Vulkan runtime only once");
        check(!(await Status()).GetProperty("startControl").GetProperty("available").GetBoolean(),"Recovery capability unavailable on Ready owner");
    }
}
