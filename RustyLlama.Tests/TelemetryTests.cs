using System.Text.Json;
using RustyLlama;
internal static class TelemetryTests
{
    public static void Run(Action<bool, string> check)
    {
        var t = new TokenTelemetry();
        string Slot(int task, int tokens, bool array = false) => "[{\"id_task\":" + task + ",\"is_processing\":true,\"next_token\":" + (array ? "[" : "") + "{\"n_decoded\":" + tokens + "}" + (array ? "]" : "") + "}]";
        t.ObserveSlots(Slot(1, 0), 1);
        check(t.Snapshot.Phase == "Processing prompt" && t.Snapshot.Rate is null, "Prompt processing is distinct from generation speed");
        t.ObserveSlots(Slot(1, 10), 2); t.ObserveSlots(Slot(1, 30, true), 3);
        check(t.Snapshot.Rate == 20 && t.Snapshot.Tokens == 30, "Live delta speed supports object and array slot formats");
        t.ObserveSlots("[]", 4);
        check(t.Snapshot.Phase == "Idle" && t.Snapshot.LastRate == 20 && t.Snapshot.LastSampled, "Idle retains explicitly sampled fallback speed");
        t.ObserveSlots(Slot(2, 2), 5);
        check(t.Snapshot.Rate is null, "New task does not inherit the previous token rate");
        check(t.ObserveTiming("slot print_timing: id 0 | task 2 | eval time = 1000.00 ms / 42 tokens (23.81 ms per token, 42.00 tokens per second)"), "Native runtime numeric completion timing is recognized");
        t.ObserveSlots("[]", 6);
        check(t.Snapshot.LastRate == 42 && !t.Snapshot.LastSampled, "Exact runtime timing takes precedence over sampled speed");
        check(!t.ObserveTiming("prompt eval time = 1000.00 ms / 100 tokens (10.00 ms per token, 100.00 tokens per second)") &&
            !t.ObserveTiming("PRIVATE_PROMPT eval time = 1000.00 ms / 42 tokens (23.81 ms per token, 42.00 tokens per second)"), "Prompt timings and arbitrary runtime text are excluded");
        check(t.ObserveTiming("llama_print_timings: eval time = 1000.00 ms / 7 runs (142.86 ms per token, 7.00 tokens per second)"), "Legacy llamafile numeric timing is recognized");
        var shortReply = new TokenTelemetry();
        shortReply.ObserveSlots("[]", 1);
        const string timestamped = "0.06.580.042 I slot print_timing: id  0 | task 4100 |        eval time =     995.06 ms /     8 tokens (  142.15 ms per token,     7.03 tokens per second)";
        check(shortReply.ObserveTiming(timestamped), "Real verbose llama.cpp timestamped completion is recognized");
        shortReply.ObserveSlots("[]", 2);
        check(shortReply.Snapshot.LastRate == 7.03 && shortReply.Snapshot.LastTokens == 8 && !shortReply.Snapshot.LastSampled && shortReply.Snapshot.Tooltip.Contains("7.0 tok/s"), "External replies completed entirely between polls reach the tray tooltip");
        shortReply.ObserveSlots(Slot(4100, 3), 3); shortReply.ObserveSlots(Slot(4100, 5), 4); shortReply.ObserveSlots("[]", 5);
        check(shortReply.Snapshot.LastRate == 7.03 && !shortReply.Snapshot.LastSampled, "A delayed slot observation cannot overwrite exact completion timing for the same task");
        check(!shortReply.ObserveTiming(timestamped.Replace("eval time", "prompt eval time")) && !shortReply.ObserveTiming("PRIVATE_TEXT " + timestamped) && !shortReply.ObserveTiming(timestamped + " private text"), "Timestamp support still rejects prompt timing and arbitrary surrounding text");
        check(!t.Complete(1, double.NaN) && !t.Complete(1, double.PositiveInfinity) && !t.Complete(-1, 2), "Invalid speed and token values are rejected");
        foreach (var bad in new[] { "{}", "[null]", "[{\"is_processing\":true,\"id_task\":\"bad\"}]", "[{\"is_processing\":true,\"id_task\":2,\"next_token\":{\"n_decoded\":\"bad\"}}]" })
        {
            bool rejected = false; try { t.ObserveSlots(bad, 7); } catch (JsonException) { rejected = true; }
            check(rejected, "Malformed telemetry fails safely: " + bad);
        }
        t.Unavailable(); check(t.Snapshot.Phase == "Speed unavailable" && t.Snapshot.LastRate == 7, "Unavailable telemetry retains clearly labeled last timing");
        check(t.Snapshot.Tooltip.Length <= 127, "Tray tooltip respects the Windows text limit");
        t.Reset("Stopped"); check(t.Snapshot.LastRate is null && t.Snapshot.Tokens == 0, "Model stop clears stale speed data");
    }
}
