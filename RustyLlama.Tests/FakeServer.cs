using System.Net;
using System.Net.Sockets;
using System.Text;
using RustyLlama;

internal static class FakeServer
{
    public static async Task RunAsync(string[] args)
    {
        string Value(string name) => args[Array.IndexOf(args, name) + 1];
        if (Path.GetFileName(Value("-m")) == "slow.gguf") await Task.Delay(30000);
        using var listener = new TcpListener(IPAddress.Loopback, int.Parse(Value("--port")));
        listener.Start();
        DateTime? activity = null;
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            var first = await reader.ReadLineAsync() ?? "";
            string line; bool authorized = false; int length = 0;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync() ?? ""))
            {
                if (line.Equals("Authorization: Bearer " + Value("--api-key"), StringComparison.OrdinalIgnoreCase)) authorized = true;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[15..].Trim(), out length);
            }
            if (length > 0 && await reader.ReadBlockAsync(new char[length], 0, length) != length) throw new IOException("Truncated test request.");
            var path = first.Split(' ').ElementAtOrDefault(1) ?? "";
            if (authorized && path == "/activity") activity = DateTime.UtcNow;
            int code = path == "/health" || authorized ? 200 : 401;
            var body = path == "/health" ? "{\"status\":\"ok\"}" : "{\"choices\":[{\"message\":{\"content\":\"Simulated response, no model loaded.\"}}],\"timings\":{\"predicted_n\":42,\"predicted_per_second\":42.0}}";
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
            var payload = Encoding.UTF8.GetBytes(body);
            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Unauthorized")}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers); await stream.WriteAsync(payload); await stream.FlushAsync();
            if (path == "/exit") Environment.Exit(13);
        }
    }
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
        var answer = await server.ChatAsync([new("user", "test")], default);
        check(answer.Contains("Simulated response"), "Chat requests use the authenticated owned backend");
        check(server.Tokens.LastRate == 42 && server.Tokens.LastTokens == 42, "Embedded chat completion timing reaches telemetry");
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
        }
        await server.StopAsync();
        check(server.Tokens.LastRate is null, "Stopping a monitored process clears telemetry");
        check(server.State == "Stopped" && server.Endpoint.Length == 0, "Simulated backend stops and clears discovery");
        var slow = Path.Combine(root, "slow.gguf"); await File.WriteAllTextAsync(slow, "test");
        profile.Model = slow; profile.Port = Port();
        var starting = server.StartAsync(profile);
        await Task.Delay(30);
        await server.StopAsync();
        try { await starting; } catch (OperationCanceledException) { }
        check(server.State == "Stopped", "Stopping during startup cancels and cleans up the child process");
        var unsupported = Path.Combine(root, "unsupported.gguf"); await File.WriteAllTextAsync(unsupported, "test");
        profile.Model = unsupported; profile.Port = Port();
        await server.StartAsync(profile);
        var unsupportedDeadline = DateTime.UtcNow.AddSeconds(5);
        while (server.Tokens.Phase != "Speed unavailable" && DateTime.UtcNow < unsupportedDeadline) await Task.Delay(25);
        check(server.IsReady && server.Tokens.Phase == "Speed unavailable", "Unsupported telemetry leaves the model ready and reports unavailable");
        await server.StopAsync();
        profile.Model = model; profile.Port = Port();
        await server.StartAsync(profile);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var response = await http.GetAsync(server.Endpoint + "/exit");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.State != "Failed" && DateTime.UtcNow < deadline) await Task.Delay(25);
        check(server.State == "Failed" && server.Detail.Contains("13"), "Unexpected backend exit is detected and its exit code reported");
    }
}
