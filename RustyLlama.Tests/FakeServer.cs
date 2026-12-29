using System.Net;
using System.Net.Sockets;
using System.Text;
using RustyLlama;

internal static class FakeServer
{
    public static async Task RunAsync(string[] args)
    {
        string Value(string name) => args[Array.IndexOf(args, name) + 1];
        var apiKey = args.Contains("--api-key-file") ? File.ReadAllText(Value("--api-key-file")).Trim() : Value("--api-key");
        if (Path.GetFileName(Value("-m")) == "slow.gguf") await Task.Delay(30000);
        if(Path.GetFileName(Value("-m"))=="broker.gguf")
        {
            var dir=Path.GetDirectoryName(Value("-m"))!;
            var marker=Path.Combine(dir,"restore-delay-ms.txt");
            if(File.Exists(marker))
            {
                int delay=int.Parse(File.ReadAllText(marker));File.Delete(marker);
                File.WriteAllText(Path.Combine(dir,"restore-started-pid.txt"),Environment.ProcessId.ToString());
                await Task.Delay(delay);
            }
        }
        using var listener = new TcpListener(IPAddress.Loopback, int.Parse(Value("--port")));
        listener.Start();
        bool broker = Path.GetFileName(Value("-m")) == "broker.gguf";
        if (broker) Console.Error.WriteLine("offloaded 25/25 layers to GPU");
        DateTime? activity = null;
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            try
            {
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            var first = await reader.ReadLineAsync() ?? "";
            string line; bool authorized = false; int length = 0;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync() ?? ""))
            {
                if (line.Equals("Authorization: Bearer " + apiKey, StringComparison.OrdinalIgnoreCase)) authorized = true;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[15..].Trim(), out length);
            }
            var chars = new char[length];
            if (length > 0 && await reader.ReadBlockAsync(chars, 0, length) != length) throw new IOException("Truncated test request.");
            bool streaming = length > 0 && new string(chars).Contains("\"stream\":true", StringComparison.Ordinal);
            // A request with the reply settings used by the tests ends at the length limit, like a real runtime would.
            var finishReason = new string(chars).Contains("\"max_tokens\":137", StringComparison.Ordinal) && new string(chars).Contains("\"temperature\":0.7", StringComparison.Ordinal) ? "length" : "stop";
            var path = first.Split(' ').ElementAtOrDefault(1) ?? "";
            if (authorized && path == "/activity") activity = DateTime.UtcNow;
            if (authorized && path == "/short-activity")
            {
                // Completes between slot polls, as a tiny external client request can.
                Console.Error.WriteLine("0.06.580.042 I slot print_timing: id  0 | task 124 |        eval time =     995.06 ms /     8 tokens (  142.15 ms per token,     7.03 tokens per second)");
            }
            int code = path == "/health" || authorized ? 200 : 401;
            var body = path == "/health" ? "{\"status\":\"ok\"}" : "{\"choices\":[{\"message\":{\"content\":\"Simulated response, no model loaded.\"}}],\"timings\":{\"predicted_n\":42,\"predicted_per_second\":42.0}}";
            if (broker && authorized)
            {
                if (path == "/v1/models" && File.Exists(Path.Combine(Path.GetDirectoryName(Value("-m"))!, "malformed-model-fixture.json")))
                    body = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Value("-m"))!, "malformed-model-fixture.json"));
                else if (path == "/v1/models") body = System.Text.Json.JsonSerializer.Serialize(new { data = new[] { new { id = Value("-m"), meta = new { n_ctx = 8192, size = 1234, ftype = "MXFP4 MoE" } } } });
                else if (path == "/apply-template") body = "{\"prompt\":\"test preflight\"}";
                else if (path == "/tokenize") body = "{\"tokens\":[1,2,3]}";
                else if (path == "/v1/chat/completions" && !streaming)
                {
                    if (new string(chars).Contains("DELAY_GENERATION_UI")) await Task.Delay(15000); else if (new string(chars).Contains("DELAY_GENERATION")) await Task.Delay(5000);
                    body = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"Broker draft.\"}}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":4},\"timings\":{\"predicted_per_second\":42}}";
                    var responseFixture=Path.Combine(Path.GetDirectoryName(Value("-m"))!,"byte-response-fixture.json");
                    if(File.Exists(responseFixture)) body=File.ReadAllText(responseFixture);
                }
            }
            if (path == "/slots")
            {
                if (Path.GetFileName(Value("-m")) == "unsupported.gguf") code = 404;
                var elapsed = activity is DateTime a ? (DateTime.UtcNow - a).TotalSeconds : 4;
                body = elapsed < 3 ? "[{\"id_task\":123,\"is_processing\":true,\"next_token\":{\"n_decoded\":" + (int)(elapsed * 10) + "}}]" : "[]";
                if (activity is not null && elapsed >= 3)
                {
                    Console.Error.WriteLine("PRIVATE_RUNTIME_TEXT_MUST_NOT_BE_LOGGED");
                    Console.Error.WriteLine("slot print_timing: id 0 | task 123 | eval time = 1000.00 ms / 30 tokens (33.33 ms per token, 30.00 tokens per second)");
                    activity = null;
                }
            }
            if (broker && path == "/slots") body = "[{\"is_processing\":false,\"n_ctx\":8192}]";
            var payload = Encoding.UTF8.GetBytes(body);
            if (streaming && authorized)
            {
                var events = new[] {
                    "data: {\"choices\":[{\"delta\":{\"content\":\"Simulated \"}}]}\n\n",
                    "data: {\"choices\":[{\"delta\":{\"content\":\"streamed \"}}]}\n\n",
                    "data: {\"choices\":[{\"delta\":{\"content\":\"response.\"}}]}\n\n",
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"" + finishReason + "\"}],\"timings\":{\"predicted_n\":3,\"predicted_per_second\":10.0}}\n\n",
                    "data: [DONE]\n\n"
                };
                if (Path.GetFileName(Value("-m")) == "truncated.gguf") events = events[..2];
                if (Path.GetFileName(Value("-m")) == "unsupported.gguf") events[3] = "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n";
                var size = events.Sum(x => Encoding.UTF8.GetByteCount(x));
                try
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: {size}\r\nConnection: close\r\n\r\n"));
                    foreach (var chunk in events) { await stream.WriteAsync(Encoding.UTF8.GetBytes(chunk)); await stream.FlushAsync(); await Task.Delay(100); }
                }
                catch (IOException) { }
                continue;
            }
            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Unauthorized")}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers); await stream.WriteAsync(payload); await stream.FlushAsync();
            if (path == "/exit") Environment.Exit(13);
            }
            catch (Exception ex) when (DisconnectedClient(ex))
            {
                // A monitor or request may cancel while this simulated single-thread server is busy.
                // Real HTTP servers survive disconnected clients; keep the fixture alive too.
            }
        }
    }
    private static bool DisconnectedClient(Exception ex) =>
        (ex as SocketException ?? ex.InnerException as SocketException)?.SocketErrorCode is
            SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown or SocketError.OperationAborted;
    public static async Task TestLifecycleAsync(string root, Action<bool, string> check)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "RustyLlama.Tests.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("Test apphost not found.", exe);
        var store = new ProfileStore(root);
        var model = Path.Combine(root, "fake.gguf"); await File.WriteAllTextAsync(model, "test");
        int Port() { using var p = new TcpListener(IPAddress.Loopback, 0); p.Start(); return ((IPEndPoint)p.LocalEndpoint).Port; }
        var profile = new ModelProfile { Executable = exe, Model = model, Acceleration = "CPU", Port = Port() };
        await using var server = new ModelServer(store);
        await server.StartAsync(profile);
        check(server.IsReady && server.Compute == "CPU", "Simulated backend starts without GPU inference");
        var beforeBenchmark = server.Performance.Entries.Count;
        var benchmark = await server.BenchmarkRunningModelAsync(default);
        check(benchmark.FirstChunkMs is >= 0 && benchmark.Chunks == 3 && benchmark.Tokens == 3 && benchmark.RuntimeTokensPerSecond == 10 &&
              server.Performance.Entries.Count == beforeBenchmark, "Managed benchmark measures real protocol events on isolated fake runtime without persisting performance history");
        var answer = await server.ChatAsync([new("user", "test")], default);
        check(answer.Contains("Simulated response"), "Chat requests use the authenticated owned backend");
        check(server.Tokens.LastRate == 42 && server.Tokens.LastTokens == 42, "Embedded chat completion timing reaches telemetry");
        var chunks = new List<string>();
        var streamed = await server.ChatStreamAsync([new("user", "stream test")], new StreamingTests.InlineProgress<string>(chunks.Add), default);
        check(streamed == "Simulated streamed response." && chunks.Count > 1 && chunks[0].Length < streamed.Length, "Streaming delivers partial text before the final response");
        var limited = await server.ReplyAsync([new("user", "long answer")], null, 137, 0.7, default);
        var normal = await server.ReplyAsync([new("user", "short answer")], null, null, null, default);
        check(limited.Truncated && limited.Text == "Simulated streamed response." && !normal.Truncated, "Reply length and temperature reach the runtime, and a reply cut at the length limit is reported");
        var local = await new LocalChatBackend(server).StreamAsync("system", [new ChatTurn("user", "long")], new ChatOptions(MaxTokens: 137, Temperature: 0.7), new StreamingTests.InlineProgress<string>(_ => { }), default);
        check(local.Truncated && local.Note == ReplyLimits.LengthNote, "The chat backend turns a length stop into a Continue note");
        var measured = server.Performance.Entries.Last();
        check(measured.FirstTokenMs is not null && measured.Tokens == 3 && measured.TokensPerSecond == 10 && measured.ProcessRamBytes > 0, "Performance history records measured streaming latency, speed and process RAM");
        using (var cancelStream = new CancellationTokenSource())
        {
            bool cancelled = false;
            try { await server.ChatStreamAsync([new("user", "cancel")], new StreamingTests.InlineProgress<string>(_ => cancelStream.Cancel()), cancelStream.Token); } catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && server.Performance.Entries.Last().Outcome == "Cancelled", "Cancelling a stream records its outcome without continuing generation");
        }
        using (var external = new HttpClient(new HttpClientHandler { UseProxy = false }))
        {
            using var connection = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.StatusPath));
            var key = Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(connection.RootElement.GetProperty("protectedApiKey").GetString()!), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            external.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var start = await external.GetAsync(server.Endpoint + "/activity");
            var until = DateTime.UtcNow.AddSeconds(5);
            while (server.Tokens.Phase != "Generating" && DateTime.UtcNow < until) await Task.Delay(25);
            check(server.Tokens.Phase == "Generating", "External client activity is detected without using embedded chat");
            until = DateTime.UtcNow.AddSeconds(6);
            while ((server.Tokens.LastRate != 30 || server.Tokens.Phase != "Idle") && DateTime.UtcNow < until) await Task.Delay(25);
            check(server.Tokens.LastRate == 30 && server.Tokens.Phase == "Idle", "External completion timing is retained when idle");
            check(!server.LogText.Contains("PRIVATE_RUNTIME_TEXT_MUST_NOT_BE_LOGGED") && !File.ReadAllText(Path.Combine(root, "latest-server.log")).Contains("PRIVATE_RUNTIME_TEXT_MUST_NOT_BE_LOGGED"), "Runtime telemetry does not persist verbose private output");
            using var shortRequest = await external.GetAsync(server.Endpoint + "/short-activity");
            until = DateTime.UtcNow.AddSeconds(3);
            while (server.Tokens.LastTokens != 8 && DateTime.UtcNow < until) await Task.Delay(25);
            await Task.Delay(1100); // An idle poll must retain the completion.
            check(server.Tokens.LastTokens == 8 && server.Tokens.LastRate == 7.03 && !server.Tokens.LastSampled && server.Tokens.Phase == "Idle", "Short external requests update completion telemetry without a sampled active slot");
        }
        // Faulting presentation observers cannot poison the monitor task or interrupt actual owned cleanup.
        int healthyNotifications = 0;
        Action observerFailure = () => throw new InvalidOperationException("Synthetic observer failure.");
        Action healthyObserver = () => Interlocked.Increment(ref healthyNotifications);
        server.TelemetryChanged += observerFailure;
        server.TelemetryChanged += healthyObserver;
        server.Changed += observerFailure;
        var untilObserver = DateTime.UtcNow.AddSeconds(4);
        while (Volatile.Read(ref healthyNotifications) == 0 && DateTime.UtcNow < untilObserver) await Task.Delay(25);
        using (var status = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.StatusPath)))
        using (var owned = System.Diagnostics.Process.GetProcessById(status.RootElement.GetProperty("processId").GetInt32()))
        {
            check(Volatile.Read(ref healthyNotifications) > 0, "A throwing telemetry observer does not terminate polling or suppress later observers");
            // Read-only log forces AppendAllText to fail with UnauthorizedAccessException on Windows.
            var logPath=Path.Combine(store.Folder,"latest-server.log");
            var priorLogAttributes=File.GetAttributes(logPath);
            File.SetAttributes(logPath,priorLogAttributes|FileAttributes.ReadOnly);
            try
            {
                await server.StopAsync();
                check(owned.HasExited && server.State == "Stopped" && server.Endpoint.Length == 0, "Throwing observers and inaccessible log cannot prevent verified owned process stop");
            }
            finally { File.SetAttributes(logPath,priorLogAttributes); }
        }
        server.TelemetryChanged -= observerFailure;
        server.TelemetryChanged -= healthyObserver;
        server.Changed -= observerFailure;
        check(server.Tokens.LastRate is null, "Stopping a monitored process clears telemetry");
        check(server.State == "Stopped" && server.Endpoint.Length == 0, "Simulated backend stops and clears discovery");
        var slow = Path.Combine(root, "slow.gguf"); await File.WriteAllTextAsync(slow, "test");
        profile.Model = slow; profile.Port = Port();
        var starting = server.StartAsync(profile);
        await Task.Delay(30);
        await server.StopAsync();
        try { await starting; } catch (OperationCanceledException) { }
        check(server.State == "Stopped", "Stopping during startup cancels and cleans up the child process");
        profile.Model = slow; profile.Port = Port();
        var loadingForGaming = server.StartAsync(profile);
        await Task.Delay(30);
        await server.SetGamingModeAsync(true);
        try { await loadingForGaming; } catch (OperationCanceledException) { }
        check(server.GamingMode && server.State == "Stopped", "Gaming mode cancels an in-progress model startup");
        await server.SetGamingModeAsync(false);
        await server.SetGamingModeAsync(true);
        bool blocked = false; try { await server.StartAsync(profile); } catch (InvalidOperationException) { blocked = true; }
        check(blocked && server.GamingMode && server.State == "Stopped", "Gaming mode blocks model starts at the server boundary");
        var prefs = store.Load(); prefs.GamingMode = true; store.Save(prefs);
        check(store.Load().GamingMode, "Gaming mode persists across app restarts");
        await server.SetGamingModeAsync(false);
        check(!server.IsReady && !server.GamingMode, "Leaving Gaming mode does not automatically load a model");
        var truncated = Path.Combine(root, "truncated.gguf"); await File.WriteAllTextAsync(truncated, "test");
        profile.Model = truncated; profile.Port = Port(); await server.StartAsync(profile);
        bool failedStream = false;
        try { await server.ChatStreamAsync([new("user", "truncated")], null, default); } catch (IOException) { failedStream = true; }
        check(failedStream && server.Performance.Entries.Last().Outcome == "Failed", "A truncated stream is reported as failed rather than a completed answer");
        await server.SetGamingModeAsync(true);
        check(server.State == "Stopped" && server.Endpoint.Length == 0, "Gaming mode stops and clears only its owned backend");
        await server.SetGamingModeAsync(false);
        var unsupported = Path.Combine(root, "unsupported.gguf"); await File.WriteAllTextAsync(unsupported, "test");
        profile.Model = unsupported; profile.Port = Port();
        await server.StartAsync(profile);
        var unsupportedDeadline = DateTime.UtcNow.AddSeconds(5);
        while (server.Tokens.Phase != "Speed unavailable" && DateTime.UtcNow < unsupportedDeadline) await Task.Delay(25);
        check(server.IsReady && server.Tokens.Phase == "Speed unavailable", "Unsupported telemetry leaves the model ready and reports unavailable");
        var withoutUsage = await server.BenchmarkRunningModelAsync(default);
        check(withoutUsage.Tokens is null && withoutUsage.RuntimeTokensPerSecond is null && withoutUsage.CharactersPerSecond is > 0,
            "Managed benchmark reports observed characters rather than inventing tokens when the runtime omits usage");
        await server.StopAsync();
        bool blockedBenchmark = false;
        try { await server.BenchmarkRunningModelAsync(default); } catch (InvalidOperationException) { blockedBenchmark = true; }
        check(blockedBenchmark && !server.IsReady, "Managed benchmark refuses a stopped model without starting it");
        profile.Model = model; profile.Port = Port();
        await server.StartAsync(profile);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var response = await http.GetAsync(server.Endpoint + "/exit");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.State != "Failed" && DateTime.UtcNow < deadline) await Task.Delay(25);
        check(server.State == "Failed" && server.Detail.Contains("13"), "Unexpected backend exit is detected and its exit code reported");
    }
}
