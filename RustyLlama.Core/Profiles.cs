using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
namespace RustyLlama;

public sealed class ModelProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New model";
    public string Runtime { get; set; } = "llama.cpp";
    public string Executable { get; set; } = "";
    public string Model { get; set; } = "";
    public string Acceleration { get; set; } = "Auto";
    public string Device { get; set; } = "";
    public int Context { get; set; } = 4096;
    public int Port { get; set; } = 8088;
    public bool ExcludeOverlays { get; set; } = true;
    public override string ToString() => Name;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100) throw new ArgumentException("Enter a model name of 1–100 characters.");
        if (Runtime is not ("llama.cpp" or "llamafile")) throw new ArgumentException("Choose llama.cpp or llamafile.");
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable) || !Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an existing runtime .exe file.");
        if (!Path.IsPathFullyQualified(Model) || !File.Exists(Model) || !Model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an existing GGUF model file.");
        if (Acceleration is not ("Vulkan" or "Auto" or "CPU")) throw new ArgumentException("Choose Vulkan, Auto, or CPU.");
        if (Context < 512 || Context > 131072) throw new ArgumentException("Context must be between 512 and 131072.");
        if (Port < 1024 || Port > 65535) throw new ArgumentException("Port must be between 1024 and 65535.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(Device, @"^(Vulkan|CUDA|ROCm|HIP)\d+$") && Device != "")
            throw new ArgumentException("Device must be a name such as Vulkan0, or blank for automatic selection.");
    }
}

public sealed class Preferences
{
    public List<ModelProfile> Profiles { get; set; } = [];
    public string SelectedId { get; set; } = "";
    public string ThemeMode { get; set; } = "Dark";
    public string AccentName { get; set; } = "Midnight Purple";
    public string CustomAccent { get; set; } = "#D58AFF";
    public string UiFont { get; set; } = "Barlow";
    public bool StartInTray { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool AutoStartModel { get; set; }
    public bool GamingMode { get; set; }
    public string TextRuntime { get; set; } = "";
    public ImageProfile Image { get; set; } = new();
    public bool ConfirmExit { get; set; } = true;
    public bool TrayNotifications { get; set; }
    public bool CheckUpdatesOnStart { get; set; } = true;
    public bool ShowInTaskbar { get; set; } = true;
    public string ChatStyle { get; set; } = "bubbles";
    public bool ChatTimestamps { get; set; } = true;
    public bool ChatAvatars { get; set; } = true;
    public string ChatDensity { get; set; } = "comfortable";
    public bool SidebarEnabled { get; set; }
    public bool SidebarReserveSpace { get; set; }
    public string SidebarEdge { get; set; } = "Right";
    public string SidebarMonitor { get; set; } = "Current";
    public int SidebarWidth { get; set; } = 400;
    /// <summary>"Pending" (new user), "Later", "Skipped" or "Done". Existing installs default to Done so upgrades are not interrupted.</summary>
    public string SetupWizard { get; set; } = "Done";
    // Usage overlay
    public bool OverlayOnStart { get; set; }
    public string OverlayCorner { get; set; } = "Top right";
    public double? OverlayLeft { get; set; }
    public double? OverlayTop { get; set; }
    public int OverlayOpacity { get; set; } = 90;
    public int OverlayTextSize { get; set; } = 13;
    public bool OverlayLocked { get; set; }
    public bool OverlayClickThrough { get; set; }
    public string OverlayHotkey { get; set; } = "Ctrl+Alt+L";
    // Quick chat bar
    public bool ChatBarEnabled { get; set; } = true;
    public string ChatBarHotkey { get; set; } = "Ctrl+Alt+Space";
    public DateTime LastUpdateCheck { get; set; }
    public bool RememberWindowSize { get; set; } = true;
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 780;
    public string DownloadFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RustyLlama", "Models");
}

public sealed class ProfileStore
{
    public string Folder { get; }
    public string SettingsPath => Path.Combine(Folder, "settings.json");
    public string StatusPath => Path.Combine(Folder, "connection.json");
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public ProfileStore(string? folder = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustyLlama");
        Directory.CreateDirectory(Folder);
        // Connection metadata includes a short-lived local API key. Restrict this directory to this user and SYSTEM.
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Folder).SetAccessControl(security);
    }
    public Preferences Load()
    {
        if (File.Exists(SettingsPath))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsPath), Json) ?? throw new InvalidDataException("Empty settings.");
                settings.Profiles ??= [];
                settings.Image ??= new();
                if (settings.Profiles.Count > 100 || settings.Profiles.Any(p => p is null || !Guid.TryParse(p.Id, out _)))
                    throw new InvalidDataException("Invalid model profiles.");
                if (settings.Profiles.Select(p => p.Id).Distinct().Count() != settings.Profiles.Count) throw new InvalidDataException("Duplicate profile identifiers.");
                return settings;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                File.Copy(SettingsPath, SettingsPath + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".invalid", true);
            }
        }
        return InitialSetup(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
    }
    public static Preferences InitialSetup(string documents)
    {
        var root = Path.Combine(documents, "ChatGPT", "Llama");
        var runtime = Path.Combine(root, "llama-cpp-b12855-vulkan");
        var exe = Directory.Exists(runtime) ? Directory.EnumerateFiles(runtime, "llama-server.exe", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).FirstOrDefault() : null;
        var model = Path.Combine(root, "coder.gguf");
        if (exe is not null && File.Exists(model))
        {
            var profile = new ModelProfile { Name = "Qwen Coding · 14B", Executable = exe, Model = model, Acceleration = "Vulkan", Device = "Vulkan0", Context = 8192 };
            return new Preferences { Profiles = [profile], SelectedId = profile.Id, TextRuntime = exe, SetupWizard = "Pending" };
        }
        return new Preferences { DownloadFolder = Path.Combine(documents, "RustyLlama", "Models"), SetupWizard = "Pending" };
    }
    public void Save(Preferences settings) => WriteAtomic(SettingsPath, JsonSerializer.Serialize(settings, Json));
    public static void WriteAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, text); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
