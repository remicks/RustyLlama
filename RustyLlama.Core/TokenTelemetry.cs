using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record TokenSnapshot(string Phase, double? Rate = null, int Tokens = 0,
    double? LastRate = null, int LastTokens = 0, bool LastSampled = false)
{
    public string Display => Phase + (Rate is double r ? $" · {r:0.0} tok/s (sampled)" : "") +
        (Tokens > 0 ? $" · {Tokens} tokens" : "") +
        (LastRate is double last ? $" · Last: {last:0.0} tok/s{(LastSampled ? " (sampled)" : "")} / {LastTokens} tokens" : "");
    public string Tooltip { get { var text = "RustyLlama · " + Display; return text.Length > 127 ? text[..127] : text; } }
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
    private long completedTask = -1;
    public TokenSnapshot Snapshot { get { lock (sync) return snapshot; } }
    public void Reset(string phase) { lock (sync) { snapshot = new(phase); task = -1; previousTokens = 0; previousTime = 0; timingForTask = false; completedTask = -1; } }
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
                if (task != current) timingForTask = current == completedTask;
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
        if (!line.Contains("eval time", StringComparison.Ordinal)) return false;
        // --verbose adds a numeric timestamp and severity, e.g. "0.06.580.042 I ".
        // Keep the entire line anchored: arbitrary runtime text must never become telemetry.
        var match = Regex.Match(line, @"^\s*(?:\d+(?:\.\d+){3}\s+I\s+)?(?:slot\s+print_timing[s]?\s*:\s*id\s+\d+\s*\|\s*task\s+(?<task>\d+)\s*\|\s*|llama_print_timings:\s*)?eval time\s*=\s*[0-9.]+\s*ms\s*/\s*(?<count>\d+)\s*(?:runs|tokens)\s*\(\s*[0-9.]+\s*ms per token,\s*(?<rate>[0-9.]+)\s*tokens per second\)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if (!match.Success || !int.TryParse(match.Groups["count"].Value, out var count) ||
            !double.TryParse(match.Groups["rate"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)) return false;
        long? taskId = null;
        if (match.Groups["task"].Success)
        {
            if (!long.TryParse(match.Groups["task"].Value, out var parsed)) return false;
            taskId = parsed;
        }
        return Complete(count, rate, taskId);
    }
    public bool Complete(int count, double rate, long? taskId = null)
    {
        if (count <= 0 || !double.IsFinite(rate) || rate <= 0) return false;
        lock (sync) { snapshot = snapshot with { LastRate = rate, LastTokens = count, LastSampled = false }; completedTask = taskId ?? task; timingForTask = true; }
        return true;
    }
}
