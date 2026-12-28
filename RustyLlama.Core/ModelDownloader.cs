using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
namespace RustyLlama;

public sealed record DownloadProgress(long Received, long Total, string Stage, double? BytesPerSecond = null)
{
    public double Percent => Total > 0 ? Math.Clamp(Received * 100d / Total, 0, 100) : 0;
    public TimeSpan? Remaining => BytesPerSecond is double speed && double.IsFinite(speed) && speed > 0 ? TimeSpan.FromSeconds(Math.Clamp((Total - Received) / speed, 0, TimeSpan.MaxValue.TotalSeconds / 2)) : null;
    public override string ToString() => $"{Stage} · {Percent:0.0}% · {Received / 1_000_000_000d:0.00} / {Total / 1_000_000_000d:0.00} GB" +
        (BytesPerSecond is > 0 && Remaining is { } remaining ? $" · {BytesPerSecond / 1_000_000d:0.0} MB/s · {Math.Ceiling(remaining.TotalMinutes):0} min remaining" : "");
}
public sealed partial class ModelDownloader : IDisposable
{
    private readonly HttpClient http;
    private readonly SemaphoreSlim gate = new(1, 1);
    public bool PartialFileRetained { get; private set; }
    public ModelDownloader(HttpMessageHandler? handler = null) =>
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
    public static bool TrustedAddress(Uri uri) =>
        SafeDownload.IsPlainHttps(uri) &&
        (uri.Host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".hf.co", StringComparison.OrdinalIgnoreCase));
    private static void ValidateOffer(ModelOffer offer)
    {
        var publishers = new[] { "Qwen", "microsoft", "ibm-granite", "bartowski", "stabilityai", "leejet", "Comfy-Org", "unsloth" };
        var remote = offer.RemotePath.Length > 0 ? offer.RemotePath : offer.FileName;
        if (!Regex.IsMatch(offer.Repository, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$") ||
            !(publishers.Contains(offer.Repository.Split('/')[0], StringComparer.Ordinal) || ModelCatalog.IsPinnedGptOss20B(offer)) || !Regex.IsMatch(offer.Revision, "^[a-f0-9]{40}$") ||
            !Regex.IsMatch(offer.Sha256, "^[a-f0-9]{64}$") || offer.Bytes < 4 ||
            !Regex.IsMatch(offer.FileName, @"^[A-Za-z0-9._-]+\.(gguf|safetensors)$") || !Regex.IsMatch(remote, @"^[A-Za-z0-9._/-]+$") ||
            remote.Split('/').Any(p => p is "" or "." or "..") || !remote.EndsWith(offer.FileName, StringComparison.Ordinal) || !TrustedAddress(offer.Download))
            throw new ArgumentException("Invalid publisher model metadata.");
    }
    private static void VerifyHeader(ReadOnlySpan<byte> header, ModelOffer offer)
    {
        if (offer.FileName.EndsWith(".gguf", StringComparison.Ordinal))
        { if (header.Length < 4 || Encoding.ASCII.GetString(header[..4]) != "GGUF") throw new ModelVerificationException("The downloaded file is not GGUF."); }
        else
        {
            if (header.Length < 8) throw new ModelVerificationException("Invalid safetensors header.");
            var length = BinaryPrimitives.ReadUInt64LittleEndian(header[..8]);
            if (length < 2 || length > 16_777_216 || length > (ulong)(offer.Bytes - 8)) throw new ModelVerificationException("Invalid safetensors header length.");
        }
    }
    private async Task<HttpResponseMessage> OpenAsync(Uri uri, CancellationToken token, long? from = null, long? to = null)
    {
        var response = await SafeDownload.OpenAsync(http, uri, TrustedAddress, () => new InvalidOperationException("The download redirected outside the trusted HTTPS model hosts."), "model", token, address =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (from is not null) request.Headers.Range = new RangeHeaderValue(from, to);
            return request;
        }).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK && !(from is not null && response.StatusCode == HttpStatusCode.PartialContent)) { var code = (int)response.StatusCode; response.Dispose(); throw new IOException($"Model download returned HTTP {code}. No profile was added."); }
        return response;
    }
    public static async Task VerifyFileAsync(string path, ModelOffer offer, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length != offer.Bytes) throw new ModelVerificationException("The model size does not match its publisher metadata.");
        var magic = new byte[Math.Min(8, file.Length)];
        await file.ReadExactlyAsync(magic, token).ConfigureAwait(false);
        VerifyHeader(magic, offer);
        file.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        if (!hash.Equals(offer.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ModelVerificationException("Model SHA-256 verification failed. No profile was added.");
    }
    public async Task<string> DownloadAsync(ModelOffer offer, string folder, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        ValidateOffer(offer);
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false)) throw new InvalidOperationException("One model download is already in progress.");
        string? partial = null;
        FileStream? downloadLock = null;
        bool keepResume = false;
        PartialFileRetained = false;
        try
        {
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Choose an absolute folder on a local drive.");
            folder = ModelStorage.ValidateRoot(folder);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, offer.FileName);
            if (ModelStorage.AttributesIfPresent(target) is FileAttributes targetAttributes)
            {
                if ((targetAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) throw new IOException("A model file must be an ordinary file.");
                progress?.Report(new(0, offer.Bytes, "Verifying existing file"));
                await VerifyFileAsync(target, offer, token).ConfigureAwait(false);
                progress?.Report(new(offer.Bytes, offer.Bytes, "Verified"));
                return target;
            }
            var drive = new DriveInfo(Path.GetPathRoot(folder)!);
            var parallel = offer.Bytes >= ParallelThreshold;
            var resumePath = target + "." + offer.Sha256[..16] + ".partial";
            long allocated = parallel && File.Exists(resumePath) && (File.GetAttributes(resumePath) & (FileAttributes.ReparsePoint | FileAttributes.SparseFile)) == 0 ? Math.Min(offer.Bytes, new FileInfo(resumePath).Length) : 0;
            if (drive.AvailableFreeSpace < offer.Bytes - allocated + 536870912) throw new IOException("There is not enough free space for the remaining model data plus 512 MB of headroom.");
            var lockPath = target + ".download.lock";
            if (ModelStorage.AttributesIfPresent(lockPath) is FileAttributes lockAttributes && (lockAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("A download lock must be an ordinary file.");
            downloadLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            var candidate = parallel ? resumePath : target + "." + Guid.NewGuid().ToString("N") + ".partial";
            var journal = candidate + ".resume.json";
            if (ModelStorage.AttributesIfPresent(candidate) is not null || ModelStorage.AttributesIfPresent(journal) is not null)
            {
                // Do not put an unrecognized pre-existing path into the cleanup path.
                if (!parallel || !File.Exists(candidate) || !File.Exists(journal) ||
                    (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(journal) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(candidate).Length != offer.Bytes || new FileInfo(journal).Length > 8192)
                    throw new IOException("Unrecognized partial model files were left untouched. Inspect them or choose another folder.");
                ResumeState? state;
                try { state = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(journal, token).ConfigureAwait(false)); }
                catch (JsonException) { throw new IOException("Unrecognized resume metadata was left untouched."); }
                if (state?.Hash != offer.Sha256 || state.Bytes != offer.Bytes || state.Parts is not { Length: Connections })
                    throw new IOException("Unrecognized resume metadata was left untouched.");
            }
            partial = candidate;
            var chunk = (offer.Bytes + Connections - 1) / Connections;
            using var response = await OpenAsync(offer.Download, token, parallel ? 0 : null, parallel ? chunk - 1 : null).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                await DownloadParallelAsync(response, partial, offer, chunk, progress, token).ConfigureAwait(false);
                progress?.Report(new(offer.Bytes, offer.Bytes, "Verifying downloaded model"));
                await VerifyFileAsync(partial, offer, token).ConfigureAwait(false);
            }
            else
            {
                if (response.Content.Headers.ContentLength is long size && size != offer.Bytes ||
                    response.Content.Headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    throw new ModelVerificationException("The server returned an unexpected model size or encoding.");
                if (parallel) { File.Delete(partial); File.Delete(partial + ".resume.json"); }
                await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    long received = 0;
                    var buffer = new byte[1_048_576];
                    var magic = new byte[8];
                    int magicBytes = 0;
                    var reportAt = Environment.TickCount64;
                    var clock = Stopwatch.StartNew();
                    while (true)
                    {
                        int count = await SafeDownload.ReadAsync(input, buffer, token).ConfigureAwait(false);
                        if (count == 0) break;
                        if (magicBytes < 8) { int copy = Math.Min(8 - magicBytes, count); Array.Copy(buffer, 0, magic, magicBytes, copy); magicBytes += copy; }
                        received += count;
                        if (received > offer.Bytes) throw new ModelVerificationException("The model download exceeded the expected size.");
                        sha.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        if (Environment.TickCount64 - reportAt >= 250) { progress?.Report(new(received, offer.Bytes, "Downloading and verifying", received / Math.Max(clock.Elapsed.TotalSeconds, 0.001))); reportAt = Environment.TickCount64; }
                    }
                    if (received != offer.Bytes) throw new ModelVerificationException("The model download was truncated.");
                    VerifyHeader(magic.AsSpan(0, magicBytes), offer);
                    if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(offer.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ModelVerificationException("Model SHA-256 verification failed. No profile was added.");
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, target, false);
            File.Delete(partial + ".resume.json");
            partial = null;
            progress?.Report(new(offer.Bytes, offer.Bytes, "Verified"));
            return target;
        }
        catch (ModelVerificationException) { throw; }
        // A dropped connection (HttpIOException), a 60-second stall or the user's own cancel keeps the resumable partial file;
        // only a failed integrity check discards it.
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException) { keepResume = true; throw; }
        finally
        {
            if (partial is not null)
            {
                if (keepResume && File.Exists(partial + ".resume.json")) PartialFileRetained = true;
                else try { File.Delete(partial); File.Delete(partial + ".resume.json"); } catch (IOException) { PartialFileRetained = true; } catch (UnauthorizedAccessException) { PartialFileRetained = true; }
            }
            downloadLock?.Dispose();
            gate.Release();
        }
    }
    public void Dispose() => http.Dispose();
}
/// <summary>The downloaded data failed an integrity check (hash, size, header), so its partial file must not be resumed.</summary>
public sealed class ModelVerificationException(string message) : IOException(message);
