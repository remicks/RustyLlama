using System.Diagnostics;
using System.Net;
namespace RustyLlama;

public sealed partial class ModelDownloader
{
    private const int Connections = 4;
    private const long ParallelThreshold = 64L * 1024 * 1024;

    private static void ValidateRange(HttpResponseMessage response, long from, long to, long total)
    {
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range is null || range.Unit != "bytes" ||
            range.From != from || range.To != to || range.Length != total ||
            response.Content.Headers.ContentLength is long size && size != to - from + 1 ||
            response.Content.Headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The server returned an invalid model byte range. No profile was added.");
    }

    private async Task DownloadParallelAsync(HttpResponseMessage first, string path, ModelOffer offer, long chunk,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        ValidateRange(first, 0, chunk - 1, offer.Bytes);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        output.SetLength(offer.Bytes);
        var handle = output.SafeFileHandle;
        var clock = Stopwatch.StartNew();
        long received = 0, reportAt = Environment.TickCount64;
        var progressLock = new object();
        progress?.Report(new(0, offer.Bytes, "Downloading (4 connections)"));

        async Task PartAsync(int index)
        {
            try
            {
                long from = index * chunk, to = Math.Min(offer.Bytes - 1, from + chunk - 1);
                // The first response detects range support and is reused, without downloading a probe twice.
                using var response = index == 0 ? null : await OpenAsync(offer.Download, cancellation.Token, from, to).ConfigureAwait(false);
                var current = response ?? first;
                ValidateRange(current, from, to, offer.Bytes);
                await using var input = await current.Content.ReadAsStreamAsync(cancellation.Token).ConfigureAwait(false);
                var buffer = new byte[1_048_576];
                long countInPart = 0;
                while (true)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    var count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (countInPart + count > to - from + 1) throw new IOException("The model byte range exceeded its expected size.");
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, count), from + countInPart, cancellation.Token).ConfigureAwait(false);
                    countInPart += count;
                    Interlocked.Add(ref received, count);
                    lock (progressLock)
                    {
                        var now = Environment.TickCount64;
                        if (now - reportAt >= 250)
                        {
                            var total = Interlocked.Read(ref received);
                            progress?.Report(new(total, offer.Bytes, "Downloading (4 connections)", total / Math.Max(clock.Elapsed.TotalSeconds, 0.001)));
                            reportAt = now;
                        }
                    }
                }
                if (countInPart != to - from + 1) throw new IOException("The model byte range was truncated.");
            }
            catch { cancellation.Cancel(); throw; }
        }

        // Wait for every writer to stop before closing/deleting the temporary file on any failure.
        await Task.WhenAll(Enumerable.Range(0, Connections).Select(PartAsync)).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
}
