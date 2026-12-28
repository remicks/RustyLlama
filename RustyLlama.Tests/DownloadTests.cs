using System.Net;
using System.Security.Cryptography;
using System.Text;
using RustyLlama;

internal static class DownloadTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => action(request, token);
    }
    private sealed class WaitingStream : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { await Task.Delay(Timeout.Infinite, token); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private static HttpResponseMessage Response(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    private static async Task<bool> FailsAsync(Func<Task> action) { try { await action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or OperationCanceledException) { return true; } }
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var data = Encoding.ASCII.GetBytes("GGUF" + new string('x', 508));
        var offer = new ModelOffer("Test", "Qwen/test-model", new string('a', 40), "test.gguf", data.Length, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), "test", "test");
        check(ModelDownloader.TrustedAddress(new Uri("https://huggingface.co/Qwen/test")) && ModelDownloader.TrustedAddress(new Uri("https://cas-bridge.xethub.hf.co/test")), "Publisher and download CDN addresses are allowed");
        check(new[] { "http://huggingface.co/test", "https://huggingface.co.evil.test/test", "https://127.0.0.1/test", "https://huggingface.co:444/test", "https://user@huggingface.co/test" }.All(x => !ModelDownloader.TrustedAddress(new Uri(x))), "Insecure, spoofed, local, credential-bearing, and nonstandard-port download hosts are blocked");
        int requests = 0;
        using (var dl = new ModelDownloader(new Handler((_, _) => { requests++; return Task.FromResult(Response(data)); })))
        {
            var path = await dl.DownloadAsync(offer, Path.Combine(root, "success"), null, default);
            check(File.ReadAllBytes(path).SequenceEqual(data), "Verified download is moved to its final path");
            await dl.DownloadAsync(offer, Path.Combine(root, "success"), null, default);
            check(requests == 1, "Existing verified models are reused without redownloading");
            var altered = data.ToArray(); altered[20] = 0; await File.WriteAllBytesAsync(path, altered);
            check(await FailsAsync(() => dl.DownloadAsync(offer, Path.Combine(root, "success"), null, default)) && File.ReadAllBytes(path).SequenceEqual(altered), "Unverified existing files are preserved rather than overwritten");
        }
        foreach (var kind in new[] { "hash", "magic", "size", "truncated" })
        {
            var bytes = data.ToArray();
            if (kind == "hash") bytes[20] = 0;
            if (kind == "magic") bytes[0] = 0;
            if (kind is "size" or "truncated") bytes = bytes[..100];
            using var dl = new ModelDownloader(new Handler((_, _) => {
                var response = Response(bytes);
                if (kind == "truncated") response.Content.Headers.ContentLength = offer.Bytes;
                return Task.FromResult(response);
            }));
            var folder = Path.Combine(root, kind);
            check(await FailsAsync(() => dl.DownloadAsync(offer, folder, null, default)) && !Directory.GetFiles(folder).Any(), "Rejected " + kind + " download leaves no model or partial file");
        }
        int redirects = 0;
        using (var dl = new ModelDownloader(new Handler((_, _) => { redirects++; var response = new HttpResponseMessage(HttpStatusCode.Redirect); response.Headers.Location = new Uri("http://127.0.0.1/private"); return Task.FromResult(response); })))
            check(await FailsAsync(() => dl.DownloadAsync(offer, Path.Combine(root, "redirect"), null, default)) && redirects == 1, "Unsafe redirects are blocked before a second request");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var dl = new ModelDownloader(new Handler((_, _) => {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new WaitingStream()) };
            response.Content.Headers.ContentLength = offer.Bytes; entered.TrySetResult(); return Task.FromResult(response);
        })))
        using (var cancel = new CancellationTokenSource())
        {
            var folder = Path.Combine(root, "cancel");
            var first = dl.DownloadAsync(offer, folder, null, cancel.Token);
            await entered.Task;
            check(await FailsAsync(() => dl.DownloadAsync(offer, Path.Combine(root, "parallel"), null, default)), "Concurrent downloads are rejected without conflicting temporary files");
            cancel.Cancel();
            check(await FailsAsync(async () => await first) && !Directory.GetFiles(folder).Any(), "Cancellation removes the partial download");
        }
        using (var dl = new ModelDownloader(new Handler((_, _) => Task.FromResult(Response(data)))))
            check(await FailsAsync(() => dl.DownloadAsync(offer with { FileName = "../escape.gguf" }, root, null, default)), "Catalog path traversal is rejected");
        var collision = Path.Combine(root, "collision");
        using (var dl = new ModelDownloader(new Handler((_, _) => { File.WriteAllText(Path.Combine(collision, offer.FileName), "keep"); return Task.FromResult(Response(data)); })))
            check(await FailsAsync(() => dl.DownloadAsync(offer, collision, null, default)) && File.ReadAllText(Path.Combine(collision, offer.FileName)) == "keep" && Directory.GetFiles(collision, "*.partial").Length == 0, "A final-path collision preserves the other file and removes the partial");
        check(ModelCatalog.Offers.Count >= 10 && ModelCatalog.Offers.All(x => x.Sha256.Length == 64 && x.Revision.Length == 40 && (x.Bytes < 10_000_000_000 || ModelCatalog.IsPinnedGptOss20B(x))) && ModelCatalog.Offers.Any(x => x.Repository.StartsWith("microsoft/")) && ModelCatalog.Offers.Any(x => x.Kind == "SDXL"), "Text/image catalog pins publisher revisions, checksums and license metadata");
        var oss = ModelCatalog.GptOss20B;
        check(ModelCatalog.Offers.Count(ModelCatalog.IsPinnedGptOss20B) == 1 &&
            oss.Bytes == 12_109_566_624 && oss.Quantization == "MXFP4" &&
            oss.License == "Apache-2.0" && oss.Download.AbsoluteUri ==
            "https://huggingface.co/ggml-org/gpt-oss-20b-GGUF/resolve/41e8a94d15d62070b36cf4553a0250717ecf46b8/gpt-oss-20b-MXFP4.gguf" &&
            oss.Sha256 == "27cd6c432c7672cb812a92f611cf3ba7bbc35928262bb1e1253ff4ee6ae35901", "gpt-oss catalog uses the exact pinned 12.1 GB MXFP4 file and publisher LFS digest");
        using (var cancelled = new CancellationTokenSource())
        using (var dl = new ModelDownloader(new Handler((_, _) => throw new Exception("No model request should leave the fake handler."))))
        {
            cancelled.Cancel();
            var noDownloadFolder = Path.Combine(root, "gpt-oss-no-download");
            bool accepted = false;
            try { await dl.DownloadAsync(oss, noDownloadFolder, null, cancelled.Token); }
            catch (OperationCanceledException) { accepted = true; }
            check(accepted && !Directory.Exists(noDownloadFolder), "Exact gpt-oss pin passes metadata validation but cancellation precedes any transfer or file creation");
            foreach (var changedPin in new[] {
                oss with { Repository = "ggml-org/different-model" },
                oss with { Revision = new string('a', 40) },
                oss with { Sha256 = new string('b', 64) },
                oss with { Bytes = oss.Bytes + 1 },
                oss with { FileName = "eagle3-gpt-oss-20b-Q8_0.gguf" },
                oss with { RemotePath = "other/" + oss.FileName }
            })
            {
                bool rejected = false;
                try { await dl.DownloadAsync(changedPin, noDownloadFolder, null, cancelled.Token); }
                catch (ArgumentException) { rejected = true; }
                check(rejected, "ggml-org trust is restricted to the full model pin");
            }
        }
        using (var source = new HuggingFaceModels(new Handler((_, _) => throw new Exception("The pinned model needs no mutable metadata request."))))
        {
            check((await source.DiscoverAsync(ModelCatalog.GptOss20BRepository, default)).SequenceEqual(new[] { oss }),
                "Guided setup shows only the locked gpt-oss catalog model, not draft models or mutable metadata");
            check(await FailsAsync(() => source.DiscoverAsync("ggml-org/other-model", default)),
                "Other ggml-org repositories are not added to guided discovery");
        }
        var safe = new byte[256]; BitConverter.GetBytes((ulong)2).CopyTo(safe, 0); Encoding.ASCII.GetBytes("{}").CopyTo(safe, 8);
        var safeOffer = offer with { Repository = "stabilityai/test", FileName = "weights.safetensors", Bytes = safe.Length, Sha256 = Convert.ToHexString(SHA256.HashData(safe)).ToLowerInvariant() };
        using (var dl = new ModelDownloader(new Handler((_, _) => Task.FromResult(Response(safe)))))
        { var path = await dl.DownloadAsync(safeOffer, Path.Combine(root, "safetensors"), null, default); check(File.Exists(path), "Safetensors downloads pass pinned size/hash and header checks"); }
        using (var dl = new ModelDownloader(new Handler((_, _) => Task.FromResult(Response(data)))))
        {
            check(await FailsAsync(() => dl.DownloadAsync(offer with { Repository = "unknown-publisher/model" }, root, null, default)), "Unapproved model publishers are rejected");
            check(await FailsAsync(() => dl.DownloadAsync(offer with { RemotePath = "../" + offer.FileName }, root, null, default)), "Remote model path traversal is rejected");
        }
    }
}
