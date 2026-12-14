using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record ChatMessage(string Role, string Content);
public sealed partial class ModelServer : IAsyncDisposable
{
    private readonly ProfileStore store;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentQueue<string> logs = new();
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 4_194_304 };
    private Process? process;
    private ProcessJob? job;
    private string apiKey = "";
    private int gpuLayers;
    private string logFile = "";
    private string? keyFile;
    private void DeleteKeyFile()
    {
        var path = keyFile; keyFile = null;
        try { if (path is not null && File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    private readonly object logLock = new();
    private CancellationTokenSource? starting;
    public event Action? Changed;
    public string State { get; private set; } = "Stopped";
    public string Detail { get; private set; } = "Choose a model and press Start.";
    public string Compute { get; private set; } = "Not running";
    public string Endpoint { get; private set; } = "";
    public ModelProfile? ActiveProfile { get; private set; }
    public bool IsReady => State == "Ready";
    public bool IsBusy => ImageBusy || State is "Starting" or "Stopping";
    private int gamingMode;
    public bool GamingMode => Volatile.Read(ref gamingMode) != 0;
    public string LogText => string.Join(Environment.NewLine, logs);
    public ModelServer(ProfileStore store, bool gamingMode = false) { this.store = store; this.gamingMode = gamingMode ? 1 : 0; WriteStatus(); }
    public async Task SetGamingModeAsync(bool enabled)
    {
        Interlocked.Exchange(ref gamingMode, enabled ? 1 : 0);
        if (enabled) await StopAsync();
        else { WriteStatus(); Changed?.Invoke(); }
    }
    private void CaptureRuntimeOutput(Process owner, string line)
    {
        // Verbose startup verifies offload. Request/token output can contain
        // private chat text, so capture runtime output only before readiness.
        if (!ReferenceEquals(process, owner)) return;
        if (State == "Starting") Log(line);
        else if (State == "Ready" && telemetry.ObserveTiming(line)) { LastUsedUtc = DateTime.UtcNow; TelemetryChanged?.Invoke(); }
    }
    public void Log(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        line = line.Replace(apiKey.Length > 0 ? apiKey : "\0", "[redacted]");
        if (line.Length > 8192) line = line[..8192] + " [truncated]";
        logs.Enqueue(line);
        while (logs.Count > 600) logs.TryDequeue(out _);
        var match = Regex.Match(line, @"offloaded\s+(\d+)/\d+\s+layers\s+to\s+GPU", RegexOptions.IgnoreCase);
        if (match.Success) Interlocked.Exchange(ref gpuLayers, int.Parse(match.Groups[1].Value));
        if (logFile.Length > 0) lock (logLock)
        {
            try { if (!File.Exists(logFile) || new FileInfo(logFile).Length < 2_000_000) File.AppendAllText(logFile, line + Environment.NewLine); } catch (IOException) { }
        }
    }
    private void SetState(string state, string detail)
    {
        State = state; Detail = detail; Log(state + ": " + detail); WriteStatus(); Changed?.Invoke();
    }
    /// <summary>Publishes connection.json for other tools. Another program reading the file can briefly block the replace, so a failed
    /// write is retried and then logged; it never aborts the state change (a throw here used to kill a model that had started fine).</summary>
    private void WriteStatus()
    {
        string text;
        try { text = StatusJson(); }
        catch (CryptographicException ex) { Log("Status file not updated: " + ex.Message); return; }
        for (int attempt = 1; ; attempt++)
        {
            try { ProfileStore.WriteAtomic(store.StatusPath, text); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 3) { Log("Status file not updated (" + ex.GetType().Name + "): " + ex.Message); return; }
                Thread.Sleep(40 * attempt);
            }
        }
    }
    private string StatusJson()
    {
        return JsonSerializer.Serialize(new {
            app = "RustyLlama", version = AppVersion.Current.ToString(), state = State, detail = GamingMode ? "Gaming mode is on. Turn it off to start a model." : Detail, compute = Compute, gamingMode = GamingMode,
            endpoint = IsReady ? Endpoint : null,
            protectedApiKey = IsReady ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey), null, DataProtectionScope.CurrentUser)) : null,
            model = ActiveProfile?.Name, processId = process is { HasExited: false } ? process.Id : (int?)null,
            updatedUtc = DateTimeOffset.UtcNow
        }, ProfileStore.Json);
    }
    /// <param name="keyFile">For llama.cpp: a private file holding <paramref name="key"/>, so the key never appears on the process command line,
    /// where other programs can read it. llamafile has no key-file option and still receives the key as an argument.</param>
    public static ProcessStartInfo BuildStartInfo(ModelProfile profile, string key, string? keyFile = null)
    {
        profile.Validate();
        var info = new ProcessStartInfo(profile.Executable) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardError = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(profile.Executable)!
        };
        void Add(params string[] args) { foreach (var a in args) info.ArgumentList.Add(a); }
        Add("-m", profile.Model, "--host", "127.0.0.1", "--port", profile.Port.ToString(),
            "-c", profile.Context.ToString(), "--parallel", "1", "--verbose");
        if (keyFile is not null && profile.Runtime == "llama.cpp") Add("--api-key-file", keyFile); else Add("--api-key", key);
        if (profile.Runtime == "llamafile") Add("--gpu", profile.Acceleration switch { "Vulkan" => "vulkan", "CPU" => "disabled", _ => "auto" });
        if (profile.Acceleration == "CPU") { Add("-ngl", "0"); if (profile.Runtime == "llama.cpp") Add("--device", "none"); }
        else
        {
            Add("-ngl", profile.Runtime == "llama.cpp" && profile.GpuLayers != "all" ? profile.GpuLayers : "999");
            if (profile.Runtime == "llama.cpp" && profile.Acceleration == "Vulkan")
                Add("--device", string.IsNullOrEmpty(profile.Device) ? "Vulkan0" : profile.Device);
        }
        foreach (var a in LlamaOptions.Arguments(profile)) Add(a);
        if (profile.ExcludeOverlays)
        {
            info.Environment["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
            info.Environment["DISABLE_CH_LAYER"] = "1";
            info.Environment["DISABLE_VULKAN_OBS_CAPTURE"] = "1";
        }
        return info;
    }
    public async Task StartAsync(ModelProfile profile)
    {
        if (ImageBusy) throw new InvalidOperationException("Wait for image generation or cancel it before starting a text model.");
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before starting a model.");
        await gate.WaitAsync();
        try
        {
            await StopInternalAsync();
            if (ImageBusy) throw new InvalidOperationException("Image generation has priority. Retry text startup afterward.");
            if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before starting a model.");
            profile.Validate();
            // A busy port is an error, never an invitation to attach to or terminate somebody else's service.
            var listener = new TcpListener(IPAddress.Loopback, profile.Port);
            try { listener.Start(); } catch (SocketException) { throw new InvalidOperationException($"Port {profile.Port} is already in use. Choose a different port in Models."); }
            finally { listener.Stop(); }
            ActiveProfile = JsonSerializer.Deserialize<ModelProfile>(JsonSerializer.Serialize(profile))!;
            apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Endpoint = $"http://127.0.0.1:{profile.Port}";
            gpuLayers = 0; Compute = "Detecting";
            logs.Clear();
            logFile = Path.Combine(store.Folder, "latest-server.log");
            File.WriteAllText(logFile, "");
            starting = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            SetState("Starting", "Loading model. The first start may take a little longer.");
            // The runtime reads its key at launch from a file in the per-user folder that only this account and SYSTEM can open.
            keyFile = Path.Combine(store.LocalFolder, "server-key-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(keyFile, apiKey);
            process = new Process { StartInfo = BuildStartInfo(profile, apiKey, keyFile), EnableRaisingEvents = true };
            var owned = process;
            owned.OutputDataReceived += (_, e) => { if (e.Data is not null) CaptureRuntimeOutput(owned, e.Data); };
            owned.ErrorDataReceived += (_, e) => { if (e.Data is not null) CaptureRuntimeOutput(owned, e.Data); };
            owned.Exited += (_, _) => _ = Task.Run(async () => {
                await gate.WaitAsync();
                try { if (ReferenceEquals(process, owned) && State == "Ready") { var code = owned.ExitCode; await StopInternalAsync(); SetState("Failed", $"The model process exited (code {code}). See Logs."); } }
                finally { gate.Release(); }
            });
            job = new ProcessJob();
            if (!owned.Start()) throw new InvalidOperationException("Unable to start model runtime.");
            try { job.Add(owned); } catch { owned.Kill(true); throw; }
            owned.BeginOutputReadLine(); owned.BeginErrorReadLine();
            while (!starting.IsCancellationRequested)
            {
                if (owned.HasExited) throw new InvalidOperationException($"Model runtime exited during startup (code {owned.ExitCode}). See Logs.");
                using var ping = CancellationTokenSource.CreateLinkedTokenSource(starting.Token);
                ping.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + "/health");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    using var response = await http.SendAsync(request, ping.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        DeleteKeyFile(); // read at launch; not needed once the server answers
                        // Allow redirected output callbacks to catch up with the server's ready signal.
                        await Task.Delay(150, starting.Token);
                        if (profile.Acceleration == "Vulkan" && gpuLayers <= 0)
                            throw new InvalidOperationException("The server is ready but GPU offloading was not verified. See Logs or explicitly choose CPU.");
                        Compute = gpuLayers > 0 ? $"GPU · {gpuLayers} layers offloaded" : "CPU";
                        telemetry.Reset("Idle"); LastUsedUtc = DateTime.UtcNow;
                        SetState("Ready", profile.Name + " is ready.");
                        monitoring = new CancellationTokenSource();
                        monitorTask = MonitorAsync(Endpoint, apiKey, monitoring.Token);
                        return;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !starting.IsCancellationRequested) { }
                await Task.Delay(600, starting.Token);
            }
            throw new OperationCanceledException("Model startup was cancelled.");
        }
        catch (Exception ex)
        {
            await StopInternalAsync(); SetState(ex is OperationCanceledException ? "Stopped" : "Failed", ex.Message);
            throw;
        }
        finally { starting?.Dispose(); starting = null; gate.Release(); }
    }
    public async Task StopAsync()
    {
        CancelImage();
        try { starting?.Cancel(); } catch (ObjectDisposedException) { }
        await gate.WaitAsync();
        try { if (process is not null) SetState("Stopping", "Stopping the model."); await StopInternalAsync(); SetState("Stopped", "Model stopped. GPU memory released."); }
        finally { gate.Release(); }
    }
    private async Task StopInternalAsync()
    {
        await StopMonitoringAsync();
        var owned = process; process = null;
        if (owned is not null)
        {
            try { if (!owned.HasExited) { owned.Kill(true); await owned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); } }
            // A slow GPU unload must not leave the app stuck in "Stopping": closing the job object below ends the process anyway.
            catch (TimeoutException) { Log("The model process did not exit within 10 seconds; closing its job to end it."); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { Log("Stopping the model process reported: " + ex.Message); }
            finally { owned.Dispose(); job?.Dispose(); job = null; }
        }
        else { job?.Dispose(); job = null; }
        DeleteKeyFile();
        Endpoint = ""; apiKey = ""; Compute = "Not running"; ActiveProfile = null;
        telemetry.Reset("Stopped"); TelemetryChanged?.Invoke();
    }
    public async ValueTask DisposeAsync() { await StopAsync(); http.Dispose(); }
}
