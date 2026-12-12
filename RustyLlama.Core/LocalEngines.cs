using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public enum LocalEngineKind { Ollama, LMStudio, OpenAICompatible }
public sealed record LocalEngineProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public LocalEngineKind Engine { get; init; }
    public string Name { get; init; } = "Local engine";
    public string Endpoint { get; init; } = "http://127.0.0.1:11434";
    public string Model { get; init; } = "";
    public int Context { get; init; } = 4096;
    public DateTimeOffset? TestedUtc { get; init; }
    public string? ProtectedCredential { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Credential
    {
        get
        {
            if (ProtectedCredential is null) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedCredential), Encoding.UTF8.GetBytes("RustyLlama local engine v1"), DataProtectionScope.CurrentUser)); }
            // Saved under another Windows account or damaged: report it like any other connection problem.
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            { throw new InvalidOperationException("The saved credential for " + Name + " can't be read on this Windows account. Remove the connection and add it again.", ex); }
        }
    }
    public LocalEngineProfile WithCredential(string value)
    {
        if (value.Length > 4096 || value.Any(char.IsControl)) throw new ArgumentException("Invalid local server credential.");
        return this with { ProtectedCredential = value.Length == 0 ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes("RustyLlama local engine v1"), DataProtectionScope.CurrentUser)) };
    }
    public string Key => "server:" + Id;
    public string Label => Name + " (" + Engine + ")";
    public void Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || Name is null || Name.Length is < 1 or > 100 || Name.Any(char.IsControl) || Model is null || ProtectedCredential?.Length > 8192 ||
            !Enum.IsDefined(Engine) || Context is < 512 or > 32768) throw new ArgumentException("Invalid local engine profile.");
        LocalEngineClient.Endpoint(Endpoint);
        if (!Regex.IsMatch(Model, @"^[A-Za-z0-9][A-Za-z0-9._:/@-]{0,199}$") || Model.Contains("..") || Model.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local model ID. Cloud-routed models are not accepted as local models.");
    }
}

