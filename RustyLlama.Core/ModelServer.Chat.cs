using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
namespace RustyLlama;

public sealed partial class ModelServer
{
    public PerformanceHistory Performance { get; } = new();
    /// <summary>When the managed model last finished a request (for unloading it after a quiet period).</summary>
    public DateTime LastUsedUtc { get; private set; } = DateTime.UtcNow;
    public sealed record Reply(string Text, bool Truncated);
    /// <summary>A reply fails when the runtime sends nothing for this long (not a cap on the whole reply, so long answers on slow PCs finish).</summary>
    internal static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(5);
    public async Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token) => (await GenerateAsync(messages, null, false, null, null, token).ConfigureAwait(false)).Text;
    public async Task<string> ChatStreamAsync(IReadOnlyList<ChatMessage> messages, IProgress<string>? progress, CancellationToken token) => (await GenerateAsync(messages, progress, true, null, null, token).ConfigureAwait(false)).Text;
    /// <summary>Streams a reply with the user's reply length and temperature, and says whether it stopped at the length limit.</summary>
    public Task<Reply> ReplyAsync(IReadOnlyList<ChatMessage> messages, IProgress<string>? progress, int? maxTokens, double? temperature, CancellationToken token) =>
        GenerateAsync(messages, progress, true, maxTokens, temperature, token);
    public sealed record ManagedBenchmark(double? FirstChunkMs, double TotalMs, int? Tokens, double? RuntimeTokensPerSecond,
        int Characters, int Chunks, double? CharactersPerSecond);

    internal const string BenchmarkPrompt = "List ten common trees. For each, give one plain sentence describing its leaves. Use a numbered list, and no introduction.";
    public async Task<ManagedBenchmark> BenchmarkRunningModelAsync(CancellationToken token)
    {
        ManagedBenchmark? result = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await GenerateAsync([new("system", "Answer the synthetic benchmark prompt directly."), new("user", BenchmarkPrompt)],
            null, true, 128, 0.1, timeout.Token, benchmark => result = benchmark).ConfigureAwait(false);
        return result ?? throw new InvalidOperationException("Benchmark did not produce a measurement.");
    }

    private async Task<Reply> GenerateAsync(IReadOnlyList<ChatMessage> messages, IProgress<string>? progress, bool streaming, int? maxTokens, double? temperature, CancellationToken token,
        Action<ManagedBenchmark>? benchmark = null)
    {
        if (!ManagedJobs) return await GenerateCoreAsync(messages, progress, streaming, maxTokens, temperature, token, benchmark).ConfigureAwait(false);
        string id = (ActiveProfile ?? idleProfile)?.Id ?? throw new InvalidOperationException("Start a model before sending a message.");
        using var lease = await Jobs.EnterAsync("Chat", token).ConfigureAwait(false);
        lease.Token.ThrowIfCancellationRequested();
        if (quarantined || !IsReady || ActiveProfile?.Id != id || GamingMode) throw new InvalidOperationException("The queued chat's model changed.");
        try
        {
            var owner = process; var identity = ActiveProfile is { } profile ? ProfileIdentity(profile) : "";
            var result = await GenerateCoreAsync(messages, progress, streaming, maxTokens, temperature, lease.Token, benchmark).ConfigureAwait(false);
            lease.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(owner, process) || !IsReady || GamingMode || ActiveProfile is not { } current ||
                ProfileIdentity(current) != identity) throw new InvalidOperationException("Managed chat identity changed.");
            return result;
        }
        catch { await QuarantineFailedJobAsync().ConfigureAwait(false); throw; }
    }

    private async Task<Reply> GenerateCoreAsync(IReadOnlyList<ChatMessage> messages, IProgress<string>? progress, bool streaming, int? maxTokens, double? temperature, CancellationToken token,
        Action<ManagedBenchmark>? benchmark = null)
    {
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before using a model.");
        if (!IsReady) throw new InvalidOperationException("Start a model before sending a message.");
        var owner = process; var profile = ActiveProfile; var endpoint = Endpoint; var key = apiKey; var compute = Compute;
        if (profile is null || (benchmark is not null &&
            (owner is not { HasExited: false } || key.Length == 0 || ImageBusy ||
             endpoint != $"http://127.0.0.1:{profile.Port}" || Tokens.Phase is "Generating" or "Processing prompt")))
            throw new InvalidOperationException("A ready, idle RustyLlama-managed model is required.");
        LastUsedUtc = DateTime.UtcNow;
        var clock = Stopwatch.StartNew();
        double? first = null, rate = null; int? tokens = null;
        string outcome = "Failed"; bool sampled = false, truncated = false;
        var output = new StringBuilder();
        double? lastChunkMs = null;
        int chunks = 0, firstChunkChars = 0;
        void Timing(JsonElement root)
        {
            if (root.TryGetProperty("timings", out var t) && t.ValueKind == JsonValueKind.Object)
            {
                if (t.TryGetProperty("predicted_n", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var value) && value >= 0) tokens = value;
                if (t.TryGetProperty("predicted_per_second", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetDouble(out var speed) && double.IsFinite(speed) && speed > 0) rate = speed;
            }
            if (tokens is null && root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                usage.TryGetProperty("completion_tokens", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var count) && count >= 0) tokens = count;
        }
        void Append(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (first is null) firstChunkChars = text.Length;
            first ??= clock.Elapsed.TotalMilliseconds;
            lastChunkMs = clock.Elapsed.TotalMilliseconds;
            chunks++;
            if (output.Length + text.Length > 1_048_576) throw new IOException("The generated response exceeded its limit.");
            output.Append(text);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(StallTimeout);
            if (ManagedJobs && (endpoint != $"http://127.0.0.1:{profile.Port}" || owner is not { HasExited: false } || !OwnedLoopbackListener.IsExclusive(profile.Port, owner.Id)))
                throw new InvalidOperationException("Managed runtime listener identity changed.");
            if (benchmark is not null && (!ReferenceEquals(process, owner) || !IsReady || GamingMode || endpoint != Endpoint || key != apiKey))
                throw new InvalidOperationException("The managed runtime changed before the benchmark started.");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/v1/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var body = new Dictionary<string, object> {
                ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }),
                ["max_tokens"] = ReplyLimits.Local(profile.Context, maxTokens), ["temperature"] = ReplyLimits.LocalTemperature(temperature), ["stream"] = streaming
            };
            if (streaming) { body["stream_options"] = new { include_usage = true }; body["timings_per_token"] = true; }
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Local model returned HTTP {(int)response.StatusCode}. Check context size and runtime support.");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            if (streaming && response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                bool finished = false, done = false; long reportedAt = 0;
                await foreach (var data in SseReader.ReadAsync(input, timeout.Token, 64L << 20).ConfigureAwait(false))
                {
                    timeout.CancelAfter(StallTimeout);
                    if (data == "[DONE]") { done = true; break; }
                    using var doc = JsonDocument.Parse(data); var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _)) throw new IOException("The runtime returned an invalid streaming event.");
                    Timing(root);
                    if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array)
                    foreach (var choice in choices.EnumerateArray())
                    {
                        if (choice.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid stream choice.");
                        if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String) { finished = true; truncated |= finish.GetString() == "length"; }
                        if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) Append(content.GetString());
                    }
                    if (output.Length > 0 && clock.ElapsedMilliseconds - reportedAt >= 75) { progress?.Report(output.ToString()); reportedAt = clock.ElapsedMilliseconds; }
                }
                if (!done && !finished) throw new IOException("The response stopped before completion. Retry when ready.");
            }
            else
            {
                using var bytes = new MemoryStream(); var buffer = new byte[8192]; int count;
                while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                { if (bytes.Length + count > 4_194_304) throw new IOException("Response size limit exceeded."); bytes.Write(buffer, 0, count); }
                using var doc = JsonDocument.Parse(bytes.ToArray()); var root = doc.RootElement;
                Timing(root); Append(root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());
                first = null; // A buffered response cannot measure time to first token.
            }
            if (rate is null && tokens is > 1 && first is double ms && clock.Elapsed.TotalMilliseconds > ms)
            { rate = (tokens.Value - 1) * 1000d / (clock.Elapsed.TotalMilliseconds - ms); sampled = true; }
            if (benchmark is not null)
            {
                var characterRate = first is double start && lastChunkMs is double end && end > start && chunks > 1
                    ? (output.Length - firstChunkChars) * 1000d / (end - start) : (double?)null;
                benchmark(new(first, clock.Elapsed.TotalMilliseconds, tokens, tokens is > 0 && !sampled ? rate : null,
                    output.Length, chunks, characterRate));
            }
            if (benchmark is null && ReferenceEquals(process, owner) && IsReady && tokens is int n && rate is double r && !sampled && telemetry.Complete(n, r)) NotifyObservers(TelemetryChanged);
            progress?.Report(output.ToString()); outcome = "Completed";
            return new Reply(output.ToString(), truncated);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { outcome = "Cancelled"; throw; }
        catch (OperationCanceledException ex) { outcome = "Timed out"; throw new TimeoutException($"The local model sent nothing for {StallTimeout.TotalMinutes:0} minutes, so the reply was stopped. Any received text has been kept.", ex); }
        finally
        {
            LastUsedUtc = DateTime.UtcNow;
            long? memory = null;
            try { if (ReferenceEquals(process, owner) && owner is { HasExited: false }) { owner.Refresh(); memory = owner.WorkingSet64; } } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (benchmark is null) Performance.Add(new(DateTimeOffset.UtcNow, profile.Name, profile.Runtime, compute, profile.Context, outcome,
                tokens, rate, sampled, first, clock.Elapsed.TotalMilliseconds, memory));
        }
    }
}
