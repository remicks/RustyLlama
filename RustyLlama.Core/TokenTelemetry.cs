using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record TokenSnapshot(string Phase, double? Rate = null, int Tokens = 0,
    double? LastRate = null, int LastTokens = 0, bool LastSampled = false)
{
    public string Display => Phase + (Rate is double r ? $" | {r:0.0} tok/s (sampled)" : "") +
        (Tokens > 0 ? $" | {Tokens} tokens" : "") +
        (LastRate is double last ? $" | Last: {last:0.0} tok/s{(LastSampled ? " (sampled)" : "")} / {LastTokens} tokens" : "");
    public string Tooltip { get { var text = "RustyLlama | " + Display; return text.Length > 127 ? text[..127] : text; } }
}

// Numeric observations only: never retain slot params, prompts, generated text or API keys.
public sealed class TokenTelemetry
{
    private readonly object sync = new();
    private TokenSnapshot snapshot = new("Stopped");
    private long task = -1;
    private int previousTokens;
    private double previousTime;
    private bool timingForTask;
    public TokenSnapshot Snapshot { get { lock (sync) return snapshot; } }
    public void Reset(string phase) { lock (sync) { snapshot = new(phase); task = -1; previousTokens = 0; previousTime = 0; timingForTask = false; } }
    public void Unavailable() { lock (sync) snapshot = snapshot with { Phase = "Speed unavailable", Rate = null, Tokens = 0 }; }
    public void ObserveSlots(string json, double now)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Invalid slots payload.");
        lock (sync)
        {
            foreach (var slot in document.RootElement.EnumerateArray())
            {
                if (slot.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid slot.");
                if (!slot.TryGetProperty("is_processing", out var active) || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new JsonException("Runtime does not expose activity state.");
                if (active.ValueKind == JsonValueKind.False) continue;
                if (!slot.TryGetProperty("id_task", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var current) ||
                    !slot.TryGetProperty("next_token", out var next)) throw new JsonException("Runtime does not expose token counts.");
                if (next.ValueKind == JsonValueKind.Array && next.GetArrayLength() == 1) next = next[0];
                if (next.ValueKind != JsonValueKind.Object || !next.TryGetProperty("n_decoded", out var decoded) ||
                    decoded.ValueKind != JsonValueKind.Number || !decoded.TryGetInt32(out var count) || count < 0)
                    throw new JsonException("Runtime does not expose token counts.");
                double? rate = null;
                if (task != current) timingForTask = false;
                if (task == current && count >= previousTokens && now > previousTime && count > previousTokens)
                    rate = (count - previousTokens) / (now - previousTime);
                else if (task == current && count == previousTokens && count > 0) rate = 0;
                task = current; previousTokens = count; previousTime = now;
                snapshot = snapshot with { Phase = count == 0 ? "Processing prompt" : "Generating", Rate = rate, Tokens = count };
                return;
            }
            if (!timingForTask && snapshot.Phase == "Generating" && snapshot.Rate is > 0)
                snapshot = snapshot with { LastRate = snapshot.Rate, LastTokens = snapshot.Tokens, LastSampled = true };
            snapshot = snapshot with { Phase = "Idle", Rate = null, Tokens = 0 };
            task = -1; previousTokens = 0;
        }
    }
    public bool ObserveTiming(string line)
    {
        // Anchored to known timing-only runtime lines; prompt eval speed is deliberately excluded.
        if (line.Length > 1024) return false;
        var match = Regex.Match(line, @"^\s*(?:slot\s+print_timing[s]?\s*:\s*id\s+\d+\s*\|\s*task\s+\d+\s*\|\s*|llama_print_timings:\s*)?eval time\s*=\s*[0-9.]+\s*ms\s*/\s*(\d+)\s*(?:runs|tokens)\s*\(\s*[0-9.]+\s*ms per token,\s*([0-9.]+)\s*tokens per second\)\s*$", RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, out var count) &&
            double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) && Complete(count, rate);
    }
    public bool Complete(int count, double rate)
    {
        if (count <= 0 || !double.IsFinite(rate) || rate <= 0) return false;
        lock (sync) { snapshot = snapshot with { LastRate = rate, LastTokens = count, LastSampled = false }; timingForTask = true; }
        return true;
    }
}
