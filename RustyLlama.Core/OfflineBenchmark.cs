using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace RustyLlama;

public sealed record OfflineBenchmarkResult(TimeSpan Setup, TimeSpan FirstChunk, TimeSpan Decode, TimeSpan Parsing, int Chunks, string Text);

// The fixture is generated locally. There is deliberately no model, file, history, HTTP or process dependency.
public static class OfflineBenchmark
{
    public static async Task<OfflineBenchmarkResult> RunAsync(CancellationToken cancellationToken = default)
    {
        const int count = 16;
        var clock = Stopwatch.StartNew();
        var fixture = Enumerable.Range(1, count)
            .Select(i => JsonSerializer.SerializeToUtf8Bytes(new Chunk($"**Demo {i}**: sample text for the offline benchmark.\n\n")))
            .ToArray();
        var setup = clock.Elapsed;
        clock.Restart();
        TimeSpan? first = null;
        var response = new StringBuilder();
        int chunks = 0;
        long parseTicks = 0;
        await foreach (var packet in Stream(fixture, cancellationToken))
        {
            long beforeParse = Stopwatch.GetTimestamp();
            var text = JsonSerializer.Deserialize<Chunk>(packet)?.Text ?? throw new InvalidOperationException("Invalid synthetic benchmark packet.");
            response.Append(text); chunks++;
            parseTicks += Stopwatch.GetTimestamp() - beforeParse;
            first ??= clock.Elapsed;
        }
        var elapsed = clock.Elapsed;
        return new(setup, first ?? elapsed, elapsed - (first ?? elapsed), TimeSpan.FromSeconds((double)parseTicks / Stopwatch.Frequency), chunks, response.ToString());
    }

    private sealed record Chunk(string Text);

    private static async IAsyncEnumerable<byte[]> Stream(byte[][] fixture, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var chunk in fixture)
        {
            // Deterministic synthetic pacing, never presented as real model throughput.
            await Task.Delay(4, cancellationToken);
            yield return chunk;
        }
    }
}
