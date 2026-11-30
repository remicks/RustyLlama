using System.Text;
using RustyLlama;
internal static class StreamingTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        async Task<List<string>> Read(string text)
        {
            using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(text));
            var events = new List<string>();
            await foreach (var value in SseReader.ReadAsync(stream)) events.Add(value);
            return events;
        }
        var result = await Read(": heartbeat\r\ndata: first 🦙\r\ndata: second\r\n\r\ndata: [DONE]\r\n\r\n");
        check(result.SequenceEqual(new[] { "first 🦙\nsecond", "[DONE]" }), "SSE handles fragmented UTF-8, CRLF, comments and multiline data");
        foreach (var bad in new[] { "data: truncated", "data: no delimiter\n", "data: " + new string('x', 65537) + "\n\n" })
        {
            bool rejected = false; try { await Read(bad); } catch (IOException) { rejected = true; }
            check(rejected, "Truncated or oversized SSE input is rejected");
        }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); bool rejected = false;
            try { await foreach (var _ in SseReader.ReadAsync(new MemoryStream([1]), cancelled.Token)) { } } catch (OperationCanceledException) { rejected = true; }
            check(rejected, "Streaming parser honors cancellation");
        }
        var history = new PerformanceHistory();
        for (int i = 0; i < 205; i++) history.Add(new(DateTimeOffset.UtcNow, "Model " + i, "llama.cpp", "GPU", 8192, "Completed", i, 42, false, 100, 1000, 1024));
        check(history.Entries.Count == 200 && history.Entries[0].Model == "Model 5", "Performance history retains only the newest 200 records");
        history.Clear(); check(history.Entries.Count == 0, "Performance history can be cleared");
        using var oversized = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(":" + new string('x', 4094) + "\n", 1025))));
        bool sizeRejected = false;
        try { await foreach (var _ in SseReader.ReadAsync(oversized)) { } } catch (IOException) { sizeRejected = true; }
        check(sizeRejected, "Streaming response byte limit applies even to comment-only events");
    }
    private sealed class FragmentedStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
    public sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