// Connection information is per-PC and never travels inside a portable copy.
public sealed class LocalEngineStore(string folder)
{
    private string Path_ => Path.Combine(folder, "local-engines.json");
    /// <summary>The saved connections. A damaged file is copied aside as local-engines.json.invalid and only its valid entries are used,
    /// so one bad entry never blocks adding or removing connections.</summary>
    public List<LocalEngineProfile> Load()
    {
        if (!File.Exists(Path_)) return [];
        List<LocalEngineProfile?>? raw = null;
        try { if (new FileInfo(Path_).Length <= 1_048_576) raw = JsonSerializer.Deserialize<List<LocalEngineProfile?>>(File.ReadAllText(Path_)); }
        catch (JsonException) { }
        var profiles = new List<LocalEngineProfile>();
        foreach (var profile in raw ?? [])
        {
            if (profile is null || profiles.Count >= 100 || profiles.Any(p => p.Id == profile.Id)) continue;
            try { profile.Validate(); profiles.Add(profile); } catch (ArgumentException) { }
        }
        if (raw is null || profiles.Count != raw.Count)
            try { File.Copy(Path_, Path_ + ".invalid", true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return profiles;
    }
    public LocalEngineProfile Save(LocalEngineProfile profile)
    {
        profile.Validate(); var profiles = Load();
        var existing = profiles.FirstOrDefault(p => p.Engine == profile.Engine && p.Model == profile.Model && LocalEngineClient.Endpoint(p.Endpoint) == LocalEngineClient.Endpoint(profile.Endpoint));
        if (existing is not null) profile = profile with { Id = existing.Id };
        profiles.RemoveAll(p => p.Id == profile.Id); profiles.Add(profile);
        if (profiles.Count > 100) throw new IOException("At most 100 local engine profiles are supported.");
        Directory.CreateDirectory(folder); ProfileStore.WriteAtomic(Path_, JsonSerializer.Serialize(profiles)); return profile;
    }
    public void Remove(string id) { var profiles = Load(); profiles.RemoveAll(p => p.Id == id); ProfileStore.WriteAtomic(Path_, JsonSerializer.Serialize(profiles)); }
}

public sealed record EngineModel(string Id, long? Bytes = null, string? Detail = null)
{
    public override string ToString() => Id + (Bytes is long bytes ? $" · {bytes / 1_000_000_000d:0.0} GB" : "");
}
public sealed record EngineMeasurement(int? Tokens, double? TokensPerSecond, double ElapsedMs, double? FirstTokenMs, string Compute);

public sealed class LocalEngineClient : IDisposable
{
    private readonly HttpClient http;
    public LocalEngineClient(HttpMessageHandler? handler = null) => http = new(handler ?? new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    public static Uri Endpoint(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port < 1024 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("Use an HTTP loopback address such as http://127.0.0.1:11434, with no path or credentials.");
        return uri;
    }
    internal async Task<HttpResponseMessage> SendAsync(LocalEngineProfile profile, HttpMethod method, string path, object? body, CancellationToken token)
    {
        var root = Endpoint(profile.Endpoint);
        using var request = new HttpRequestMessage(method, new Uri(root, path));
        if (profile.Credential is string key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) { var status = (int)response.StatusCode; response.Dispose(); throw new IOException($"Local engine returned HTTP {status}. Check that its server is running and its local model is installed."); }
        return response;
    }
    internal static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bytes = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        { if (bytes.Length + read > 1_048_576) throw new IOException("Local engine metadata exceeded its limit."); bytes.Write(buffer, 0, read); }
        return JsonDocument.Parse(bytes.ToArray());
    }
    public async Task<IReadOnlyList<EngineModel>> ListModelsAsync(LocalEngineProfile profile, CancellationToken token)
    {
        if (profile.Engine != LocalEngineKind.Ollama)
        {
            using var listing = await SendAsync(profile, HttpMethod.Get, "v1/models", null, token).ConfigureAwait(false);
            using var document = await ReadJsonAsync(listing, token).ConfigureAwait(false);
            var discovered = new List<EngineModel>();
            foreach (var item in document.RootElement.GetProperty("data").EnumerateArray())
            {
                if (discovered.Count >= 1000) throw new IOException("Too many engine models.");
                // One model the app can't use (an unusual ID, a cloud-routed model) is skipped instead of hiding every other model.
                var id = item.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                if (IsUsableModelId(profile, id)) discovered.Add(new(id));
            }
            return discovered;
        }
        using var response = await SendAsync(profile, HttpMethod.Get, "api/tags", null, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        var result = new List<EngineModel>();
        foreach (var item in json.RootElement.GetProperty("models").EnumerateArray())
        {
            if (result.Count >= 1000) throw new IOException("Too many engine models.");
            var id = item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "" : "";
            if (id.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase) || item.TryGetProperty("remote_host", out _) || !IsUsableModelId(profile, id)) continue;
            long? size = item.TryGetProperty("size", out var value) && value.TryGetInt64(out var bytes) && bytes > 0 ? bytes : null;
            result.Add(new(id, size));
        }
        return result;
    }
    private static bool IsUsableModelId(LocalEngineProfile profile, string id)
    {
        try { (profile with { Model = id }).Validate(); return true; }
        catch (ArgumentException) { return false; }
    }
    public async Task PullAsync(LocalEngineProfile profile, string model, IProgress<string>? progress, CancellationToken token)
    {
        (profile with { Model = model }).Validate();
        // The user explicitly starts a pull; no shell, arbitrary registry URL, or credentials are used.
        if (model.Contains('/')) throw new ArgumentException("Use an Ollama library model name, without a registry or namespace.");
        using var response = await SendAsync(profile, HttpMethod.Post, "api/pull", new { model, stream = true }, token).ConfigureAwait(false);
        bool complete = false;
        await foreach (var line in JsonLinesAsync(response, token).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line)) continue; using var json = JsonDocument.Parse(line); var root = json.RootElement;
            if (root.TryGetProperty("error", out _)) throw new IOException("Ollama could not download that model. Check its library name and server logs.");
            var status = root.TryGetProperty("status", out var s) ? s.GetString() : null;
            if (status == "success") complete = true;
            if (root.TryGetProperty("total", out var total) && total.TryGetInt64(out var size) && size > 0 && root.TryGetProperty("completed", out var done) && done.TryGetInt64(out var received))
                progress?.Report($"Downloading model: {Math.Clamp(received * 100d / size, 0, 100):0}%");
            else progress?.Report(status == "success" ? "Download complete." : "Ollama is preparing or verifying the model.");
        }
        if (!complete) throw new IOException("The model pull stopped before Ollama confirmed success.");
    }
    public async Task VerifyLocalModelAsync(LocalEngineProfile profile, CancellationToken token)
    {
        using var response = await SendAsync(profile, HttpMethod.Post, "api/show", new { model = profile.Model }, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        if (json.RootElement.TryGetProperty("remote_host", out _) || json.RootElement.TryGetProperty("remote_model", out _))
            throw new IOException("This Ollama model routes to a remote host. Choose a downloaded local model instead.");
        if (json.RootElement.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Array &&
            !capabilities.EnumerateArray().Any(c => c.GetString() == "completion")) throw new IOException("This model does not advertise text completion support.");
    }
    public async Task<EngineConnectionStatus> CheckConnectionAsync(LocalEngineProfile profile, CancellationToken token)
    {
        profile.Validate();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var models = await ListModelsAsync(profile, timeout.Token).ConfigureAwait(false);
            if (!models.Any(m => m.Id == profile.Model)) return new("Model unavailable", "Server responded, but this saved model was not listed. Open guided setup to select an installed model.", false);
            if (profile.Engine == LocalEngineKind.Ollama) await VerifyLocalModelAsync(profile, timeout.Token).ConfigureAwait(false);
            return new("Available", profile.Engine == LocalEngineKind.Ollama ? "Installed local completion model. Text/code chat; GPU settings and service lifetime belong to Ollama." : "Model listed by the compatible API. Text/code integration; actual chat support requires a setup test. The host controls privacy, context, GPU settings and service lifetime.", true);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new("Timed out", "No response within five seconds. Start the host application and check its local server settings.", false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException or CryptographicException or FormatException)
        { return new("Connection needs attention", "Check the host is running, the model is installed and its local address/token are current. Reconnect in guided setup. No chat prompt was sent.", false); }
    }
    internal static async IAsyncEnumerable<string> JsonLinesAsync(HttpResponseMessage response, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[8192]; using var line = new MemoryStream(); long total = 0; int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            total += read; if (total > 16_777_216) throw new IOException("Local engine response exceeded its limit.");
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] == 10) { yield return Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r'); line.SetLength(0); }
                else { if (line.Length >= 65536) throw new IOException("Local engine event exceeded its limit."); line.WriteByte(buffer[i]); }
            }
        }
        if (line.Length > 0) yield return Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
    }
    public async Task<string> ComputeAsync(LocalEngineProfile profile, CancellationToken token)
    {
        using var response = await SendAsync(profile, HttpMethod.Get, "api/ps", null, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        foreach (var item in json.RootElement.GetProperty("models").EnumerateArray())
            if (item.GetProperty("name").GetString() == profile.Model && item.TryGetProperty("size_vram", out var size) && size.TryGetInt64(out var bytes))
                return bytes > 0 ? $"GPU memory reported: {bytes / 1_048_576d:0} MiB (may include partial offload)" : "CPU reported by engine";
        return "Compute unavailable";
    }
    public void Dispose() => http.Dispose();
}
public sealed record EngineConnectionStatus(string State, string Detail, bool Available);

