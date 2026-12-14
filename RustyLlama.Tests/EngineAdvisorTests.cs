using System.Net;
using System.Text;
using RustyLlama;
internal static class EngineAdvisorTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token); }
    public static async Task RunAsync(Action<bool, string> check)
    {
        var gpu = new GpuCapacity("Test 16 GiB", 16L << 30); var snapshot = new HardwareSnapshot(32L << 30, 24L << 30, [gpu]);
        var small = ModelAdvisor.Assess(4L << 30, snapshot, gpu);
        var large = ModelAdvisor.Assess(30L << 30, snapshot, gpu);
        check(large.Guidance.Contains("Advanced llama.cpp options") && !small.Guidance.Contains("Advanced llama.cpp options"), "Advisor points to the advanced options only when the GPU is tight");
        check(small.Rating.StartsWith("Within") && small.RecommendedContext == 4096 && large.Rating.StartsWith("Likely exceeds"), "Advisor distinguishes roomy and oversized models without assuming file size is total runtime memory");
        check(ModelAdvisor.Assess(4L << 30, snapshot, gpu, 16384).UpperBytes > small.UpperBytes, "Advisor increases its illustrative memory range with context size");
        var unknown = ModelAdvisor.Assess(4L << 30, new(null, null, []), null);
        check(unknown.Rating.Contains("unavailable") && unknown.RecommendedContext == 4096 && unknown.Guidance.Contains("not free VRAM"), "Missing hardware information remains unavailable and never becomes a compatibility guarantee");
        check(ModelAdvisor.Assess(4L << 30, new(8L << 30, 1L << 30, []), null).Guidance.Contains("RAM is also tight"), "Advisor considers currently available system RAM for CPU guidance");
        foreach (var bytes in new[] { 0L, -1L, long.MaxValue }) { bool rejected = false; try { ModelAdvisor.Assess(bytes, snapshot, gpu); } catch (ArgumentException) { rejected = true; } check(rejected, "Advisor rejects invalid or unbounded model size"); }
        var profile = new LocalEngineProfile { Name = "test", Model = "test:small" };
        foreach (var kind in new[] { "ready", "missing", "remote", "redirect", "malformed" })
        {
            var paths = new List<string>();
            using var client = new LocalEngineClient(new Handler((r, _) => {
                paths.Add(r.RequestUri!.AbsolutePath);
                string data = r.RequestUri.AbsolutePath == "/api/show" ? (kind == "remote" ? "{\"remote_host\":\"https://cloud.invalid\"}" : "{\"capabilities\":[\"completion\"]}") : kind == "missing" ? "{\"models\":[]}" : kind == "malformed" ? "{}" : "{\"models\":[{\"name\":\"test:small\"}]}";
                return Task.FromResult(new HttpResponseMessage(kind == "redirect" ? HttpStatusCode.Redirect : HttpStatusCode.OK) { Content = new StringContent(data, Encoding.UTF8, "application/json") });
            }));
            var result = await client.CheckConnectionAsync(profile, default);
            check(result.Available == (kind == "ready") && paths.All(p => p is "/api/tags" or "/api/show"), "Dashboard " + kind + " check uses bounded metadata only; no generation or process control");
        }
        using (var cancel = new CancellationTokenSource())
        using (var client = new LocalEngineClient(new Handler(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new(HttpStatusCode.OK); })))
        {
            cancel.Cancel(); bool cancelled = false; try { await client.CheckConnectionAsync(profile, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            check(cancelled, "Dashboard checks honor user cancellation rather than misreporting a server failure");
        }
    }
}
