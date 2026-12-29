using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;
using RustyLlama;
internal static class ManagedBrokerTests
{
    public static async Task RunAsync(string root, Action<bool,string> check)
    {
        var q = new ManagedJobQueue();
        Task<ManagedJobQueue.Lease> next, last;
        using (var first = await q.EnterAsync("first", default))
        {
            next = q.EnterAsync("second", default);
            using var cancelled = new CancellationTokenSource();
            var skip = q.EnterAsync("cancelled", cancelled.Token);
            last = q.EnterAsync("last", default);
            cancelled.Cancel();
            try { await skip; throw new Exception("cancelled waiter ran"); } catch (OperationCanceledException) { }
            check(q.Snapshot == ("first",2,false) && q.TryEnter("start") is null && !next.IsCompleted && !last.IsCompleted, "Managed FIFO blocks starts and removes cancelled waiter without dispatch");
        }
        (await next).Dispose(); (await last).Dispose();
        // Independent queue verifies order and pause barrier separately.
        q = new ManagedJobQueue();
        var a = await q.EnterAsync("a", default);
        var b = q.EnterAsync("b", default);
        var c = q.EnterAsync("c", default);
        a.Dispose();
        using (var bb = await b) { a.Dispose(); check(bb.Kind == "b" && !c.IsCompleted && q.Snapshot.Active=="b", "Managed FIFO grants second job; stale disposed lease cannot release its owner"); }
        using (var cc = await c)
        {
            var pending = q.EnterAsync("pending", default);
            var pause = q.PauseAsync();
            try { await pending; throw new Exception("paused job ran"); } catch (InvalidOperationException) { }
            check(cc.Token.IsCancellationRequested && !pause.IsCompleted && q.TryEnter("start") is null, "Stop cancels active job, rejects queued jobs, and retains lease through cleanup");
            cc.Dispose();
            using var blocked = await pause; check(q.TryEnter("start") is null, "Stop barrier blocks model starts during cleanup");
        }
        using (var available = q.TryEnter("new")) check(available is not null, "New explicit action admitted after stop barrier");
        var wedged = new ManagedJobQueue();
        using var wedgedOwner = await wedged.EnterAsync("wedged", default);
        // 45-second bounded stop; the deliberately wedged lease is never forcibly transferred.
        var boundedPause = wedged.PauseAsync();
        try { await boundedPause; throw new Exception("wedged pause completed unexpectedly"); }
        catch (InvalidOperationException) { }
        check(wedged.Snapshot.Paused && wedged.TryEnter("next") is null && wedged.Snapshot.Active=="wedged", "Wedged cleanup times out without transferring ownership");
        wedgedOwner.Dispose();
        check(wedged.TryEnter("next") is null && wedged.Snapshot.Paused,"Timed-out pause stays fail-closed after old owner eventually exits");

        var store = new ProfileStore(root);
        var model = Path.Combine(root, "broker.gguf"); File.WriteAllText(model,"test only");
        using var listener = new TcpListener(IPAddress.Loopback,0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var exe = Path.Combine(AppContext.BaseDirectory, "RustyLlama.Tests.exe");
        var profile = new ModelProfile { Executable=exe, Model=model, Acceleration="Vulkan", Context=8192, Port=port };
        var settings = store.Load(); settings.Profiles.Add(profile); settings.SelectedId=profile.Id; settings.ManagedJobs=true; store.Save(settings);
        string oldKey;
        await using (var legacy = new ModelServer(store))
        {
            await legacy.StartAsync(profile);
            using var old = JsonDocument.Parse(File.ReadAllText(store.StatusPath));
            oldKey = Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(old.RootElement.GetProperty("protectedApiKey").GetString()!),null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
            check(old.RootElement.GetProperty("mode").GetString()=="legacy-direct" && oldKey.Length==64,"Legacy direct mode retains existing DPAPI discovery");
        }
        await using var server = new ModelServer(store, false, true);
        string Discovery(string property)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(store.StatusPath));
            return doc.RootElement.GetProperty(property).GetString()!;
        }
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<NamedPipeClientStream> Connect()
        {
            var pipe = new NamedPipeClientStream(".",Discovery("brokerPipe"),PipeDirection.InOut,PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);ManagedJobPipe.RequireCurrentUserPipeOwner(pipe); return pipe;
        }
        async Task<ManagedJobResponse> Call(ManagedJobRequest req)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var client = await Connect(); await ManagedJobPipe.WriteFrameAsync(client,JsonSerializer.SerializeToUtf8Bytes(req,wire),deadline.Token);
            return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(client,deadline.Token),wire)!;
        }
        var answer = await Call(new(1,"status"));
        check(answer.Status == "ok", "Same-user local named pipe returns status");
        await server.StartAsync(profile);
        using (var meta = JsonDocument.Parse(File.ReadAllText(store.StatusPath)))
        {
            check(meta.RootElement.GetProperty("protectedApiKey").ValueKind == JsonValueKind.Null && meta.RootElement.GetProperty("endpoint").ValueKind == JsonValueKind.Null &&
                meta.RootElement.GetProperty("mode").GetString()=="managed", "Managed mode never publishes raw endpoint or DPAPI token");
        }
        using (var http = new HttpClient(new HttpClientHandler {UseProxy=false}))
            {
                check((await http.GetAsync(server.Endpoint + "/v1/models")).StatusCode==HttpStatusCode.Unauthorized,"Raw API remains authenticated");
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",oldKey);
                check((await http.GetAsync(server.Endpoint + "/v1/models")).StatusCode==HttpStatusCode.Unauthorized,"Legacy credential cannot authenticate after managed restart");
            }
        ManagedJobRequest Byte(string prompt, string? id=null) => new(1,"byte",id??profile.Id,[new("system","synthetic"),new("user",prompt)],256,"low",30,1234,"MXFP4 MoE",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe))),new FileInfo(model).Length,new FileInfo(model).LastWriteTimeUtc.Ticks,Discovery("brokerInstance"),Guid.NewGuid().ToString("N"));
        var bad = await Call(Byte("invalid",Guid.NewGuid().ToString("N")));
        check(bad.Status=="rejected" && server.IsReady,"Wrong profile rejected without touching current runtime");
        var request = Byte("synthetic prompt");
        var good = await Call(request);
        check(good.Status=="draft_unverified" && good.Text=="Broker draft." && good.PromptTokens==3 && good.CompletionTokens==4,"Byte preflight and generation completed inside managed lease");
        check((await Call(request)).Status=="rejected","Duplicate request ID cannot replay a job");
        check((await Call(Byte("stale") with { HostInstance = Guid.NewGuid().ToString("N") })).Status=="rejected","Stale host instance cannot admit a job");
        check((await Call(Byte("bad pin") with { ModelFileSize = 99999 })).Status=="rejected" && server.IsReady,"Modified pinned file identity rejected before dispatch");
        async Task<ManagedJobResponse> Raw(byte[] data)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)); using var client=await Connect();
            await ManagedJobPipe.WriteFrameAsync(client,data,deadline.Token);
            return JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(client,deadline.Token),wire)!;
        }
        check((await Raw(Encoding.UTF8.GetBytes("{\"protocol\":1,\"operation\":\"status\",\"Operation\":\"byte\"}"))).Status=="rejected","Ambiguous duplicate JSON keys rejected");
        check((await Raw([0xff,0xff])).Status=="rejected","Invalid UTF8 frame rejected");
        check((await Raw(Encoding.UTF8.GetBytes("{\"protocol\":1,\"operation\":\"status\",\"extra\":1}"))).Status=="rejected","Unknown fields rejected");
        using(var oversize=await Connect())
        {
            await oversize.WriteAsync(BitConverter.GetBytes(262145));
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result=JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(oversize,deadline.Token),wire);
            check(result?.Status=="rejected","Oversize frame header rejected before body allocation");
        }
        var malformed = Path.Combine(root,"malformed-model-fixture.json");
        string[] invalidModels = ["{\"data\":[]}", "{\"data\":null}", "{\"data\":[null]}", "{\"data\":[{}]}", "{\"data\":[{\"meta\":{}}]}",
          "{\"data\":[{\"id\":42,\"meta\":{}}]}", "{\"data\":[{\"id\":\"bad\",\"meta\":{\"n_ctx\":8.5}}]}", "invalid json"];
        foreach(var invalid in invalidModels)
        {
            File.WriteAllText(malformed,invalid);
            check((await Call(Byte("malformed profile data"))).Status=="rejected","Malformed runtime metadata contained within request");
        }
        File.Delete(malformed);
        var invalidDiag=((JsonElement)(await Call(new(1,"status"))).Runtime!).GetProperty("lifecycle").GetProperty("lastByteFailure");
        check(invalidDiag.GetProperty("phase").GetString()=="runtime_preflight" && !invalidDiag.GetProperty("dispatched").GetBoolean() && server.IsReady,"Metadata-only failed Byte preflight retains healthy runtime");
        check((await Call(new(1,"status"))).Status=="ok" && (await Call(Byte("valid after malformed"))).Status=="draft_unverified","Pipe workers survive malformed runtime responses");
        check(!server.LogText.Contains("synthetic prompt"),"Managed job prompt excluded from runtime logs");
        var byteFirst=Call(Byte("DELAY_GENERATION"));
        var enteredUntil=DateTime.UtcNow.AddSeconds(3);
        while(server.Jobs.Snapshot.Active!="Byte" && DateTime.UtcNow<enteredUntil)await Task.Delay(20);
        var native=server.ChatStreamAsync([new("user","native behind Byte")],null,default);
        check(server.Jobs.Snapshot.Queued==1 && !native.IsCompleted,"Native text chat queues behind active supervised Byte job");
        check((await byteFirst).Status=="draft_unverified" && (await native)=="Simulated streamed response.","Native chat runs after Byte release, not concurrently");
        check(await server.TryUnloadIdleAsync(profile.Id,5,DateTime.UtcNow.AddMinutes(6)) && !server.IsReady,"Managed idle unload releases owned model");
        good = await Call(Byte("wake exact"));
        check(good.Status=="draft_unverified" && server.IsReady && server.ActiveProfile?.Id==profile.Id,"Broker job wakes exact idle-unloaded saved profile");
        using (var cancelledClient = await Connect())
        {
            await ManagedJobPipe.WriteFrameAsync(cancelledClient,JsonSerializer.SerializeToUtf8Bytes(Byte("DELAY_GENERATION"),wire),default);
            var until = DateTime.UtcNow.AddSeconds(5);
            while (server.Jobs.Snapshot.Active!="Byte" && DateTime.UtcNow<until) await Task.Delay(20);
            check(server.Jobs.Snapshot.Active=="Byte","Byte job owns lease");
            bool blocked=false; try { await server.StartAsync(profile); } catch (InvalidOperationException) { blocked=true; }
            check(blocked && !await server.TryUnloadIdleAsync(profile.Id,5,DateTime.UtcNow.AddMinutes(6)),"Model start and idle unload cannot interrupt Byte lease");
            // Allow the short preflight to reach synthetic delayed HTTP generation.
            await Task.Delay(350);
            using var queued = await Connect();
            await ManagedJobPipe.WriteFrameAsync(queued,JsonSerializer.SerializeToUtf8Bytes(Byte("queued must not run"),wire),default);
            var pendingUntil=DateTime.UtcNow.AddSeconds(3);
            while(server.Jobs.Snapshot.Queued!=1 && DateTime.UtcNow<pendingUntil) await Task.Delay(20);
            check(server.Jobs.Snapshot.Queued==1,"Second Byte connection queues behind first");
            queued.Dispose();
            var removalUntil=DateTime.UtcNow.AddSeconds(3);
            while(server.Jobs.Snapshot.Queued!=0 && DateTime.UtcNow<removalUntil) await Task.Delay(20);
            check(server.Jobs.Snapshot.Queued==0,"Disconnected queued Byte removed without generation");
        }
        var deadline2=DateTime.UtcNow.AddSeconds(8);
        while (server.Jobs.Snapshot.Active is not null && DateTime.UtcNow<deadline2) await Task.Delay(20);
        check(server.Jobs.Snapshot.Active is null && !server.IsReady,"Disconnected Byte job stops owned runtime before lease release");
        var failedDiag=((JsonElement)(await Call(new(1,"status"))).Runtime!).GetProperty("lifecycle");
        check(failedDiag.GetProperty("lastStop").GetProperty("reason").GetString()=="managed_byte_failed_after_dispatch" && failedDiag.GetProperty("lastByteFailure").GetProperty("dispatched").GetBoolean() && failedDiag.GetProperty("lastByteFailure").GetProperty("cleanup").GetString()=="verified","Byte disconnect records failure phase and verified cleanup separate from user Stop");
        await server.StartAsync(profile);
        await server.SetGamingModeAsync(true);
        check((await Call(Byte("gaming denied"))).Status=="rejected" && !server.IsReady,"Gaming mode rejects Byte jobs without replay");
        await server.SetGamingModeAsync(false);
        check(!server.IsReady,"Resume Gaming mode does not automatically replay jobs");
        await server.StartAsync(profile);
        string imageModel=Path.Combine(root,"image-fixture.gguf"); File.WriteAllText(imageModel,"synthetic weights");
        var imageProfile=new ImageProfile { Executable=exe, Model=imageModel, Backend="Vulkan" };
        using(var held=await server.Jobs.EnterAsync("text fixture",default))
        {
            var imageTask=server.GenerateImageAsync(imageProfile,new("queued synthetic image"),default);
            check(server.Jobs.Snapshot.Queued==1 && server.IsReady && !server.ImageBusy,"Native image waits behind managed text owner without unloading");
            held.Dispose();
            var img=await imageTask;
            check(File.Exists(img.Path) && !server.IsReady && server.Jobs.Snapshot.Active is null,"Managed image obtains exclusive lease, unloads text and finishes without hidden restore");
        }
        await server.StartAsync(profile);
        using(var held=await server.Jobs.EnterAsync("text fixture",default))
        {
            var imageTask=server.GenerateImageAsync(imageProfile,new("slow-image"),default);
            var pause=server.SetGamingModeAsync(true);
            check(!pause.IsCompleted && held.Token.IsCancellationRequested,"Gaming Mode waits for text owner rather than starting queued image");
            held.Dispose();
            await pause;
            bool blocked=false; try { await imageTask; } catch(InvalidOperationException){blocked=true;}
            check(blocked && !server.IsReady && !server.ImageBusy,"Queued image revoked by Gaming Mode without dispatch");
        }
        await server.SetGamingModeAsync(false);
        var slowImage=server.GenerateImageAsync(imageProfile,new("slow-image"),default);
        var imagingDeadline=DateTime.UtcNow.AddSeconds(5);
        while(server.State!="Imaging" && DateTime.UtcNow<imagingDeadline) await Task.Delay(20);
        await server.SetGamingModeAsync(true);
        bool imageCancelled=false;try{await slowImage;}catch(OperationCanceledException){imageCancelled=true;}
        check(imageCancelled && !server.ImageBusy && server.Jobs.Snapshot.Active is null,"Gaming Mode cancels/drains actual synthetic image owner before release");
        await server.SetGamingModeAsync(false);
        var badResponse=Path.Combine(root,"byte-response-fixture.json");
        async Task RejectResponse(string response, string phase, string reason, string detail)
        {
            await server.StartAsync(profile);
            File.WriteAllText(badResponse,response);
            var rejected=await Call(Byte("synthetic response diagnostic"));
            File.Delete(badResponse);
            var lifecycle=((JsonElement)(await Call(new(1,"status"))).Runtime!).GetProperty("lifecycle");
            var failure=lifecycle.GetProperty("lastByteFailure");
            check(rejected.Status=="rejected"&&rejected.Error==reason&&rejected.Text is null&&
                failure.GetProperty("reason").GetString()==reason&&failure.GetProperty("phase").GetString()==phase&&
                failure.GetProperty("responseDetail").GetString()==detail&&failure.GetProperty("dispatched").GetBoolean(),"Broker publishes fixed detail, preserves error/phase: "+detail);
            check(!server.IsReady&&server.Jobs.Snapshot.Active is null&&failure.GetProperty("cleanup").GetString()=="verified"&&
                lifecycle.GetProperty("lastStop").GetProperty("reason").GetString()=="managed_byte_failed_after_dispatch"&&
                !lifecycle.GetRawText().Contains("PRIVATE_RUNTIME_VALUE")&&!server.LogText.Contains("PRIVATE_RUNTIME_VALUE"),"Rejected generation remains quarantined and payload never appears: "+detail);
        }
        await RejectResponse("""{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":"PRIVATE_RUNTIME_VALUE"}}],"usage":{"prompt_tokens":3,"completion_tokens":256}}""","response_validation","BYTE_RESPONSE_VALIDATION_FAILED","FinishLength");
        await RejectResponse("{PRIVATE_RUNTIME_VALUE","generation_transport","BYTE_GENERATION_TRANSPORT_FAILED","MalformedJson");
    }
}