public sealed class ExternalChatBackend(LocalEngineProfile profile, Action<TokenSnapshot>? telemetry = null, Action<EngineMeasurement>? measured = null, HttpMessageHandler? handler = null) : IChatBackend
{
    public string Label => profile.Label;
    public bool IsCloud => false;
    public bool SupportsImages => false;
    public bool SupportsPdfs => false;
    public bool SupportsWebSearch => false;
    public async Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        profile.Validate();
        if (turns.Any(t => t.Attachments?.Any(a => !a.IsText) == true)) throw new NotSupportedException("This local connection currently supports text and code attachments only.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var client = new LocalEngineClient(handler);
        if (profile.Engine != LocalEngineKind.Ollama)
            return await OpenAIEngineChat.StreamAsync(client, profile, system, turns, options, progress, telemetry, measured, timeout.Token).ConfigureAwait(false);
        await client.VerifyLocalModelAsync(profile, timeout.Token).ConfigureAwait(false);
        var messages = new List<object> { new { role = "system", content = system } };
        messages.AddRange(turns.Select(t => (object)new { role = t.Role, content = ChatText.WithTextAttachments(t) }));
        var clock = Stopwatch.StartNew(); double? first = null; int? count = null; double? speed = null; long input = 0;
        using var response = await client.SendAsync(profile, HttpMethod.Post, "api/chat", new { model = profile.Model, stream = true, messages, options = new { num_ctx = profile.Context, num_predict = ReplyLimits.Local(profile.Context, options.MaxTokens), temperature = ReplyLimits.LocalTemperature(options.Temperature) } }, timeout.Token).ConfigureAwait(false);
        var output = new StringBuilder(); bool done = false, truncated = false; long reportAt = 0;
        telemetry?.Invoke(new("Generating"));
        try
        {
            await foreach (var line in LocalEngineClient.JsonLinesAsync(response, timeout.Token).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(line)) continue; using var json = JsonDocument.Parse(line); var root = json.RootElement;
                if (root.TryGetProperty("error", out _)) throw new IOException("The local engine rejected this request. Check its model and context configuration.");
                if (root.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var text) && text.GetString() is { Length: > 0 } delta)
                {
                    first ??= clock.Elapsed.TotalMilliseconds;
                    if (output.Length + delta.Length > 1_048_576) throw new IOException("Local response exceeded its limit.");
                    output.Append(delta);
                    if (clock.ElapsedMilliseconds - reportAt >= 75) { progress.Report(output.ToString()); reportAt = clock.ElapsedMilliseconds; }
                }
                if (root.TryGetProperty("done", out var finished) && finished.ValueKind == JsonValueKind.True)
                {
                    done = true;
                    truncated = root.TryGetProperty("done_reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() == "length";
                    if (root.TryGetProperty("eval_count", out var n) && n.TryGetInt32(out var tokens) && tokens > 0) count = tokens;
                    if (count is int c && root.TryGetProperty("eval_duration", out var d) && d.TryGetDouble(out var duration) && double.IsFinite(duration) && duration > 0) { var rate = c * 1e9 / duration; if (double.IsFinite(rate) && rate > 0) speed = rate; }
                    if (root.TryGetProperty("prompt_eval_count", out var p)) p.TryGetInt64(out input);
                    break;
                }
            }
            if (!done) throw new IOException("The local response stopped before completion.");
            progress.Report(output.ToString());
            var elapsed = clock.Elapsed.TotalMilliseconds;
            var compute = "Compute unavailable";
            try { using var probe = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token); probe.CancelAfter(TimeSpan.FromSeconds(2)); compute = await client.ComputeAsync(profile, probe.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or OperationCanceledException) { }
            measured?.Invoke(new(count, speed, elapsed, first, compute));
            return new(output.ToString(), count is int total ? new(input, total, null) : null, truncated ? ReplyLimits.LengthNote : compute, Truncated: truncated);
        }
        finally { telemetry?.Invoke(new("Idle", LastRate: speed, LastTokens: count ?? 0)); }
    }
}
