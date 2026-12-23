using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using RustyLlama;

internal static class ParallelDownloadTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
    private sealed class BarrierStream(byte[] data, int start, int length, Task barrier) : MemoryStream(data, start, length, false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await barrier.WaitAsync(token);
            await Task.Delay(20, token);
            return await base.ReadAsync(buffer, token);
        }
    }
    /// <summary>Serves part of a range, then fails the way a dropped connection does (an IOException, not an HttpRequestException).</summary>
    private sealed class DroppingStream(byte[] data, int start, int length, Task completedPart) : MemoryStream(data, start, length, false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) { await completedPart.WaitAsync(token); throw new HttpIOException(HttpRequestError.ResponseEnded, "The connection was reset."); }
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 4096)], token);
        }
    }
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var data = new byte[64 * 1024 * 1024 + 19];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 31 + 7);
        "GGUF"u8.CopyTo(data);
        var offer = new ModelOffer("Parallel test", "Qwen/test", new string('a', 40), "parallel.gguf", data.Length,
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), "test", "test");
        var chunk = (offer.Bytes + 3) / 4;
        HttpResponseMessage Range(HttpRequestMessage request, Task? barrier = null)
        {
            var range = request.Headers.Range!.Ranges.Single();
            var from = range.From!.Value; var to = range.To!.Value;
            var length = checked((int)(to - from + 1));
            HttpContent content = barrier is null ? new ByteArrayContent(data, (int)from, length) :
                new StreamContent(new BarrierStream(data, (int)from, length, barrier));
            content.Headers.ContentLength = length;
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, offer.Bytes);
            return new(HttpStatusCode.PartialContent) { Content = content };
        }
        async Task<bool> Fails(Func<Task> action)
        { try { await action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { return true; } }

        var ranges = new ConcurrentBag<(long From, long To)>();
        var allConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stages = new ConcurrentQueue<DownloadProgress>();
        int redirects = 0;
        using (var dl = new ModelDownloader(new Handler((request, _) => {
            if (request.RequestUri!.Host == "huggingface.co")
            {
                Interlocked.Increment(ref redirects);
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://cdn-lfs.hf.co/pinned-model");
                return Task.FromResult(redirect);
            }
            var r = request.Headers.Range!.Ranges.Single(); ranges.Add((r.From!.Value, r.To!.Value));
            if (ranges.Count == 4) allConnected.TrySetResult();
            return Task.FromResult(Range(request, allConnected.Task));
        })))
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            var path = await dl.DownloadAsync(offer, Path.Combine(root, "parallel"), new StreamingTests.InlineProgress<DownloadProgress>(stages.Enqueue), deadline.Token);
            var sorted = ranges.OrderBy(x => x.From).ToArray();
            check(sorted.Length == 4 && redirects == 4 && sorted.Select((r, i) => r.From == i * chunk && r.To == Math.Min(offer.Bytes - 1, (i + 1) * chunk - 1)).All(x => x),
                "Four concurrent connections cover every model byte exactly once, including an uneven last range");
            check(new FileInfo(path).Length == offer.Bytes && stages.Any(x => x.Stage == "Verifying downloaded model"),
                "Parallel models are fully verified before being installed");
            var counts = stages.Select(x => x.Received).ToArray();
            check(stages.All(x => x.Received >= 0 && x.Received <= x.Total) && counts.Zip(counts.Skip(1)).All(p => p.First <= p.Second), "Combined parallel progress stays within the pinned file size and never moves backwards");
            check(stages.Any(x => x.BytesPerSecond is > 0 && x.Remaining is not null), "Active parallel transfers expose measured speed and an ETA");
        }
        int requests = 0;
        using (var dl = new ModelDownloader(new Handler((_, _) => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }); })))
        {
            var path = await dl.DownloadAsync(offer, Path.Combine(root, "fallback"), null, default);
            check(requests == 1 && File.Exists(path), "A host ignoring ranges falls back to the same full response without downloading twice");
        }
        foreach (var kind in new[] { "wrong-range", "wrong-total", "short-body", "oversized-body", "ignored-later-range", "corrupt", "unsafe-redirect", "http-error" })
        {
            var folder = Path.Combine(root, kind);
            using var dl = new ModelDownloader(new Handler((request, _) => {
                var response = Range(request);
                if (request.Headers.Range!.Ranges.Single().From == chunk)
                {
                    if (kind == "wrong-range") response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, chunk - 1, offer.Bytes);
                    if (kind == "wrong-total") response.Content.Headers.ContentRange = new ContentRangeHeaderValue(chunk, 2 * chunk - 1, offer.Bytes + 1);
                    if (kind is "short-body" or "oversized-body" or "corrupt")
                    {
                        var bytes = kind == "short-body" ? new byte[4] : kind == "oversized-body" ? new byte[(int)chunk + 1] : new byte[(int)chunk];
                        response.Content.Dispose(); response.Content = new ByteArrayContent(bytes);
                        response.Content.Headers.ContentLength = chunk;
                        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(chunk, 2 * chunk - 1, offer.Bytes);
                    }
                    if (kind == "ignored-later-range") response.StatusCode = HttpStatusCode.OK;
                    if (kind == "http-error") response.StatusCode = HttpStatusCode.ServiceUnavailable;
                    if (kind == "unsafe-redirect") { response.StatusCode = HttpStatusCode.Redirect; response.Headers.Location = new Uri("https://example.com/model"); }
                }
                return Task.FromResult(response);
            }));
            check(await Fails(() => dl.DownloadAsync(offer, folder, null, default)) && !Directory.EnumerateFiles(folder).Any(),
                "Parallel " + kind + " responses fail safely and remove all temporary data");
        }
        int cancelConnections = 0;
        using (var cancel = new CancellationTokenSource())
        using (var dl = new ModelDownloader(new Handler((request, _) => { Interlocked.Increment(ref cancelConnections); return Task.FromResult(Range(request, Task.CompletedTask)); })))
        {
            var folder = Path.Combine(root, "cancel");
            var progress = new StreamingTests.InlineProgress<DownloadProgress>(p => { if (p.Received > 0) cancel.Cancel(); });
            check(await Fails(() => dl.DownloadAsync(offer, folder, progress, cancel.Token)) && cancelConnections == 4 && !Directory.EnumerateFiles(folder).Any(),
                "Cancelling parallel download stops every connection before deleting temporary data");
        }
        check(new DownloadProgress(50, 100, "Downloading", 25).Remaining == TimeSpan.FromSeconds(2) &&
            new DownloadProgress(0, 100, "Waiting", double.NaN).Remaining is null &&
            new DownloadProgress(50, 100, "Downloading", 25).ToString().Contains("MB/s"),
            "Download status reports bounded speed and remaining time without invalid estimates");
        var unknownFolder = Path.Combine(root, "unrecognized"); Directory.CreateDirectory(unknownFolder);
        var unknownPartial = Path.Combine(unknownFolder, offer.FileName + "." + offer.Sha256[..16] + ".partial");
        File.WriteAllText(unknownPartial, "manual data");
        int unknownRequests = 0;
        using (var dl = new ModelDownloader(new Handler((request, _) => { unknownRequests++; return Task.FromResult(Range(request)); })))
        {
            check(await Fails(() => dl.DownloadAsync(offer, unknownFolder, null, default)) && unknownRequests == 0 &&
                File.ReadAllText(unknownPartial) == "manual data", "Unrecognized partial model data is never overwritten or deleted");
        }
        var resumeFolder = Path.Combine(root, "resume"); Directory.CreateDirectory(resumeFolder);
        var partial = Path.Combine(resumeFolder, offer.FileName + "." + offer.Sha256[..16] + ".partial");
        await File.WriteAllBytesAsync(partial, data);
        var hashes = Enumerable.Range(0, 4).Select(i => Convert.ToHexString(SHA256.HashData(data.AsSpan((int)(i * chunk), (int)Math.Min(chunk, offer.Bytes - i * chunk))))).ToArray();
        await File.WriteAllTextAsync(partial + ".resume.json", System.Text.Json.JsonSerializer.Serialize(new { Hash = offer.Sha256, Bytes = offer.Bytes, Parts = hashes }));
        using (var changed = new FileStream(partial, FileMode.Open, FileAccess.Write)) { changed.Position = chunk + 8; changed.WriteByte(0); }
        var resumed = new ConcurrentBag<long>();
        using (var dl = new ModelDownloader(new Handler((request, _) => { resumed.Add(request.Headers.Range!.Ranges.Single().From!.Value); return Task.FromResult(Range(request)); })))
        {
            var path = await dl.DownloadAsync(offer, resumeFolder, null, default);
            check(resumed.Count == 2 && resumed.Contains(chunk) && File.Exists(path) && !File.Exists(partial + ".resume.json"), "Resume rehashes retained chunks, redownloads altered content and verifies the final publisher digest");
        }
        var lockedFolder = Path.Combine(root, "locked"); Directory.CreateDirectory(lockedFolder);
        using (var held = new FileStream(Path.Combine(lockedFolder, offer.FileName + ".download.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var dl = new ModelDownloader(new Handler((request, _) => Task.FromResult(Range(request)))))
            check(await Fails(() => dl.DownloadAsync(offer, lockedFolder, null, default)), "A second downloader cannot modify the same model while its cross-instance lock is held");
        var interruptedFolder = Path.Combine(root, "interrupted");
        using (var cancel = new CancellationTokenSource())
        using (var dl = new ModelDownloader(new Handler((request, _) => Task.FromResult(Range(request)))))
        {
            var progress = new StreamingTests.InlineProgress<DownloadProgress>(p => { if (p.Stage == "Saved resumable part") cancel.Cancel(); });
            check(await Fails(() => dl.DownloadAsync(offer, interruptedFolder, progress, cancel.Token)) && dl.PartialFileRetained && Directory.EnumerateFiles(interruptedFolder, "*.resume.json").Any(), "Explicit cancellation retains completed chunks after every writer stops");
        }
        var droppedFolder = Path.Combine(root, "dropped");
        var completedPart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        using (var dl = new ModelDownloader(new Handler((request, _) => {
            var range = request.Headers.Range!.Ranges.Single();
            if (range.From!.Value != 3 * chunk) return Task.FromResult(Range(request));
            var length = checked((int)(range.To!.Value - range.From.Value + 1));
            var content = new StreamContent(new DroppingStream(data, (int)range.From.Value, length, completedPart.Task));
            content.Headers.ContentLength = length; content.Headers.ContentRange = new ContentRangeHeaderValue(range.From.Value, range.To.Value, offer.Bytes);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        })))
            check(await Fails(() => dl.DownloadAsync(offer, droppedFolder, new StreamingTests.InlineProgress<DownloadProgress>(p => { if (p.Stage == "Saved resumable part") completedPart.TrySetResult(); }), deadline.Token)) && completedPart.Task.IsCompletedSuccessfully && !deadline.IsCancellationRequested && dl.PartialFileRetained && Directory.EnumerateFiles(droppedFolder, "*.resume.json").Any(),
                "A dropped connection keeps the completed parts for resuming instead of deleting the partial model");
        using (var dl = new ModelDownloader(new Handler((request, _) => Task.FromResult(Range(request)))))
        {
            bool reused = false;
            var path = await dl.DownloadAsync(offer, interruptedFolder, new StreamingTests.InlineProgress<DownloadProgress>(p => { if (p.Stage.StartsWith("Resuming") && p.Received > 0) reused = true; }), default);
            check(reused && File.Exists(path), "A retry resumes a real cancelled download and installs only the fully verified model");
        }
    }
}
