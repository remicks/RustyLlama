using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using RustyLlama;

if(args is ["--sleep-fixture",var sleepMarker]) { File.WriteAllText(sleepMarker,Environment.ProcessId.ToString()); await Task.Delay(TimeSpan.FromSeconds(60));return; }
if(args is ["--port-client-fixture",var portFixture]) { await ManagedImageClientFixture.RunAsync(portFixture,false,true);return; }
if(args is ["--managed-start-client-fixture",var startFixture]) { await ManagedImageClientFixture.RunAsync(startFixture,false);return; }
if(args is ["--managed-image-client-fixture",var imageFixture]) { await ManagedImageClientFixture.RunAsync(imageFixture);return; }
if (args is ["--managed-client-fixture", var fixtureFolder]) { await using var fixtureServer = new ModelServer(new ProfileStore(fixtureFolder),false,true); await Task.Delay(TimeSpan.FromSeconds(30)); return; }
if (args is ["--session-storage-fixture"])
{
    var isolated = Path.Combine(Path.GetTempPath(), "RustyLlama-session-storage-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(isolated);
    try
    {
        await SessionKeySecurityTests.RunAsync(isolated, (ok,name) => { if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name); });
    }
    finally { Directory.Delete(isolated,true); }
    return;
}
if (args.Contains("--hardware-info")) { Console.WriteLine(JsonSerializer.Serialize(HardwareInfo.Capture())); return; }
if (args.Contains("--live-runtimes")) { await LiveRuntimeCheck.RunAsync(); return; }
if (args.Contains("--prompt-file")) { await ImageTests.FakeImageAsync(args); return; }
if (args.Contains("-m")) { await FakeServer.RunAsync(args); return; }
var root = Path.Combine(Path.GetTempPath(), "RustyLlama-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); passed++; }
try
{
    if(args.Contains("--byte-response-only")) { ByteResponseDiagnosticTests.Run(Check);Console.WriteLine($"All {passed} Byte response checks passed.");return; }
    if(args.Contains("--managed-status-only")) { await ManagedStatusProofTests.RunAsync(Check);Console.WriteLine($"All {passed} managed-status proof checks passed.");return; }
    if(args.Contains("--managed-status-native")) { await ManagedStatusNativeTests.RunAsync(Path.Combine(root,"managed-status-native"),Check);Console.WriteLine($"All {passed} managed-status native checks passed.");return; }
    if (args.Contains("--port-recovery-only")) { await LocalPortRecoveryTests.RunAsync(Path.Combine(root,"port-recovery"),Check,args.Length==2?int.Parse(args[1]):null); Console.WriteLine($"All {passed} port-recovery checks passed."); return; }
    if (args.Contains("--managed-lifecycle-only")) { await ManagedLifecycleBrokerTests.RunAsync(Path.Combine(root,"managed-lifecycle"),Check); Console.WriteLine($"All {passed} managed-lifecycle checks passed."); return; }
    if (args.Contains("--managed-start-only")) { await ManagedStartBrokerTests.RunAsync(Path.Combine(root,"managed-start"),Check); Console.WriteLine($"All {passed} managed-start checks passed."); return; }
    if (args.Contains("--managed-reference-only")) { await ManagedImageReferenceTests.RunAsync(Path.Combine(root,"managed-reference"),Check); Console.WriteLine($"All {passed} managed-reference checks passed."); return; }
    if (args.Contains("--managed-image-only")) { await ManagedImageBrokerTests.RunAsync(Path.Combine(root,"managed-image"),Check); Console.WriteLine($"All {passed} managed-image checks passed."); return; }
    if (args.Contains("--managed-broker-only")) { await ManagedBrokerTests.RunAsync(Path.Combine(root, "managed-broker"), Check); Console.WriteLine($"All {passed} managed-broker checks passed."); return; }
    ByteResponseDiagnosticTests.Run(Check);
    var palette = FamilyPalette.Write("#aB1234");
    using (var paletteStream = new MemoryStream(palette))
        Check(FamilyPalette.Read(paletteStream) == "#AB1234" && Encoding.UTF8.GetString(palette) == """{"format":"family-palette","version":1,"accent":"#AB1234"}""",
              "Family palette round trips as exact schema and uppercase accent");
    string validPalette = Encoding.UTF8.GetString(palette);
    bool RejectPalette(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        try { FamilyPalette.Read(stream); return false; }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { return true; }
    }
    var bomPalette = "\uFEFF" + validPalette;
    var bomAtLimit = bomPalette + new string(' ', FamilyPalette.MaxBytes - Encoding.UTF8.GetByteCount(bomPalette));
    using (var bomInput = new MemoryStream(Encoding.UTF8.GetBytes(bomAtLimit)))
        Check(FamilyPalette.Read(bomInput) == "#AB1234" && RejectPalette(bomAtLimit + " "), "optional UTF-8 BOM counts toward the palette size limit");
    Check(RejectPalette(validPalette + new string(' ', FamilyPalette.MaxBytes)) &&
          RejectPalette(validPalette[..^1]) && RejectPalette("[]"), "Palette rejects oversize, malformed JSON, and non-object data");
    Check(RejectPalette(validPalette.Replace("family-palette", "other")) &&
          RejectPalette(validPalette.Replace("\"version\":1", "\"version\":2")) &&
          RejectPalette(validPalette.Replace("\"version\":1", "\"version\":1.0")), "Palette rejects an incompatible format or version");
    Check(RejectPalette(validPalette.Replace("#AB1234", "AB1234")) &&
          RejectPalette(validPalette.Replace("#AB1234", "#ABCDEF12")) &&
          RejectPalette(validPalette.Replace("#AB1234", "#ＡB1234")), "Palette accepts only # plus six ASCII hex digits");
    Check(RejectPalette(validPalette.Replace(",\"accent\":\"#AB1234\"", "")) &&
          RejectPalette(validPalette.Insert(1, "\"accent\":\"#112233\",")) &&
          RejectPalette(validPalette.Insert(1, "\"url\":\"https://example.test/palette\",")) &&
          RejectPalette(validPalette.Insert(1, "\"mode\":\"Light\",")), "Palette rejects missing, duplicate and extra fields");
    var originalLook = new Preferences { UiFont = "Poppins", SaveChatHistory = true };
    var newLook = new Preferences { ThemeMode = "Light", AccentName = "Custom", CustomAccent = "#010203", ChatDensity = "compact", ChatAvatars = false };
    Check(!AppearanceOptions.TrySave(originalLook, newLook, () => false) &&
          (originalLook.ThemeMode, originalLook.AccentName, originalLook.CustomAccent, originalLook.UiFont, originalLook.ChatDensity, originalLook.ChatAvatars) ==
          ("Dark", "Midnight Purple", "#D58AFF", "Poppins", "comfortable", true) && originalLook.SaveChatHistory,
          "Failed appearance save restores last applied preferences without modifying unrelated state");
    Check(AppearanceOptions.TrySave(originalLook, newLook, () => originalLook.CustomAccent == "#010203") &&
          originalLook.ThemeMode == "Light" && originalLook.SaveChatHistory, "Successful appearance save commits only appearance fields");
    originalLook.Replies = new() { ["old"] = new() };
    var edit = originalLook.StageSettingsEdit();
    edit.Replies!.Clear(); edit.SaveChatHistory = false;
    Check(originalLook.Replies.Count == 1 && originalLook.SaveChatHistory, "Unsaved Settings drafts never modify saved replies or toggles");

    var store = new ProfileStore(root);
    var settings = store.Load();
    if (settings.Profiles.Count == 0) settings.Profiles.Add(new ModelProfile());
    store.Save(settings);
    Check(store.Load().Profiles[0].Id == settings.Profiles[0].Id, "Profile settings round trip");
    settings.StartInTray = true; settings.MinimizeToTray = false; settings.CloseToTray = false; settings.AutoStartModel = true; settings.TrayNotifications = true;
    store.Save(settings);
    var restored = store.Load();
    Check(restored.StartInTray && !restored.MinimizeToTray && !restored.CloseToTray && restored.AutoStartModel && restored.TrayNotifications, "Window and startup preferences persist independently");
    Check(!StartupPresentation.ShouldReveal([], true) && StartupPresentation.ShouldReveal([], false),
          "Normal app launches honor the tray preference independently of Windows sign-in startup");
    Check(!StartupPresentation.ShouldReveal(["--launch-to-tray"], true) &&
          !StartupPresentation.ShouldReveal(["--launch-to-tray"], false),
          "An explicit launch-to-tray shortcut hides the window independently of Windows sign-in startup");
    Check(!StartupPresentation.ShouldReveal(["--tray"], true) && StartupPresentation.ShouldReveal(["--tray"], false),
          "Existing Windows sign-in entries honor the independent tray preference");
    Check(!StartupPresentation.ShouldReveal(["--after-update", "42", "--tray"], false) &&
          StartupPresentation.ShouldReveal(["--after-update", "42"], true),
          "Updating preserves whether the old window was hidden");
    Console.WriteLine("Directory permission hardening available: " + new DirectoryInfo(root).GetAccessControl().AreAccessRulesProtected);
    var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes("test-key"), null, DataProtectionScope.CurrentUser);
    Check(Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser)) == "test-key", "Windows user-bound API-key encryption round trip");
    File.WriteAllText(store.SettingsPath, "{broken json");
    _ = store.Load();
    Check(Directory.GetFiles(root, "*.invalid").Length == 1, "Corrupt settings are preserved and recover safely");
    var exe = Path.Combine(root, "runtime with spaces.exe"); File.WriteAllText(exe, "");
    var model = Path.Combine(root, "model with spaces.gguf"); File.WriteAllText(model, "");
    var profile = new ModelProfile { Executable = exe, Model = model };
    var info = ModelServer.BuildStartInfo(profile, "test-key");
    Check(!info.UseShellExecute && info.CreateNoWindow, "Model process has no terminal or shell");
    var hostIndex = info.ArgumentList.IndexOf("--host");
    Check(hostIndex >= 0 && info.ArgumentList[hostIndex + 1] == "127.0.0.1", "Model binds only to loopback");
    Check(info.ArgumentList.Contains(model) && !info.Arguments.Contains(model), "Paths with spaces use structured process arguments");
    Check(info.Environment["VK_LOADER_LAYERS_DISABLE"] == "~implicit~", "Overlay exclusion is scoped to child environment");
    var keyed = ModelServer.BuildStartInfo(profile, "secret-session-key", Path.Combine(root, "key.txt"));
    Check(!keyed.ArgumentList.Contains("secret-session-key") && keyed.ArgumentList.Contains("--api-key-file") && !keyed.ArgumentList.Contains("--api-key"),
          "The llama.cpp session key is passed in a private file, not on the command line");
    var invalid = new ModelProfile { Executable = exe, Model = model, Port = 80 };
    bool rejected = false; try { invalid.Validate(); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "Invalid server port is rejected");
    profile.Acceleration = "CPU"; info = ModelServer.BuildStartInfo(profile, "key");
    Check(info.ArgumentList.Contains("none") && info.ArgumentList.Contains("0"), "Explicit CPU mode disables offloading");
    // Advanced llama.cpp options: defaults change nothing; each option maps to its flag; extra arguments are allowlisted.
    var plain = new ModelProfile { Executable = exe, Model = model, Acceleration = "Vulkan" };
    var baseArgs = ModelServer.BuildStartInfo(plain, "key").ArgumentList.ToList();
    Check(baseArgs.SkipWhile(a => a != "-ngl").Skip(1).FirstOrDefault() == "999" && !baseArgs.Intersect(["-fa", "-ctk", "-ctv", "-t", "--n-cpu-moe"]).Any(),
          "Default advanced options leave the start arguments unchanged");
    var tuned = new ModelProfile { Executable = exe, Model = model, Acceleration = "Vulkan", GpuLayers = "auto", FlashAttention = "on", KvCacheType = "q8_0", Threads = 8, CpuMoeLayers = 12, ExtraArguments = "-ub 1024 -lm mlock -ts 3,1" };
    var tunedArgs = string.Join(" ", ModelServer.BuildStartInfo(tuned, "key").ArgumentList);
    Check(tunedArgs.Contains("-ngl auto") && tunedArgs.Contains("-fa on") && tunedArgs.Contains("-ctk q8_0 -ctv q8_0") && tunedArgs.Contains("-t 8")
          && tunedArgs.Contains("--n-cpu-moe 12") && tunedArgs.EndsWith("-ub 1024 -lm mlock -ts 3,1") && tunedArgs.Contains("--host 127.0.0.1"),
          "Advanced options map to llama.cpp flags without touching host or key");
    tuned.GpuLayers = "20"; Check(string.Join(" ", ModelServer.BuildStartInfo(tuned, "key").ArgumentList).Contains("-ngl 20"), "A custom GPU layer count is passed through");
    tuned.Acceleration = "CPU"; var cpuArgs = ModelServer.BuildStartInfo(tuned, "key").ArgumentList.ToList();
    Check(cpuArgs.SkipWhile(a => a != "-ngl").Skip(1).FirstOrDefault() == "0", "CPU mode ignores the GPU layer setting");
    bool Rejects(Action<ModelProfile> change)
    {
        var p = new ModelProfile { Executable = exe, Model = model }; change(p);
        try { p.Validate(); return false; } catch (ArgumentException) { return true; }
    }
    Check(Rejects(p => p.ExtraArguments = "--host 0.0.0.0") && Rejects(p => p.ExtraArguments = "--api-key x") && Rejects(p => p.ExtraArguments = "--port 9000")
          && Rejects(p => p.ExtraArguments = "-m other.gguf") && Rejects(p => p.ExtraArguments = "--hf-repo a/b") && Rejects(p => p.ExtraArguments = "--log-file x.txt"),
          "Extra arguments can't change the address, key, model, downloads or logging");
    Check(Rejects(p => p.ExtraArguments = "-ub") && Rejects(p => p.ExtraArguments = "-ub C:\\x") && Rejects(p => p.ExtraArguments = "-ub 512 -ub 256")
          && Rejects(p => p.ExtraArguments = "-ub \"512\"") && Rejects(p => p.ExtraArguments = new string('a', 301)),
          "Extra arguments need plain values, once each, within 300 characters");
    Check(Rejects(p => p.GpuLayers = "1000") && Rejects(p => p.GpuLayers = "-1") && Rejects(p => p.GpuLayers = "07") && Rejects(p => p.FlashAttention = "yes")
          && Rejects(p => p.KvCacheType = "q2_k") && Rejects(p => { p.KvCacheType = "q4_0"; p.FlashAttention = "off"; }) && Rejects(p => p.Threads = 999)
          && Rejects(p => { p.Runtime = "llamafile"; p.Threads = 4; }) && !Rejects(p => { p.GpuLayers = "0"; p.KvCacheType = "q4_0"; p.ExtraArguments = "--load-mode mmap+mlock -sm row"; }),
          "Advanced option values are validated");
    var legacy = JsonSerializer.Deserialize<ModelProfile>("""{"Name":"Old","Runtime":"llama.cpp","Context":8192}""", ProfileStore.Json)!;
    Check(legacy.GpuLayers == "all" && legacy.FlashAttention == "auto" && legacy.KvCacheType == "f16" && legacy.ExtraArguments == "" && !LlamaOptions.HasAdvanced(legacy),
          "Profiles saved before advanced options load with the defaults");
    await using (var server = new ModelServer(store))
    {
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        profile.Port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        rejected = false; try { await server.StartAsync(profile); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && server.State == "Failed", "Busy ports fail without attaching to another service");
        await server.StopAsync();
        using var status = JsonDocument.Parse(File.ReadAllText(store.StatusPath));
        Check(status.RootElement.GetProperty("protectedApiKey").ValueKind == JsonValueKind.Null, "Stopped state clears the API key");
    }
    await DownloadTests.RunAsync(Path.Combine(root, "downloads"), Check);
    await ParallelDownloadTests.RunAsync(Path.Combine(root, "parallel-downloads"), Check);
    TelemetryTests.Run(Check);
    await StreamingTests.RunAsync(Check);
    await ImageTests.RunAsync(Path.Combine(root, "images"), Check);
    await UpdateTests.RunAsync(Path.Combine(root, "updates"), Check);
    LayoutTests.Run(Path.Combine(root, "layout"), Check);
    await RuntimeTests.RunAsync(Path.Combine(root, "runtimes"), Check);
    if (args.Contains("--skip-install-tests")) Console.WriteLine("SKIPPED: Registry/shortcut installation tests (explicit restricted-environment option).");
    else InstallTests.Run(Path.Combine(root, "install"), Check);
    OverlayTests.Run(Path.Combine(root, "overlay"), Check);
    await PortableTests.RunAsync(Path.Combine(root, "portable"), Check);
    await CloudTests.RunAsync(Path.Combine(root, "cloud"), Check);
    await ProjectChatToolsTests.RunAsync(Path.Combine(root, "project-chat-tools"), Check);
    await ModelWorkflowTests.RunAsync(Path.Combine(root, "workflow"), Check);
    ContextTests.Run(Path.Combine(root, "context"), Check);
    ConversationDeletionTests.Run(Path.Combine(root, "conversation-deletion"), Check);
    await EngineAdvisorTests.RunAsync(Check);
    await LocalEngineTests.RunAsync(Path.Combine(root, "local-engines"), Check);
    await FakeServer.TestLifecycleAsync(Path.Combine(root, "fake-lifecycle"), Check);
    await ManagedStatusProofTests.RunAsync(Check);
    await ManagedStatusNativeTests.RunAsync(Path.Combine(root,"managed-status-native"),Check);
    await ManagedBrokerTests.RunAsync(Path.Combine(root, "managed-broker"), Check);
    await ManagedImageBrokerTests.RunAsync(Path.Combine(root,"managed-image"),Check);
    await ManagedImageReferenceTests.RunAsync(Path.Combine(root,"managed-reference"),Check);
    await ManagedStartBrokerTests.RunAsync(Path.Combine(root,"managed-start"),Check);
    await ManagedLifecycleBrokerTests.RunAsync(Path.Combine(root,"managed-lifecycle"),Check);
    await LocalPortRecoveryTests.RunAsync(Path.Combine(root,"port-recovery"),Check);
    await SessionKeySecurityTests.RunAsync(Path.Combine(root,"session-key-acl"),Check);
    if (args.Contains("--integration"))
    {
        // Explicitly opt in and provide known local paths. Never auto-discover a user's model.
        var devExe = Environment.GetEnvironmentVariable("RUSTYLLAMA_TEST_RUNTIME");
        var devModel = Environment.GetEnvironmentVariable("RUSTYLLAMA_TEST_MODEL");
        if (string.IsNullOrWhiteSpace(devExe) || !Path.IsPathFullyQualified(devExe) || !File.Exists(devExe) ||
            string.IsNullOrWhiteSpace(devModel) || !Path.IsPathFullyQualified(devModel) || !File.Exists(devModel))
            throw new Exception("FAIL: --integration requires explicit RUSTYLLAMA_TEST_RUNTIME and RUSTYLLAMA_TEST_MODEL paths.");
        var actualStore = new ProfileStore(Path.Combine(root, "integration"));
        var actual = new ModelProfile { Name = "Qwen Coding · 14B", Executable = devExe, Model = devModel, Acceleration = "Vulkan", Device = "Vulkan0", Context = 8192, Port = 18649 };
        await using var server = new ModelServer(actualStore);
        await server.StartAsync(actual);
        Check(server.IsReady && server.Compute.StartsWith("GPU"), "Real Qwen model starts with verified GPU offload");
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var unauthorized = await http.GetAsync(server.Endpoint + "/v1/models");
        Check(unauthorized.StatusCode == HttpStatusCode.Unauthorized, "Unauthenticated API calls are rejected");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var privacyMarker = "PRIVATE_CHAT_" + Guid.NewGuid().ToString("N");
        var answer = await server.ChatAsync([new ChatMessage("user", privacyMarker + "\nGive three concise edge cases to test when building a Windows tray app that starts and stops local model servers. Do not write code.")], timeout.Token);
        Check(answer.Length > 20, "Authenticated local chat returns a response");
        Check(!server.LogText.Contains(privacyMarker) && !File.ReadAllText(Path.Combine(actualStore.Folder, "latest-server.log")).Contains(privacyMarker), "Private chat prompts are excluded from persisted and in-app logs");
        Console.WriteLine("Local model test suggestions:\n" + answer);
        using var connection = JsonDocument.Parse(File.ReadAllText(actualStore.StatusPath));
        var rawKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(connection.RootElement.GetProperty("protectedApiKey").GetString()!), null, DataProtectionScope.CurrentUser));
        Check(!File.ReadAllText(actualStore.StatusPath).Contains(rawKey), "Discovery file does not store the API key in plaintext");
        server.Log("Probe secret: " + rawKey);
        Check(!server.LogText.Contains(rawKey), "API key is redacted from logs");
        await server.StopAsync();
        Check(server.State == "Stopped" && server.Endpoint == "", "Real model stop releases the owned process");
    }
    Console.WriteLine($"All {passed} checks passed.");
}
finally
{
    if (Path.GetFileName(root).StartsWith("RustyLlama-tests-")) Directory.Delete(root, true);
}
