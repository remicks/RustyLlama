using System.Net;
using System.Text;
using System.Text.Json;
using RustyLlama;
internal static class LocalEngineTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token); }
    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    private static async Task<bool> Fails(Func<Task> action) { try { await action(); return false; } catch (Exception e) when (e is ArgumentException or IOException or JsonException or OperationCanceledException or HttpRequestException) { return true; } }
    public static async Task RunAsync(string root, Action<bool,string> check)
    {
        Directory.CreateDirectory(root);
        var profile = new LocalEngineProfile { Name="Test", Model="test:small" };
        foreach(var endpoint in new[]{"https://127.0.0.1:11434", "http://localhost:11434", "http://127.0.0.1.evil:11434", "http://192.168.1.2:11434", "http://127.0.0.1:11434/?token=secret", "http://user:secret@127.0.0.1:11434", "http://127.0.0.1:80"})
            check(await Fails(()=>Task.Run(()=>LocalEngineClient.Endpoint(endpoint))), "External engine rejects unsafe address: "+endpoint.Split('?')[0]);
        var store = new LocalEngineStore(root); store.Save(profile);
        check(store.Load().Single().Model==profile.Model, "External local connections persist in the selected per-PC store");
        check(store.Save(profile with { Id = Guid.NewGuid().ToString("N") }).Id == profile.Id && store.Load().Count == 1, "Repeated engine setup reuses the existing connection");
        store.Remove(profile.Id);check(store.Load().Count==0,"External connections can be removed without touching an engine process");
        store.Save(profile);
        var engineFile = Path.Combine(root, "local-engines.json");
        File.WriteAllText(engineFile, File.ReadAllText(engineFile).TrimEnd(']') + ",{\"Id\":\"not-a-guid\",\"Model\":\"x\"}]");
        check(store.Load().Single().Id == profile.Id && File.Exists(engineFile + ".invalid"), "A damaged connection entry is skipped and the file copied aside, instead of blocking every connection");
        File.WriteAllText(engineFile, "{ not json");
        check(store.Load().Count == 0 && store.Save(profile).Id == profile.Id && store.Load().Count == 1, "Unreadable connection settings no longer block adding a connection");
        store.Remove(profile.Id);
        using(var client=new LocalEngineClient(new Handler((r,_)=>Task.FromResult(Json("{\"models\":[{\"name\":\"test:small\",\"size\":123},{\"name\":\"remote-cloud\"},{\"name\":\"alias\",\"remote_host\":\"https://remote\"}]}")))))
            check((await client.ListModelsAsync(profile,default)).Single().Id==profile.Model,"Ollama discovery excludes cloud-routed models and reads installed model sizes");
        using(var client=new LocalEngineClient(new Handler((r,_)=>Task.FromResult(Json("{\"data\":[{\"id\":\"qwen2.5-7b-instruct@q4_k_m\"},{\"id\":\"bad id with spaces\"},{\"id\":\"phi-4\"}]}")))))
            check((await client.ListModelsAsync(profile with { Engine = LocalEngineKind.LMStudio, Endpoint = "http://127.0.0.1:1234" },default)).Select(m=>m.Id).SequenceEqual(["qwen2.5-7b-instruct@q4_k_m","phi-4"]),
                  "OpenAI-compatible discovery skips an unusable model ID instead of failing the whole list");
        int chats=0; EngineMeasurement? metrics=null;var snapshots=new List<TokenSnapshot>();var chunks=new List<string>();
        using(var handler=new Handler((r,_)=>{
            if(r.RequestUri!.AbsolutePath=="/api/show")return Task.FromResult(Json("{\"capabilities\":[\"completion\"]}"));
            if(r.RequestUri.AbsolutePath=="/api/ps")return Task.FromResult(Json("{\"models\":[{\"name\":\"test:small\",\"size_vram\":1048576}]}"));
            chats++;return Task.FromResult(Json("{\"message\":{\"content\":\"Ready\"},\"done\":false}\n{\"done\":true,\"eval_count\":10,\"eval_duration\":500000000,\"prompt_eval_count\":5}\n"));
        }))
        {
            var backend=new ExternalChatBackend(profile,snapshots.Add,m=>metrics=m,handler);
            var reply=await backend.StreamAsync("system",[new("user","hello")],new(),new StreamingTests.InlineProgress<string>(chunks.Add),default);
            check(reply.Text=="Ready"&&chats==1&&reply.Usage?.OutputTokens==10,"Ollama chat streams text through the shared chat backend");
            check(metrics?.TokensPerSecond==20&&metrics.Compute.Contains("1 MiB")&&snapshots.Last().LastTokens==10,"Ollama completion reports exact token speed and engine-reported GPU memory");
        }
        foreach(var kind in new[]{"remote","incomplete","oversized","redirect"})
        {
            int sent=0;
            using var handler=new Handler((r,_)=>{
                if(r.RequestUri!.AbsolutePath=="/api/show")return Task.FromResult(Json(kind=="remote"?"{\"remote_host\":\"https://cloud\"}":"{\"capabilities\":[\"completion\"]}"));
                sent++;var response=Json(kind=="oversized"?new string('x',65537):"{\"message\":{\"content\":\"partial\"},\"done\":false}\n");
                if(kind=="redirect"){response.StatusCode=HttpStatusCode.Redirect;response.Headers.Location=new Uri("https://example.com");}return Task.FromResult(response);
            });
            check(await Fails(()=>new ExternalChatBackend(profile,handler:handler).StreamAsync("system",[new("user","private")],new(),new StreamingTests.InlineProgress<string>(_=>{}),default))&&(kind!="remote"||sent==0),"External chat rejects "+kind+" before declaring success or forwarding to cloud");
        }
        using(var source=new HuggingFaceModels(new Handler((_,_)=>Task.FromResult(Json("{\"sha\":\""+new string('b',40)+"\",\"cardData\":{\"license\":\"apache-2.0\"},\"siblings\":[{\"rfilename\":\"model-q4.gguf\",\"lfs\":{\"size\":100,\"sha256\":\""+new string('c',64)+"\"}},{\"rfilename\":\"model-00001-of-00002.gguf\",\"lfs\":{\"size\":100,\"sha256\":\""+new string('c',64)+"\"}}]}")))))
        {
            var offers=await source.DiscoverAsync("Qwen/test",default);
            check(offers.Count==1&&offers[0].Revision==new string('b',40)&&offers[0].Sha256==new string('c',64),"Guided Hugging Face import pins revision/hash/size and excludes incomplete split models");
            check(await Fails(()=>source.DiscoverAsync("other/test",default)),"Guided model discovery requires an approved publisher");
        }
        var file=Path.Combine(root,"model.gguf");
        var compatible = (profile with { Engine = LocalEngineKind.LMStudio, Endpoint = "http://127.0.0.1:1234" }).WithCredential("test-private-token");
        check(!JsonSerializer.Serialize(compatible).Contains("test-private-token") && compatible.Credential == "test-private-token", "Local API credentials use DPAPI and never serialize as plaintext");
        { bool reported = false; try { _ = (compatible with { ProtectedCredential = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }) }).Credential; } catch (InvalidOperationException ex) { reported = ex.Message.Contains("can't be read"); } check(reported, "An unreadable saved credential is reported as a connection problem, not an unexpected error"); }
        using (var handler = new Handler((r, _) => {
            check(r.Headers.Authorization?.Parameter == "test-private-token" && r.RequestUri!.Host == "127.0.0.1", "Compatible API sends credentials only to the configured loopback server");
            return Task.FromResult(Json("data: {\"choices\":[{\"delta\":{\"content\":\"Ready\"}}]}\n\ndata: {\"choices\":[],\"usage\":{\"completion_tokens\":2,\"prompt_tokens\":4}}\n\ndata: [DONE]\n\n"));
        }))
        {
            EngineMeasurement? metric = null;
            var reply = await new ExternalChatBackend(compatible, measured: m => metric = m, handler: handler).StreamAsync("system", [new("user", "hello")], new(), new StreamingTests.InlineProgress<string>(_ => {}), default);
            check(reply.Text == "Ready" && reply.Usage?.OutputTokens == 2 && metric?.TokensPerSecond is null, "Compatible SSE reads usage without inventing decode speed");
        }
        using (var handler = new Handler((_, _) => Task.FromResult(Json("data: {\"choices\":[]}\n\n"))))
            check(await Fails(() => new ExternalChatBackend(compatible, handler: handler).StreamAsync("system", [], new(), new StreamingTests.InlineProgress<string>(_ => {}), default)), "Compatible SSE requires an explicit completion marker");
        using(var output=new BinaryWriter(File.Create(file))){output.Write(0x46554747U);output.Write(3U);output.Write(0UL);output.Write(2UL);void Text(string s){var b=Encoding.UTF8.GetBytes(s);output.Write((ulong)b.Length);output.Write(b);}Text("general.architecture");output.Write(8U);Text("qwen2");Text("qwen2.context_length");output.Write(4U);output.Write(32768U);}
        var info=await GgufInspector.ReadAsync(file,default);
        check(info.Architecture=="qwen2"&&info.TrainedContext==32768,"Guided local GGUF setup reads architecture and trained context without loading weights");
        await File.WriteAllTextAsync(file,"invalid");check(await Fails(()=>GgufInspector.ReadAsync(file,default)),"Invalid GGUF headers fail before creating a profile");
    }
}
