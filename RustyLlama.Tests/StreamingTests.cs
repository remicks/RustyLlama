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
        // Cloud streams pass text to the UI at most every interval; the final text is always reported.
        var seen = new List<string>(); var reporter = new StreamReporter(new InlineProgress<string>(seen.Add), 10_000); var built = new StringBuilder();
        for (int i = 0; i < 500; i++) { built.Append('x'); reporter.Update(built); }
        reporter.Flush(built);
        check(seen.Count == 2 && seen[0] == "x" && seen[^1].Length == 500, "Streamed text is throttled for the UI and the final text is always delivered");
        // Reply length: automatic is a quarter of context (128–2048) and a chosen length never exceeds what the context leaves.
        check(ReplyLimits.Local(8192, null) == 2048 && ReplyLimits.Local(4096, null) == 1024 && ReplyLimits.Local(512, null) == 128 && ReplyLimits.Local(4096, 8192) == 3840 &&
              ReplyLimits.Local(65536, 16384) == 16384 && ReplyLimits.Local(4096, 50) == 128 && ReplyLimits.LocalTemperature(null) == 0.3 && ReplyLimits.LocalTemperature(9) == 2 && ReplyLimits.LocalTemperature(double.NaN) == 0.3,
              "Reply length and temperature limits are applied consistently for local models");
        // Diagnostics never carry keys, tokens, e-mail addresses, the profile folder or the user name.
        var redacted = Diagnostics.Redact(@"C:\Users\alice\AppData x sk-ant-api03-SECRETSECRET Bearer abc.def --api-key=zzz123 alice@example.com alicex ALICE", @"C:\Users\alice", "alice");
        check(redacted == @"%USERPROFILE%\AppData x [key] Bearer [redacted] --api-key=[redacted] [email] alicex <user>", "Diagnostics redact keys, tokens, e-mail, profile paths and the user name: " + redacted);
        var problems = Diagnostics.RecentProblems(["ok", "load failed: out of memory", "all good", "Error: x"], 5);
        check(problems.SequenceEqual(["load failed: out of memory", "Error: x"]), "Diagnostics keep only problem lines");
        var history = new PerformanceHistory();
        for (int i = 0; i < 205; i++) history.Add(new(DateTimeOffset.UtcNow, "Model " + i, "llama.cpp", "GPU", 8192, "Completed", i, 42, false, 100, 1000, 1024));
        check(history.Entries.Count == 200 && history.Entries[0].Model == "Model 5", "Performance history retains only the newest 200 records");
        history.Clear(); check(history.Entries.Count == 0, "Performance history can be cleared");
        using var oversized = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(":" + new string('x', 4094) + "\n", 1025))));
        bool sizeRejected = false;
        try { await foreach (var _ in SseReader.ReadAsync(oversized)) { } } catch (IOException) { sizeRejected = true; }
        check(sizeRejected, "Streaming response byte limit applies even to comment-only events");
        oversized.Position = 0; int longEvents = 0;
        await foreach (var _ in SseReader.ReadAsync(oversized, default, 64L << 20)) longEvents++;
        check(longEvents == 0 && oversized.Position == oversized.Length, "Long local replies (per-token timings) can raise the stream cap without lifting per-event limits");
    }
    private sealed class FragmentedStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
    public sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
