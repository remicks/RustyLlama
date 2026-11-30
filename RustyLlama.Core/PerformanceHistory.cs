namespace RustyLlama;

public sealed record PerformanceEntry(DateTimeOffset CompletedUtc, string Model, string Runtime, string Compute,
    int Context, string Outcome, int? Tokens, double? TokensPerSecond, bool Sampled, double? FirstTokenMs, double ElapsedMs, long? ProcessRamBytes);

// Session-only, numeric request measurements. Never contains prompts, replies, errors or credentials.
public sealed class PerformanceHistory
{
    private readonly object sync = new();
    private readonly Queue<PerformanceEntry> entries = new();
    public event Action? Changed;
    public IReadOnlyList<PerformanceEntry> Entries { get { lock (sync) return entries.ToArray(); } }
    public void Add(PerformanceEntry entry)
    {
        lock (sync) { entries.Enqueue(entry); while (entries.Count > 200) entries.Dequeue(); }
        Changed?.Invoke();
    }
    public void Clear() { lock (sync) entries.Clear(); Changed?.Invoke(); }
}
