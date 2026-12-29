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
    private bool processStarted, processJobAttached;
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
    public event Action? ManagedJobsChanged;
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
    public bool ManagedJobs { get; }
    public ManagedJobQueue Jobs { get; } = new();
    private ModelProfile? idleProfile;
    private volatile bool quarantined;
    private sealed record VerifiedOwnedStop(string ProfileIdentity,int Port,long Stamp);
    private VerifiedOwnedStop? previousOwnedStop;
    private sealed record RecoverablePortFailure(string ProfileIdentity,string FileIdentity);
    private RecoverablePortFailure? recoverablePortFailure;
    private void QuarantineManagedRuntime()
    {
        quarantined=true;
        if(ManagedJobs)Jobs.BlockUntilRestart();
    }
    public bool ManagedRestartRequired => ManagedJobs && (quarantined || Jobs.RestartRequired);
    public string? ManagedIdleProfileId => ManagedJobs ? idleProfile?.Id : null;
    private ManagedJobPipe? pipe;
    public ModelServer(ProfileStore store, bool gamingMode = false, bool managedJobs = false)
        : this(store,gamingMode,managedJobs,ManagedImageRuntimePin.ReviewedManifest) { }

    // Synthetic tests use an inert apphost pin, never a user-controlled runtime override.
    internal ModelServer(ProfileStore store,bool gamingMode,bool managedJobs,IReadOnlyDictionary<string,string> referenceRuntimeManifest)
    {
        this.store = store; this.gamingMode = gamingMode ? 1 : 0; ManagedJobs = managedJobs;
        this.referenceRuntimeManifest=referenceRuntimeManifest;
        if (managedJobs)
        {
            ProfileStore.RequirePrivateFolder(store.LocalFolder);
            // Reference inbox creation is host-owned; failure disables reference mode, not text jobs.
            try{ManagedImageReference.CheckInbox(store.LocalFolder,create:true);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException) { }
            ObserveDesiredConfiguration(store.Load(),true); pipe = new ManagedJobPipe(this, store);
            Jobs.Changed += () => NotifyObservers(ManagedJobsChanged);
        }
        WriteStatus();
    }
    public async Task SetGamingModeAsync(bool enabled)
    {
        if (Interlocked.Exchange(ref gamingMode, enabled ? 1 : 0)!=(enabled?1:0) && ManagedJobs) InvalidateDesiredState();
        if (enabled) await StopWithReasonAsync("gaming");
        else { WriteStatus(); NotifyObservers(Changed); }
    }
    private void CaptureRuntimeOutput(Process owner, string line)
    {
        // Verbose startup verifies offload. Request/token output can contain
        // private chat text, so capture runtime output only before readiness.
        if (!ReferenceEquals(process, owner)) return;
        if (State == "Starting") Log(line);
        else if (State == "Ready" && telemetry.ObserveTiming(line)) { LastUsedUtc = DateTime.UtcNow; NotifyObservers(TelemetryChanged); }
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
            try { if (!File.Exists(logFile) || new FileInfo(logFile).Length < 2_000_000) File.AppendAllText(logFile, line + Environment.NewLine); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }
    private void SetState(string state, string detail)
    {
        State = state; Detail = detail; Log(state + ": " + detail); WriteStatus(); NotifyObservers(Changed);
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
            try
            {
                if (ManagedJobs) store.WriteManagedStatus(text);
                else ProfileStore.WriteAtomic(store.StatusPath, text);
                return;
            }
            catch (PrivateSessionStorageException)
            {
                // Do not publish metadata into unverifiable storage or allow new managed work.
                if (ManagedJobs) Jobs.BlockUntilRestart();
                try { Log("Managed status not updated: private session storage unavailable."); } catch { }
                return;
            }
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
            mode = ManagedJobs ? "managed" : "legacy-direct",
            brokerPipe = ManagedJobs ? pipe?.Name : null, brokerInstance = ManagedJobs ? pipe?.Instance : null, hostProcessId = ManagedJobs ? Environment.ProcessId : (int?)null,
            profileId = ManagedJobs ? (ActiveProfile ?? idleProfile)?.Id : null,
            endpoint = !ManagedJobs && IsReady ? Endpoint : null,
            protectedApiKey = !ManagedJobs && IsReady ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey), null, DataProtectionScope.CurrentUser)) : null,
            model = ActiveProfile?.Name, processId = process is { HasExited: false } ? process.Id : (int?)null,
            lifecycle = ManagedJobs ? LifecycleDiagnostics() : null,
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
        if(ManagedJobs) InvalidateDesiredState();
        using var lease = ManagedJobs ? Jobs.TryEnter("Start") ?? throw new InvalidOperationException("Model start blocked by a managed job.") : null;
        idleProfile = null;
        await StartCoreAsync(profile, lease?.Token ?? CancellationToken.None);
    }
    private async Task StartCoreAsync(ModelProfile profile, CancellationToken token,string? requestId=null)
    {
        if (ImageBusy) throw new InvalidOperationException("Wait for image generation or cancel it before starting a text model.");
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before starting a model.");
        await gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref recoverablePortFailure,null);
            if (ManagedJobs && quarantined) throw new InvalidOperationException("Managed runtime termination was not verified. Restart the app after checking its process.");
            var oldProfile=ActiveProfile?.Id; await StopInternalAsync(); if(oldProfile is not null)RecordStop("explicit_restart",oldProfile,requestId);
            if (ManagedJobs && quarantined) throw new InvalidOperationException("Managed runtime termination was not verified.");
            if (ImageBusy) throw new InvalidOperationException("Image generation has priority. Retry text startup afterward.");
            if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before starting a model.");
            profile.Validate();
            // A busy port is an error, never an invitation to attach to or terminate somebody else's service.
            var previous=Volatile.Read(ref previousOwnedStop);
            bool cooldown=ManagedJobs && previous is not null && previous.Port==profile.Port && previous.ProfileIdentity==ProfileIdentity(profile) &&
                Stopwatch.GetElapsedTime(previous.Stamp)<=TimeSpan.FromMinutes(5);
            if(ManagedJobs)await LocalPortReadiness.WaitAsync(profile.Port,cooldown,token,LocalPortReadiness.CooldownLimit,
                ()=>SetState("Starting","Waiting for previous owned local TCP connection cooldown. Stop or Gaming cancels immediately."));
            else if(LocalPortReadiness.NormalBind(profile.Port) is not null)throw new LocalPortUnavailableException(profile.Port,false);
            token.ThrowIfCancellationRequested();
            ActiveProfile = JsonSerializer.Deserialize<ModelProfile>(JsonSerializer.Serialize(profile))!;
            apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Endpoint = $"http://127.0.0.1:{profile.Port}";
            gpuLayers = 0; Compute = "Detecting";
            logs.Clear();
            logFile = Path.Combine(store.Folder, "latest-server.log");
            File.WriteAllText(logFile, "");
            starting = CancellationTokenSource.CreateLinkedTokenSource(token); starting.CancelAfter(TimeSpan.FromMinutes(5));
            SetState("Starting", "Loading model. The first start may take a little longer.");
            // The runtime reads its key at launch from a file in the per-user folder that only this account and SYSTEM can open.
            keyFile = profile.Runtime == "llama.cpp" ? store.CreatePrivateSessionKey(apiKey) : null;
            process = new Process { StartInfo = BuildStartInfo(profile, apiKey, keyFile), EnableRaisingEvents = true };
            var owned = process;
            owned.OutputDataReceived += (_, e) => { if (e.Data is not null) CaptureRuntimeOutput(owned, e.Data); };
            owned.ErrorDataReceived += (_, e) => { if (e.Data is not null) CaptureRuntimeOutput(owned, e.Data); };
            owned.Exited += (_, _) => _ = Task.Run(async () => {
                await gate.WaitAsync();
                try { if (ReferenceEquals(process, owned) && State == "Ready") { var code = owned.ExitCode; var id=ActiveProfile?.Id; await StopInternalAsync(); RecordStop("runtime_exit",id,null); SetState("Failed", $"The model process exited (code {code}). See Logs."); } }
                finally { gate.Release(); }
            });
            job = new ProcessJob();
            if (!owned.Start()) throw new InvalidOperationException("Unable to start model runtime.");
            processStarted=true;
            try { job.Add(owned);processJobAttached=true; }
            catch
            {
                if(ManagedJobs)QuarantineManagedRuntime(); // root/tree ownership could not be established
                else owned.Kill(true);
                throw;
            }
            owned.BeginOutputReadLine(); owned.BeginErrorReadLine();
            while (!starting.IsCancellationRequested)
            {
                if (owned.HasExited) throw new InvalidOperationException($"Model runtime exited during startup (code {owned.ExitCode}). See Logs.");
                using var ping = CancellationTokenSource.CreateLinkedTokenSource(starting.Token);
                ping.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    if (ManagedJobs && !OwnedLoopbackListener.IsExclusive(profile.Port, owned.Id)) { await Task.Delay(100, starting.Token); continue; }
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
            var id=ActiveProfile?.Id??profile.Id; await StopInternalAsync();
            if(ManagedJobs && ex is LocalPortUnavailableException portFailure && !ManagedRestartRequired && process is null && ActiveProfile is null)
            {
                try{Volatile.Write(ref recoverablePortFailure,new(ProfileIdentity(profile),TextDispatchIdentity(profile)));}catch{/* recovery remains unavailable */}
                RecordStartFailure(portFailure.Code,profile.Id,requestId,Volatile.Read(ref recoverablePortFailure) is not null);
            }
            RecordStop(ex is OperationCanceledException?"start_cancelled":"start_failed",id,requestId); SetState(ManagedJobs&&quarantined?"Failed":ex is OperationCanceledException ? "Stopped" : "Failed", ManagedJobs&&quarantined?"Owned runtime cleanup unverified; restart required.":ex.Message);
            throw;
        }
        finally { starting?.Dispose(); starting = null; gate.Release(); }
    }
    public Task StopAsync()=>StopWithReasonAsync("explicit_stop");
    private async Task StopWithReasonAsync(string reason)
    {
        RecordStopIntent(reason);
        if(ManagedJobs) InvalidateDesiredState();
        using var pause = ManagedJobs ? await Jobs.PauseAsync() : null;
        idleProfile = null;
        await StopCoreAsync(reason);
    }
    private async Task StopCoreAsync(string reason="image_restore_suppressed",string? requestId=null)
    {
        CancelImage();
        try { starting?.Cancel(); } catch (ObjectDisposedException) { }
        await gate.WaitAsync();
        try { var hadOwner=process is not null || ActiveProfile is not null || State!="Stopped"; var id=ActiveProfile?.Id ?? idleProfile?.Id; if (process is not null) SetState("Stopping", "Stopping the model."); await StopInternalAsync(); if(hadOwner)RecordStop(reason,id,requestId); if (ManagedJobs && quarantined) SetState("Failed", "Owned model exit not verified; managed jobs blocked."); else SetState("Stopped", "Model stopped. GPU memory released."); }
        finally { gate.Release(); }
    }
    private async Task StopInternalAsync()
    {
        await StopMonitoringAsync();
        var previousProfile=ActiveProfile; var owned=process;process=null;
        var ownedJob=job;job=null;
        bool launched=processStarted, attached=processJobAttached;
        processStarted=processJobAttached=false;
        if(ManagedJobs)
        {
            try
            {
                if(ownedJob is not null && !await ownedJob.TerminateAndWaitEmptyAsync(TimeSpan.FromSeconds(10)))
                {
                    QuarantineManagedRuntime();Log("Owned text job process count did not reach zero. Managed jobs blocked.");
                }
                if(launched)
                {
                    if(!attached || ownedJob is null)QuarantineManagedRuntime();
                    if(owned is null)QuarantineManagedRuntime();
                    else
                    {
                        try
                        {
                            if(!owned.HasExited)
                            {
                                if(!attached || quarantined)owned.Kill(true);
                                await owned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                            }
                        }
                        catch(Exception)
                        {
                            QuarantineManagedRuntime();Log("Owned text root exit could not be verified. Managed jobs blocked.");
                        }
                    }
                }
            }
            catch(Exception){QuarantineManagedRuntime();Log("Unexpected text runtime cleanup failure; managed jobs blocked.");}
            finally {try{ownedJob?.Dispose();}catch{QuarantineManagedRuntime();}finally{owned?.Dispose();}}
        }
        else if(owned is not null)
        {
            try { if(!owned.HasExited){owned.Kill(true);await owned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));} }
            catch(TimeoutException){Log("The model process did not exit within 10 seconds; closing its job to end it.");}
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){Log("Stopping the model process reported: "+ex.Message);}
            finally {owned.Dispose();ownedJob?.Dispose();}
        }
        else ownedJob?.Dispose();
        if(ManagedJobs && launched && attached && owned is not null && previousProfile is not null && !ManagedRestartRequired)
            Volatile.Write(ref previousOwnedStop,new(ProfileIdentity(previousProfile),previousProfile.Port,Stopwatch.GetTimestamp()));
        DeleteKeyFile();
        Endpoint = ""; apiKey = ""; Compute = "Not running"; ActiveProfile = null;
        telemetry.Reset("Stopped"); NotifyObservers(TelemetryChanged);
    }
    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref shuttingDown,1); if(ManagedJobs) InvalidateDesiredState();
        try { if (pipe is not null) await pipe.DisposeAsync(); }
        finally { try { await StopWithReasonAsync("shutdown"); } finally { http.Dispose(); } }
    }
    public async Task<bool> TryUnloadIdleAsync(string profileId, int minutes, DateTime nowUtc)
    {
        if (!ManagedJobs) return false;
        using var lease = Jobs.TryEnter("Idle unload");
        if (lease is null || !IsReady || GamingMode || ActiveProfile?.Id != profileId || minutes <= 0 ||
            nowUtc - LastUsedUtc < TimeSpan.FromMinutes(minutes)) return false;
        idleProfile = ActiveProfile;
        await StopCoreAsync("idle_unload");
        if (quarantined) { idleProfile = null; WriteStatus(); return false; }
        return true;
    }
    public async Task WakeManagedIdleAsync(string profileId, CancellationToken token)
    {
        if (!ManagedJobs) throw new InvalidOperationException("Managed mode required.");
        using var lease = await Jobs.EnterAsync("Chat wake", token);
        lease.Token.ThrowIfCancellationRequested();
        if (GamingMode || quarantined) throw new InvalidOperationException("Managed jobs are unavailable.");
        var saved = store.Load().Profiles.Where(p => p.Id == profileId).ToArray();
        if (saved.Length != 1) throw new InvalidOperationException("Idle profile no longer exists.");
        if (IsReady && ActiveProfile is { } current && ProfileIdentity(current) == ProfileIdentity(saved[0])) return;
        if (idleProfile is not { } sleeping || sleeping.Id != profileId || ProfileIdentity(sleeping) != ProfileIdentity(saved[0]))
            throw new InvalidOperationException("Idle profile changed. Start the model explicitly.");
        await StartCoreAsync(saved[0], lease.Token);
        idleProfile = null; WriteStatus();
    }
    private static string ProfileIdentity(ModelProfile p) => JsonSerializer.Serialize(p);
    private async Task<ModelProfile> EnsureBrokerProfileAsync(string id, ManagedJobRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (GamingMode) throw new InvalidOperationException("Gaming mode enabled.");
        var current = ActiveProfile ?? idleProfile;
        var prefs = store.Load();
        var saved = prefs.Profiles.Where(p => p.Id == id).ToArray();
        if (quarantined || prefs.GamingMode || prefs.SelectedId != id || current is null || current.Id != id || current.Runtime != "llama.cpp" || current.Acceleration != "Vulkan" || saved.Length != 1 || ProfileIdentity(saved[0]) != ProfileIdentity(current))
            throw new InvalidOperationException("Requested profile is no longer active or idle-unloaded. Start it explicitly.");
        ValidateBytePinFiles(current, request, token);
        if (!IsReady)
        {
            if (idleProfile is null) throw new InvalidOperationException("Start the requested model explicitly.");
            await StartCoreAsync(saved[0], token);
            idleProfile = null; WriteStatus();
        }
        token.ThrowIfCancellationRequested();
        if (!IsReady || ActiveProfile?.Id != id) throw new InvalidOperationException("Model identity changed.");
        return ActiveProfile;
    }
    private async Task QuarantineFailedJobAsync(string? requestId=null)
    {
        // HTTP cancellation alone is not proof the GPU request ended. Kill our owned runtime
        // while the lease is still held; callers explicitly start again, no automatic replay.
        idleProfile = null;
        await StopCoreAsync(requestId is null?"managed_chat_failed":"managed_byte_failed_after_dispatch",requestId);
    }
}
