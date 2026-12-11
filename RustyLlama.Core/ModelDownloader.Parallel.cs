using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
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
            throw new ModelVerificationException("The server returned an invalid model byte range. No profile was added.");
    }

    private async Task DownloadParallelAsync(HttpResponseMessage first, string path, ModelOffer offer, long chunk,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        ValidateRange(first, 0, chunk - 1, offer.Bytes);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var journal = path + ".resume.json";
        if (File.Exists(journal) && (File.GetAttributes(journal) & FileAttributes.ReparsePoint) != 0) throw new IOException("Resume metadata cannot be a link.");
        string?[] saved = new string?[Connections];
        if (File.Exists(path) && new FileInfo(path).Length == offer.Bytes && File.Exists(journal) && new FileInfo(journal).Length <= 8192)
        {
            try { var state = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(journal, token).ConfigureAwait(false)); if (state?.Hash == offer.Sha256 && state.Bytes == offer.Bytes && state.Parts is { Length: Connections }) saved = state.Parts; }
            catch (JsonException) { }
        }
        await using var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        output.SetLength(offer.Bytes);
        var handle = output.SafeFileHandle;
        async Task<string> HashPartAsync(int index)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[1_048_576];
            long start = index * chunk, length = Math.Min(chunk, offer.Bytes - start), read = 0;
            while (read < length) { int count = await RandomAccess.ReadAsync(handle, buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - read)), start + read, token).ConfigureAwait(false); if (count == 0) throw new IOException("Resume part truncated."); hash.AppendData(buffer, 0, count); read += count; }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        for (int i = 0; i < Connections; i++) if (saved[i] is string hash && hash != await HashPartAsync(i).ConfigureAwait(false)) saved[i] = null;
        var clock = Stopwatch.StartNew();
        long received = Enumerable.Range(0, Connections).Where(i => saved[i] is not null).Sum(i => Math.Min(chunk, offer.Bytes - i * chunk)), reportAt = Environment.TickCount64;
        long resumedBytes = received;
        var progressLock = new object();
        progress?.Report(new(received, offer.Bytes, received > 0 ? "Resuming verified parts (4 connections)" : "Downloading (4 connections)"));

        async Task PartAsync(int index)
        {
            try
            {
                if (saved[index] is not null) return;
                long from = index * chunk, to = Math.Min(offer.Bytes - 1, from + chunk - 1);
                // The first response detects range support and is reused, without downloading a probe twice.
                using var response = index == 0 ? null : await OpenAsync(offer.Download, cancellation.Token, from, to).ConfigureAwait(false);
                var current = response ?? first;
                ValidateRange(current, from, to, offer.Bytes);
                await using var input = await current.Content.ReadAsStreamAsync(cancellation.Token).ConfigureAwait(false);
                var buffer = new byte[1_048_576];
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long countInPart = 0;
                while (true)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    var count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (countInPart + count > to - from + 1) throw new ModelVerificationException("The model byte range exceeded its expected size.");
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, count), from + countInPart, cancellation.Token).ConfigureAwait(false);
                    digest.AppendData(buffer, 0, count);
                    countInPart += count;
                    Interlocked.Add(ref received, count);
                    lock (progressLock)
                    {
                        var now = Environment.TickCount64;
                        if (now - reportAt >= 250)
                        {
                            var total = Interlocked.Read(ref received);
                            progress?.Report(new(total, offer.Bytes, "Downloading (4 connections)", (total - resumedBytes) / Math.Max(clock.Elapsed.TotalSeconds, 0.001)));
                            reportAt = now;
                        }
                    }
                }
                if (countInPart != to - from + 1) throw new ModelVerificationException("The model byte range was truncated.");
                var partHash = Convert.ToHexString(digest.GetHashAndReset());
                lock (progressLock)
                {
                    output.Flush(true); saved[index] = partHash;
                    ProfileStore.WriteAtomic(journal, JsonSerializer.Serialize(new ResumeState(offer.Sha256, offer.Bytes, saved)));
                    progress?.Report(new(Interlocked.Read(ref received), offer.Bytes, "Saved resumable part"));
                }
            }
            catch { cancellation.Cancel(); throw; }
        }

        // Wait for every writer to stop before closing/deleting the temporary file on any failure.
        await Task.WhenAll(Enumerable.Range(0, Connections).Select(PartAsync)).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
    private sealed record ResumeState(string Hash, long Bytes, string?[] Parts);
}
