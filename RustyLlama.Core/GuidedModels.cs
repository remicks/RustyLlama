using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record GgufInfo(string Architecture, string Name, long Bytes, long? TrainedContext)
{
    public override string ToString() => $"{Name} · {Architecture} · {Bytes / 1_000_000_000d:0.00} GB" +
        (TrainedContext is long context ? $" · model context {context:N0}" : "") + ". Start at 4K context; file size excludes runtime and KV-cache memory. A real runtime test is required.";
}
public static class GgufInspector
{
    public static Task<GgufInfo> ReadAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        using var file = File.OpenRead(path); using var reader = new BinaryReader(file, Encoding.UTF8);
        if (file.Length < 24 || reader.ReadUInt32() != 0x46554747 || reader.ReadUInt32() is not (2 or 3)) throw new IOException("Select a GGUF v2/v3 model file.");
        _ = reader.ReadUInt64(); var entries = reader.ReadUInt64(); if (entries > 20000) throw new IOException("GGUF metadata exceeded its limit.");
        string Text()
        {
            var size = reader.ReadUInt64(); if (size > 1_048_576 || size > (ulong)(file.Length - file.Position)) throw new IOException("Invalid GGUF metadata string.");
            var bytes = reader.ReadBytes((int)size); if (bytes.Length != (int)size) throw new EndOfStreamException();
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        object? Value(uint type, int depth = 0)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 2 || file.Position > 64_000_000) throw new IOException("GGUF metadata exceeded its limits.");
            switch (type)
            {
                case 0: return (long)reader.ReadByte(); case 1: return (long)reader.ReadSByte();
                case 2: return (long)reader.ReadUInt16(); case 3: return (long)reader.ReadInt16();
                case 4: return (long)reader.ReadUInt32(); case 5: return (long)reader.ReadInt32();
                case 6: return reader.ReadSingle(); case 7: return reader.ReadBoolean(); case 8: return Text();
                case 9:
                    var element = reader.ReadUInt32(); var count = reader.ReadUInt64();
                    if (count > 1_000_000) throw new IOException("GGUF metadata array exceeded its limit.");
                    for (ulong i = 0; i < count; i++) _ = Value(element, depth + 1);
                    return null;
                case 10: return reader.ReadUInt64(); case 11: return reader.ReadInt64(); case 12: return reader.ReadDouble();
                default: throw new IOException("Unknown GGUF metadata type.");
            }
        }
        string architecture = "Unknown architecture", name = Path.GetFileNameWithoutExtension(path); long? context = null;
        for (ulong i = 0; i < entries; i++)
        {
            var key = Text(); var value = Value(reader.ReadUInt32());
            if (key == "general.architecture" && value is string a) architecture = a;
            if (key == "general.name" && value is string n) name = n;
            if (key.EndsWith(".context_length", StringComparison.Ordinal) && value is long length && length > 0) context = length;
        }
        return new GgufInfo(architecture[..Math.Min(100, architecture.Length)], name[..Math.Min(100, name.Length)], file.Length, context);
    }, token);
}

public sealed class HuggingFaceModels : IDisposable
{
    private readonly HttpClient http;
    public HuggingFaceModels(HttpMessageHandler? handler = null) => http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
    public async Task<IReadOnlyList<ModelOffer>> DiscoverAsync(string repository, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The pinned catalog entry also works in guided setup. Do not offer arbitrary
        // ggml-org revisions, repositories or speculative draft-model weights.
        if (repository == ModelCatalog.GptOss20BRepository) return [ModelCatalog.GptOss20B];
        var publishers = new[] { "Qwen", "microsoft", "ibm-granite", "bartowski", "unsloth" };
        if (!Regex.IsMatch(repository, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$") || !publishers.Contains(repository.Split('/')[0]))
            throw new ArgumentException("Use a Qwen, microsoft, ibm-granite, bartowski or unsloth repository in owner/name form, or the pinned ggml-org/gpt-oss-20b-GGUF model.");
        using var response = await http.GetAsync("https://huggingface.co/api/models/" + repository + "?blobs=true", HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new IOException("The public model repository could not be read. Gated or private models require the publisher's official setup.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bytes = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = await SafeDownload.ReadAsync(stream, buffer, token).ConfigureAwait(false)) > 0) { if (bytes.Length + count > 8_388_608) throw new IOException("Repository metadata exceeded its limit."); bytes.Write(buffer, 0, count); }
        using var json = JsonDocument.Parse(bytes.ToArray()); var root = json.RootElement;
        var revision = root.GetProperty("sha").GetString() ?? "";
        if (!Regex.IsMatch(revision, "^[a-f0-9]{40}$")) throw new IOException("The publisher did not provide a pinned revision.");
        var license = root.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object && card.TryGetProperty("license", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "See model card" : "See model card";
        var offers = new List<ModelOffer>();
        foreach (var sibling in root.GetProperty("siblings").EnumerateArray())
        {
            var remote = sibling.GetProperty("rfilename").GetString() ?? ""; var filename = remote.Split('/').Last();
            if (!Regex.IsMatch(remote, @"^[A-Za-z0-9._/-]+\.gguf$") || remote.Split('/').Any(p => p is ".." or "." or "") ||
                !Regex.IsMatch(filename, @"^[A-Za-z0-9._-]+\.gguf$") || Regex.IsMatch(filename, @"-\d+-of-\d+\.gguf$") || !sibling.TryGetProperty("lfs", out var lfs)) continue;
            var hash = lfs.TryGetProperty("sha256", out var sha) ? sha.GetString() ?? "" : "";
            if (!Regex.IsMatch(hash, "^[a-f0-9]{64}$") || !lfs.TryGetProperty("size", out var size) || !size.TryGetInt64(out var length) || length is < 24 or > 100_000_000_000) continue;
            if (offers.Count >= 500) throw new IOException("Too many GGUF files. Choose a smaller repository.");
            offers.Add(new(filename, repository, revision, filename, length, hash, "Publisher GGUF import; runtime compatibility must be tested.", "Choose a quantization that leaves room for context and runtime memory.", license, "See file name", "Text", remote));
        }
        return offers;
    }
    public void Dispose() => http.Dispose();
}
