using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace RustyLlama;

internal static class OpenAIEngineChat
{
    internal static async Task<ChatReply> StreamAsync(LocalEngineClient client, LocalEngineProfile profile, string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, Action<TokenSnapshot>? telemetry, Action<EngineMeasurement>? measured, CancellationToken token)
    {
        var messages = new List<object> { new { role = "system", content = system } };
        messages.AddRange(turns.Select(t => (object)new { role = t.Role, content = ChatText.WithTextAttachments(t) }));
        var clock = Stopwatch.StartNew(); double? first = null; int? tokens = null; long input = 0;
        var text = new StringBuilder(); bool done = false, truncated = false; long reportAt = 0;
        telemetry?.Invoke(new("Generating"));
        try
        {
            using var response = await client.SendAsync(profile, HttpMethod.Post, "v1/chat/completions", new { model = profile.Model, messages, stream = true, stream_options = new { include_usage = true }, max_tokens = ReplyLimits.Local(profile.Context, options.MaxTokens), temperature = ReplyLimits.LocalTemperature(options.Temperature) }, token).ConfigureAwait(false);
            var data = new StringBuilder();
            await foreach (var line in LocalEngineClient.JsonLinesAsync(response, token).ConfigureAwait(false))
            {
                if (line.StartsWith(':')) continue;
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0) data.Append('\n'); data.Append(line[5..].TrimStart(' '));
                    if (data.Length > 65536) throw new IOException("Local engine event exceeded its limit.");
                    continue;
                }
                if (line.Length != 0 || data.Length == 0) continue;
                var payload = data.ToString(); data.Clear();
                if (payload == "[DONE]") { done = true; break; }
                using var json = JsonDocument.Parse(payload); var root = json.RootElement;
                if (root.TryGetProperty("error", out _)) throw new IOException("Local server rejected the chat request. Check its model configuration.");
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("completion_tokens", out var n) && n.TryGetInt32(out var count) && count > 0) tokens = count;
                    if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt64(out var countIn) && countIn >= 0) input = countIn;
                }
                if (root.TryGetProperty("choices", out var choices)) foreach (var choice in choices.EnumerateArray())
                {
                    if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String && finish.GetString() == "length") truncated = true;
                    if (!choice.TryGetProperty("delta", out var delta) || !delta.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String) continue;
                    var chunk = content.GetString()!; if (chunk.Length == 0) continue;
                    first ??= clock.Elapsed.TotalMilliseconds;
                    if (text.Length + chunk.Length > 1_048_576) throw new IOException("Local response exceeded its limit.");
                    text.Append(chunk); if (clock.ElapsedMilliseconds - reportAt >= 75) { progress.Report(text.ToString()); reportAt = clock.ElapsedMilliseconds; }
                }
            }
            if (!done) throw new IOException("Local server stream ended before its completion marker.");
            progress.Report(text.ToString());
            // An OpenAI-compatible usage count is not an engine decode-time measurement.
            measured?.Invoke(new(tokens, null, clock.Elapsed.TotalMilliseconds, first, "Compute and decode speed unavailable from compatible API"));
            return new(text.ToString(), tokens is int total ? new(input, total, null) : null, truncated ? ReplyLimits.LengthNote : "Local server owns GPU/context settings. Decode speed unavailable.", Truncated: truncated);
        }
        finally { telemetry?.Invoke(new("Idle", LastTokens: tokens ?? 0)); }
    }
}
